using System;
using System.Collections.Generic;
using System.IO;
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
            Upstream = target.Upstream;
            bool ok = target.Outcome == PdfPageOutcome.Saved;
            Page = target.PageNumber > 0 && ok ? target.PageNumber.ToString() : "—";
            Status = ok ? "已出图"
                : target.Outcome == PdfPageOutcome.NotSelected ? "主动未选"
                : target.Outcome == PdfPageOutcome.BatchAborted ? "整批中止"
                : target.Outcome == PdfPageOutcome.Ineligible ? "资格不足" : "失败";
            IsIssue = !ok && target.Outcome != PdfPageOutcome.NotSelected;
            Error = IsIssue ? target.LastError : "";
            FilePath = ok ? target.FilePath : "";
            string plannedPath = string.IsNullOrEmpty(target.PlannedPath) ? target.FilePath : target.PlannedPath;
            FileDisplay = ok ? FilePath : IsIssue && !string.IsNullOrEmpty(plannedPath)
                ? Path.GetFileName(plannedPath) + "（未写出）" : "";
        }

        public string FrameHandle { get; }
        public string MachineId { get; }
        public string CircuitName { get; }
        public string Upstream { get; }
        public string Status { get; }
        public string Page { get; }
        public string Error { get; }
        public string FilePath { get; }
        public string FileDisplay { get; }
        public bool IsIssue { get; }
    }

    /// <summary>
    /// U1PDF 出图结果窗（D-042 UI 信息完整性）：每个图框一行（状态/原因/文件），
    /// 失败不再只给“首个失败诊断”；进度在进度窗、明细在这里。
    /// </summary>
    public sealed partial class PdfExportResultWindow : FluentWindow
    {
        private readonly string _outputRoot;
        private readonly IReadOnlyList<PdfExportResultRow> _allRows;
        private readonly PdfOutputMode _mode;
        private readonly PdfDeliverySummary _result;
        public string Heading => (_result.Aborted > 0 ? "整批中止" : _result.Saved == 0 ? "未生成 PDF"
            : _result.Issues > 0 ? "部分输出" : "出图完成")
            + $" · 已保存 {_result.FileCount} 个 PDF · 共 {_result.Saved} 页";

        public string NextStep => _result.Aborted > 0
            ? "本次未写出任何文件。核对占用、目录和权限后，重跑 U1PDF。"
            : _result.Issues > 0
            ? (_result.Saved > 0 ? "成功文件已保留。" : "")
                + "请查看异常原因，修复后重跑 U1PDF。重出多页文件时请勾齐要保留的页面。"
            : _mode == PdfOutputMode.Combined ? "合并的 PDF 已保存在输出目录。"
            : "PDF 已保存在各机台文件夹，与 BOQ、DWG 同目录。";

        public string Footer => _mode == PdfOutputMode.Combined ? "整批合并 · 每个图框一页"
            : _mode == PdfOutputMode.PerMachine ? "按机台 ID 输出 · 每台机台一份 PDF"
            : "逐框输出 · 同名回路文件名自动去重。";

        /// <summary>复制文本入口（默认写系统剪贴板；测试注入替身）。</summary>
        internal Action<string> CopyText { get; set; }

        /// <summary>保留旧窗口调用签名。状态和文件数统一从实际交付明细计算。</summary>
        public PdfExportResultWindow(IReadOnlyList<PdfExportTarget> targets,
            int rendered, int failed, string outputRoot, PdfOutputMode mode = PdfOutputMode.PerFrame)
            : this(new PdfDeliverySummary(targets), outputRoot, mode) { }

        internal PdfExportResultWindow(PdfDeliverySummary result, string outputRoot, PdfOutputMode mode)
        {
            _mode = mode;
            _result = result;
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
            UiShell.ObserveCompact(this, compact => RowsGrid.RowHeight = compact ? 30 : 34);
            DataContext = this;
            List<PdfExportResultRow> rows = result.Targets
                .Select(target => new PdfExportResultRow(target)).ToList();
            _allRows = rows;
            OnlyIssuesCheck.Content = "仅看异常 (" + result.Issues + ")";
            PreviewKeyDown += OnPreviewKeyDown;
            ApplyFilter();
            var badges = new List<StatusBadge>
                { new StatusBadge($"成功 {result.Saved} 页", result.Saved > 0 ? "success" : "neutral") };
            if (result.NotSelected > 0) badges.Add(new StatusBadge($"主动未选 {result.NotSelected} 页", "neutral"));
            if (result.Ineligible > 0) badges.Add(new StatusBadge($"资格不足 {result.Ineligible} 框", "caution"));
            if (result.Aborted > 0) badges.Add(new StatusBadge($"整批中止 {result.Aborted} 页", "critical"));
            badges.Add(new StatusBadge($"失败 {result.Failed} 页", result.Failed > 0 ? "critical" : "neutral"));
            StatusBadgeBar.Build(BadgeBar, badges);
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
            FilterCountText.Text = "显示 " + visible.Count + " / " + _allRows.Count + " 框"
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
