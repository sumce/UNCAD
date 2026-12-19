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

        internal PdfOutputPlan OutputPlan { get; private set; }
        internal PdfPageOptions PageOptions { get; private set; }
        internal string OutputRoot { get; private set; }

        internal PdfExportReviewWindow(IReadOnlyList<PdfExportTarget> targets, string outputRoot,
            string combinedName, Func<PdfOutputMode, string, string, IReadOnlyList<PdfExportTarget>,
                PdfOutputPlan> plan)
        {
            _plan = plan ?? throw new ArgumentNullException(nameof(plan));
            _rows = targets.Select(target => new FrameRow(target, RefreshPreview)).ToList();
            _view = new ListCollectionView(_rows);
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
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

        private PdfOutputMode Mode => (PdfOutputMode)ModeBox.SelectedValue;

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
            _refreshEnabled = false;
            try
            {
                foreach (FrameRow row in _rows) row.Included = include;
            }
            finally { _refreshEnabled = true; }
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
            ExportButton.IsEnabled = selected.Length > 0;

            PdfOutputPlan current = _plan(Mode, RootBox.Text.Trim(), CombinedNameBox.Text.Trim(), selected);
            _planError = current.Error;
            var pages = new Dictionary<PdfExportTarget, (string Path, int Number)>();
            if (string.IsNullOrEmpty(_planError))
            {
                foreach (PdfOutputFile file in current.Files)
                    for (int i = 0; i < file.Pages.Count; i++)
                        pages.Add(file.Pages[i], (file.FilePath, i + 1));
            }
            foreach (FrameRow row in _rows)
            {
                pages.TryGetValue(row.Target, out var page);
                row.SetDestination(page.Path, page.Number);
            }
            if (_view.Filter != null) _view.Refresh();
            SummaryText.Text = $"已选 {selected.Length} / {_rows.Count} 框    跳过 {_rows.Count - eligible} 框    "
                + $"共 {current.Files.Count} 份 PDF";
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
                if (!ExportButton.IsEnabled) FrameGrid.Focus();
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
            public string Detail => $"图框 {Handle} · {MachineId} · {Circuit} · "
                + (string.IsNullOrEmpty(Upstream) ? "" : Upstream + " · ")
                + (HasSize ? $"{Size} mm {Orientation} · " : "")
                + (Page.HasValue ? $"第 {Page} 页 · {_path}" : Destination);

            internal void SetDestination(string path, int number)
            {
                _path = path;
                Page = number > 0 ? number : (int?)null;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Page)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Destination)));
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Detail)));
            }

            public event PropertyChangedEventHandler PropertyChanged;
        }
    }
}
