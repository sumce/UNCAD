using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using UNCAD.Core.Search;
using Wpf.Ui.Controls;

namespace UNCAD.UI
{
    /// <summary>用户要求的读图范围。Refresh 保留上次选区。</summary>
    internal enum SearchScopeRequest { Refresh, Pick, CurrentSpace }

    /// <summary>图内搜索非模态窗口。只接收纯文本快照，所有 CAD 操作交回命令会话处理。</summary>
    internal partial class XSearchWindow : FluentWindow
    {
        private static readonly SearchField[] Fields = (SearchField[])Enum.GetValues(typeof(SearchField));
        private IReadOnlyList<SearchItem> _items;
        private IReadOnlyList<SearchHit> _hits = Array.Empty<SearchHit>();
        private CancellationTokenSource _filter;
        private int _located = -1;
        private bool? _pendingPrevious;
        private bool _busy;
        private bool _canRefresh = true;
        private bool _canRestore;
        private string _block = "";
        private string _notice = "";

        internal event Action<SearchScopeRequest> ScopeRequested;
        internal event Action<SearchHit> LocateRequested;
        internal event Action<IReadOnlyList<SearchHit>> SelectRequested;
        internal event Action RestoreRequested;

        internal static XSearchWindow Create() => new XSearchWindow();

        private XSearchWindow()
        {
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            FieldBox.ItemsSource = Fields.Select(SearchResultPreview.Label).ToArray();
            FieldBox.SelectedIndex = 0;
            Loaded += (s, e) => { if (ShowActivated) FocusQuery(); };
            Closed += (s, e) => CancelSearch();
        }

        internal void FocusQuery()
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
            Activate();
            SearchBox.Focus();
            SearchBox.SelectAll();
        }

        internal void ContinueNavigation()
        {
            // CAD 命令上下文可能拿走输入焦点。还给搜索框以便连续回车，同时保留插入点。
            if (!IsVisible || WindowState == WindowState.Minimized) return;
            Activate();
            if (!Results.IsKeyboardFocusWithin) SearchBox.Focus();
        }

        // 贴近绘图区右侧打开，允许用户自由移动。小屏幕沿用 UiShell 的工作区限制。
        internal void Place(double left, double top, double width, double height)
        {
            if (width < Width + 12 || height < MinHeight) return;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Left = left + width - Width - 12;
            Height = Math.Max(MinHeight, Math.Min(Height, height - 24));
            Top = top + Math.Max(0, (height - Height) / 2);
        }

        internal double UncoveredCenter(double left, double width)
        {
            if (width <= 0 || double.IsNaN(Left) || WindowState == WindowState.Minimized) return 0.5;
            double start = Math.Max(0, (Left - left) / width);
            double end = Math.Min(1, (Left + ActualWidth - left) / width);
            if (start >= end) return 0.5;
            return start >= 1 - end ? start / 2 : end + (1 - end) / 2;
        }

        internal void SetSnapshot(IReadOnlyList<SearchItem> items, bool selection, int objects, int skipped)
        {
            _items = items;
            _block = "";
            _notice = "";
            _canRefresh = true;
            ScopeText.Text = (selection ? "选区" : "当前空间") + $"  ·  {objects:N0} 个对象"
                + (skipped > 0 ? $"  ·  跳过 {skipped:N0} 项" : "");
            ScopeText.ToolTip = ScopeText.Text + (skipped > 0 ? "（已删除、不可读取或嵌套过深）" : "");
            SpaceButton.Visibility = selection ? Visibility.Visible : Visibility.Collapsed;
            PickButton.Content = selection ? "重选" : "选择范围";
            QueueSearch();
        }

        internal void SetAvailability(string reason, bool allowRefresh, bool canRestore)
        {
            _block = reason ?? "";
            _canRefresh = allowRefresh;
            _canRestore = canRestore;
            if (_block.Length > 0) _pendingPrevious = null;
            UpdateActions();
        }

        internal void SetBusy(bool busy)
        {
            _busy = busy;
            UpdateActions();
        }

        internal void Report(string message)
        {
            _notice = message ?? "";
            UpdateActions();
        }

        internal void Restored()
        {
            _located = -1;
            Report("已返回首次定位前的视图。");
        }

        internal bool IsCurrent(SearchHit hit) => _filter == null && Results.SelectedItem is SearchHit current
            && ReferenceEquals(hit.Item, current.Item);

        internal bool IsCurrent(IReadOnlyList<SearchHit> hits) => _filter == null && ReferenceEquals(_hits, hits);

        private void CancelSearch()
        {
            _pendingPrevious = null;
            _filter?.Cancel();
            _filter?.Dispose();
            _filter = null;
        }

        private void OnQueryChanged(object sender, RoutedEventArgs e)
        {
            if (_items != null) QueueSearch();
        }

        private void QueueSearch()
        {
            CancelSearch();
            _located = -1;
            _notice = "";
            string input = SearchBox.Text;
            if (string.IsNullOrWhiteSpace(input) || _items.Count == 0)
            {
                ShowResults(Array.Empty<SearchHit>());
                return;
            }
            _filter = new CancellationTokenSource();
            UpdateActions();
            var field = FieldBox.SelectedIndex < 0 ? SearchField.Any : Fields[FieldBox.SelectedIndex];
            _ = FilterAsync(_items, input, field, WholeBox.IsChecked == true,
                CaseBox.IsChecked == true, _filter.Token);
        }

        private async Task FilterAsync(IReadOnlyList<SearchItem> items, string input, SearchField field,
            bool whole, bool matchCase, CancellationToken token)
        {
            try
            {
                // 延迟和遍历均不占用 CAD 线程。输入改变时旧任务即使刚好算完也不能覆盖新结果。
                await Task.Delay(90, token).ConfigureAwait(false);
                var hits = DrawingSearch.Find(items, input, field, whole, matchCase, token);
                if (token.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    if (!token.IsCancellationRequested) ShowResults(hits);
                }, DispatcherPriority.Normal);
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (token.IsCancellationRequested || Dispatcher.HasShutdownStarted) return;
                _ = Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (token.IsCancellationRequested) return;
                    ShowResults(Array.Empty<SearchHit>());
                    Report("筛选未完成，请刷新后重试。");
                }));
            }
        }

        private void ShowResults(IReadOnlyList<SearchHit> hits)
        {
            _filter?.Dispose();
            _filter = null;
            _hits = hits;
            Results.ItemsSource = hits;
            Results.SelectedIndex = hits.Count > 0 ? 0 : -1;
            if (hits.Count > 0) Results.ScrollIntoView(Results.SelectedItem);
            EmptyPanel.Visibility = hits.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
            bool blank = string.IsNullOrWhiteSpace(SearchBox.Text);
            EmptyHeading.Text = _items.Count == 0 ? "当前范围没有可搜索的对象"
                : blank ? "输入关键词开始搜索" : "没有匹配结果";
            EmptyHint.Text = _items.Count == 0 ? "选择其他范围或刷新图纸"
                : blank ? "空格分隔多个关键词，例如 M603 电源"
                : "缩短关键词，或检查查找类型和搜索范围";
            UpdateActions();
            bool? pending = _pendingPrevious;
            _pendingPrevious = null;
            if (pending.HasValue) Step(pending.Value);
        }

        private void UpdateActions()
        {
            bool searching = _filter != null;
            bool enabled = !_busy && _block.Length == 0;
            bool found = _hits.Count > 0 && !searching;
            bool current = found && Results.SelectedIndex >= 0;
            Results.IsEnabled = !searching;
            CountText.Text = searching ? "正在筛选…" : !found ? "搜索结果"
                : current ? $"{Results.SelectedIndex + 1:N0} / {_hits.Count:N0} 处" : $"{_hits.Count:N0} 处";
            CopyButton.IsEnabled = current;
            SelectButton.IsEnabled = PreviousButton.IsEnabled = NextButton.IsEnabled = enabled && found;
            NextButton.Content = current && _located == Results.SelectedIndex && _hits.Count > 1 ? "下一处" : "定位";
            RestoreButton.IsEnabled = !_busy && _canRestore;
            RefreshButton.IsEnabled = PickButton.IsEnabled = SpaceButton.IsEnabled = !_busy && _canRefresh;
            Feedback.Text = _block.Length > 0 ? _block : _busy ? "正在处理 CAD 操作…"
                : _notice.Length > 0 ? _notice : found ? "双击定位    Enter 下一处    Shift+Enter 上一处"
                : "Ctrl+F 输入关键词    F5 刷新    Esc 清空或关闭";
            Feedback.SetResourceReference(ForegroundProperty, _block.Length > 0
                ? "UncadWarningFgBrush" : "UncadTextSecondaryBrush");
        }

        private void OnSelection(object sender, SelectionChangedEventArgs e)
        {
            _notice = "";
            UpdateActions();
        }

        internal void Step(bool previous)
        {
            if (_busy || _block.Length > 0) return;
            // 先按回车后完成筛选时，定位请求只属于本轮输入，绝不使用上一次的结果行。
            if (_filter != null)
            {
                _pendingPrevious = previous;
                return;
            }
            int selected = Results.SelectedIndex;
            if (previous && selected == 0 && _located == -1) selected = -1;
            int next = DrawingSearch.Navigate(_hits.Count, selected, _located, previous);
            if (next < 0) return;
            Results.SelectedIndex = next;
            Results.ScrollIntoView(Results.SelectedItem);
            LocateSelected();
        }

        private void LocateSelected()
        {
            if (_filter == null && !_busy && _block.Length == 0 && Results.SelectedItem is SearchHit hit)
                LocateRequested?.Invoke(hit);
        }

        internal void Located(SearchHit hit)
        {
            if (!IsCurrent(hit)) return;
            _located = Results.SelectedIndex;
            Report("");
        }

        private void OnDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject source
                && ItemsControl.ContainerFromElement(Results, source) is ListBoxItem)
            {
                e.Handled = true;
                LocateSelected();
            }
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (FieldBox.IsDropDownOpen || e.Key == Key.ImeProcessed) return;
            if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control
                && SearchBox.IsKeyboardFocusWithin && SearchBox.SelectionLength == 0 && CopyButton.IsEnabled)
            {
                CopyCurrent();
                e.Handled = true;
                return;
            }
            if (TableInteraction.TryHandleShortcut(e, SearchBox, CopyCurrent))
            {
                e.Handled = true;
                return;
            }
            if (e.Key == Key.System && e.SystemKey == Key.Left && Keyboard.Modifiers == ModifierKeys.Alt)
            {
                if (RestoreButton.IsEnabled) RestoreRequested?.Invoke();
            }
            else if (e.Key == Key.Escape)
            {
                if (SearchBox.Text.Length == 0) Close();
                else { SearchBox.Clear(); SearchBox.Focus(); }
            }
            else if (e.Key == Key.F5 && RefreshButton.IsEnabled) OnRefresh(sender, e);
            else if (e.Key == Key.F3 || (e.Key == Key.Return
                && (SearchBox.IsKeyboardFocusWithin || Results.IsKeyboardFocusWithin)))
                Step((Keyboard.Modifiers & ModifierKeys.Shift) != 0);
            else if (SearchBox.IsKeyboardFocusWithin && (e.Key == Key.Down || e.Key == Key.Up)
                && _filter == null && _hits.Count > 0)
            {
                Results.SelectedIndex = Math.Max(0, Math.Min(_hits.Count - 1,
                    Results.SelectedIndex + (e.Key == Key.Down ? 1 : -1)));
                Results.ScrollIntoView(Results.SelectedItem);
            }
            else return;
            e.Handled = true;
        }

        private void CopyCurrent()
        {
            if (!CopyButton.IsEnabled || !(Results.SelectedItem is SearchHit hit)) return;
            Report(TableInteraction.TryCopyToClipboard(hit.Item.Value, out string error)
                ? "已复制当前结果的完整内容。" : error);
        }

        private void OnCopy(object sender, RoutedEventArgs e) => CopyCurrent();
        private void OnSelect(object sender, RoutedEventArgs e) => SelectRequested?.Invoke(_hits);
        private void OnRestore(object sender, RoutedEventArgs e) => RestoreRequested?.Invoke();
        private void OnNext(object sender, RoutedEventArgs e) => Step(false);
        private void OnPrevious(object sender, RoutedEventArgs e) => Step(true);
        private void OnSpace(object sender, RoutedEventArgs e) => ScopeRequested?.Invoke(SearchScopeRequest.CurrentSpace);
        private void OnPick(object sender, RoutedEventArgs e) => ScopeRequested?.Invoke(SearchScopeRequest.Pick);
        private void OnRefresh(object sender, RoutedEventArgs e) => ScopeRequested?.Invoke(SearchScopeRequest.Refresh);
    }
}
