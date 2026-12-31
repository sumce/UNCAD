using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using UNCAD.Cad;
using UNCAD.Cad.Search;
using UNCAD.Core.Search;
using UNCAD.Features.Shared;
using UNCAD.Infra;
using UNCAD.UI;

namespace UNCAD.Features.Search
{
    /// <summary>每次只保留一个搜索窗。所有读图、定位和选择均在原文档的命令上下文重新核实。</summary>
    internal sealed class XSearchSession : DrawingWindowSession<XSearchWindow>
    {
        private static XSearchSession _active;
        private DrawingSearchSnapshot _snapshot;
        private DrawingSearchView _original;
        private ReviewSettings _review;
        private ObjectId[] _selection;

        private XSearchSession(Document doc) : base(doc, XSearchWindow.Create(), CommandIds.Search) { }

        internal static void Open(CadContext ctx, ObjectId[] selection)
        {
            if (_active != null && ReferenceEquals(_active._ctx.Doc, ctx.Doc))
            {
                if (!_active.Busy) _active.Read(selection);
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

        private void Read(ObjectId[] selection)
        {
            // 扫描中止或失败后，旧清单不能冒充这次的结果。
            Dirty = true;
            _review = ReviewSettings.Current();
            var snapshot = DrawingSearchReader.Read(_ctx, selection);
            if (_original != null && !_original.IsCurrent(_ctx)) _original = null;
            _window.SetSnapshot(snapshot.Items, selection != null, snapshot.Objects, snapshot.Skipped, snapshot.Limits);
            _snapshot = snapshot;
            _selection = selection;
            Dirty = false;
            UpdateStatus();
        }

        private void Attach()
        {
            _window.BeforeCopyMissing += UpdateStatus;
            _window.ScopeRequested += ChangeScope;
            _window.LocateRequested += Locate;
            _window.SelectRequested += Select;
            _window.RestoreRequested += Restore;
            AttachHost();
        }

        protected override void Disconnected()
        {
            if (ReferenceEquals(_active, this)) _active = null;
            _window.BeforeCopyMissing -= UpdateStatus;
            _window.SetAvailability("原图纸会话已关闭。", false, false);
            _window.ScopeRequested -= ChangeScope;
            _window.LocateRequested -= Locate;
            _window.SelectRequested -= Select;
            _window.RestoreRequested -= Restore;
        }

        protected override void SetBusy(bool value) => _window.SetBusy(value);
        protected override void Report(string message) => _window.Report(message);
        protected override void ContinueNavigation() => _window.ContinueNavigation();

        protected override void UpdateStatus()
        {
            if (Closed) return;
            try
            {
                bool active = Active;
                bool same = active && _snapshot.IsCurrent(_ctx);
                string reason = !active ? "已切换图纸。请回到原图或在新图中运行 XSEARCH。"
                    : !same ? "空间或视口已变化，按 F5 搜索当前空间。"
                    : Dirty ? "图纸已修改或扫描未完成，按 F5 刷新后继续。" : "";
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
                selection = PickScope();
                if (Closed) return;
                if (selection == null || selection.Length == 0)
                {
                    _window.PickCancelled();
                    return;
                }
            }
            Read(selection);
            _window.FocusQuery();
        });

        // 只有拾取阶段的取消可退回原清单。扫描开始后失败必须保留 Dirty。
        private ObjectId[] PickScope()
        {
            try
            {
                var selected = XSearchFeature.Preselection(_ctx);
                if (selected != null) return selected;
                _ctx.Doc.Window.Focus();
                var pick = _ctx.Ed.GetSelection(new PromptSelectionOptions
                {
                    MessageForAdding = "\n[XSEARCH] 选择搜索范围，回车确认，Esc 保留原范围："
                });
                return !Closed && pick.Status == PromptStatus.OK && pick.Value?.Count > 0
                    ? pick.Value.GetObjectIds() : null;
            }
            catch (Exception ex) when (ex is OperationCanceledException
                || ex is Autodesk.AutoCAD.Runtime.Exception cad
                    && cad.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.UserBreak)
            {
                return null;
            }
        }

        private void RequireSnapshot()
        {
            if (Dirty || !_snapshot.IsCurrent(_ctx))
                throw new InvalidOperationException("图纸已变化，请刷新后再操作。");
        }

        private void Locate(SearchHit hit) => InCommand(() =>
        {
            if (!_window.IsCurrent(hit)) return;
            RequireSnapshot();
            var target = _snapshot.Locate(_ctx, hit);
            var previous = DrawingSearchView.Zoom(_ctx, target, LocateCenter(), _review.SearchZoom, _review.Trace.ShowMarkers);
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
    }
}
