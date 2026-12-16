using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Input;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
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
        public string NoteText => string.Join("；", Notes.Distinct(
            StringComparer.OrdinalIgnoreCase));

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

        public string Heading => "批量完成 · " + _frameCount + " 个图框 / "
            + _machineCount + " 个机台";
        public string SummaryText => "表格写入 " + _tableRows + " 行 · 块 " + _blocks
            + " 个共更新 " + _attributeValues + " 项属性 · BOQ 新建 " + _boqAdded
            + " / 覆盖 " + _boqReplaced;
        public string Footer => "BOQ / DWG / PDF 都在输出目录的机台文件夹里；"
            + "跳过 BOQ 的机台把回路画全后重跑 U1U 即可补齐。";
        /// <summary>UX-009：下一步指引随是否存在跳过/异常机台变化。</summary>
        public string NextStep => _attentionCount > 0
            ? "下一步：按“仅看异常 / 跳过”逐台核对备注；跳过 BOQ 的机台把回路画全后重跑 U1U 即可补齐。"
            : "下一步：结果全部正常；打开机台文件夹核对 BOQ / DWG / PDF，或直接交付。";

        /// <summary>复制文本入口（默认写系统剪贴板；测试注入替身）。</summary>
        internal Action<string> CopyText { get; set; }

        private readonly int _frameCount;
        private readonly int _machineCount;
        private readonly int _tableRows;
        private readonly int _blocks;
        private readonly int _attributeValues;
        private readonly int _boqAdded;
        private readonly int _boqReplaced;

        public BatchUpdateResultWindow(IReadOnlyList<BatchUpdateMachineRow> rows,
            int frameCount, int tableRows, int blocks, int attributeValues,
            int boqAdded, int boqReplaced, string outputRoot)
        {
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
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            DataContext = this;
            RowsGrid.ItemsSource = _allRows;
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
                         "跳过", "失败", "缺少", "缺回路", "回路不全", "未生成",
                         "未匹配", "警告", "异常", "占用", "不可写", "回退", "降级"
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

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (TableInteraction.TryHandleShortcut(e, SearchBox, CopyCurrentPage))
                e.Handled = true;
        }

        /// <summary>复制当前可见行（TSV，含表头）到剪贴板；只影响复制内容，不改结果口径。</summary>
        internal void CopyCurrentPage()
        {
            string tsv = TableInteraction.BuildTsv(RowsGrid, RowsGrid.Items.Cast<object>());
            if (string.IsNullOrEmpty(tsv))
            {
                ShowFeedback("当前没有可复制的表格内容。");
                return;
            }
            int rows = RowsGrid.Items.Count;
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

        private string SelectedOutputPath => RowsGrid.SelectedItems.Count == 1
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
