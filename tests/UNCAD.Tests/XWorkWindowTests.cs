using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Work;
using UNCAD.UI;
using Wpf.Ui.Appearance;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class XWorkWindowTests
    {
        private static IReadOnlyList<WorkMachine> Example(bool withLedger = true)
        {
            const string id = "M603";
            var record = new FrameInfoJsonRecord
            {
                TotalCableM = "48.6", MeasuredCableM = "44.1",
                DeviceReserveMm = "1500", PanelReserveMm = "2000"
            };
            WorkFrame Frame(string h, string c, string p, bool keyed = true) =>
                WorkMachineTests.Frame(h, c, p, id, keyed, record: record);
            MachineRow Row(int n, string c, string p, string m = id) =>
                new MachineRow { MachineId = m, SourceRow = n, CircuitName = c, Fr = p };
            var frames = new[]
            {
                Frame("21AF", "主电源", "PP-01"), Frame("21D1", "SP8", "PP-08"),
                Frame("21E3", "SP8", "PP-09"), Frame("222B", "冷却泵", "PP-03"),
                Frame("225F", "冷却泵", "PP-03"), Frame("227D", "控制箱", "PP-06"),
                Frame("2290", "排风", "", false), Frame("22B0", "检修", "PP-10"),
                WorkMachineTests.Frame("3015", "主电源", "PP-11", "M604")
            };
            var rows = new[]
            {
                Row(81, "主电源", "PP-01"), Row(82, "SP8", "PP-08"), Row(83, "SP8", "PP-09"),
                Row(84, "冷却泵", "PP-03"), Row(85, "控制箱", "PP-07"), Row(86, "排风", "PP-04"),
                Row(87, "排风", "PP-05"), Row(88, "照明", "PP-12"), Row(89, "主电源", "PP-11", "M604")
            };
            return WorkMachine.Create(frames, new[] { "21AF", "21D1", "3015" },
                withLedger ? rows : Array.Empty<MachineRow>());
        }

        [Theory]
        [InlineData(ApplicationTheme.Light, 1.0)]
        [InlineData(ApplicationTheme.Dark, 1.0)]
        [InlineData(ApplicationTheme.Light, 1.5)]
        [InlineData(ApplicationTheme.Dark, 1.5)]
        public void LayoutKeepsFrameListAndActionsVisible(ApplicationTheme theme, double scale)
        {
            ReviewUiTest.Run(() =>
            {
                var window = XWorkWindow.Create();
                try
                {
                    UiShell.ApplyFluentTheme(window, theme);
                    if (scale > 1) window.Width = window.MinWidth;
                    window.Present(Example(), "");
                    ReviewUiTest.Show(window, scale);
                    string name = theme + (scale > 1 ? "-compact" : "");
                    Capture(window, "work-" + name);
                    Assert.True(window.FrameGrid.ActualHeight >= 145, "Grid " + window.FrameGrid.ActualHeight);
                    Assert.True(window.PdfButton.TranslatePoint(new Point(window.PdfButton.ActualWidth,
                        window.PdfButton.ActualHeight), window).Y < window.ActualHeight);
                    Assert.True(window.AddButton.IsEnabled);
                    Assert.Contains("48.6 m", window.Record.Text);
                    Assert.Equal(1, window.Current.CandidateCount);
                    Assert.True(window.FrameGrid.Items.Count >= 9);
                    Assert.Contains(window.Current.Rows, r => r.State == WorkState.Pending);
                    Assert.Contains(window.Current.Rows, r => r.State == WorkState.Conflict);
                    Assert.Equal(2, window.Current.Rows.Count(r => r.State == WorkState.Duplicate));
                    ReviewUiTest.Click(window.DwgButton);
                    ReviewUiTest.Settle(window);
                    Assert.True(window.ConfirmButton.IsVisible);
                    Capture(window, "confirm-" + name);
                    window.FrameGrid.SelectedItem = window.Current.Rows.First(r => !r.HasFrame);
                    Assert.False(window.LocateButton.IsEnabled);
                    Assert.Equal(Visibility.Collapsed, window.Record.Visibility);
                    window.Present(Example(false), "本地没有台账快照。");
                    ReviewUiTest.Settle(window);
                    Assert.False(window.AddButton.IsEnabled);
                    Assert.True(window.LocateButton.IsEnabled);
                    Assert.Contains("未校验", window.Coverage.Text);
                    Capture(window, "uncached-" + name);
                }
                finally { window.Close(); }
            });
        }

        [Theory]
        [InlineData(1.0)]
        [InlineData(1.5)]
        [InlineData(2.0)]
        public void BatchModeAlwaysShowsMachineScopeAndRechecksAfterChanges(double scale)
        {
            ReviewUiTest.Run(() =>
            {
                var w = XWorkWindow.Create();
                var actions = new List<(WorkAction Action, string[] Handles)>();
                w.Requested += (a, _, h) => actions.Add((a, w.Batch.Handles.ToArray()));
                try
                {
                    UiShell.ApplyFluentTheme(w, scale > 1 ? ApplicationTheme.Dark : ApplicationTheme.Light);
                    if (scale > 1) w.Width = w.MinWidth;
                    var machines = Example();
                    w.Present(machines, "");
                    ReviewUiTest.Show(w, scale);
                    Assert.Equal(WorkRange.Current, w.Batch.Range);
                    w.RangeBox.SelectedIndex = (int)WorkRange.AllChecked;
                    ReviewUiTest.Click(w.AddButton);
                    Assert.Equal(4, w.Batch.Handles.Count);
                    Assert.Contains("2 台", w.RangeLabel.Text);
                    ReviewUiTest.Click(w.TraceButton);
                    Assert.Equal(WorkAction.Trace, actions.Single().Action);
                    Assert.Equal(new[] { "21AF", "21D1", "21E3", "3015" }, actions.Single().Handles);
                    ReviewUiTest.Click(w.UpdateButton);
                    Assert.True(w.ConfirmBar.IsVisible && w.BatchReview.IsVisible);
                    Assert.Equal(2, w.BatchReview.Items.Count);
                    ReviewUiTest.Settle(w);
                    var first = (ListBoxItem)w.BatchReview.ItemContainerGenerator.ContainerFromIndex(0);
                    Assert.NotNull(first);
                    Assert.True(first.ActualHeight > 0 && first.ActualHeight <= w.BatchReview.ActualHeight);
                    ReviewUiTest.Capture(w, "group-" + (int)(100 * scale));
                    Assert.True(w.ConfirmButton.TranslatePoint(new Point(w.ConfirmButton.ActualWidth,
                        w.ConfirmButton.ActualHeight), w).Y < w.ActualHeight);
                    Assert.True(w.FrameGrid.ActualHeight >= (scale > 1.5 ? 54 : 120), $"Frame grid {w.FrameGrid.ActualHeight}");
                    w.MachineBox.SelectedIndex = 1;
                    Assert.False(w.ConfirmBar.IsVisible);
                    ReviewUiTest.Click(w.DwgButton);
                    w.RangeBox.SelectedIndex = (int)WorkRange.VerifiedOnly;
                    Assert.False(w.ConfirmBar.IsVisible);
                    Assert.Equal("3015", Assert.Single(w.Batch.Handles));
                    Assert.Contains("跳过", w.RangeLabel.Text);
                    ReviewUiTest.Click(w.SubmitButton);
                    Assert.True(w.BatchReview.IsVisible);
                    Assert.Contains("跳过", w.BatchReview.Items[0].ToString());
                    ReviewUiTest.Click(w.ConfirmButton);
                    Assert.Equal(WorkAction.Submit, actions.Last().Action);
                    Assert.Equal("3015", Assert.Single(actions.Last().Handles));
                    var focus = w.Current.Rows.Last(r => r.HasFrame);
                    w.FrameGrid.SelectedItem = focus;
                    w.Present(machines, "", keepRange: true);
                    Assert.Equal(focus.Handle, ((WorkRow)w.FrameGrid.SelectedItem).Handle);
                    Assert.Equal(WorkRange.VerifiedOnly, w.Batch.Range);
                    w.RangeBox.SelectedIndex = (int)WorkRange.AllChecked;
                    ReviewUiTest.Click(w.ResetButton);
                    Assert.Equal(3, w.Batch.Handles.Count);
                    ReviewUiTest.Click(w.DwgButton);
                    w.SetAvailability("已修改", true, false);
                    Assert.False(w.RangeBox.IsEnabled || w.Actions.IsEnabled || w.ConfirmBar.IsVisible);
                    w.Present(Example(false), "");
                    Assert.Equal(WorkRange.Current, w.Batch.Range);
                    w.RangeBox.SelectedIndex = (int)WorkRange.VerifiedOnly;
                    Assert.False(w.Actions.IsEnabled);
                    Assert.Contains("暂无", w.Feedback.Text);
                    w.Present(machines.Skip(1).ToArray(), "");
                    Assert.False(w.RangeBox.IsVisible);
                    Assert.Equal(WorkRange.Current, w.Batch.Range);
                }
                finally { w.Close(); }
            });
        }

        [Fact]
        public void PreviewRestoreAndHandoffUseCurrentMachineOnly()
        {
            ReviewUiTest.Run(() =>
            {
                var window = XWorkWindow.Create();
                try
                {
                    var calls = new List<(WorkAction Action, string Machine, string[] Picks, string Handle)>();
                    window.Requested += (a, m, h) => calls.Add((a, m.MachineId, m.SelectedHandles, h));
                    window.Present(Example(), "");
                    ReviewUiTest.Show(window);
                    ReviewUiTest.Click(window.LocateButton);
                    Assert.Equal("21E3", Assert.Single(calls).Handle);
                    ReviewUiTest.Click(window.AddButton);
                    Assert.Equal(3, window.Current.SelectedCount);
                    Assert.True(window.ResetButton.IsEnabled);
                    Assert.False(window.AddButton.IsEnabled);
                    ReviewUiTest.Click(window.UpdateButton);
                    Assert.Single(calls);
                    Assert.True(window.ConfirmButton.IsVisible);
                    ReviewUiTest.Click(window.ConfirmButton);
                    Assert.Equal(WorkAction.Update, calls.Last().Action);
                    Assert.Equal(new[] { "21AF", "21D1", "21E3" }, calls.Last().Picks);
                    ReviewUiTest.Click(window.DwgButton);
                    window.MachineBox.SelectedIndex = 1;
                    Assert.False(window.ConfirmButton.IsVisible);
                    ReviewUiTest.Click(window.PdfButton);
                    Assert.Equal(WorkAction.Pdf, calls.Last().Action);
                    Assert.Equal("M604", calls.Last().Machine);
                    Assert.Equal("3015", Assert.Single(calls.Last().Picks));
                    ReviewUiTest.Click(window.DwgButton);
                    Assert.Equal(3, calls.Count);
                    ReviewUiTest.Click(window.ConfirmButton);
                    Assert.Equal(WorkAction.Dwg, calls.Last().Action);
                    window.MachineBox.SelectedIndex = 0;
                    Assert.Equal(3, window.Current.SelectedCount);
                    ReviewUiTest.Click(window.ResetButton);
                    ReviewUiTest.Click(window.SelectButton);
                    Assert.Equal(new[] { "21AF", "21D1" }, calls.Last().Picks);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void ReturningFromCadRestoresListFocusOnlyForTheActiveDrawing()
        {
            ReviewUiTest.Run(() =>
            {
                var window = XWorkWindow.Create();
                try
                {
                    window.Present(Example(), "");
                    Assert.False(window.PrepareNavigationReturn());
                    ReviewUiTest.Show(window);
                    var current = window.FrameGrid.SelectedItem;
                    window.SetBusy(true);
                    Assert.True(window.PrepareNavigationReturn());
                    window.SetBusy(false);
                    Assert.Same(window.FrameGrid, FocusManager.GetFocusedElement(window));
                    Assert.Same(current, window.FrameGrid.SelectedItem);
                    window.SetBusy(true);
                    window.SetAvailability("已切换图纸", false, false);
                    Assert.False(window.PrepareNavigationReturn());
                    window.SetBusy(false);
                    Assert.False(window.NextButton.IsEnabled);
                    window.SetAvailability("图纸已变化", true, true);
                    Assert.False(window.PrepareNavigationReturn());
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void ReviewCyclesEveryProblemFrameWithoutChangingPicks()
        {
            ReviewUiTest.Run(() =>
            {
                var window = XWorkWindow.Create();
                try
                {
                    var handles = new List<string>();
                    window.Requested += (a, m, h) =>
                    {
                        Assert.Equal(WorkAction.Locate, a);
                        handles.Add(h);
                    };
                    window.Present(Example(), "");
                    ReviewUiTest.Show(window);
                    var initial = window.Current.SelectedHandles;
                    ReviewUiTest.Click(window.DwgButton);
                    for (int i = 0; i < 5; ++i) ReviewUiTest.Click(window.NextButton);
                    Assert.False(window.ConfirmBar.IsVisible);
                    Assert.Equal(new[] { "222B", "225F", "227D", "2290", "22B0" }, handles);
                    window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window),
                        0, Key.F3) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    Assert.Equal("222B", handles.Last());
                    Assert.Equal(initial, window.Current.SelectedHandles);
                    window.MachineBox.SelectedIndex = 1;
                    Assert.False(window.NextButton.IsEnabled);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void KeyboardCheckboxAndInvalidationCancelConfirmation()
        {
            ReviewUiTest.Run(() =>
            {
                var window = XWorkWindow.Create();
                try
                {
                    var actions = new List<WorkAction>();
                    window.Requested += (a, m, h) => actions.Add(a);
                    window.Present(Example(), "");
                    ReviewUiTest.Show(window);
                    void KeyDown(UIElement target, Key key)
                    {
                        var args = new KeyEventArgs(Keyboard.PrimaryDevice,
                            PresentationSource.FromVisual(window), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                        target.RaiseEvent(args);
                        ReviewUiTest.Settle(window);
                    }
                    KeyDown(window.FrameGrid, Key.Space);
                    Assert.Equal(3, window.Current.SelectedCount);
                    var row = (DataGridRow)window.FrameGrid.ItemContainerGenerator.ContainerFromItem(
                        window.FrameGrid.SelectedItem);
                    var box = Descendant<CheckBox>(row);
                    Assert.True(box.IsChecked);
                    ReviewUiTest.Click(box);
                    Assert.Equal(2, window.Current.SelectedCount);
                    KeyDown(window.FrameGrid, Key.Enter);
                    Assert.Equal(WorkAction.Locate, Assert.Single(actions));
                    ReviewUiTest.Click(window.DwgButton);
                    KeyDown(window, Key.Escape);
                    Assert.False(window.ConfirmBar.IsVisible);
                    Assert.True(window.IsVisible);
                    ReviewUiTest.Click(window.DwgButton);
                    window.SetAvailability("请按 F5 刷新", true, true);
                    Assert.False(window.ConfirmBar.IsVisible);
                    Assert.False(window.Actions.IsEnabled);
                    Assert.False(window.FrameGrid.IsEnabled);
                    Assert.True(window.BackButton.IsEnabled);
                    KeyDown(window, Key.F5);
                    Assert.Equal(WorkAction.Refresh, actions.Last());
                    window.SetAvailability("已切换图纸", false, false);
                    Assert.False(window.PickButton.IsEnabled);
                    Assert.False(window.RefreshButton.IsEnabled);
                    window.SetAvailability("", true, false);
                    window.SetBusy(true);
                    Assert.False(window.Actions.IsEnabled);
                    window.SetBusy(false);
                    Assert.True(window.SelectButton.IsEnabled);
                }
                finally { window.Close(); }
            });
        }

        private static T Descendant<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T match) return match;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var item = Descendant<T>(VisualTreeHelper.GetChild(root, i));
                if (item != null) return item;
            }
            return null;
        }

        private static void Capture(Window window, string name)
            => ReviewUiTest.Capture(window, name, "UNCAD_XWORK_SHOTS");
    }
}
