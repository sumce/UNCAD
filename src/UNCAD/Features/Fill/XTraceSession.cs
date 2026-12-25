using System;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Cad.Search;
using UNCAD.Core.Report;
using UNCAD.Core.Trace;
using UNCAD.Features.Shared;
using UNCAD.Infra;
using UNCAD.UI;

namespace UNCAD.Features.Fill
{
    /// <summary>CAD 命令线程上采集和重验快照。跨图、跨空间或改图后禁止复用旧定位与导出。</summary>
    internal sealed class XTraceSession : DrawingWindowSession<XTraceWindow>
    {
        private static XTraceSession _active;
        private readonly string _command;
        private TraceRead _snapshot;
        private DrawingSearchView _original;
        private bool _ledgerChanged;

        private XTraceSession(Document doc, string command) : base(doc, XTraceWindow.Create(), command)
            => _command = command;

        internal static void Open(CadContext ctx, ObjectId[] selection, string command, TraceMode mode)
        {
            if (_active?.Busy == true) throw new InvalidOperationException("正在核对，请稍后重试。");
            if (_active != null && _active._command == command && ReferenceEquals(_active._ctx.Doc, ctx.Doc))
            {
                _active.Read(selection, mode);
                _active._window.Activate();
                return;
            }
            var session = new XTraceSession(ctx.Doc, command);
            try
            {
                session.Read(selection, mode);
                if (_active != null && ReferenceEquals(_active._ctx.Doc, ctx.Doc))
                    session._original = _active._original;
                _active?._window.Close();
                session.PlaceWindow();
                session._window.Requested += session.OnRequest;
                session.AttachHost();
                _active = session;
                ModelessWindowHost.Show(session._window);
                session.UpdateStatus();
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
        protected override void ContinueNavigation() => _window.ReturnFocus();

        private void Read(ObjectId[] selection, TraceMode mode, bool refresh = false)
        {
            TraceRead next;
            using (var progress = new ReadProgress())
                next = new TraceRead(_ctx, selection, ReviewSettings.Current(), FillSettings.Current(),
                    StatisticsSettings.Current(), progress.Report);
            if (Closed || !Active || next.Scope.Drawing.Space != _ctx.CurrentSpaceId)
                throw new InvalidOperationException("核对期间图纸或空间发生变化，请重新选择。");
            _snapshot = next;
            Dirty = _ledgerChanged = false;
            if (_original != null && !_original.IsCurrent(_ctx)) _original = null;
            _window.Present(next.Frames, next.Settings.Trace, _command, mode, next.Scope.Notice,
                next.Scope.Drawing.PickedSource, refresh);
            UpdateStatus();
        }

        private string BlockReason()
        {
            if (!Active) return "已切换图纸。回到原图后可继续核对。";
            if (_ctx.CurrentSpaceId != _snapshot.Scope.Drawing.Space) return "已切换空间，请回原空间或重新选择。";
            if (Dirty) return "图纸已修改，请按 F5 刷新。原图框已删除时请重新选择。";
            return _ledgerChanged ? "台账已更新或切换，请按 F5 重新核对。" : "";
        }

        protected override void UpdateStatus()
        {
            if (Closed || _snapshot == null) return;
            try
            {
                _window.SetAvailability(BlockReason(), Active, Active && _original != null && _original.IsCurrent(_ctx));
            }
            catch (Exception)
            {
                _window.SetAvailability("图纸暂时不可用，请重新打开工程量核对。", false, false);
            }
        }

        private void RequireCurrent()
        {
            string reason = BlockReason();
            if (reason.Length > 0) throw new InvalidOperationException(reason);
            var ledger = _snapshot.Scope.Ledger;
            if (ledger == null || ledger.IsCurrent(WorkScope.Source)) return;
            _ledgerChanged = true;
            throw new InvalidOperationException(BlockReason());
        }

        private void OnRequest(TraceAction action) => InCommand(() =>
        {
            try { Execute(action); }
            catch (Exception ex) when (TraceRead.Cancelled(ex)) { Report("已取消，保留原结果。"); }
        }, continueNavigation: action == TraceAction.Frame || action == TraceAction.Locate || action == TraceAction.Back);

        private void Execute(TraceAction action)
        {
            var drawing = _snapshot.Scope.Drawing;
            switch (action)
            {
                case TraceAction.Pick:
                    _ctx.Doc.Window.Focus();
                    var ids = SelectionService.Pick(_ctx, XTraceFeature.Prompt, XTraceFeature.Filter);
                    if (Closed || !Active) return;
                    if (ids == null || ids.Length == 0) Report("已取消，保留原结果。");
                    else Read(ids, _window.Mode);
                    return;
                case TraceAction.Refresh:
                    Read(drawing.Resolve(_ctx.Db, drawing.InitialHandles), _window.Mode, true);
                    return;
                case TraceAction.Back:
                    _original?.Restore(_ctx);
                    _original = null;
                    Report("已返回原视图。");
                    return;
            }

            RequireCurrent();
            if (_window.Current == null || !_snapshot.Frames.Contains(_window.Current)) return;
            if (action == TraceAction.Frame || action == TraceAction.Locate)
            {
                var part = action == TraceAction.Locate ? _window.CurrentPart : null;
                var box = _snapshot.Targets.Bounds(_ctx, drawing, _window.Current, part);
                if (_original != null && !_original.IsCurrent(_ctx)) _original = null;
                var settings = _snapshot.Settings;
                double pad = part == null || part.Handle == _window.Current.Handle
                    ? settings.WorkZoom : settings.Trace.Padding;
                var previous = DrawingSearchView.Zoom(_ctx, box, LocateCenter(), pad, settings.Trace.ShowMarkers);
                _original ??= previous;
                Report(part == null ? "已定位图框 " + _window.Current.Handle + "。"
                    : "已定位 " + part.Source + "  ·  " + part.Note);
                return;
            }
            var visible = _window.VisibleFrames;
            var selected = drawing.Resolve(_ctx.Db, visible.Select(f => f.Handle));
            if (action == TraceAction.Select)
            {
                SelectionService.SetVerifiedPickFirst(_ctx, selected);
                Report($"已在 CAD 中选中列表里的 {selected.Length} 张图框。可接着执行 U1U 或 XWORK。");
            }
            else if (action == TraceAction.Export)
            {
                string path = _window.ChooseReport();
                if (Closed || string.IsNullOrEmpty(path)) return;
                RequireCurrent();
                try
                {
                    TraceExcelReporter.WriteNew(path, visible, _snapshot.Settings.Trace,
                        _snapshot.Frames.Count, _snapshot.Scope.Notice, _snapshot.ReportContext, _window.Mode);
                    Report($"已导出 {visible.Count} 张图框的核对报告。{path}");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException)
                {
                    Report("报告未保存，请更换目录或文件名。" + ex.Message);
                }
            }
        }
    }
}
