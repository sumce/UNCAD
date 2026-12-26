using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using UNCAD.Core.Dwg;
using UNCAD.Infra;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>
    /// XLAYOUT 排版完成后的机台完整性统计窗（3.0 WPF 版，D-038，P2 模式）。
    /// 上半：机台密排表（图框/应有/缺/多/重复/待确认/状态/详情）；下半
    /// （D-057）：选中机台的**全量**回路名单（缺少/多出/待确认/重复图框）
    /// 与本次参与排版的图框明细——双击图框行或点「定位图框」把视图平移到
    /// 那张图框。只读汇报：定位只改视图，不改图形；关闭/Esc/Enter 只是关窗。
    /// </summary>
    public sealed partial class XLayoutSummaryWindow : FluentWindow
    {
        public string Heading => "排版完成 · " + _frameCount + " 个图框 / "
            + _rowCount + " 个机台";

        /// <summary>只针对实际诊断给出操作建议。机台标签和图框外围线各有独立含义。</summary>
        public string NextStep
        {
            get
            {
                if (_conflictMachines > 0)
                    return "请先核对「上游冲突」的图框标注和台账要求，确认实际供电上游后执行 U1F 或 U1U，再重排。";
                if (_unresolvedMachines > 0)
                    return "请核实「待确认」图框的上游编号，用 U1F 或 U1U 指认回路后重排。";
                if (_missingMachines > 0)
                    return "请先核对本次勾选范围，确认回路缺失后补画并重排。";
                if (_duplicateMachines > 0)
                    return "请双击明细逐张比对重复组。重复数只计多出的图框，涉及张数包含整组。";
                if (_unknownMachines > 0)
                    return "部分机台没有台账基准，请在 U1SET 刷新机台数据后重排。";
                if (_warningMachines > 0)
                    return "请核对详情中的多出回路与台账，确认图框所属机台。";
                return "全部机台完整，可执行 U1U 生成清单。";
            }
        }

        public string Footer
        {
            get
            {
                string footer = "机台标签颜色与本统计只反映本次实际参与重排的回路。"
                    + (_skippedInPlace > 0 ? " 原位跳过 " + _skippedInPlace + " 个图框。" : "");
                return string.IsNullOrWhiteSpace(_scopeNote)
                    ? footer : footer + " " + _scopeNote;
            }
        }

        /// <summary>
        /// 导出回调（Features 注入，D-055）：写出 Excel 并返回文件路径；
        /// 抛异常=失败（异常消息进提示文本）。UI 只消费结果，不落盘。
        /// </summary>
        public Func<string> ExportRequested { get; set; }
        // 失败后可以在同一窗口重试，命令关闭窗口时只记录最后一次导出结果。
        internal Exception ExportFailure { get; private set; }

        /// <summary>
        /// 定位回调（Features 注入，D-057）：参数为图框句柄，返回是否成功。
        /// 只平移视图，不改图形。
        /// </summary>
        public Func<string, bool> LocateRequested { get; set; }

        private readonly int _frameCount;
        private readonly int _rowCount;
        private readonly int _completeMachines;
        private readonly int _warningMachines;
        private readonly int _missingMachines;
        private readonly int _unknownMachines;
        private readonly int _unresolvedMachines;
        private readonly int _conflictMachines;
        private readonly int _duplicateMachines;
        private readonly bool _markersEnabled;
        private readonly int _skippedInPlace;
        private readonly string _scopeNote;

        /// <summary>详情条当前显示的行（测试/外部断言用）。</summary>
        internal IReadOnlyList<KeyValuePair<string, string>> DetailRows => _detailRows;
        internal string DetailTitleText => DetailTitle.Text;

        private List<KeyValuePair<string, string>> _detailRows =
            new List<KeyValuePair<string, string>>();

        public XLayoutSummaryWindow(IReadOnlyList<XLayoutMachineSummary> summaries,
            int frameCount, int skippedInPlace = 0, string scopeNote = null,
            bool markersEnabled = true)
        {
            _frameCount = frameCount;
            _rowCount = summaries?.Count ?? 0;
            _skippedInPlace = Math.Max(0, skippedInPlace);
            _scopeNote = scopeNote ?? "";
            _markersEnabled = markersEnabled;
            foreach (XLayoutMachineSummary summary in summaries
            ?? (IReadOnlyList<XLayoutMachineSummary>)new List<XLayoutMachineSummary>())
            {
                switch (summary.LabelStatus)
                {
                    case XLayoutLabelStatus.Complete: _completeMachines++; break;
                    case XLayoutLabelStatus.Missing: _missingMachines++; break;
                    default: _warningMachines++; break;
                }
                if (!summary.StatusKnown) _unknownMachines++;
                if (summary.UnresolvedCircuitCount > 0) _unresolvedMachines++;
                if (summary.UpstreamConflictCount > 0) _conflictMachines++;
                if (summary.DuplicateCircuitCount > 0) _duplicateMachines++;
            }
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            DataContext = this;
            SummaryGrid.ItemsSource = summaries ?? new List<XLayoutMachineSummary>();
            // 保持排版顺序，默认打开第一台有图框提示的机台，避免告警藏在列表下方。
            if (SummaryGrid.Items.Count > 0)
            {
                SummaryGrid.SelectedItem = summaries.FirstOrDefault(machine =>
                    machine.Frames.Any(frame => frame.MarkerKind != XLayoutMarkerKind.None))
                    ?? summaries[0];
                SummaryGrid.ScrollIntoView(SummaryGrid.SelectedItem);
            }
            StatusBadgeBar.Build(BadgeBar, new[]
            {
                new StatusBadge("完整 " + _completeMachines + " 台", "success"),
                new StatusBadge("警告 " + _warningMachines + " 台",
                    _warningMachines > 0 ? "caution" : "neutral"),
                new StatusBadge("缺回路 " + _missingMachines + " 台",
                    _missingMachines > 0 ? "critical" : "neutral"),
                new StatusBadge("待确认 " + _unresolvedMachines + " 台",
                    _unresolvedMachines > 0 ? "caution" : "neutral"),
                new StatusBadge("未判断 " + _unknownMachines + " 台",
                    _unknownMachines > 0 ? "caution" : "neutral")
            });
        }

        private void OnSummarySelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (SummaryGrid.SelectedItem is XLayoutMachineSummary summary)
                ShowMachineDetail(summary);
        }

        /// <summary>选中机台：全量回路名单 + 图框明细。</summary>
        internal void ShowMachineDetail(XLayoutMachineSummary summary)
        {
            var guide = new List<string> { "双击图框行定位" };
            if (!_markersEnabled) guide.Add("图上提示框已关闭");
            else
            {
                if (summary.Frames.Any(row => row.MarkerKind == XLayoutMarkerKind.Duplicate))
                    guide.Add("黄框为重复组");
                if (summary.Frames.Any(row => row.MarkerKind == XLayoutMarkerKind.UpstreamConflict))
                    guide.Add("红框为上游冲突");
                if (summary.Frames.Any(row => row.MarkerKind == XLayoutMarkerKind.Pending))
                    guide.Add("橙框为待确认");
            }
            FrameGuide.Text = string.Join("    ", guide);
            string title = "机台 " + summary.MachineId + " · 本次排版 " + summary.CircuitCount
                + " 个图框"
                + (summary.StatusKnown ? " / 应有 " + summary.ExpectedCircuitCount + " 条回路" : "")
                + " · " + summary.StatusText;
            var rows = new List<KeyValuePair<string, string>>();
            if (!summary.StatusKnown)
                rows.Add(Row("基准", new[]
                    { "无 Excel 基准，未判断回路是否齐全（U1SET 刷新机台数据后重跑）" }));
            else
            {
                rows.Add(Row("缺少回路", summary.MissingCircuitNames));
                rows.Add(Row("多出回路", summary.ExtraCircuitNames));
            }
            rows.Add(Row("待确认", summary.UnresolvedCircuitNames));
            rows.Add(Row("上游冲突", summary.UpstreamConflictNames));
            rows.Add(Row("重复图框", summary.DuplicateCircuitNames));
            _detailRows = rows;
            DetailTitle.Text = title;
            DetailBody.ItemsSource = rows.OrderBy(row => row.Value == "无").ToList();
            FrameGrid.ItemsSource = summary.Frames;
            var firstMarker = summary.Frames.FirstOrDefault(frame =>
                frame.MarkerKind != XLayoutMarkerKind.None);
            if (firstMarker != null) FrameGrid.ScrollIntoView(firstMarker);
            LocateButton.IsEnabled = false;
        }

        private static KeyValuePair<string, string> Row(string label,
            IReadOnlyList<string> values)
            => new KeyValuePair<string, string>(label,
                values == null || values.Count == 0 ? "无" : string.Join("；", values));

        // ---------- 定位图框（D-057） ----------

        private void OnFrameSelectionChanged(object sender, SelectionChangedEventArgs e)
            => LocateButton.IsEnabled = FrameGrid.SelectedItem is XLayoutFrameRow
                && LocateRequested != null;

        private void OnFrameDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        {
            if (UiShell.TrySelectDoubleClickedRow(FrameGrid, e))
                LocateSelectedFrame();
        }

        private void OnLocate(object sender, RoutedEventArgs e) => LocateSelectedFrame();

        /// <summary>把视图平移到图框明细里选中的那张图框（Features 注入回调）。</summary>
        internal void LocateSelectedFrame()
        {
            if (!(FrameGrid.SelectedItem is XLayoutFrameRow row)) return;
            Func<string, bool> locate = LocateRequested;
            if (locate == null)
            {
                ExportPathText.Text = "当前环境无法定位图框。";
                return;
            }
            bool found;
            try { found = locate(row.Handle); }
            catch (System.Exception ex) { found = false; Log.Warn("[XLAYOUT] 定位图框失败：" + ex.Message); }
            ExportPathText.Text = found
                ? "已定位到图框 " + row.Handle + "（" + row.CircuitName + "）。"
                : "定位失败：图框 " + row.Handle + " 不在当前图形里。";
        }

        private void OnClose(object sender, System.Windows.RoutedEventArgs e) => Close();

        private void OnExportExcel(object sender, System.Windows.RoutedEventArgs e)
        {
            Func<string> export = ExportRequested;
            if (export == null)
            {
                ExportPathText.Text = "导出不可用。";
                return;
            }
            ExportButton.IsEnabled = false;
            try
            {
                string path = export();
                ExportFailure = null;
                ExportPathText.Text = "已导出：" + path;
            }
            catch (System.Exception ex)
            {
                ExportFailure = ex;
                ExportButton.IsEnabled = true;
                ExportPathText.Text = "导出失败：" + ex.Message;
            }
        }
    }
}
