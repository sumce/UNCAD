using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Infra;
using UNCAD.UI;
using AcApplication = Autodesk.AutoCAD.ApplicationServices.Application;

namespace UNCAD.Features.Fill
{
    /// <summary>
    /// 单一非模态写入评审。仅 CAD UI 线程使用；预检命令返回后不持有锁/事务，
    /// 确认时由 AutoCAD 恢复命令上下文。任何已知失效都拒绝使用旧计划。
    /// </summary>
    internal sealed class FillReviewSession
    {
        private static FillReviewSession _current;
        private readonly CadContext _ctx;
        private readonly Document _doc;
        private readonly Database _db;
        private readonly ObjectId _space;
        private readonly Window _window;
        private readonly Func<bool> _confirmed;
        private readonly Func<bool> _commit;
        private readonly string _path;
        private readonly FillWorkbookSnapshot _workbook;
        private readonly string _command;
        private readonly Dictionary<string, string> _settings;
        private readonly FillReviewSessionState _state = new FillReviewSessionState();
        private bool _closed;

        private FillReviewSession(CadContext ctx, Window window,
            Func<bool> confirmed, Func<bool> commit, string path,
            FillWorkbookSnapshot workbook, string command)
        {
            _ctx = ctx;
            _doc = ctx.Doc;
            _db = ctx.Db;
            _space = ctx.CurrentSpaceId;
            _window = window;
            _confirmed = confirmed;
            _commit = commit;
            _path = path;
            _workbook = workbook;
            _command = command;
            _settings = CaptureSettings();
        }

        internal static bool TryActivate(CadContext ctx)
        {
            var session = _current;
            if (session == null) return false;
            if (ReferenceEquals(session._doc, ctx.Doc) && !session._closed)
            {
                if (session._window.WindowState == WindowState.Minimized)
                    session._window.WindowState = WindowState.Normal;
                session._window.Activate();
            }
            else
                ctx.Write("\n[UNCAD] 已有待结束的清单核对，请先回原图纸确认或取消。");
            CancelDuplicateCommand(ctx.Operation, session._ctx.Operation);
            return true;
        }

        // CommandBase 返回时会补记成功。只取消本次重复调用，原核对仍由会话收尾。
        internal static void CancelDuplicateCommand(OperationLogScope incoming, OperationLogScope pending)
        {
            if (!ReferenceEquals(incoming, pending))
                incoming?.Cancel("已有清单核对会话，本次重复命令未提交。");
        }

        internal static void Show(CadContext ctx, Window window,
            Func<bool> confirmed, Func<bool> commit, string path,
            FillWorkbookSnapshot workbook, string command)
        {
            if (_current != null || ctx.Db.TransactionManager.NumberOfActiveTransactions != 0)
                throw new InvalidOperationException("已有核对会话或活动事务，不能打开非模态评审。");

            var session = new FillReviewSession(ctx, window, confirmed, commit,
                path, workbook, command);
            _current = session;
            ctx.OperationDeferred = true;
            try
            {
                session.Attach();
                ModelessWindowHost.Show(window);
                ctx.Write("\n[" + command + "] 预检完成，待确认；可直接缩放、平移 CAD 图纸。");
            }
            catch
            {
                ctx.OperationDeferred = false;
                session.Detach();
                if (ReferenceEquals(_current, session)) _current = null;
                try { window.Close(); } catch { }
                throw;
            }
        }

        private void Attach()
        {
            _db.ObjectModified += OnObjectChanged;
            _db.ObjectAppended += OnObjectChanged;
            _db.ObjectErased += OnObjectErased;
            _db.ObjectUnappended += OnObjectChanged;
            _db.ObjectReappended += OnObjectChanged;
            AcApplication.DocumentManager.DocumentToBeDestroyed += OnDocumentDestroy;
            _window.Closed += OnClosed;
        }

        private void Detach()
        {
            // 文档销毁路径也必须解除事件。不能因一个已释放的 native wrapper
            // 而漏掉其余订阅或保留全局会话。
            TryDetach(() => _db.ObjectModified -= OnObjectChanged);
            TryDetach(() => _db.ObjectAppended -= OnObjectChanged);
            TryDetach(() => _db.ObjectErased -= OnObjectErased);
            TryDetach(() => _db.ObjectUnappended -= OnObjectChanged);
            TryDetach(() => _db.ObjectReappended -= OnObjectChanged);
            TryDetach(() => AcApplication.DocumentManager.DocumentToBeDestroyed -= OnDocumentDestroy);
            _window.Closed -= OnClosed;
        }

        private static void TryDetach(Action detach)
        {
            try { detach(); }
            catch (System.Exception ex) { Log.Warn("评审解除事件失败: " + ex.Message); }
        }

        private void OnObjectChanged(object sender, ObjectEventArgs args)
        {
            if (AffectsPlan(args.DBObject)) _state.Invalidate();
        }

        private void OnObjectErased(object sender, ObjectErasedEventArgs args)
        {
            if (AffectsPlan(args.DBObject)) _state.Invalidate();
        }

        // 普通导航修改视图而非工程数据。其余对象保守判失效，包括新增/删除、
        // 块定义、图层、表格、扩展记录和 Undo/Redo；不能按颜色猜测哪些可忽略。
        private static bool AffectsPlan(DBObject obj)
            => !(obj is Viewport) && !(obj is ViewTableRecord)
                && !(obj is ViewportTableRecord);

        private void OnDocumentDestroy(object sender, DocumentCollectionEventArgs args)
        {
            if (!ReferenceEquals(args.Document, _doc)) return;
            _state.Invalidate();
            if (!_closed)
            {
                try { _window.Close(); }
                catch (System.Exception ex)
                {
                    Log.Warn("关闭原图纸评审窗失败: " + ex.Message);
                    Finish(false, "原图纸已关闭，核对取消。");
                }
            }
        }

        private static Dictionary<string, string> CaptureSettings()
        {
            return typeof(ConfigKeys).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(f => f.IsLiteral && f.FieldType == typeof(string))
                .Select(f => (string)f.GetRawConstantValue())
                .Where(ConfigShareService.IsShareable)
                .Distinct(StringComparer.Ordinal)
                .ToDictionary(k => k, k => Settings.Get(k, null), StringComparer.Ordinal);
        }

        private bool InputsStillCurrent()
        {
            if (_state.IsInvalid
                || !ReferenceEquals(AcApplication.DocumentManager.MdiActiveDocument, _doc)
                || _ctx.CurrentSpaceId != _space
                || _db.TransactionManager.NumberOfActiveTransactions != 0)
                return false;
            if (_settings.Any(p => !string.Equals(p.Value, Settings.Get(p.Key, null),
                    StringComparison.Ordinal))) return false;
            return MachineWorkbookSource.TryGetSnapshot(_path, out MachineWorkbookSnapshotInfo current)
                && current != null
                && string.Equals(current.RefreshedUtc, _workbook.LastRefreshUtc,
                    StringComparison.Ordinal)
                && current.RowCount == _workbook.SnapshotRowCount
                && string.Equals(current.WorkbookHash, _workbook.WorkbookHash,
                    StringComparison.Ordinal);
        }

        private async void OnClosed(object sender, EventArgs args)
        {
            _closed = true;
            try
            {
                if (!_confirmed())
                {
                    Finish(false, "用户取消清单核对，未执行提交。");
                    return;
                }

                // 模态命令上下文已结束。若用户正在另一条 CAD 命令中，或者
                // 切换到其他图纸，不排队写入，更不强制切回原图纸。
                if (!InputsStillCurrent() || !string.IsNullOrEmpty(_doc.CommandInProgress)
                    || !_state.TryQueue())
                {
                    Finish(false, "原图纸、配置或台账已变化，或 CAD 正在执行命令；请重新执行核对。");
                    return;
                }

                await AcApplication.DocumentManager.ExecuteInCommandContextAsync(
                    unused =>
                    {
                        // 异常不能从 AutoCAD 的命令上下文回调逸出。
                        try
                        {
                            if (_state.IsFinished || !InputsStillCurrent())
                            {
                                Finish(false, "提交前数据已变化，未使用旧计划写入。");
                                return Task.CompletedTask;
                            }
                            ProductMetadata.EnsureCommandAllowed(_command);
                            // 后续数据库事件由本次提交产生，不再属于外部变化。
                            Detach();
                            using (Log.Command(_command))
                            {
                                if (_commit())
                                    Finish(true, "清单核对提交完成。");
                                else
                                    Fail("提交未完成或已取消；实际 CAD/BOQ 状态见命令行与日志。");
                            }
                        }
                        catch (System.Exception ex)
                        {
                            Fail("清单提交失败；实际 CAD/BOQ 状态见日志。", ex);
                        }
                        return Task.CompletedTask;
                    }, null);
                if (!_state.IsFinished)
                    Finish(false, "CAD 未执行提交回调，核对已结束。");
            }
            catch (System.Exception ex)
            {
                Fail("无法恢复 CAD 命令上下文；请检查日志并重新执行核对。", ex);
            }
        }

        private void Finish(bool success, string message)
        {
            if (!_state.TryFinish()) return;
            try
            {
                if (success) _ctx.Operation?.Complete(message);
                else _ctx.Operation?.Cancel(message);
                Write(message);
            }
            finally { Release(); }
        }

        private void Fail(string message, System.Exception ex = null)
        {
            if (!_state.TryFinish()) return;
            try
            {
                Log.Error(message, ex);
                _ctx.Operation?.Fail(message, ex);
                Write(message);
            }
            finally { Release(); }
        }

        private void Write(string message)
        {
            try { _ctx.Write("\n[" + _command + "] " + message); }
            catch { Log.Info(message); }
        }

        private void Release()
        {
            Detach();
            if (ReferenceEquals(_current, this)) _current = null;
            _ctx.Operation?.Dispose();
        }
    }
}
