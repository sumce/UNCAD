using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Cad.Search;
using UNCAD.Core.Text;
using UNCAD.Core.Work;
using UNCAD.Features.Shared;
using UNCAD.Infra;
using UNCAD.UI;

namespace UNCAD.Features.Work
{
    /// <summary>只保留原文档的一份清单。勾选在内存中进行，直到用户明确选择下一步。</summary>
    internal sealed class XWorkSession : DrawingWindowSession<XWorkWindow>
    {
        private static XWorkSession _active;
        private WorkDrawing _drawing;
        private WorkLedger _ledger;
        private IReadOnlyList<WorkMachine> _machines;
        private DrawingSearchView _original;
        private ReviewSettings _review;
        private bool _ledgerChanged;
        private bool _refreshFailed;

        private XWorkSession(Document doc) : base(doc, XWorkWindow.Create(), CommandIds.Work) { }

        internal static void Open(CadContext ctx, ObjectId[] selection)
        {
            if (_active != null && ReferenceEquals(_active._ctx.Doc, ctx.Doc))
            {
                if (!_active.Busy) _active.Read(selection, false);
                _active._window.Activate();
                return;
            }
            var session = new XWorkSession(ctx.Doc);
            try
            {
                session.AttachHost();
                session.Read(selection, false);
                _active?._window.Close();
                session.PlaceWindow();
                session._window.Requested += session.OnRequest;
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

        protected override void Disconnected()
        {
            if (ReferenceEquals(_active, this)) _active = null;
            _window.Requested -= OnRequest;
        }

        protected override void SetBusy(bool value) => _window.SetBusy(value);
        protected override void Report(string message) => _window.Report(message);
        protected override void ContinueNavigation()
        {
            if (_window.PrepareNavigationReturn()) _window.Activate();
        }

        private static string Source => WorkScope.Source;

        private void Read(ObjectId[] selection, bool refresh)
        {
            long revision = Revision;
            var settings = ReviewSettings.Current();
            var scope = new WorkScope(_ctx, selection, Source);
            var ledger = scope.Ledger;
            var machines = scope.Machines;
            string message = "";
            bool keepRange = false;
            if (refresh)
            {
                var prior = _machines.ToDictionary(m => m.MachineId, IdentityTextNormalizer.Comparer);
                bool reset = prior.Count != machines.Count;
                foreach (var m in machines)
                {
                    if (ledger == null || !ledger.SameAs(_ledger)
                        || !prior.TryGetValue(m.MachineId, out var old) || !m.KeepSelection(old)) reset = true;
                }
                keepRange = !reset;
                message = reset ? "图框身份或台账已变化。受影响的机台已恢复初选，请核对。" : "已刷新，保留了勾选。";
                if (scope.Notice.Length > 0) message = reset ? message + " " + scope.Notice : "";
            }

            AcceptSnapshot(revision, scope.Drawing.Space);
            _review = settings;
            _drawing = scope.Drawing;
            _ledger = ledger;
            _machines = machines;
            _refreshFailed = _ledgerChanged = false;
            if (_original != null && !_original.IsCurrent(_ctx)) _original = null;
            _window.Present(machines, scope.Notice, message, keepRange);
            UpdateStatus();
        }

        private string BlockReason()
        {
            if (!Active) return "已切换图纸。请回到原图或在新图中运行 XWORK。";
            if (_ctx.CurrentSpaceId != _drawing.Space) return "已切换空间。请回到原空间或重选图框。";
            if (_refreshFailed) return "初选图框已失效或无法读取，请点「重选图框」。";
            if (Dirty) return "图纸已修改，按 F5 刷新后再操作。";
            return _ledgerChanged ? "台账已更新或切换，请按 F5 重新核对。" : "";
        }

        protected override void UpdateStatus()
        {
            if (Closed || _drawing == null) return;
            try
            {
                bool active = Active;
                _window.SetAvailability(BlockReason(), active,
                    active && _original != null && _original.IsCurrent(_ctx));
            }
            catch (Exception)
            {
                _window.SetAvailability("无法访问原图纸，请重新运行 XWORK。", false, false);
            }
        }

        private void OnRequest(WorkAction action, WorkMachine machine, string handle) =>
            Run(action, machine, handle, _window.Batch);

        private void Run(WorkAction action, WorkMachine machine, string handle, WorkBatch batch) => InCommand(() =>
        {
            if (action == WorkAction.Pick)
            {
                _ctx.Doc.Window.Focus();
                var ids = SelectionService.Pick(_ctx, XWorkFeature.Prompt, new TypedValue(0, "INSERT"));
                if (Closed || !Active) return;
                if (ids == null || ids.Length == 0) Report("已取消，仍使用原来的图框。");
                else Read(ids, false);
                return;
            }
            if (action == WorkAction.Refresh)
            {
                try { Read(_drawing.Resolve(_ctx.Db, _drawing.InitialHandles), true); }
                catch
                {
                    _refreshFailed = Active && _ctx.CurrentSpaceId == _drawing.Space;
                    throw;
                }
                return;
            }
            if (action == WorkAction.Back)
            {
                _original?.Restore(_ctx);
                _original = null;
                Report("已返回定位前的视图。");
                return;
            }
            if (!ReferenceEquals(machine, _window.Current) || !_machines.Contains(machine)) return;
            string reason = BlockReason();
            if (reason.Length > 0) throw new InvalidOperationException(reason);
            if (action == WorkAction.Locate)
            {
                if (_original != null && !_original.IsCurrent(_ctx)) _original = null;
                var previous = DrawingSearchView.Zoom(_ctx, _drawing.Bounds(_ctx.Db, handle),
                    LocateCenter(), _review.WorkZoom, _review.Trace.ShowMarkers);
                _original ??= previous;
                Report("已定位图框 " + handle + "。按「原视图」返回。");
                return;
            }
            if (!ReferenceEquals(batch, _window.Batch) || !batch.IsCurrent(_machines, machine) || batch.Handles.Count == 0)
                throw new InvalidOperationException("所选范围已变化，请重新核对。");
            HandOff(action, batch);
        }, continueNavigation: action == WorkAction.Locate || action == WorkAction.Back);

        private void HandOff(WorkAction action, WorkBatch batch)
        {
            string command = action switch
            {
                WorkAction.Trace => CommandIds.Trace,
                WorkAction.Submit => CommandIds.Submit,
                WorkAction.Update => CommandIds.FillUpdate,
                WorkAction.Dwg => CommandIds.DwgExport,
                WorkAction.Pdf => CommandIds.PdfExport,
                WorkAction.Select => null,
                _ => throw new InvalidOperationException("无法识别此操作。")
            };
            if (command != null && action != WorkAction.Trace && _ledger == null)
                throw new InvalidOperationException("台账读取失败，请按 F5 重新核对。");
            if (_ledger != null && !_ledger.IsCurrent(Source))
            {
                _ledgerChanged = true;
                throw new InvalidOperationException(BlockReason());
            }
            var ids = _drawing.Resolve(_ctx.Db, batch.Handles);
            SelectionService.SetVerifiedPickFirst(_ctx, ids);
            if (command == null)
            {
                Report($"已在 CAD 中选中 {batch.MachineCount} 台的 {ids.Length} 张图框。");
                return;
            }

            // 同步调用已注册的 UsePickSet 命令。原命令负责授权、业务确认、事务及结果；
            // 不向命令行排队字符串，也不把一次操作的选择留给后续任意命令。
            try
            {
                _ctx.Ed.Command(command);
                Report($"已调用 {command}，共 {batch.MachineCount} 台 {ids.Length} 张。请查看原命令的结果。");
            }
            finally
            {
                if (!Closed && Active) SelectionService.ClearPickFirst(_ctx);
            }
        }
    }
}
