using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using UNCAD.Core.Dwg;

namespace UNCAD.UI
{
    internal sealed partial class XmergeReviewWindow : Wpf.Ui.Controls.FluentWindow
    {
        private readonly ListCollectionView _view;
        private readonly int _count;
        private bool _placed;
        internal Action<XmergeConflict> LocateRequested { get; set; }

        internal XmergeReviewWindow(XmergeConflict[] rows, int files, int frames)
        {
            InitializeComponent();
            UiShell.ApplyFluentTheme(this);
            _count = rows.Length;
            Frame.Heading = $"已合并 {files} 份 DWG、{frames} 个图框 · {_count} 项标注待核对";
            _view = new ListCollectionView(rows);
            RowsGrid.ItemsSource = _view;
            RefreshSelection();
        }

        // 初次定位给绘图区留出空间，之后保留用户拖动的位置和尺寸。
        internal double RevealDrawing(double left, double top, double width, double height)
        {
            if ((!_placed || WindowState == WindowState.Maximized) && width > MinWidth + 12)
            {
                WindowState = WindowState.Normal;
                Width = Math.Max(MinWidth, Math.Min(Width, width * 0.48));
                this.Place(left, top, width, height);
                UpdateLayout();
                _placed = true;
            }
            return this.UncoveredCenter(left, width);
        }

        private void OnFilter(object sender, TextChangedEventArgs e)
        {
            if (_view == null) return;
            string query = Query.Text.Trim();
            _view.Filter = query.Length == 0 ? (Predicate<object>)null
                : row => TableInteraction.RowMatches(RowsGrid, row, query);
            RefreshSelection();
        }

        private void RefreshSelection()
        {
            CountText.Text = $"显示 {_view.Count} / {_count} 项";
            CopyButton.IsEnabled = _view.Count > 0;
            if (RowsGrid.SelectedItem == null && _view.Count > 0) RowsGrid.SelectedIndex = 0;
            ShowDetails();
        }

        private void OnSelection(object sender, SelectionChangedEventArgs e) => ShowDetails();

        private void ShowDetails()
        {
            var row = RowsGrid.SelectedItem as XmergeConflict;
            Locate.IsEnabled = row != null;
            ValuesText.Text = row == null ? "没有匹配的冲突，请调整筛选条件。"
                : $"{row.MachineId} / {row.Circuit}  ·  {row.Field}  ·  {row.Values.Replace(@"\P", " / ")}";
            PathText.Text = row == null ? "" : $"源图框 #{row.FrameHandle}  ·  {row.FilePath}";
            Feedback.Text = row == null ? "" : "双击或按 Enter 定位合并后的图框。";
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            if (TableInteraction.TryHandleShortcut(e, Query, Copy)) e.Handled = true;
            else if (e.Key == Key.Enter && Locate.IsEnabled &&
                (RowsGrid.IsKeyboardFocusWithin || Query.IsKeyboardFocusWithin))
            {
                e.Handled = true;
                if (!e.IsRepeat) LocateSelected();
            }
        }

        private void OnDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (UiShell.TrySelectDoubleClickedRow(RowsGrid, e)) LocateSelected();
        }

        private void OnLocate(object sender, RoutedEventArgs e) => LocateSelected();
        private void OnClose(object sender, RoutedEventArgs e) => Close();
        private void OnCopy(object sender, RoutedEventArgs e) => Copy();

        private void LocateSelected()
        {
            if (!(RowsGrid.SelectedItem is XmergeConflict row)) return;
            if (LocateRequested == null) { Feedback.Text = "当前环境无法定位图框。"; return; }
            try
            {
                LocateRequested(row);
                Feedback.Text = "已定位  " + row.MachineId + " / " + row.Circuit;
            }
            catch (Exception ex) { Feedback.Text = "已合并，定位失败。" + ex.Message; }
        }

        private void Copy()
        {
            if (!CopyButton.IsEnabled) return;
            Feedback.Text = TableInteraction.TryCopyToClipboard(
                TableInteraction.BuildTsv(RowsGrid, RowsGrid.Items), out string error)
                ? $"已复制 {_view.Count} 项，可粘贴到 Excel。" : error;
        }
    }
}
