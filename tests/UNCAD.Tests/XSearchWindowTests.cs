using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UNCAD.Core.Search;
using UNCAD.UI;
using Wpf.Ui.Appearance;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>在 STA 上实际布局搜索窗，验证输入竞态、快捷导航、失效和界面可达性。</summary>
    [Collection("WpfUiSerial")]
    public sealed class XSearchWindowTests
    {
        private static readonly SearchItem[] Sample =
        {
            new SearchItem(SearchField.Attribute, "M603", "U_EQUIP", "设备图框 · 机台号", "21AF"),
            new SearchItem(SearchField.Text, "M603 主电源", "U_CABLE", "单行文字", "546F"),
            new SearchItem(SearchField.Cell, "动力分配 / M603 / 控制箱", "U_TABLE", "第 3 行 · 第 2 列", "87C"),
            new SearchItem(SearchField.Annotation, "接至 M603 上游柜", "U_CABLE", "多重引线", "1532"),
            new SearchItem(SearchField.Block, "M603-柜体", "E-POWER", "块参照", "891B"),
            new SearchItem(SearchField.Layer, "电气-M603-设备", "电气-M603-设备", "LINE", "AD1"),
            new SearchItem(SearchField.Attribute, "M604", "U_EQUIP", "设备图框 · 机台号", "1742")
        };

        [Theory]
        [InlineData(ApplicationTheme.Light, 1.0)]
        [InlineData(ApplicationTheme.Dark, 1.5)]
        [InlineData(ApplicationTheme.Light, 1.5)]
        public void Layout_VisibleActionsAndReadableRows(ApplicationTheme theme, double scale)
        {
            ReviewUiTest.Run(() =>
            {
                var window = XSearchWindow.Create();
                try
                {
                    UiShell.ApplyFluentTheme(window, theme);
                    if (scale > 1) window.Width = window.MinWidth;
                    window.SetSnapshot(Sample, selection: scale > 1, 1248, 0);
                    ReviewUiTest.Show(window, scale);
                    Assert.True(window.EmptyPanel.IsVisible);
                    Assert.False(window.NextButton.IsEnabled);
                    Capture(window, $"empty-{theme}-{scale:0.0}");
                    window.SearchBox.Text = "M603";
                    WaitFor(window, () => window.NextButton.IsEnabled);
                    Assert.Equal(6, window.Results.Items.Count);
                    Assert.False(window.EmptyPanel.IsVisible);
                    Assert.True(window.Results.ActualHeight > 110, "Results " + window.Results.ActualHeight);
                    Assert.True(window.NextButton.TranslatePoint(new Point(window.NextButton.ActualWidth,
                        window.NextButton.ActualHeight), window).Y < window.ActualHeight);
                    Assert.True(window.FieldBox.ActualWidth > 98, "Field width " + window.FieldBox.ActualWidth);
                    foreach (var box in new[] { window.ListMode, window.WholeBox, window.CaseBox })
                    {
                        var caption = new TextBlock { Text = (string)box.Content, FontSize = box.FontSize,
                            FontFamily = box.FontFamily, FontWeight = box.FontWeight };
                        caption.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        Assert.True(box.ActualWidth >= caption.DesiredSize.Width + 22,
                            $"{box.Content} needs {caption.DesiredSize.Width} plus checkbox, got {box.ActualWidth}");
                    }
                    Assert.True(window.SearchBox.ActualWidth > 330);
                    Assert.True(window.SelectButton.IsVisible && window.RefreshButton.IsVisible);
                    var row = (ListBoxItem)window.Results.ItemContainerGenerator.ContainerFromIndex(0);
                    Assert.NotNull(row);
                    Assert.True(row.ActualHeight > 38 && row.ActualWidth <= window.ActualWidth);
                    Capture(window, $"results-{theme}-{scale:0.0}");
                    window.SetAvailability("图纸已修改，按 F5 刷新后继续定位。", true, true);
                    Assert.False(window.NextButton.IsEnabled);
                    Assert.False(window.SelectButton.IsEnabled);
                    Assert.True(window.RestoreButton.IsEnabled);
                    Assert.True(window.RefreshButton.IsEnabled);
                    Capture(window, $"changed-{theme}-{scale:0.0}");
                    window.SetAvailability("已切换图纸。", false, false);
                    Assert.False(window.RefreshButton.IsEnabled);
                    Assert.False(window.PickButton.IsEnabled);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void TypeAndPressEnter_UsesLatestQueryOnly_AndCyclesFromChosenRow()
        {
            ReviewUiTest.Run(() =>
            {
                var window = XSearchWindow.Create();
                try
                {
                    var located = new List<string>();
                    window.LocateRequested += hit =>
                    {
                        located.Add(hit.Item.Handle);
                        window.Located(hit);
                    };
                    window.SetSnapshot(Sample, false, 7, 0);
                    ReviewUiTest.Show(window);
                    window.SearchBox.Text = "M604";
                    window.Step(false);
                    window.SearchBox.Text = "m603";
                    WaitFor(window, () => window.NextButton.IsEnabled);
                    Assert.Empty(located);
                    window.Step(false);
                    window.Step(false);
                    window.Step(true);
                    window.Step(true);
                    window.Results.SelectedIndex = 2;
                    window.Step(false);
                    Assert.Equal(new[] { "21AF", "546F", "21AF", "AD1", "87C" }, located);
                    window.SearchBox.Text = "M604";
                    window.Step(false);
                    Assert.False(window.SelectButton.IsEnabled);
                    WaitFor(window, () => located.Count == 6);
                    Assert.Equal("1742", located.Last());
                    window.SetAvailability("图纸已修改", true, false);
                    window.Step(true);
                    Assert.Equal(6, located.Count);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void ScopeAndFilter_KeepInput_RejectHiddenRows_AndRestoreAfterRefresh()
        {
            ReviewUiTest.Run(() =>
            {
                var window = XSearchWindow.Create();
                try
                {
                    window.SetSnapshot(Sample, true, 7, 0);
                    ReviewUiTest.Show(window);
                    var requests = new List<SearchScopeRequest>();
                    window.ScopeRequested += requests.Add;
                    ReviewUiTest.Click(window.SpaceButton);
                    ReviewUiTest.Click(window.PickButton);
                    ReviewUiTest.Click(window.RefreshButton);
                    Assert.Equal(new[] { SearchScopeRequest.CurrentSpace, SearchScopeRequest.Pick, SearchScopeRequest.Refresh }, requests);
                    window.SearchBox.Text = "m603";
                    window.WholeBox.IsChecked = true;
                    window.CaseBox.IsChecked = true;
                    WaitFor(window, () => window.CountText.Text == "搜索结果");
                    Assert.True(window.EmptyPanel.IsVisible);
                    window.CaseBox.IsChecked = false;
                    WaitFor(window, () => window.NextButton.IsEnabled);
                    Assert.Single(window.Results.Items.Cast<SearchHit>());
                    window.WholeBox.IsChecked = false;
                    window.FieldBox.SelectedIndex = (int)SearchField.Cell;
                    WaitFor(window, () => window.NextButton.IsEnabled);
                    IReadOnlyList<SearchHit> selected = null;
                    window.SelectRequested += hits => selected = hits;
                    ReviewUiTest.Click(window.SelectButton);
                    Assert.Equal("87C", Assert.Single(selected).Item.Handle);
                    window.SetSnapshot(Sample.Take(1).ToArray(), false, 1, 0);
                    WaitFor(window, () => window.CountText.Text == "搜索结果");
                    Assert.False(window.SpaceButton.IsVisible);
                    Assert.Equal("m603", window.SearchBox.Text);
                    Assert.False(window.SelectButton.IsEnabled);
                    Assert.Contains("没有匹配", window.EmptyHeading.Text);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void Restore_RevisitsSelectedHit_AndTypingInvalidatesQueuedActions()
        {
            ReviewUiTest.Run(() =>
            {
                var window = XSearchWindow.Create();
                try
                {
                    window.SetSnapshot(Sample, false, 7, 0);
                    ReviewUiTest.Show(window);
                    var located = new List<SearchHit>();
                    window.LocateRequested += hit => { located.Add(hit); window.Located(hit); };
                    IReadOnlyList<SearchHit> oldSelection = null;
                    window.SelectRequested += matches => oldSelection = matches;
                    window.SearchBox.Text = "M603";
                    WaitFor(window, () => window.NextButton.IsEnabled);
                    Press(window, Key.F3);
                    Assert.Equal("下一处", window.NextButton.Content);
                    window.Restored();
                    Assert.Equal("定位", window.NextButton.Content);
                    ReviewUiTest.Click(window.NextButton);
                    Assert.Same(located[0].Item, located[1].Item);
                    ReviewUiTest.Click(window.SelectButton);
                    Assert.True(window.IsCurrent(oldSelection));
                    Assert.True(window.IsCurrent(located[0]));
                    window.SearchBox.Text = "M604";
                    Assert.False(window.IsCurrent(oldSelection));
                    Assert.False(window.IsCurrent(located[0]));
                    Press(window, Key.Escape);
                    Assert.Equal("", window.SearchBox.Text);
                    Assert.False(window.NextButton.IsEnabled);
                    Assert.True(window.IsVisible);
                    SearchScopeRequest? request = null;
                    window.ScopeRequested += scope => request = scope;
                    Press(window, Key.F5);
                    Assert.Equal(SearchScopeRequest.Refresh, request);
                }
                finally { window.Close(); }
            });
        }

        private static void Press(XSearchWindow window, Key key)
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window), 0, key)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            window.RaiseEvent(args);
            Assert.True(args.Handled);
        }

        [Fact]
        public void QueuedLocate_ExpiresWhenListSearchSelectsTheSameItem()
        {
            ReviewUiTest.Run(() =>
            {
                var window = XSearchWindow.Create();
                try
                {
                    window.SetSnapshot(Sample, false, 7, 0);
                    ReviewUiTest.Show(window);
                    var requests = new List<SearchHit>();
                    window.LocateRequested += requests.Add;
                    window.SearchBox.Text = "M603";
                    WaitFor(window, () => window.NextButton.IsEnabled);
                    window.Step(false);
                    var queued = Assert.Single(requests);
                    window.SetBusy(true);
                    Assert.True(window.IsCurrent(queued));

                    window.ListMode.IsChecked = true;
                    window.SearchBox.Text = "M603\nM604";
                    WaitFor(window, () => window.Results.Items.Count == 2);
                    Assert.Same(queued.Item, ((SearchHit)window.Results.SelectedItem).Item);
                    Assert.False(window.IsCurrent(queued));
                    window.Located(queued);
                    window.SetBusy(false);
                    window.Step(false);
                    Assert.Equal(2, requests.Count);
                    Assert.Same(queued.Item, requests[1].Item);
                    Assert.True(window.IsCurrent(requests[1]));
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void LocateCenter_StaysOnUncoveredSideWhenWindowMoves()
        {
            ReviewUiTest.Run(() =>
            {
                var window = XSearchWindow.Create();
                try
                {
                    window.SetSnapshot(Sample, false, 7, 0);
                    ReviewUiTest.Show(window);
                    double width = window.ActualWidth * 2;
                    Assert.Equal(0.75, window.UncoveredCenter(window.Left, width), 3);
                    Assert.Equal(0.25, window.UncoveredCenter(window.Left - width / 2, width), 3);
                    Assert.Equal(0.5, window.UncoveredCenter(window.Left + width, width), 3);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void LargeDrawing_RecyclesRows_AndDoesNotNavigateAfterClose()
        {
            ReviewUiTest.Run(() =>
            {
                var window = XSearchWindow.Create();
                try
                {
                    window.SetSnapshot(Enumerable.Repeat(Sample[0], 100000).ToArray(), false, 100000, 0);
                    ReviewUiTest.Show(window, 1.5);
                    window.SearchBox.Text = "M603";
                    WaitFor(window, () => window.NextButton.IsEnabled);
                    Assert.Equal(100000, window.Results.Items.Count);
                    Assert.Null(window.Results.ItemContainerGenerator.ContainerFromIndex(50000));
                    window.LocateRequested += hit => window.Located(hit);
                    window.Step(true);
                    ReviewUiTest.Settle(window);
                    Assert.Equal(99999, window.Results.SelectedIndex);
                    Assert.NotNull(window.Results.ItemContainerGenerator.ContainerFromIndex(99999));
                    window.SearchBox.Text = "M";
                    window.Step(false);
                }
                finally { window.Close(); }
                Thread.Sleep(120);
                ReviewUiTest.Settle(window);
                Assert.Equal(99999, window.Results.SelectedIndex);
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void PlainTextOnlyPaste_UsesAllRowsOnlyWhenReplacingTheWholeQuery(bool partialSelection)
        {
            ReviewUiTest.Run(() =>
            {
                var w = XSearchWindow.Create();
                try
                {
                    w.SetSnapshot(Sample, false, 7, 0);
                    ReviewUiTest.Show(w);
                    if (partialSelection)
                    {
                        w.SearchBox.Text = "M603";
                        w.SearchBox.Select(1, 3);
                    }
                    var data = new DataObject(DataFormats.Text, "M604\tM603\r\nM999", false);
                    var paste = new DataObjectPastingEventArgs(data, false, DataFormats.Text);
                    w.SearchBox.RaiseEvent(paste);
                    Assert.Equal(!partialSelection, paste.CommandCancelled);
                    Assert.Equal(!partialSelection, w.ListMode.IsChecked);
                    if (partialSelection) return;
                    WaitFor(w, () => w.CopyMissing.IsEnabled);
                    Assert.Equal(new[] { "M604", "M603" }, w.Results.Items.Cast<SearchHit>().Select(h => h.Item.Value));
                    Assert.Equal("M999", w.CopyMissing.ToolTip);
                }
                finally { w.Close(); }
            });
        }

        [Theory]
        [InlineData(1.0)]
        [InlineData(1.5)]
        [InlineData(2.0)]
        public void ListPasteUsesOnlyThePastedTextAndRespectsScopeInvalidation(double scale)
        {
            ReviewUiTest.Run(() =>
            {
                var w = XSearchWindow.Create();
                try
                {
                    UiShell.ApplyFluentTheme(w, scale > 1 ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    if (scale > 1) w.Width = w.MinWidth;
                    w.SetSnapshot(Sample, true, 7, 0);
                    ReviewUiTest.Show(w, scale);
                    w.SearchBox.Text = "主电源";
                    w.SearchBox.SelectAll();
                    var data = new DataObject(DataFormats.UnicodeText, "M604\r\nM603\r\nm603\r\nM999", false);
                    var paste = new DataObjectPastingEventArgs(data, false, DataFormats.UnicodeText);
                    w.SearchBox.RaiseEvent(paste);
                    Assert.True(paste.CommandCancelled);
                    Assert.True(w.ListMode.IsChecked);
                    Assert.True(w.WholeBox.IsChecked);
                    Assert.False(w.WholeBox.IsEnabled);
                    WaitFor(w, () => w.CopyMissing.IsEnabled);
                    Assert.Contains("2 / 3", w.ListSummaryText.Text);
                    Assert.Equal("M999", w.CopyMissing.ToolTip);
                    Assert.Equal(2, w.Results.Items.Count);
                    Assert.Equal("M604", ((SearchHit)w.Results.SelectedItem).Item.Value);
                    ReviewUiTest.Capture(w, "search-list-" + (int)(100 * scale));
                    Assert.True(w.Results.ActualHeight > 45, $"Results {w.Results.ActualHeight}");
                    Assert.True(w.NextButton.TranslatePoint(new Point(0, w.NextButton.ActualHeight), w).Y < w.ActualHeight);
                    w.SetAvailability("按 F5 刷新", true, false);
                    Assert.False(w.CopyMissing.IsEnabled || w.NextButton.IsEnabled);
                    w.SetSnapshot(Sample.Take(1).ToArray(), true, 1, 0);
                    WaitFor(w, () => w.CopyMissing.IsEnabled);
                    Assert.Contains("1 / 3", w.ListSummaryText.Text);
                    w.ListMode.IsChecked = false;
                    Assert.False(w.WholeBox.IsChecked);
                    Assert.True(w.WholeBox.IsEnabled);
                    Assert.Equal("主电源", w.SearchBox.Text);
                    WaitFor(w, () => !w.NextButton.IsEnabled && w.EmptyPanel.IsVisible);
                    w.ListMode.IsChecked = true;
                    Assert.Contains("M999", w.SearchBox.Text);
                    w.SearchBox.Text = "M603\nM604";
                    w.SearchBox.Text = "M999";
                    WaitFor(w, () => w.CopyMissing.IsEnabled);
                    Assert.Contains("0 / 1", w.ListSummaryText.Text);
                    Assert.Empty(w.Results.Items);
                }
                finally { w.Close(); }
            });
        }

        private static void WaitFor(XSearchWindow window, Func<bool> condition)
        {
            var watch = Stopwatch.StartNew();
            while (!condition() && watch.ElapsedMilliseconds < 8000)
            {
                ReviewUiTest.Settle(window);
                Thread.Sleep(12);
            }
            ReviewUiTest.Settle(window);
            Assert.True(condition(), window.CountText.Text + " / " + window.Feedback.Text);
        }

        private static void Capture(Window window, string name)
            => ReviewUiTest.Capture(window, name, "UNCAD_XSEARCH_SHOTS");
    }
}
