using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using UNCAD.Core.Submission;
using Forms = System.Windows.Forms;

namespace UNCAD.UI
{
    /// <summary>
    /// U1PDF 出图前只读预览。勾选、页码和路径只写到窗口行。
    /// 通过确认校验后，命令层取得原图框对象组成的计划并负责实际出图。
    /// </summary>
    internal sealed partial class PdfExportReviewWindow : Wpf.Ui.Controls.FluentWindow
    {
        private const string Fit = "自动适配";
        private const string ScaleError = "请输入正数比例，例如 1:125，或选择“自动适配”。";
        private readonly Func<PdfOutputMode, string, string, IReadOnlyList<PdfExportTarget>,
            PdfOutputPlan> _plan;
        private readonly List<FrameRow> _rows;
        private readonly ListCollectionView _view;
        private bool _refreshEnabled;
        private string _planError;
        private bool[] _beforeBatch;
        private int _fileCount;

        internal PdfOutputPlan OutputPlan { get; private set; }
        internal PdfPageOptions PageOptions { get; private set; }
        internal string OutputRoot { get; private set; }

        internal PdfExportReviewWindow(IReadOnlyList<PdfExportTarget> targets, string outputRoot,
            string combinedName, Func<PdfOutputMode, string, string, IReadOnlyList<PdfExportTarget>,
                PdfOutputPlan> plan)
        {
            _plan = plan ?? throw new ArgumentNullException(nameof(plan));
            _rows = targets.Select(target => new FrameRow(target, OnRowChecked)).ToList();
            _view = new ListCollectionView(_rows);
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            UiShell.NameEditablePart(ScaleBox);
            UiShell.ObserveCompact(this, ApplyCompactLayout);
            FrameGrid.ItemsSource = _view;
            RootBox.Text = outputRoot ?? "";
            CombinedNameBox.Text = combinedName ?? "";
            ScaleBox.ItemsSource = new[]
            {
                Fit, "1:1", "1:2", "1:5", "1:10", "1:20", "1:25", "1:50",
                "1:75", "1:100", "1:150", "1:200", "1:250", "1:300", "1:500", "1:1000"
            };
            ScaleBox.SelectedIndex = 0;
            ScaleBox.AddHandler(TextBoxBase.TextChangedEvent,
                new TextChangedEventHandler(OnScaleEdited), true);
            _refreshEnabled = true;
            RefreshPreview();
            FrameGrid.SelectedItem = _rows.FirstOrDefault(row => row.Eligible) ?? _rows.FirstOrDefault();
        }

        // 部分 .NET Framework 宿主在 SelectionChanged 返回后才提交 SelectedValue。
        // 读取本次已选的 ComboBoxItem，避免切换到合并模式却仍预览上一模式的文件。
        private PdfOutputMode Mode => (PdfOutputMode)((ComboBoxItem)ModeBox.SelectedItem).Tag;

        private void ApplyCompactLayout(bool compact)
        {
            PathBar.Margin = compact ? new Thickness(0, 3, 0, 3) : new Thickness(0, 10, 0, 12);
            SelectionBar.Margin = new Thickness(0, 0, 0, compact ? 3 : 8);
            DetailText.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
            ErrorText.TextWrapping = ReplaceText.TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap;
            FrameGrid.RowHeight = compact ? 30 : 34;
            FrameGrid.ColumnHeaderHeight = compact ? 30 : 36;
            SummaryText.FontSize = compact ? 12 : 14;
            // 尺寸、方向仍在每个文件的悬停详情中。紧凑时把横向空间留给上游和出图范围。
            foreach (var column in FrameGrid.Columns.Skip(7))
                column.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnPathChanged(object sender, TextChangedEventArgs e) => RefreshPreview();
        private void OnModeChanged(object sender, SelectionChangedEventArgs e) => RefreshPreview();

        private void OnBrowse(object sender, RoutedEventArgs e)
        {
            using (var dialog = new Forms.FolderBrowserDialog
            {
                Description = "选择本次 PDF 输出目录",
                SelectedPath = RootBox.Text.Trim(),
                ShowNewFolderButton = false
            })
            {
                var owner = new WindowWrapper(new WindowInteropHelper(this).Handle);
                if (dialog.ShowDialog(owner) == Forms.DialogResult.OK)
                    RootBox.Text = dialog.SelectedPath;
            }
        }

        private void OnToggleAll(object sender, RoutedEventArgs e)
        {
            // 全选包含被搜索隐藏的行，批量勾选只计算一次计划。
            bool include = _rows.Any(row => row.Eligible && !row.Included);
            ApplyBatch(_rows.Select(row => row.Eligible && include).ToArray(), true);
        }

        private void OnOnlyCurrent(object sender, RoutedEventArgs e)
        {
            var visible = new HashSet<FrameRow>(_view.Cast<FrameRow>().Where(r => r.Eligible));
            if (visible.Count == 0) return;
            ApplyBatch(_rows.Select(visible.Contains).ToArray(), true);
        }

        private void OnUndoSelection(object sender, RoutedEventArgs e)
        {
            if (_beforeBatch != null) ApplyBatch(_beforeBatch, false);
        }

        private void ApplyBatch(bool[] selection, bool remember)
        {
            bool[] previous = _rows.Select(row => row.Included).ToArray();
            if (remember && previous.SequenceEqual(selection)) return;
            int removed = previous.Select((wasSelected, i) => wasSelected && !selection[i]).Count(x => x);
            _beforeBatch = remember ? previous : null;
            UndoSelectionButton.IsEnabled = _beforeBatch != null;
            UndoSelectionButton.ToolTip = remember && removed > 0
                ? $"已取消 {removed} 框的勾选，点击撤销" : "撤销上一次批量勾选";
            _refreshEnabled = false;
            try
            {
                for (int i = 0; i < _rows.Count; i++) _rows[i].Included = selection[i];
            }
            finally { _refreshEnabled = true; }
            RefreshPreview();
        }

        private void OnRowChecked()
        {
            if (!_refreshEnabled) return;
            _beforeBatch = null;
            UndoSelectionButton.IsEnabled = false;
            RefreshPreview();
        }

        private void OnSearchChanged(object sender, TextChangedEventArgs e)
        {
            if (!_refreshEnabled) return;
            string text = SearchBox.Text.Trim();
            _view.Filter = text.Length == 0 ? (Predicate<object>)null
                : row => TableInteraction.RowMatches(FrameGrid, row, text);
            if (FrameGrid.SelectedItem == null && _view.Count > 0)
                FrameGrid.SelectedIndex = 0;
            UpdateScope();
        }

        private void UpdateScope()
        {
            var visible = _view.Cast<FrameRow>().ToArray();
            int current = visible.Count(row => row.Eligible);
            int selected = _rows.Count(row => row.Included);
            int outside = selected - visible.Count(row => row.Included);
            OnlyCurrentButton.Content = $"仅选当前 {current} 框";
            OnlyCurrentButton.IsEnabled = current > 0;
            SummaryText.Text = $"可见 {visible.Length} 框 · 筛选外已选 {outside} 框 · "
                + (_fileCount > 0 ? $"将出 {selected} 页 / {_fileCount} 份 PDF" : $"已选 {selected} 框 · 暂不可出图");
        }

        private void OnWindowKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
                e.Handled = true;
            }
        }

        private void OnGridKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Space || Keyboard.Modifiers != ModifierKeys.None) return;
            var row = (e.OriginalSource as FrameworkElement)?.DataContext as FrameRow
                ?? FrameGrid.SelectedItem as FrameRow;
            if (row == null) return;
            e.Handled = true;
            if (!e.IsRepeat) row.Included = !row.Included;
        }

        private void RefreshPreview()
        {
            if (_refreshEnabled) ReviewSelection();
        }

        private PdfOutputPlan ReviewSelection()
        {
            NamePanel.IsEnabled = Mode == PdfOutputMode.Combined;
            // 始终沿用收集器提供的图面顺序。DataGrid 的 Items 可能已排序或筛选。
            var selected = _rows.Where(row => row.Included).Select(row => row.Target).ToArray();
            int eligible = _rows.Count(row => row.Eligible);
            AllCheck.IsEnabled = eligible > 0;
            AllCheck.IsChecked = selected.Length == 0 ? false
                : selected.Length == eligible ? true : (bool?)null;
            AllCheck.Content = selected.Length == eligible && eligible > 0
                ? $"取消全选 {eligible} 框" : $"选全部 {eligible} 框";

            PdfOutputPlan current = _plan(Mode, RootBox.Text.Trim(), CombinedNameBox.Text.Trim(), selected);
            _planError = current.Error;
            _fileCount = current.Files.Count;
            var pages = new Dictionary<PdfExportTarget, (string Path, int Number, string Count)>();
            var partial = new List<string>();
            if (string.IsNullOrEmpty(_planError))
            {
                var counts = current.CandidatePageCounts(_rows.Select(r => r.Target));
                foreach (PdfOutputFile file in current.Files)
                {
                    string count = $"{file.Pages.Count} / {counts[file]} 页";
                    if (file.Pages.Count < counts[file])
                        partial.Add(Path.GetFileName(file.FilePath) + "（" + count + "）");
                    for (int i = 0; i < file.Pages.Count; i++)
                        pages.Add(file.Pages[i], (file.FilePath, i + 1, count));
                }
            }
            ReplaceText.Text = partial.Count > 0
                ? "整份替换，未选页不保留 · " + string.Join("、", partial)
                : Mode == PdfOutputMode.PerFrame ? "成功后替换同名 PDF，未选文件不变。"
                : "成功后整份替换同名 PDF。本次可选页只统计选集内有效图框。";
            ReplaceText.SetResourceReference(TextBlock.ForegroundProperty,
                partial.Count > 0 ? "UncadWarningFgBrush" : "UncadTextSecondaryBrush");
            foreach (FrameRow row in _rows)
            {
                pages.TryGetValue(row.Target, out var page);
                row.SetDestination(page.Path, page.Number, page.Count);
            }
            if (_view.Filter != null) _view.Refresh();
            UpdateScope();
            ShowError(TryReadScale(ScaleBox.Text, out _) ? _planError : ScaleError);
            return current;
        }

        private void OnScaleEdited(object sender, TextChangedEventArgs e)
        {
            if (e.OriginalSource is TextBox editor)
                ShowError(TryReadScale(editor.Text, out _) ? _planError : ScaleError);
        }

        // 比例下拉框支持常用值和手工 1:N。零只用于显式选择自动适配。
        internal static bool TryReadScale(string text, out double denominator)
        {
            denominator = 0;
            string value = (text ?? "").Trim().Replace('：', ':');
            if (value == Fit) return true;
            int separator = value.IndexOf(':');
            if (separator >= 0)
            {
                if (value.Substring(0, separator).Trim() != "1") return false;
                value = value.Substring(separator + 1).Trim();
            }
            const NumberStyles style = NumberStyles.AllowDecimalPoint;
            return (double.TryParse(value, style, CultureInfo.CurrentCulture, out denominator)
                || double.TryParse(value, style, CultureInfo.InvariantCulture, out denominator))
                && denominator > 0 && !double.IsInfinity(denominator);
        }

        private void ShowError(string message)
        {
            bool invalidScale = message == ScaleError;
            bool invalidName = NamePanel.IsEnabled && _planError?.Contains("文件名") == true;
            bool invalidRoot = !invalidName && !string.IsNullOrEmpty(_planError)
                && _rows.Any(r => r.Included);
            ScaleLabel.Text = invalidScale ? "比例无效 · 请输入正数" : "比例（可输入 1:N）";
            if (invalidScale) ScaleLabel.SetResourceReference(TextBlock.ForegroundProperty, "UncadDangerFgBrush");
            else ScaleLabel.ClearValue(TextBlock.ForegroundProperty);
            NameLabel.Text = invalidName ? "合并文件名无效" : "合并文件名";
            RootLabel.Text = invalidRoot ? "输出目录无效" : "输出目录";
            ExportButton.IsEnabled = string.IsNullOrEmpty(message) && _fileCount > 0;
            ExportButton.Content = ExportButton.IsEnabled ? $"导出 {_fileCount} 份 PDF" : "开始出图";
            ErrorText.Text = message ?? "";
            ErrorText.Visibility = string.IsNullOrEmpty(message) ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnCancel(object sender, RoutedEventArgs e) => Close();

        private void OnExport(object sender, RoutedEventArgs e)
        {
            PdfOutputPlan current = ReviewSelection();
            if (!TryReadScale(ScaleBox.Text, out double ratio))
            {
                ScaleBox.Focus();
                return;
            }
            if (!string.IsNullOrEmpty(current.Error) || current.Files.Count == 0)
            {
                if (!_rows.Any(r => r.Included)) FrameGrid.Focus();
                else if (NamePanel.IsEnabled && current.Error?.Contains("文件名") == true)
                    CombinedNameBox.Focus();
                else RootBox.Focus();
                return;
            }
            OutputRoot = RootBox.Text.Trim();
            PageOptions = new PdfPageOptions
            {
                Paper = (string)PaperBox.SelectedValue,
                ScaleDenominator = ratio
            };
            OutputPlan = current;
            DialogResult = true;
        }

        // WPF 绑定只读取 public 属性。行对象只在本窗口内存活。
        internal sealed class FrameRow : INotifyPropertyChanged
        {
            private readonly Action _changed;
            private bool _included;
            private string _path;
            private string _count;
            internal PdfExportTarget Target { get; }

            internal FrameRow(PdfExportTarget target, Action changed)
            {
                Target = target;
                _changed = changed;
                _included = Eligible;
            }

            public string Handle => Target.FrameHandle;
            public string CheckLabel => "导出图框 " + Handle;
            public string MachineId => Target.MachineId;
            public string Circuit => Target.Label;
            public string Upstream => string.IsNullOrEmpty(Target.DisplayUpstream)
                ? Target.UpstreamId : Target.DisplayUpstream;
            public bool Skipped => Target.Skipped;
            public bool Eligible => !Skipped;
            public bool Included
            {
                get => _included;
                set
                {
                    if (!Eligible || _included == value) return;
                    _included = value;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Included)));
                    _changed();
                }
            }

            private bool HasSize => Target.FrameWidth > 0 && Target.FrameHeight > 0;
            public string Size => HasSize ? $"{Target.FrameWidth:0.##} × {Target.FrameHeight:0.##}" : "—";
            public string Orientation => !HasSize ? "—" : Target.FrameWidth == Target.FrameHeight
                ? "方形" : Target.FrameWidth > Target.FrameHeight ? "横向" : "纵向";
            public int? Page { get; private set; }
            public string Destination => Skipped ? "跳过 · " + Target.LastError
                : !Included ? "未勾选" : _path == null ? "待检查" : Path.GetFileName(_path);
            public string FileSummary => string.IsNullOrEmpty(_count)
                ? Destination : _count + " · " + Destination;
            public string Detail => $"图框 {Handle} · {MachineId} · {Circuit} · "
                + (string.IsNullOrEmpty(Upstream) ? "" : Upstream + " · ")
                + (HasSize ? $"{Size} mm {Orientation} · " : "")
                + (Page.HasValue ? $"第 {Page} 页 · 已选 / 可选 {_count} · {_path}" : Destination);

            internal void SetDestination(string path, int number, string count)
            {
                _path = path;
                _count = count;
                Page = number > 0 ? number : (int?)null;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Page)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Destination)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(FileSummary)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Detail)));
            }

            public event PropertyChangedEventHandler PropertyChanged;
        }
    }
}
