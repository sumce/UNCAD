using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Infra;
using UNCAD.UI;
using AcApp = Autodesk.AutoCAD.ApplicationServices.Application;

namespace UNCAD.Features.Shared
{
    /// <summary>非模态图纸工具共用的宿主边界。原图关闭即解绑，切图、命令排队和数据库事件在此统一守卫。</summary>
    internal abstract class DrawingWindowSession<T> where T : Window
    {
        private readonly Database _db;
        private readonly string _command;
        private bool _queued;
        protected readonly CadContext _ctx;
        protected readonly T _window;
        protected bool Dirty { get; set; }
        protected bool Busy { get; private set; }
        protected bool Closed { get; private set; }

        protected DrawingWindowSession(Document doc, T window, string command)
        {
            _ctx = new CadContext(doc);
            _db = _ctx.Db;
            _window = window;
            _command = command;
        }

        protected abstract void Disconnected();
        protected abstract void UpdateStatus();
        protected abstract void Report(string message);
        protected abstract void SetBusy(bool value);
        protected virtual void ContinueNavigation() { }

        protected void PlaceWindow()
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

        protected double LocateCenter()
        {
            try
            {
                var doc = _ctx.Doc.Window;
                return _window.UncoveredCenter(doc.DeviceIndependentLocation.X, doc.DeviceIndependentSize.Width);
            }
            catch (Exception) { return 0.5; }
        }

        protected void AttachHost()
        {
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

        protected void Detach()
        {
            if (Closed) return;
            Closed = true;
            Disconnected();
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

        private void TryRemove(Action remove)
        {
            try { remove(); }
            catch (Exception ex) { Log.Warn(_command + " 解除订阅失败 " + ex.GetType().Name); }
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
            if (Dirty || Closed || obj is Viewport or ViewTableRecord or ViewportTableRecord) return;
            if (!(obj is Entity or LayerTableRecord or BlockTableRecord or DimStyleTableRecord or TextStyleTableRecord))
                return;
            Dirty = true;
            QueueStatus();
        }

        // 原生数据库回调中不访问图纸、不更新 WPF，合并一次编辑触发的多条通知。
        private void QueueStatus()
        {
            if (_queued || Closed || _window.Dispatcher.HasShutdownStarted) return;
            _queued = true;
            _window.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                _queued = false;
                UpdateStatus();
            }));
        }

        protected bool Active => ReferenceEquals(AcApp.DocumentManager.MdiActiveDocument, _ctx.Doc);

        protected async void InCommand(Action action, bool continueNavigation = false)
        {
            if (Closed || Busy) return;
            try
            {
                if (!Active || !string.IsNullOrEmpty(_ctx.Doc.CommandInProgress)
                    || _db.TransactionManager.NumberOfActiveTransactions != 0)
                {
                    Report("请先结束正在执行的 CAD 命令。");
                    return;
                }
                Busy = true;
                SetBusy(true);
                bool ran = false;
                await AcApp.DocumentManager.ExecuteInCommandContextAsync(unused =>
                {
                    // 不能从宿主回调抛出异常，排队期间也可能切图、关窗或启动其他命令。
                    try
                    {
                        ran = true;
                        if (!Closed && Active && _db.TransactionManager.NumberOfActiveTransactions == 0)
                        {
                            ProductMetadata.EnsureCommandAllowed(_command);
                            action();
                        }
                        else if (!Closed) Report("图纸忙，请稍后重试。");
                    }
                    catch (Exception ex) { ReportFailure(ex); }
                    return Task.CompletedTask;
                }, null);
                if (!ran && !Closed) Report("CAD 未执行操作，请稍后重试。");
                if (continueNavigation && !Closed && Active) ContinueNavigation();
            }
            catch (Exception ex) { ReportFailure(ex); }
            finally
            {
                Busy = false;
                if (!Closed)
                {
                    SetBusy(false);
                    UpdateStatus();
                }
            }
        }

        private void ReportFailure(Exception ex)
        {
            if (Closed) return;
            Log.Warn(_command + " 操作未完成 " + ex.GetType().Name);
            Report(ex is InvalidOperationException ? ex.Message
                : "无法完成操作，请确认对象仍可见并按 F5 刷新。");
        }
    }
}
