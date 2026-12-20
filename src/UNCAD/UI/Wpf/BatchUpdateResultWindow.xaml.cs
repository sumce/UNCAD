using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>D-061 每框保留一条，不能按相同的预留提醒文字合并。</summary>
    public sealed class BatchReserveIssue
    {
        internal BatchReserveIssue(string machineId, string circuit, string upstream,
            string frameHandle, double? millimeters, string message)
        {
            MachineId = machineId ?? "";
            Circuit = circuit ?? "";
            Upstream = upstream ?? "";
            FrameHandle = frameHandle ?? "";
            Millimeters = millimeters;
            Message = message;
        }

        public string MachineId { get; }
        public string Circuit { get; }
        public string Upstream { get; }
        public string FrameHandle { get; }
        public double? Millimeters { get; }
        public string Kind => !Millimeters.HasValue ? "预留无效"
            : Millimeters == 0d ? "零预留" : "预留偏低";
        public string Message { get; }
        public string Detail => $"机台 {MachineId} · 回路 {Circuit} · 上游 {Upstream} · 图框 {FrameHandle} · {Kind} · {Message}";
    }

    /// <summary>U1U 批量结果的一行：一个机台一条，聚合它所有图框的写入量。</summary>
    public sealed class BatchUpdateMachineRow
    {
        public BatchUpdateMachineRow(string machineId)
        {
            MachineId = machineId ?? "";
        }

        public string MachineId { get; }
        public int Frames { get; set; }
        public int TableRows { get; set; }
        public int AttributeValues { get; set; }
        /// <summary>已生成 / 跳过（回路不全） / —</summary>
        public string BoqStatus { get; set; } = "—";
        public string BoqPath { get; set; } = "";
        public List<string> Notes { get; } = new List<string>();
        public List<BatchReserveIssue> ReserveIssues { get; } = new List<BatchReserveIssue>();
        private readonly HashSet<string> _circuitKeys =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>D-056：回路数（按身份键去重，同名回路不塌缩）。</summary>
        public int Circuits => _circuitKeys.Count;

        /// <summary>按身份键计数一条回路（无键回退按名）。</summary>
        public void CountCircuit(string circuitKey, string circuitName)
        {
            string key = string.IsNullOrWhiteSpace(circuitKey)
                ? "n:" + (circuitName ?? "").Trim() : "k:" + circuitKey.Trim();
            if (key.Length > 2) _circuitKeys.Add(key);
        }

        /// <summary>备注去重后拼接（同一机台多张图框常产生相同提示）。</summary>
        public string NoteText => string.Join("；", ReserveIssues.Select(issue => issue.Detail)
            .Concat(Notes.Distinct(StringComparer.OrdinalIgnoreCase)));

        /// <summary>同一机台多张图框时把提示按原文去重合并。</summary>
        public void AddNote(string note)
        {
            if (string.IsNullOrWhiteSpace(note)) return;
            Notes.Add(note.Trim());
        }
    }

    /// <summary>
    /// U1U 批量更新结果窗（3.0 WPF，D-038/D-042）：批量“做了什么、结果如何、
    /// 文件在哪”都在这里看，命令行只留一行摘要。只读汇报；可打开输出根目录、
    /// 所选成果所在目录，关闭（Esc/Enter 同关）不影响已提交结果。
    /// </summary>
    public sealed partial class BatchUpdateResultWindow : FluentWindow
    {
        private readonly string _outputRoot;
        private readonly IReadOnlyList<BatchUpdateMachineRow> _allRows;
        private readonly int _skippedCount;
        private readonly int _attentionCount;
        private readonly List<BatchReserveIssue> _reserveIssues;

        private readonly string _failure;
        private readonly string _recovery;
        public string Heading => (_failure == null ? "批量完成 · " : "图纸已更新，BOQ 输出失败 · ")
            + _frameCount + " 个图框 / "
            + _machineCount + " 个机台";
        public string SummaryText => "表格写入 " + _tableRows + " 行 · 块 " + _blocks
            + " 个共更新 " + _attributeValues + " 项属性"
            + (_failure == null ? $" · BOQ 新建 {_boqAdded} / 覆盖 {_boqReplaced}" : "");
        public string Footer => _failure != null ? "受影响的 BOQ 目标路径见表格，可复制当前页。"
            : string.IsNullOrWhiteSpace(_outputRoot)
            ? "本次只更新图纸，未生成 BOQ。" : "已生成的 BOQ / DWG / PDF 保存在各机台的输出文件夹里。";
        /// <summary>UX-009：下一步指引随是否存在跳过/异常机台变化。</summary>
        public string NextStep => _failure != null ? _recovery
            : _reserveIssues.Count > 0
            ? "点击“逐框核对预留”查看机台、回路、上游和图框，可按条件筛选并复制。"
                + (_skippedCount > 0 ? " 另有 BOQ 跳过，请核对机台备注。" : "")
            : _attentionCount > 0
            ? "勾选“仅看异常 / 跳过”核对备注。未校验时请检查 U1SET 中的校验开关和机台数据，缺回路时请补齐回路，再重跑 U1U。"
            : "结果全部正常。交付前请打开机台文件夹核对 BOQ / DWG / PDF。";

        /// <summary>复制文本入口（默认写系统剪贴板；测试注入替身）。</summary>
        internal Action<string> CopyText { get; set; }
        internal Func<string, bool> LocateRequested { get; set; }

        private readonly int _frameCount;
        private readonly int _machineCount;
        private readonly int _tableRows;
        private readonly int _blocks;
        private readonly int _attributeValues;
        private readonly int _boqAdded;
        private readonly int _boqReplaced;

        public BatchUpdateResultWindow(IReadOnlyList<BatchUpdateMachineRow> rows,
            int frameCount, int tableRows, int blocks, int attributeValues,
            int boqAdded, int boqReplaced, string outputRoot,
            string failure = null, string recovery = null)
        {
            _failure = failure;
            _recovery = recovery;
            _frameCount = frameCount;
            _machineCount = rows?.Count ?? 0;
            _tableRows = tableRows;
            _blocks = blocks;
            _attributeValues = attributeValues;
            _boqAdded = boqAdded;
            _boqReplaced = boqReplaced;
            _outputRoot = outputRoot ?? "";
            _allRows = rows ?? (IReadOnlyList<BatchUpdateMachineRow>)
                new List<BatchUpdateMachineRow>();
            _skippedCount = _allRows.Count(row => IsAnomaly(row)
                && (row.BoqStatus ?? "").Contains("跳过"));
            _attentionCount = _allRows.Count(IsAnomaly);
            _reserveIssues = _allRows.SelectMany(row => row.ReserveIssues).ToList();
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            DataContext = this;
            UiShell.ObserveCompact(this, compact =>
            {
                RowsGrid.RowHeight = ReserveGrid.RowHeight = compact ? 30 : 34;
                SearchBox.Width = compact ? 205 : 240;
            });
            RowsGrid.ItemsSource = _allRows;
            if (failure != null)
            {
                NextStepText.Visibility = Visibility.Collapsed;
                FailureNotice.Visibility = Visibility.Visible;
                FailureText.Text = failure + Environment.NewLine + recovery;
            }
            OpenFolderButton.IsEnabled = !string.IsNullOrWhiteSpace(_outputRoot);
            if (_reserveIssues.Count > 0)
            {
                int zero = _reserveIssues.Count(issue => issue.Millimeters == 0d);
                int invalid = _reserveIssues.Count(issue => !issue.Millimeters.HasValue);
                int machines = _allRows.Count(row => row.ReserveIssues.Count > 0);
                ReserveStrip.Visibility = Visibility.Visible;
                ReserveSummary.Text = (_failure == null ? $"已生成 {_boqAdded + _boqReplaced} 份 BOQ · " : "")
                    + $"{machines} 台 {_reserveIssues.Count} 框需核对"
                    + $" · 零预留 {zero} 框、偏低 {_reserveIssues.Count - zero - invalid} 框"
                    + (invalid > 0 ? $"、无效 {invalid} 框" : "");
            }
            StatusBadgeBar.Build(BadgeBar, new[]
            {
                new StatusBadge("机台 " + _machineCount + " 台", "success"),
                new StatusBadge("图框 " + _frameCount + " 个", "neutral"),
                new StatusBadge("表格行 " + _tableRows + " 行", "neutral"),
                new StatusBadge("跳过 BOQ " + _skippedCount + " 台",
                    _skippedCount > 0 ? "caution" : "neutral"),
                new StatusBadge("需关注 " + _attentionCount + " 台",
                    _attentionCount > 0 ? "caution" : "neutral")
            });
            OnlyIssuesCheck.Content = _attentionCount > 0
                ? "仅看异常 / 跳过 (" + _attentionCount + ")" : "仅看异常 / 跳过";
            PreviewKeyDown += OnPreviewKeyDown;
            ApplyFilter();
        }

        private static bool IsAnomaly(BatchUpdateMachineRow row)
        {
            if (row == null) return false;
            if (row.ReserveIssues.Count > 0) return true;
            // 只把真正需要关注的“跳过/失败/缺失/占用”等提示算异常；普通完成说明
            //（如“5 个图框完成批量更新；BOQ 数据行 15 行”）不算异常，避免徽章虚高。
            if (HasAttentionKeyword(row.BoqStatus)) return true;
            return row.Notes.Any(HasAttentionKeyword);
        }

        private static bool HasAttentionKeyword(string text)
        {
            string value = text ?? "";
            if (value.Length == 0) return false;
            foreach (string keyword in new[]
                     {
                         "跳过", "失败", "缺少", "缺回路", "回路不全", "未生成", "未校验",
                         "未匹配", "警告", "异常", "占用", "不可写", "回退", "降级",
                         "设备内预留为 0", "低于现场最少要求"
                     })
            {
                if (value.IndexOf(keyword, StringComparison.Ordinal) >= 0) return true;
            }
            return false;
        }

        internal void ApplyFilter()
        {
            if (RowsGrid == null || SearchBox == null || OnlyIssuesCheck == null) return;
            string query = (SearchBox.Text ?? "").Trim();
            if (ReserveToggle.IsChecked == true)
            {
                var issues = _reserveIssues.Where(issue =>
                    TableInteraction.RowMatches(ReserveGrid, issue, query)).ToList();
                ReserveGrid.ItemsSource = issues;
                FilterCountText.Text = $"显示 {issues.Count} / {_reserveIssues.Count} 框";
                CopyButton.IsEnabled = issues.Count > 0;
                return;
            }
            bool onlyIssues = OnlyIssuesCheck.IsChecked == true;
            List<BatchUpdateMachineRow> visible = _allRows
                .Where(row => !onlyIssues || IsAnomaly(row))
                .Where(row => TableInteraction.RowMatches(RowsGrid, row, query))
                .ToList();
            RowsGrid.ItemsSource = visible;
            FilterCountText.Text = "显示 " + visible.Count + " / " + _allRows.Count + " 台"
                + (query.Length > 0 || onlyIssues ? "（已筛选）" : "");
            CopyButton.IsEnabled = visible.Count > 0;
        }

        private void OnSearchChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
            => ApplyFilter();

        private void OnFilterChanged(object sender, System.Windows.RoutedEventArgs e)
            => ApplyFilter();

        private void OnReserveToggle(object sender, RoutedEventArgs e)
        {
            bool details = ReserveToggle.IsChecked == true;
            RowsGrid.Visibility = details ? Visibility.Collapsed : Visibility.Visible;
            OnlyIssuesCheck.Visibility = RowsGrid.Visibility;
            ReserveGrid.Visibility = details ? Visibility.Visible : Visibility.Collapsed;
            ReserveToggle.Content = details ? "返回机台结果" : "逐框核对预留";
            LocateButton.Visibility = ReserveGrid.Visibility;
            NextStepText.Text = details
                ? "选择一行后点“定位图框”或双击该行，只平移视图。可按上游编号筛选，再复制当前页。"
                : NextStep;
            SearchBox.PlaceholderText = details ? "机台、回路、上游、图框" : "搜索机台 / 状态 / 备注";
            System.Windows.Automation.AutomationProperties.SetName(SearchBox,
                details ? "搜索预留提醒的机台、回路、上游或图框" : "搜索批量结果");
            OutputFeedback.Visibility = Visibility.Collapsed;
            ApplyFilter();
            UpdateLocateState();
            OpenSelectedFolderButton.IsEnabled = !string.IsNullOrWhiteSpace(SelectedOutputPath);
        }

        private string SelectedHandle => ReserveToggle.IsChecked == true
            ? (ReserveGrid.SelectedItem as BatchReserveIssue)?.FrameHandle : null;

        private void UpdateLocateState()
            => LocateButton.IsEnabled = LocateRequested != null && !string.IsNullOrWhiteSpace(SelectedHandle);

        private void OnReserveSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            UpdateLocateState();
            ShowFeedback(null);
        }

        private void OnReserveDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (UiShell.TrySelectDoubleClickedRow(ReserveGrid, e)) LocateSelectedFrame();
        }

        private void OnLocate(object sender, RoutedEventArgs e) => LocateSelectedFrame();

        internal void LocateSelectedFrame()
        {
            string handle = SelectedHandle;
            if (string.IsNullOrWhiteSpace(handle) || LocateRequested == null)
            {
                ShowFeedback("请在当前图纸的逐框提醒中选择有图框句柄的一行。");
                return;
            }
            bool found;
            try { found = LocateRequested(handle); }
            catch (Exception ex)
            {
                UNCAD.Infra.Log.Warn("[U1U] 预留提醒定位失败：" + ex.Message);
                found = false;
            }
            ShowFeedback(found ? "已定位到图框 " + handle + "，未修改图形。"
                : "无法定位图框 " + handle + "，请核对当前图纸和视图。");
        }

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (TableInteraction.TryHandleShortcut(e, SearchBox, CopyCurrentPage))
                e.Handled = true;
        }

        /// <summary>复制当前可见行（TSV，含表头）到剪贴板；只影响复制内容，不改结果口径。</summary>
        internal void CopyCurrentPage()
        {
            var grid = ReserveToggle.IsChecked == true ? ReserveGrid : RowsGrid;
            string tsv = TableInteraction.BuildTsv(grid, grid.Items.Cast<object>());
            if (string.IsNullOrEmpty(tsv))
            {
                ShowFeedback("当前没有可复制的表格内容。");
                return;
            }
            int rows = grid.Items.Count;
            if (CopyText != null)
            {
                try
                {
                    CopyText(tsv);
                    ShowFeedback("已复制当前页 " + rows + " 行（含表头，TSV），可直接粘贴到 Excel。");
                }
                catch (Exception ex) { ShowFeedback("复制失败：" + ex.Message); }
                return;
            }
            ShowFeedback(TableInteraction.TryCopyToClipboard(tsv, out string error)
                ? "已复制当前页 " + rows + " 行（含表头，TSV），可直接粘贴到 Excel。"
                : error);
        }

        private void OnCopy(object sender, System.Windows.RoutedEventArgs e) => CopyCurrentPage();

        private void ShowFeedback(string message)
        {
            if (OutputFeedback == null) return;
            OutputFeedback.Text = message ?? "";
            OutputFeedback.Visibility = string.IsNullOrWhiteSpace(message)
                ? System.Windows.Visibility.Collapsed : System.Windows.Visibility.Visible;
        }

        private string SelectedOutputPath => ReserveToggle.IsChecked != true && RowsGrid.SelectedItems.Count == 1
            && RowsGrid.SelectedItem is BatchUpdateMachineRow row ? row.BoqPath : null;

        private void OnOutputSelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (OpenSelectedFolderButton == null || OutputFeedback == null) return;
            OpenSelectedFolderButton.IsEnabled = !string.IsNullOrWhiteSpace(SelectedOutputPath);
            OutputFeedback.Visibility = System.Windows.Visibility.Collapsed;
        }

        private void OnOpenFolder(object sender, System.Windows.RoutedEventArgs e)
            => ResultOutputActions.OpenDirectory(OutputFeedback, _outputRoot, false);

        private void OnOpenSelectedFolder(object sender, System.Windows.RoutedEventArgs e)
            => ResultOutputActions.OpenDirectory(OutputFeedback, SelectedOutputPath, true);

        private void OnClose(object sender, System.Windows.RoutedEventArgs e) => Close();
    }
}
