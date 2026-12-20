using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using UNCAD.Core.Dwg;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>U1DWG 结果窗一行：一个机台一份 DWG。</summary>
    public sealed class DwgExportMachineRow
    {
        public DwgExportMachineRow(DwgExportMachine machine)
        {
            MachineId = machine.MachineId ?? "";
            Frames = machine.Frames;
            CircuitsText = machine.Circuits.Count == 0
                ? "—"
                : string.Join("、", machine.Circuits);
            CircuitCount = machine.Circuits.Count;
            FilePath = machine.FilePath ?? "";
            DeliveryStatus = machine.DeliveryStatus;
            CoverageDetails = machine.CoverageDetails;
            FrameDetails = machine.FrameDetails;
        }

        public string MachineId { get; }
        public int Frames { get; }
        public int CircuitCount { get; }
        public string CircuitsText { get; }
        public string FilePath { get; }
        public string DeliveryStatus { get; }
        public string CoverageDetails { get; }
        public string FrameDetails { get; }
        public string Details => MachineId + " · " + DeliveryStatus
            + Environment.NewLine + CoverageDetails + Environment.NewLine + FrameDetails;
    }

    /// <summary>
    /// U1DWG 导出结果窗（D-042 UI 信息完整性）：按机台列出本次导出的图框/回路/文件，
    /// 打开输出目录一键直达；命令行只留一行摘要。
    /// </summary>
    public sealed partial class DwgExportResultWindow : FluentWindow
    {
        private readonly string _outputRoot;
        private readonly IReadOnlyList<DwgExportMachineRow> _allRows;

        public string Heading => "导出完成 · " + _frameCount + " 个图框 / "
            + _machineCount + " 个机台文件";
        public string Footer => "仅有文件路径的行已写出。展开所选机台可查全部缺项和图框。";

        private readonly int _frameCount;
        private readonly int _machineCount;

        /// <summary>复制文本入口（默认写系统剪贴板；测试注入替身）。</summary>
        internal Action<string> CopyText { get; set; }

        public DwgExportResultWindow(IReadOnlyList<DwgExportMachine> machines,
            int frameCount, string outputRoot)
        {
            _frameCount = frameCount;
            _machineCount = machines?.Count(m => !string.IsNullOrWhiteSpace(m.FilePath)) ?? 0;
            _outputRoot = outputRoot ?? "";
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            UiShell.ObserveCompact(this, compact => RowsGrid.RowHeight = compact ? 30 : 34);
            DataContext = this;
            List<DwgExportMachineRow> rows = (machines ?? new List<DwgExportMachine>())
                .Select(machine => new DwgExportMachineRow(machine)).ToList();
            _allRows = rows;
            PreviewKeyDown += OnPreviewKeyDown;
            ApplyFilter();
            var badges = new List<StatusBadge>
            {
                new StatusBadge("机台 " + rows.Count + " 台", "neutral"),
                new StatusBadge("图框 " + _frameCount + " 个", "neutral"),
                new StatusBadge("DWG " + _machineCount + " 份", "success")
            };
            if (rows.Count > _machineCount)
                badges.Add(new StatusBadge("本次跳过 " + (rows.Count - _machineCount) + " 台", "caution"));
            StatusBadgeBar.Build(BadgeBar, badges);
        }

        internal void ApplyFilter()
        {
            if (RowsGrid == null || SearchBox == null) return;
            string query = (SearchBox.Text ?? "").Trim();
            List<DwgExportMachineRow> visible = _allRows
                .Where(row => TableInteraction.RowMatches(RowsGrid, row, query))
                .ToList();
            RowsGrid.ItemsSource = visible;
            FilterCountText.Text = "显示 " + visible.Count + " / " + _allRows.Count + " 台"
                + (query.Length > 0 ? "（已筛选）" : "");
            CopyButton.IsEnabled = visible.Count > 0;
        }

        private void OnSearchChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
            => ApplyFilter();

        private void OnPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (TableInteraction.TryHandleShortcut(e, SearchBox, CopyCurrentPage))
                e.Handled = true;
        }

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
            && RowsGrid.SelectedItem is DwgExportMachineRow row ? row.FilePath : null;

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
