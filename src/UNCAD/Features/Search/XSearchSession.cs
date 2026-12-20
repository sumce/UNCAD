using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using UNCAD.Cad;
using UNCAD.Cad.Search;
using UNCAD.Core.Search;
using UNCAD.Features.Shared;
using UNCAD.Infra;
using UNCAD.UI;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace UNCAD.Features.Search
{
    /// <summary>每次只保留一个搜索窗。所有读图、定位和选择均在原文档的命令上下文重新核实。</summary>
    internal sealed class XSearchSession
    {
        private static XSearchSession _active;
        private readonly CadContext _ctx;
        private readonly Database _db;
        private readonly XSearchWindow _window;
        private DrawingSearchSnapshot _snapshot;
        private DrawingSearchView _original;
        private ObjectId[] _selection;
        private bool _dirty, _busy, _queued, _closed;

        private XSearchSession(Document doc)
        {
            _ctx = new CadContext(doc);
            _db = _ctx.Db;
            _window = XSearchWindow.Create();
        }

        internal static void Open(CadContext ctx, ObjectId[] selection)
        {
            if (_active != null && ReferenceEquals(_active._ctx.Doc, ctx.Doc))
            {
                if (!_active._busy) _active.Read(selection);
                _active._window.FocusQuery();
                return;
            }
            _active?._window.Close();
            var session = new XSearchSession(ctx.Doc);
            try
            {
                session.Read(selection);
                session.PlaceWindow();
                session.Attach();
                _active = session;
                ModelessWindowHost.Show(session._window);
            }
            catch
            {
                session.Detach();
                try { session._window.Close(); } catch { }
                throw;
            }
        }

        private void PlaceWindow()
        {
            try
            {
                var doc = _ctx.Doc.Window;
                var origin = doc.DeviceIndependentLocation;
                var size = doc.DeviceIndependentSize;
                _window.Place(origin.X, origin.Y, size.Width, size.Height);
            }
            catch (Exception) { /* 无可用窗口坐标时沿用 UiShell 工作区布局。 */ }
        }

        private double LocateCenter()
        {
            try
            {
                var doc = _ctx.Doc.Window;
                return _window.UncoveredCenter(doc.DeviceIndependentLocation.X, doc.DeviceIndependentSize.Width);
            }
            catch (Exception) { return 0.5; }
        }

        private void Read(ObjectId[] selection)
        {
            var snapshot = DrawingSearchReader.Read(_ctx, selection);
            _snapshot = snapshot;
            _selection = selection;
            _dirty = false;
            if (_original != null && !_original.IsCurrent(_ctx)) _original = null;
            _window.SetSnapshot(snapshot.Items, selection != null, snapshot.Objects, snapshot.Skipped);
            UpdateStatus();
        }

        private void Attach()
        {
            _window.ScopeRequested += ChangeScope;
            _window.LocateRequested += Locate;
            _window.SelectRequested += Select;
            _window.RestoreRequested += Restore;
            _window.Activated += OnActivated;
            _window.Closed += OnClosed;
            _db.ObjectModified += OnChange;
            _db.ObjectAppended += OnChange;
            _db.ObjectUnappended += OnChange;
            _db.ObjectReappended += OnChange;
            _db.ObjectErased += OnErase;
            AcApp.DocumentManager.DocumentToBeDestroyed += OnDestroy;
            AcApp.DocumentManager.DocumentActivated += OnDocument;
            _ctx.Doc.CommandEnded += OnCommand;
            _ctx.Doc.CommandCancelled += OnCommand;
            _ctx.Doc.CommandFailed += OnCommand;
        }

        private void Detach()
        {
            if (_closed) return;
            _closed = true;
            if (ReferenceEquals(_active, this)) _active = null;
            _window.ScopeRequested -= ChangeScope;
            _window.LocateRequested -= Locate;
            _window.SelectRequested -= Select;
            _window.RestoreRequested -= Restore;
            _window.Activated -= OnActivated;
            _window.Closed -= OnClosed;
            // 销毁文档时 CAD 可能已经释放原生包装器。一个注销失败不能留下全局静态订阅。
            TryRemove(() => AcApp.DocumentManager.DocumentToBeDestroyed -= OnDestroy);
            TryRemove(() => AcApp.DocumentManager.DocumentActivated -= OnDocument);
            TryRemove(() => _db.ObjectModified -= OnChange);
            TryRemove(() => _db.ObjectAppended -= OnChange);
            TryRemove(() => _db.ObjectUnappended -= OnChange);
            TryRemove(() => _db.ObjectReappended -= OnChange);
            TryRemove(() => _db.ObjectErased -= OnErase);
            TryRemove(() => _ctx.Doc.CommandEnded -= OnCommand);
            TryRemove(() => _ctx.Doc.CommandCancelled -= OnCommand);
            TryRemove(() => _ctx.Doc.CommandFailed -= OnCommand);
        }

        private static void TryRemove(Action remove)
        {
            try { remove(); }
            catch (Exception ex) { Log.Warn("XSEARCH 解除订阅失败 " + ex.GetType().Name); }
        }

        private void OnClosed(object sender, EventArgs e) => Detach();
        private void OnDestroy(object sender, DocumentCollectionEventArgs e)
        {
            if (!ReferenceEquals(e.Document, _ctx.Doc)) return;
            Detach();
            try { _window.Close(); } catch (Exception) { }
        }

        private void OnActivated(object sender, EventArgs e) => QueueStatus();
        private void OnDocument(object sender, DocumentCollectionEventArgs e) => QueueStatus();
        private void OnCommand(object sender, CommandEventArgs e) => QueueStatus();
        private void OnChange(object sender, ObjectEventArgs e) => Invalidate(e.DBObject);
        private void OnErase(object sender, ObjectErasedEventArgs e) => Invalidate(e.DBObject);

        private void Invalidate(DBObject obj)
        {
            if (_dirty || _closed || obj is Viewport or ViewTableRecord or ViewportTableRecord) return;
            if (!(obj is Entity or LayerTableRecord or BlockTableRecord or DimStyleTableRecord or TextStyleTableRecord))
                return;
            _dirty = true;
            QueueStatus();
        }

        // 原生数据库回调中不访问图纸、不更新 WPF，合并一次编辑触发的多条通知。
        private void QueueStatus()
        {
            if (_queued || _closed || _window.Dispatcher.HasShutdownStarted) return;
            _queued = true;
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _queued = false;
                UpdateStatus();
            }));
        }

        private bool Active => ReferenceEquals(AcApp.DocumentManager.MdiActiveDocument, _ctx.Doc);

        private void UpdateStatus()
        {
            if (_closed) return;
            try
            {
                bool active = Active;
                bool same = active && _snapshot.IsCurrent(_ctx);
                string reason = !active ? "已切换图纸。请回到原图或在新图中运行 XSEARCH。"
                    : !same ? "空间或视口已变化，按 F5 搜索当前空间。"
                    : _dirty ? "图纸已修改，按 F5 刷新后继续定位。" : "";
                _window.SetAvailability(reason, active, same && _original != null);
            }
            catch (Exception)
            {
                _window.SetAvailability("无法访问原图纸，请重新运行 XSEARCH。", false, false);
            }
        }

        private void ChangeScope(SearchScopeRequest request) => InCommand(() =>
        {
            ObjectId[] selection = null;
            if (request == SearchScopeRequest.Refresh && _snapshot.IsCurrent(_ctx)) selection = _selection;
            if (request == SearchScopeRequest.Pick)
            {
                selection = XSearchFeature.Preselection(_ctx);
                if (selection == null)
                {
                    _ctx.Doc.Window.Focus();
                    var pick = _ctx.Ed.GetSelection(new PromptSelectionOptions
                    {
                        MessageForAdding = "\n[XSEARCH] 选择搜索范围，回车确认，Esc 保留原范围："
                    });
                    if (_closed) return;
                    if (pick.Status != PromptStatus.OK || pick.Value == null || pick.Value.Count == 0)
                    {
                        _window.Report("已取消选择，仍使用原范围。");
                        return;
                    }
                    selection = pick.Value.GetObjectIds();
                }
            }
            Read(selection);
            _window.FocusQuery();
        });

        private void RequireSnapshot()
        {
            if (_dirty || !_snapshot.IsCurrent(_ctx))
                throw new InvalidOperationException("图纸已变化，请刷新后再操作。");
        }

        private void Locate(SearchHit hit) => InCommand(() =>
        {
            if (!_window.IsCurrent(hit)) return;
            RequireSnapshot();
            var target = _snapshot.Locate(_ctx, hit);
            var previous = DrawingSearchView.Zoom(_ctx, target, LocateCenter());
            _original ??= previous;
            _window.Located(hit);
        }, continueNavigation: true);

        private void Select(IReadOnlyList<SearchHit> hits) => InCommand(() =>
        {
            if (!_window.IsCurrent(hits)) return;
            RequireSnapshot();
            ObjectId[] ids = _snapshot.MatchingObjects(_ctx, hits);
            _ctx.Ed.SetImpliedSelection(ids);
            _window.Report($"已在 CAD 选中 {ids.Length:N0} 个对象，同一对象只选择一次。");
        });

        private void Restore() => InCommand(() =>
        {
            _original?.Restore(_ctx);
            _original = null;
            _window.Restored();
        });

        private async void InCommand(Action action, bool continueNavigation = false)
        {
            if (_closed || _busy) return;
            try
            {
                if (!Active || !string.IsNullOrEmpty(_ctx.Doc.CommandInProgress)
                    || _db.TransactionManager.NumberOfActiveTransactions != 0)
                {
                    _window.Report("请先结束正在执行的 CAD 命令。");
                    return;
                }
                _busy = true;
                _window.SetBusy(true);
                bool ran = false;
                await AcApp.DocumentManager.ExecuteInCommandContextAsync(unused =>
                {
                    // 不能从宿主回调抛出异常，排队期间也可能切图、关窗或启动其他命令。
                    try
                    {
                        ran = true;
                        if (!_closed && Active && _db.TransactionManager.NumberOfActiveTransactions == 0)
                        {
                            ProductMetadata.EnsureCommandAllowed(CommandIds.Search);
                            action();
                        }
                        else if (!_closed) _window.Report("图纸忙，请稍后重试。");
                    }
                    catch (Exception ex) { ReportFailure(ex); }
                    return Task.CompletedTask;
                }, null);
                if (!ran && !_closed) _window.Report("CAD 未执行操作，请稍后重试。");
                if (continueNavigation && !_closed && Active) _window.ContinueNavigation();
            }
            catch (Exception ex) { ReportFailure(ex); }
            finally
            {
                _busy = false;
                if (!_closed)
                {
                    _window.SetBusy(false);
                    UpdateStatus();
                }
            }
        }

        private void ReportFailure(Exception ex)
        {
            if (_closed) return;
            Log.Warn("XSEARCH 操作未完成 " + ex.GetType().Name);
            _window.Report(ex is InvalidOperationException ? ex.Message
                : "无法完成操作，请确认对象仍可见并按 F5 刷新。");
        }
    }
}
