using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using UNCAD.Core.Submission;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>U1PDF 结果窗一行：一个图框对应的页面。</summary>
    public sealed class PdfExportResultRow
    {
        public PdfExportResultRow(PdfExportTarget target)
        {
            MachineId = target.MachineId ?? "";
            CircuitName = string.IsNullOrWhiteSpace(target.CircuitName)
                ? "(未识别回路)" : target.CircuitName;
            FrameHandle = target.FrameHandle ?? "";
            Page = target.PageNumber > 0 && !target.Skipped && string.IsNullOrEmpty(target.LastError)
                ? target.PageNumber.ToString() : "—";
            bool ok = !target.Skipped && string.IsNullOrWhiteSpace(target.LastError);
            Status = target.Skipped ? "跳过" : ok ? "已出图" : "失败";
            Error = ok ? "" : target.LastError;
            FilePath = ok ? target.FilePath : "";
        }

        public string FrameHandle { get; }
        public string MachineId { get; }
        public string CircuitName { get; }
        public string Status { get; }
        public string Page { get; }
        public string Error { get; }
        public string FilePath { get; }
        /// <summary>失败或跳过 = 需关注行（用于“仅看失败 / 跳过”）。</summary>
        public bool IsIssue => !string.Equals(Status, "已出图", StringComparison.Ordinal);
    }

    /// <summary>
    /// U1PDF 出图结果窗（D-042 UI 信息完整性）：每个图框一行（状态/原因/文件），
    /// 失败不再只给“首个失败诊断”；进度在进度窗、明细在这里。
    /// </summary>
    public sealed partial class PdfExportResultWindow : FluentWindow
    {
        private readonly string _outputRoot;
        private readonly IReadOnlyList<PdfExportResultRow> _allRows;
        private readonly int _issueCount;

        private readonly PdfOutputMode _mode;
        private readonly int _files;
        private string Unit => _mode == PdfOutputMode.PerFrame ? " 份" : " 页";
        public string Heading => "出图完成 · 成功 " + _rendered + " / 失败 "
            + _failed + (_skipped > 0 ? " / 跳过 " + _skipped : "") + "（共 " + _total + Unit + "）"
            + (_mode == PdfOutputMode.PerFrame ? "" : " · 已保存 " + _files + " 个 PDF");

        public string NextStep => _failed > 0 || _skipped > 0
            ? "请查看失败或跳过原因，修复后重跑 U1PDF。重出多页文件时请勾选所需的全部图框。"
            : _mode == PdfOutputMode.Combined ? "合并的 PDF 已保存在输出目录。"
            : "PDF 已保存在各机台文件夹，与 BOQ、DWG 同目录。";

        public string Footer => _mode == PdfOutputMode.Combined ? "整批合并 · 每个图框一页"
            : _mode == PdfOutputMode.PerMachine ? "按机台 ID 输出 · 每台机台一份 PDF"
            : "逐框输出 · 同名回路文件名自动去重。";

        private readonly int _rendered;
        private readonly int _failed;
        private readonly int _skipped;
        private readonly int _total;

        /// <summary>复制文本入口（默认写系统剪贴板；测试注入替身）。</summary>
        internal Action<string> CopyText { get; set; }

        public PdfExportResultWindow(IReadOnlyList<PdfExportTarget> targets,
            int rendered, int failed, string outputRoot, PdfOutputMode mode = PdfOutputMode.PerFrame)
        {
            _mode = mode;
            _files = targets?.Where(t => !t.Skipped && string.IsNullOrEmpty(t.LastError)
                    && !string.IsNullOrEmpty(t.FilePath))
                .Select(t => t.FilePath).Distinct(StringComparer.OrdinalIgnoreCase).Count() ?? 0;
            _rendered = rendered;
            _failed = failed;
            _total = targets?.Count ?? 0;
            _skipped = targets?.Count(target => target.Skipped) ?? 0;
            _outputRoot = outputRoot ?? "";
            InitializeComponent();
            if (_mode != PdfOutputMode.PerFrame)
                RowsGrid.Columns.Insert(0, new System.Windows.Controls.DataGridTextColumn
                {
                    Header = "页码",
                    Binding = new System.Windows.Data.Binding(nameof(PdfExportResultRow.Page)),
                    Width = 56
                });
            UiShell.ApplyFluentTheme(this);
            DataContext = this;
            List<PdfExportResultRow> rows = (targets ?? new List<PdfExportTarget>())
                .Select(target => new PdfExportResultRow(target)).ToList();
            _allRows = rows;
            _issueCount = rows.Count(row => row.IsIssue);
            OnlyIssuesCheck.Content = _issueCount > 0
                ? "仅看失败 / 跳过 (" + _issueCount + ")" : "仅看失败 / 跳过";
            PreviewKeyDown += OnPreviewKeyDown;
            ApplyFilter();
            StatusBadgeBar.Build(BadgeBar, new[]
            {
                new StatusBadge("成功 " + _rendered + Unit,
                    _rendered > 0 ? "success" : "neutral"),
                new StatusBadge("失败 " + _failed + Unit,
                    _failed > 0 ? "critical" : "neutral"),
                new StatusBadge("跳过 " + _skipped + Unit, "neutral"),
                new StatusBadge("合计 " + _total + Unit, "neutral")
            });
        }

        internal void ApplyFilter()
        {
            if (RowsGrid == null || SearchBox == null || OnlyIssuesCheck == null) return;
            string query = (SearchBox.Text ?? "").Trim();
            bool onlyIssues = OnlyIssuesCheck.IsChecked == true;
            List<PdfExportResultRow> visible = _allRows
                .Where(row => !onlyIssues || row.IsIssue)
                .Where(row => TableInteraction.RowMatches(RowsGrid, row, query))
                .ToList();
            RowsGrid.ItemsSource = visible;
            FilterCountText.Text = "显示 " + visible.Count + " / " + _allRows.Count + Unit
                + (query.Length > 0 || onlyIssues ? "（已筛选）" : "");
            CopyButton.IsEnabled = visible.Count > 0;
        }

        private void OnSearchChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
            => ApplyFilter();

        private void OnFilterChanged(object sender, RoutedEventArgs e) => ApplyFilter();

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (TableInteraction.TryHandleShortcut(e, SearchBox, CopyCurrentPage))
                e.Handled = true;
        }

        /// <summary>复制当前可见行（TSV，含表头）；只改复制内容，不影响出图结果口径。</summary>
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

        private void OnCopy(object sender, RoutedEventArgs e) => CopyCurrentPage();

        private void ShowFeedback(string message)
        {
            if (OutputFeedback == null) return;
            OutputFeedback.Text = message ?? "";
            OutputFeedback.Visibility = string.IsNullOrWhiteSpace(message)
                ? Visibility.Collapsed : Visibility.Visible;
        }

        private string SelectedOutputPath => RowsGrid.SelectedItems.Count == 1
            && RowsGrid.SelectedItem is PdfExportResultRow row ? row.FilePath : null;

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
