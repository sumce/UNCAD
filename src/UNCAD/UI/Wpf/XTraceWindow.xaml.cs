using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using UNCAD.Core.Trace;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    internal enum TraceAction { Locate, Frame, Pick, Refresh, Back, Select, Export }

    /// <summary>窗口只持有一次快照的结果值。选择、定位和文件操作由宿主复核后执行。</summary>
    internal partial class XTraceWindow : FluentWindow
    {
        private IReadOnlyList<TraceFrame> _all = Array.Empty<TraceFrame>();
        private string _notice = "", _block = "", _feedback = "";
        private bool _binding, _busy, _active = true, _canBack, _focusParts, _returnToList;
        private TraceFilter _filter;
        private TraceEvidence _lastLocated;
        private string _unmatchedSource;
        private TraceEvidence _unmatchedPart;
        private TraceFrame _lastFrame;
        private bool ShowingHistory => HistoryGrid.Visibility == Visibility.Visible;
        internal event Action<TraceAction> Requested;
        internal IReadOnlyList<TraceFrame> VisibleFrames { get; private set; } = Array.Empty<TraceFrame>();
        internal TraceFrame Current => Frames.SelectedItem as TraceFrame;
        internal TraceEvidence CurrentPart => ShowingHistory ? null : Parts.SelectedItem as TraceEvidence;
        internal TraceMode Mode => Changes.IsChecked == true ? TraceMode.Changes
            : Issues.IsChecked == true ? TraceMode.Issues : Unknown.IsChecked == true ? TraceMode.Unknown : TraceMode.All;
        internal static XTraceWindow Create() => new XTraceWindow();

        private XTraceWindow()
        {
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            SizeChanged += (_, e) =>
            {
                bool compact = e.NewSize.Height < 630;
                bool shortView = e.NewSize.Height < 490;
                bool small = e.NewSize.Height < 390;
                Header.Margin = new Thickness(15, shortView ? 1 : 6, 15, shortView ? 3 : 7);
                FilterBar.Margin = new Thickness(0, shortView ? 3 : 7, 0, 0);
                Frames.ColumnHeaderHeight = Parts.ColumnHeaderHeight = HistoryGrid.ColumnHeaderHeight = compact ? 27 : 33;
                ComparisonLine.Visibility = small ? Visibility.Collapsed : Visibility.Visible;
                Message.Margin = new Thickness(0, 0, 0, shortView ? 3 : 7);
                Summary.Padding = small ? new Thickness(10, 0, 10, 0) : new Thickness(10, compact ? 4 : 9, 10, compact ? 4 : 9);
                Summary.Margin = new Thickness(14, 0, 14, small ? 3 : 7);
                Footer.Padding = small ? new Thickness(14, 1, 14, 2) : new Thickness(14, compact ? 4 : 7, 14, compact ? 5 : 11);
                Frames.RowHeight = Parts.RowHeight = HistoryGrid.RowHeight = compact ? 28 : 32;
                HandleColumn.Visibility = e.NewSize.Width < 780 ? Visibility.Collapsed : Visibility.Visible;
                MeasuredColumn.Visibility = e.NewSize.Width < 700 ? Visibility.Collapsed : Visibility.Visible;
                Message.TextWrapping = e.NewSize.Height < 485 ? TextWrapping.NoWrap : TextWrapping.Wrap;
                Breakdown.Visibility = e.NewSize.Height < 435 ? Visibility.Collapsed : Visibility.Visible;
                Scope.Visibility = e.NewSize.Width < 675 ? Visibility.Collapsed : Visibility.Visible;
            };
        }

        internal void Present(IReadOnlyList<TraceFrame> frames, TraceOptions options, string command,
            TraceMode mode, string notice, string source, bool refresh = false)
        {
            _binding = true;
            var previous = refresh ? Current?.Handle : null;
            // 反复刷新时仍须唯一匹配原明细。没有匹配时不能回退到第一条无关记录。
            // 历史页暂时隐藏明细，只禁用定位，不能丢失被隐藏的原选项。
            var selected = Parts.SelectedItem as TraceEvidence;
            var previousPart = refresh ? (selected?.CanLocate == true ? selected : _unmatchedPart) : null;
            if (refresh && string.IsNullOrEmpty(source) && previousPart == null) source = _unmatchedSource;
            _all = frames;
            _notice = notice ?? "";
            _block = _feedback = "";
            _lastLocated = null;
            Caption.Title = "工程量核对  ·  " + command;
            if (!refresh) Query.Clear();
            All.Content = $"全部  {frames.Count}";
            Changes.Content = $"有变化  {frames.Count(f => f.Changed)}";
            Issues.Content = $"需核对  {frames.Count(f => f.HasIssues)}";
            Unknown.Content = $"缺少对比  {frames.Count(f => !f.Comparable)}";
            Scope.Text = "阈值 " + TraceNumbers.Format(options.DeltaMm)
                + (options.CheckRoutes ? " mm  ·  含线路" : " mm  ·  未查线路");
            if (!options.CheckRoutes) _notice = ("线路检查已关闭。 " + _notice).Trim();
            Unknown.ToolTip = "缺少可以比较的电缆实测和合计。仍可能有台账字段差异";
            Changes.ToolTip = "图框记录与台账的字段不一致，或电缆实测、含预留合计变化达到 " + TraceNumbers.Format(options.DeltaMm) + " mm。可在 U1SET 修改";
            Issues.ToolTip = "有待核对项的图框数量，同一张图框可以同时有变化和待核对项";
            (mode switch
            {
                TraceMode.Changes => Changes, TraceMode.Issues => Issues,
                TraceMode.Unknown => Unknown, _ => All
            }).IsChecked = true;
            _binding = false;
            Filter(previous, source, previousPart);
        }

        internal void SetAvailability(string reason, bool active, bool canBack)
        {
            _active = active;
            _block = reason ?? "";
            _canBack = canBack;
            EnableActions();
        }

        internal void SetBusy(bool value)
        {
            _busy = value;
            Frames.IsEnabled = Parts.IsEnabled = HistoryGrid.IsEnabled = Query.IsEnabled =
                Filters.IsEnabled = Reset.IsEnabled = !value;
            EnableActions();
            if (value || !_returnToList) return;
            _returnToList = false;
            if (IsActive && _active && _block.Length == 0) (_focusParts ? Parts : Frames).Focus();
        }

        internal void ReturnFocus()
        {
            if (!IsVisible || WindowState == WindowState.Minimized || !_active || _block.Length > 0) return;
            _returnToList = true;
            Activate();
        }

        internal void Report(string text)
        {
            _feedback = text ?? "";
            EnableActions();
        }

        private void EnableActions()
        {
            bool ready = !_busy && _active;
            bool fresh = ready && _block.Length == 0 && Current != null;
            Pick.IsEnabled = Refresh.IsEnabled = ready;
            Back.IsEnabled = ready && _canBack;
            LocateFrame.IsEnabled = Select.IsEnabled = Export.IsEnabled = fresh;
            History.IsEnabled = !_busy && Current?.History.Count > 0;
            Locate.IsEnabled = fresh && CurrentPart?.CanLocate == true;
            Next.IsEnabled = fresh && _filter.CanNavigate;
            Select.Content = "图上选中 " + VisibleFrames.Count + " 张";
            Next.Content = Mode == TraceMode.Issues ? "下个问题" : Mode == TraceMode.Changes ? "下张变化" : "下一处";
            Next.ToolTip = Mode == TraceMode.Changes ? "F3 定位下一个有变化的图框，Shift+F3 返回上一个"
                : "F3 向后，Shift+F3 向前。有明细关键词时只定位命中项，「需核对」只定位问题。";
            string tip = ShowingHistory ? "图框最近保存的字段变更。按时间倒序显示，Ctrl+C 复制本表。"
                : CurrentPart?.IsIssue == true ? CurrentPart.Note : "";
            if (tip.Length == 0) tip = Current == null ? "切换上方筛选可查看其他图框。" : "双击定位    F3 下一处    Ctrl+C 复制明细    F5 刷新";
            string message = _busy ? "正在处理…" : _block.Length > 0 ? _block :
                _feedback.Length > 0 ? _feedback : tip;
            Message.Text = message + (_notice.Length == 0 || _busy || _block.Length > 0 ? "" : "  " + _notice);
            Message.ToolTip = Message.Text;
        }

        private void Filter(string previous = null, string source = null, TraceEvidence previousPart = null)
        {
            _binding = true;
            _filter = new TraceFilter(_all, Mode, Query.Text);
            VisibleFrames = _filter.Frames;
            _lastFrame = null;
            _lastLocated = null;
            _feedback = "";
            Frames.ItemsSource = VisibleFrames;
            Frames.SelectedItem = VisibleFrames.FirstOrDefault(f => f.Handle == previous) ?? VisibleFrames.FirstOrDefault();
            Empty.Visibility = Current == null ? Visibility.Visible : Visibility.Collapsed;
            EmptyText.Text = Query.Text.Trim().Length > 0 ? "没有符合关键词的图框" : Mode switch
            {
                TraceMode.Changes => "未见达到阈值的长度变化或台账差异，可查「缺少对比」",
                TraceMode.Issues => "当前检查范围未发现待核对项",
                TraceMode.Unknown => "所有图框均有可比较的电缆数据",
                _ => "没有可显示的图框"
            };
            _binding = false;
            ShowFrame(source, Current?.Handle == previous ? previousPart : null);
            if (Current != null) Frames.ScrollIntoView(Current);
        }

        private void ShowFrame(string source = null, TraceEvidence previousPart = null)
        {
            _binding = true;
            _feedback = "";
            var f = Current;
            FrameTitle.Text = f == null ? "请在上方选择图框" : f.Title + "   ·   #" + f.Handle;
            FrameTitle.ToolTip = FrameTitle.Text + (string.IsNullOrEmpty(f?.LastUpdated) ? "" : "   上次更新 " + f.LastUpdated);
            Measured.Text = f == null ? "" : Compare("实测", f.PreviousText, f.CurrentText, f.ChangeText, "未取得");
            Total.Text = f == null ? "" : Compare("预计合计", f.PreviousTotalText, f.TotalText, f.TotalChangeText, "待核对");
            if (f != null) FrameTitle.ToolTip += "\n" + Measured.Text + "    " + Total.Text + "\n" + f.Breakdown;
            Measured.ToolTip = "上次记录 → 本次实测，括号内为差额（米）。" + Measured.Text;
            Total.ToolTip = "按本次设置预估，实际以 U1U 确认结果为准。" + Total.Text;
            Breakdown.Text = f?.Breakdown ?? "";
            Breakdown.ToolTip = Breakdown.Text;
            ShowHistory(false);
            Parts.ItemsSource = f?.Parts;
            _unmatchedSource = null;
            _unmatchedPart = null;
            TraceEvidence first;
            if (f != null && !string.IsNullOrEmpty(source))
            {
                var matches = f.Parts.Where(p => p.RefersTo(source));
                first = Mode == TraceMode.Issues ? matches.FirstOrDefault(p => p.IsIssue) :
                    matches.FirstOrDefault(p => p.Handle.Equals(source, StringComparison.OrdinalIgnoreCase) && p.Millimeters.HasValue)
                    ?? matches.FirstOrDefault(p => p.Kind == TraceKind.Cable)
                    ?? matches.FirstOrDefault(p => p.Millimeters.HasValue);
                first ??= matches.FirstOrDefault();
                if (first == null)
                {
                    _unmatchedSource = source;
                    _feedback = "已找到所属图框。所选对象没有可核实的计量明细，请检查统计开关或标注关联。";
                }
            }
            else if (f != null && previousPart != null)
            {
                // 一条多行文字可以贡献多项。只恢复唯一的同对象明细，不依赖刷新前的行号。
                var same = f.Parts.Where(p => p.Handle == previousPart.Handle && p.Line == previousPart.Line
                    && p.Kind == previousPart.Kind && p.Title == previousPart.Title).Take(2).ToArray();
                first = same.Length == 1 ? same[0] : null;
                if (first == null)
                {
                    _unmatchedPart = previousPart;
                    _feedback = "上次查看的明细已消失或无法唯一识别，请重新选择。";
                }
            }
            else
            {
                var hit = _filter.FirstHit(f);
                first = hit ??
                    (Mode == TraceMode.Changes ? f?.Parts.FirstOrDefault(p => p.Kind == TraceKind.Field) : null)
                    ?? (Mode == TraceMode.Issues ? f?.Parts.FirstOrDefault(p => p.IsIssue) : f?.Parts.FirstOrDefault(p => !p.IsIssue && p.CanLocate))
                    ?? f?.Parts.FirstOrDefault();
                if (hit?.CanLocate == false)
                    _feedback = "命中明细没有可定位的图面对象，可定位所属图框。";
            }
            Parts.SelectedItem = first;
            if (first != null) Parts.ScrollIntoView(first);
            _binding = false;
            EnableActions();
        }

        private void ShowHistory(bool value)
        {
            bool show = value && Current?.History.Count > 0;
            HistoryGrid.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            HistoryGrid.ItemsSource = show ? Current.History : null;
            History.Content = show ? "回到明细" : "历史 " + (Current?.History.Count ?? 0);
            History.ToolTip = show ? "返回本次核对的计算与来源" :
                Current?.History.Count > 0 ? "图框保存的最近字段变化，时间按本机时区显示" : "图框没有可信的历史字段变化";
            Parts.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            if (show) HistoryGrid.SelectedIndex = 0;
        }

        private void OnHistory(object sender, RoutedEventArgs e)
        {
            ShowHistory(!ShowingHistory);
            Report("");
            if (ShowingHistory) HistoryGrid.Focus();
            else Parts.Focus();
        }

        private static string Compare(string label, string previous, string current, string delta, string missing)
        {
            if (current == "—") return label + "   " + missing + (previous == "—" ? "" : $"   (上次 {previous} m)");
            if (previous == "—") return $"{label}   {current} m   (无历史数据)";
            return $"{label}   {previous}  →  {current} m     ({delta})";
        }

        private void Navigate(bool reverse)
        {
            if (!Next.IsEnabled) return;
            // 从当前手选行起步，首次按键也定位当前目标，连续按键跨图框循环。
            int index = Frames.SelectedIndex;
            int step = reverse ? -1 : 1;
            if (ShowingHistory) ShowHistory(false);
            if (Mode == TraceMode.Changes)
            {
                if (ReferenceEquals(_lastFrame, Current))
                    Frames.SelectedIndex = (index + VisibleFrames.Count + step) % VisibleFrames.Count;
                Frames.ScrollIntoView(Current);
                Request(TraceAction.Frame);
                return;
            }
            for (int count = 0; count <= VisibleFrames.Count; ++count)
            {
                var f = VisibleFrames[index];
                bool start = count == 0 && Parts.SelectedIndex >= 0;
                int i = start ? Parts.SelectedIndex : reverse ? f.Parts.Count - 1 : 0;
                if (start && ReferenceEquals(CurrentPart, _lastLocated)) i += step;
                for (; i >= 0 && i < f.Parts.Count; i += step)
                {
                    if (!_filter.Navigable(f, f.Parts[i])) continue;
                    Frames.SelectedItem = f;
                    Frames.ScrollIntoView(f);
                    Parts.SelectedIndex = i;
                    Parts.ScrollIntoView(f.Parts[i]);
                    Request(TraceAction.Locate);
                    return;
                }
                index = (index + VisibleFrames.Count + step) % VisibleFrames.Count;
            }
        }

        private void OnQuery(object sender, TextChangedEventArgs e)
        {
            if (!_binding && IsInitialized) Filter(Current?.Handle);
        }
        private void OnMode(object sender, RoutedEventArgs e)
        {
            if (!_binding && IsInitialized) Filter(Current?.Handle);
        }
        private void OnFrame(object sender, SelectionChangedEventArgs e)
        {
            if (!_binding) ShowFrame();
        }
        private void OnPart(object sender, SelectionChangedEventArgs e)
        {
            if (_binding) return;
            _unmatchedSource = null;
            _unmatchedPart = null;
            Report("");
        }
        private void OnFrameDouble(object sender, MouseButtonEventArgs e)
        {
            if (UiShell.TrySelectDoubleClickedRow(Frames, e) && LocateFrame.IsEnabled) Request(TraceAction.Frame);
        }
        private void OnPartDouble(object sender, MouseButtonEventArgs e)
        {
            if (UiShell.TrySelectDoubleClickedRow(Parts, e) && Locate.IsEnabled) Request(TraceAction.Locate);
        }
        internal bool TryNavigateKey(Key key, ModifierKeys modifiers)
        {
            if (_busy || key != Key.F3 || !Next.IsEnabled) return false;
            Navigate((modifiers & ModifierKeys.Shift) != 0);
            return true;
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (_busy) return;
            if (TableInteraction.TryHandleShortcut(e, Query, Copy)) { e.Handled = true; return; }
            if (TryNavigateKey(e.Key, Keyboard.Modifiers)) { e.Handled = true; return; }
            if (e.Key == Key.F5 && Refresh.IsEnabled) Request(TraceAction.Refresh);
            else if (e.Key == Key.Enter && Parts.IsKeyboardFocusWithin && Locate.IsEnabled) Request(TraceAction.Locate);
            else if (e.Key == Key.Enter && (Frames.IsKeyboardFocusWithin || Query.IsKeyboardFocusWithin)
                && LocateFrame.IsEnabled) Request(TraceAction.Frame);
            else if (e.Key == Key.Escape)
            {
                if (ShowingHistory) OnHistory(sender, e);
                else if (Query.Text.Length > 0) Query.Clear();
                else Close();
            }
            else return;
            e.Handled = true;
        }

        private void Copy()
        {
            if (Current == null || _block.Length > 0) return;
            string tsv = Frames.IsKeyboardFocusWithin
                ? TableInteraction.BuildTsv(Frames, VisibleFrames)
                : ShowingHistory ? TableInteraction.BuildTsv(HistoryGrid, Current.History)
                : TableInteraction.BuildTsv(Parts, Current.Parts);
            Report(TableInteraction.TryCopyToClipboard(tsv, out string error) ? "已复制到剪贴板。" : error);
        }

        private void Request(TraceAction action)
        {
            if (_busy) return;
            if (action == TraceAction.Refresh || action == TraceAction.Pick) _lastLocated = null;
            if (action == TraceAction.Locate) _lastLocated = CurrentPart;
            if (action == TraceAction.Frame || action == TraceAction.Locate) _lastFrame = Current;
            _focusParts = action == TraceAction.Locate || (action == TraceAction.Back && _focusParts);
            Requested?.Invoke(action);
        }

        private void OnReset(object sender, RoutedEventArgs e)
        {
            _binding = true;
            Query.Clear();
            All.IsChecked = true;
            _binding = false;
            Filter();
        }
        private void OnPick(object sender, RoutedEventArgs e) => Request(TraceAction.Pick);
        private void OnRefresh(object sender, RoutedEventArgs e) => Request(TraceAction.Refresh);
        private void OnLocateFrame(object sender, RoutedEventArgs e) => Request(TraceAction.Frame);
        private void OnLocate(object sender, RoutedEventArgs e) => Request(TraceAction.Locate);
        private void OnNext(object sender, RoutedEventArgs e) => Navigate(false);
        private void OnBack(object sender, RoutedEventArgs e) => Request(TraceAction.Back);
        private void OnSelect(object sender, RoutedEventArgs e) => Request(TraceAction.Select);
        private void OnExport(object sender, RoutedEventArgs e) => Request(TraceAction.Export);

        internal string ChooseReport()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Excel 工作簿 (*.xlsx)|*.xlsx", DefaultExt = ".xlsx", AddExtension = true,
                OverwritePrompt = false, Title = "另存核对报告，请使用新文件名",
                FileName = $"UNCAD-工程量核对-{DateTime.Now:yyyyMMdd-HHmmss}.xlsx"
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }
    }
}
