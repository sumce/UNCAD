using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Submission;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>U1PDF 结果窗一行：一份 PDF（一个图框 = 一个回路）。</summary>
    public sealed class PdfExportResultRow
    {
        public PdfExportResultRow(PdfExportTarget target)
        {
            MachineId = target.MachineId ?? "";
            CircuitName = string.IsNullOrWhiteSpace(target.CircuitName)
                ? "(未识别回路)" : target.CircuitName;
            FrameHandle = target.FrameHandle ?? "";
            bool ok = !target.Skipped && string.IsNullOrWhiteSpace(target.LastError);
            Status = target.Skipped ? "跳过" : ok ? "已出图" : "失败";
            Error = ok ? "" : target.LastError;
            FilePath = ok ? target.FilePath : "";
        }

        public string FrameHandle { get; }
        public string MachineId { get; }
        public string CircuitName { get; }
        public string Status { get; }
        public string Error { get; }
        public string FilePath { get; }
    }

    /// <summary>
    /// U1PDF 出图结果窗（D-042 UI 信息完整性）：每份 PDF 一行（状态/原因/文件），
    /// 失败不再只给“首个失败诊断”；进度在进度窗、明细在这里。
    /// </summary>
    public sealed partial class PdfExportResultWindow : FluentWindow
    {
        private readonly string _outputRoot;

        public string Heading => "出图完成 · 成功 " + _rendered + " / 失败 "
            + _failed + (_skipped > 0 ? " / 跳过 " + _skipped : "") + "（共 " + _total + " 份）";

        /// <summary>下一步指引：失败的说先看原因，成功的说交付方式。</summary>
        public string NextStep => _failed > 0 || _skipped > 0
            ? "下一步：先看失败或跳过行的原因，修复后重跑 U1PDF 即可补出。"
            : "下一步：PDF 已在各机台文件夹里，与 BOQ / DWG 同夹，可直接交付。";

        public string Footer => "一个图框 = 一个回路 = 一份 PDF；同名回路文件名自动去重。";

        private readonly int _rendered;
        private readonly int _failed;
        private readonly int _skipped;
        private readonly int _total;

        public PdfExportResultWindow(IReadOnlyList<PdfExportTarget> targets,
            int rendered, int failed, string outputRoot)
        {
            _rendered = rendered;
            _failed = failed;
            _total = targets?.Count ?? 0;
            _skipped = targets?.Count(target => target.Skipped) ?? 0;
            _outputRoot = outputRoot ?? "";
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            DataContext = this;
            List<PdfExportResultRow> rows = (targets ?? new List<PdfExportTarget>())
                .Select(target => new PdfExportResultRow(target)).ToList();
            RowsGrid.ItemsSource = rows;
            StatusBadgeBar.Build(BadgeBar, new[]
            {
                new StatusBadge("成功 " + _rendered + " 份",
                    _rendered > 0 ? "success" : "neutral"),
                new StatusBadge("失败 " + _failed + " 份",
                    _failed > 0 ? "critical" : "neutral"),
                new StatusBadge("跳过 " + _skipped + " 份", "neutral"),
                new StatusBadge("合计 " + _total + " 份", "neutral")
            });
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
