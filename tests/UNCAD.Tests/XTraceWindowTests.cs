using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using UNCAD.Core.Trace;
using UNCAD.Core.Fill;
using UNCAD.UI;
using Wpf.Ui.Appearance;
using Xunit;
using static UNCAD.Tests.TraceQuantityTests;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class XTraceWindowTests
    {
        private static TraceFrame[] Example() => new[]
        {
            Calculate(Frame("38.1", "44.1", handle: "21AF", circuit: "主电源", panel: "PP-01",
                machine: "M603"), text: "42400mm"),
            Calculate(Frame("5.1", "11.1", handle: "21D1", panel: "PP-08", machine: "M603")),
            Calculate(Frame("", "", handle: "21E3", machine: "M603")),
            Calculate(Frame("12", "18", ledger: false, handle: "222B", circuit: "冷却泵", machine: "M604")),
            TraceFrame.Failed(Frame(handle: "225F", circuit: "控制箱", machine: "M604"),
                new TraceOptions(), "未找到图框统计表。"),
            Calculate(Frame("5.1", "11.1", handle: "2290", circuit: "排风", machine: "M604"), owner: 4000),
            Calculate(Frame("13.08", "19.08", handle: "22B0", circuit: "照明", machine: "M604"),
                text: "13080mm")
        };

        [Theory]
        [InlineData(ApplicationTheme.Light, 1.0)]
        [InlineData(ApplicationTheme.Dark, 1.0)]
        [InlineData(ApplicationTheme.Light, 1.5)]
        [InlineData(ApplicationTheme.Dark, 1.5)]
        [InlineData(ApplicationTheme.Dark, 2.0)]
        public void CompactAndNormalLayoutsKeepBothTablesAndAllActions(ApplicationTheme theme, double scale)
        {
            ReviewUiTest.Run(() =>
            {
                var w = XTraceWindow.Create();
                try
                {
                    UiShell.ApplyFluentTheme(w, theme);
                    if (scale > 1) w.Width = w.MinWidth;
                    w.Present(Example(), new TraceOptions(), "XTRACE", TraceMode.All, "", "");
                    ReviewUiTest.Show(w, scale);
                    string name = theme + (scale > 1.5 ? "-small" : scale > 1 ? "-compact" : "");
                    ReviewUiTest.Capture(w, "trace-" + name);
                    double minimum = scale > 1.5 ? 60 : 80;
                    Assert.True(w.Parts.ActualHeight >= minimum && w.Frames.ActualHeight >= minimum,
                        $"Frame table {w.Frames.ActualHeight} / details {w.Parts.ActualHeight}");
                    Assert.Contains("42.4", w.Measured.Text);
                    Assert.Contains("48.4", w.Total.Text);
                    Assert.True(w.Locate.IsEnabled);
                    Assert.True(w.Next.IsEnabled);
                    Assert.Equal("21AF", w.Current.Handle);
                    w.Issues.IsChecked = true;
                    w.Report("台账与图纸信息不一致，请核对机台、回路和上游。已保留所有明细，双击问题可定位至图面。框内没有对应清单表，请先检查框线。");
                    ReviewUiTest.Capture(w, "issues-" + name);
                    var bottom = w.Locate.TranslatePoint(new Point(w.Locate.ActualWidth, w.Locate.ActualHeight), w);
                    Assert.True(bottom.Y < w.ActualHeight, $"Action ends at {bottom.Y} of {w.ActualHeight}");
                    Assert.True(bottom.X < w.ActualWidth);
                    Assert.True(w.CurrentPart.IsIssue);
                }
                finally { w.Close(); }
            });
        }

        [Fact]
        public void HistoryIsDistinctFromCurrentEvidenceAndDiffNavigationMovesByFrame()
        {
            ReviewUiTest.Run(() =>
            {
                var w = XTraceWindow.Create();
                try
                {
                    var row = Frame("5.1", "11.1", handle: "1568", circuit: "泵", machine: "M603");
                    row.Frame.Record.Next = "I-Line";
                    row.Frame.Record.Changes.Add(new FrameInfoJsonChange {
                        Field = "DeviceReserveMm", Before = "1500", After = "2000",
                        Command = "U1U", TimestampUtc = "2026-12-25T04:10:11Z"
                    });
                    row.Frame.Record.Changes.Add(new FrameInfoJsonChange {
                        Field = "DeviceFloor", Before = "2F", After = "3F",
                        Command = "U1U", TimestampUtc = "2026-12-25T04:10:11Z"
                    });
                    var changed = Calculate(row);
                    var samples = new[] { changed }.Concat(Example()).ToArray();
                    w.Present(samples, new TraceOptions(), "XDIFF", TraceMode.Changes, "", "");
                    ReviewUiTest.Show(w);
                    Assert.Equal(TraceKind.Field, w.CurrentPart.Kind);
                    Assert.True(w.History.IsEnabled);
                    ReviewUiTest.Click(w.History);
                    Assert.True(w.HistoryGrid.IsVisible);
                    Assert.False(w.Parts.IsVisible || w.Locate.IsEnabled);
                    Assert.Equal(2, w.HistoryGrid.Items.Count);
                    ReviewUiTest.Capture(w, "history");
                    var located = new List<string>();
                    w.Requested += a =>
                    {
                        Assert.Equal(TraceAction.Frame, a);
                        located.Add(w.Current.Handle);
                    };
                    ReviewUiTest.Click(w.Next);
                    Assert.True(w.Parts.IsVisible);
                    ReviewUiTest.Click(w.Next);
                    Assert.Equal(new[] { "1568", "21AF" }, located);
                    Assert.False(w.History.IsEnabled);
                    Assert.False(w.HistoryGrid.IsVisible);
                }
                finally { w.Close(); }
            });
        }

        [Fact]
        public void FilterControlsSelectionAndExportAndSurvivesRefreshOnly()
        {
            ReviewUiTest.Run(() =>
            {
                var w = XTraceWindow.Create();
                try
                {
                    var exported = new List<string>();
                    w.Requested += a =>
                    {
                        Assert.Equal(TraceAction.Export, a);
                        exported.AddRange(w.VisibleFrames.Select(f => f.Handle));
                    };
                    w.Present(Example(), new TraceOptions(), "XDIFF", TraceMode.Changes, "", "");
                    ReviewUiTest.Show(w);
                    Assert.Equal(new[] { "21AF", "222B", "2290" }, w.VisibleFrames.Select(f => f.Handle));
                    w.Unknown.IsChecked = true;
                    Assert.Equal(new[] { "21E3", "225F" }, w.VisibleFrames.Select(f => f.Handle));
                    w.Query.Text = "ｍ６０４  控制箱";
                    Assert.Equal("225F", Assert.Single(w.VisibleFrames).Handle);
                    Assert.Contains("1 张", w.Select.Content.ToString());
                    ReviewUiTest.Click(w.Export);
                    Assert.Equal("225F", Assert.Single(exported));
                    w.Present(Example(), new TraceOptions(), "XDIFF", w.Mode, "", "", refresh: true);
                    Assert.Equal("225F", Assert.Single(w.VisibleFrames).Handle);
                    w.Query.Text = "无此标注";
                    Assert.True(w.Empty.IsVisible);
                    Assert.False(w.Next.IsEnabled || w.Locate.IsEnabled || w.Export.IsEnabled || w.Select.IsEnabled);
                    ReviewUiTest.Click(w.Reset);
                    Assert.Equal(TraceMode.All, w.Mode);
                    Assert.Equal(7, w.VisibleFrames.Count);
                    Assert.Empty(w.Query.Text);
                    w.Query.Text = "21D1";
                    w.Present(Example(), new TraceOptions(checkRoutes: false), "XTRACE", TraceMode.All, "", "B1");
                    Assert.Empty(w.Query.Text);
                    Assert.Equal(TraceKind.Bridge, w.CurrentPart.Kind);
                    Assert.Contains("线路检查已关闭", w.Message.Text);
                    var previousPart = w.CurrentPart;
                    w.Present(Example(), new TraceOptions(), "XTRACE", TraceMode.All, "", "", refresh: true);
                    Assert.Equal(TraceKind.Bridge, w.CurrentPart.Kind);
                    Assert.NotSame(previousPart, w.CurrentPart);
                    var changed = Example();
                    changed[0] = TraceFrame.Failed(Frame(handle: "21AF"), new TraceOptions(), "图框更新中");
                    w.Present(changed, new TraceOptions(), "XTRACE", TraceMode.All, "", "", refresh: true);
                    Assert.Null(w.CurrentPart);
                    Assert.False(w.Locate.IsEnabled);
                    Assert.Contains("重新选择", w.Message.Text);
                    w.Present(Example(), new TraceOptions(), "XTRACE", TraceMode.All, "", "AB12");
                    w.Present(Example(), new TraceOptions(), "XTRACE", TraceMode.All, "", "", refresh: true);
                    Assert.Null(w.CurrentPart);
                    Assert.False(w.Locate.IsEnabled);
                    Assert.True(w.Next.IsEnabled);
                    Assert.Contains("所选对象没有", w.Message.Text);
                    var reserve = new[] { Calculate(Frame(), markers: new[] {
                        new DeviceReserveMarkerHit("A8", "50mm", 50) }) };
                    w.Present(reserve, new TraceOptions(), "XTRACE", TraceMode.All, "", "A8");
                    Assert.Equal(TraceKind.Reserve, w.CurrentPart.Kind);
                    w.Present(reserve, new TraceOptions(), "XCHECK", TraceMode.Issues, "", "A8");
                    Assert.Equal(TraceKind.Issue, w.CurrentPart.Kind);
                    Assert.Equal("设备预留偏低", w.CurrentPart.Title);
                }
                finally { w.Close(); }
            });
        }

        [Fact]
        public void RefreshFromHistoryRechecksTheHiddenSourceInsteadOfPickingTheFirstRow()
        {
            ReviewUiTest.Run(() =>
            {
                var w = XTraceWindow.Create();
                try
                {
                    var row = Frame();
                    row.Frame.Record.Changes.Add(new FrameInfoJsonChange {
                        Field = "DeviceFloor", Before = "2F", After = "3F",
                        Command = "U1U", TimestampUtc = "2026-12-25T04:10:11Z"
                    });
                    var options = new TraceOptions();
                    w.Present(new[] { Calculate(row) }, options, "XTRACE", TraceMode.All, "", "B1");
                    ReviewUiTest.Show(w);
                    ReviewUiTest.Click(w.History);
                    Assert.True(w.HistoryGrid.IsVisible);
                    Assert.Null(w.CurrentPart);
                    w.Present(new[] { Calculate(row) }, options, "XTRACE", TraceMode.All, "", "", refresh: true);
                    Assert.Equal("B1", w.CurrentPart.Handle);

                    w.Present(new[] { Calculate(row) }, options, "XTRACE", TraceMode.All, "", "FF");
                    Assert.Equal("FF/1", w.CurrentPart.Line);
                    ReviewUiTest.Click(w.History);
                    w.Present(new[] { Calculate(row, cable: false) }, options, "XTRACE", TraceMode.All, "", "", refresh: true);
                    Assert.Null(w.CurrentPart);
                    Assert.False(w.Locate.IsEnabled);
                    Assert.Contains("重新选择", w.Message.Text);
                }
                finally { w.Close(); }
            });
        }

        [Fact]
        public void RepeatedRefreshNeverSwitchesFromALostSourceToUnrelatedEvidence()
        {
            ReviewUiTest.Run(() =>
            {
                var w = XTraceWindow.Create();
                try
                {
                    var options = new TraceOptions();
                    w.Present(Example(), options, "XTRACE", TraceMode.All, "", "B1");
                    ReviewUiTest.Show(w);
                    Assert.Equal(TraceKind.Bridge, w.CurrentPart.Kind);
                    var changed = Example();
                    changed[0] = TraceFrame.Failed(Frame(handle: "21AF"), options, "图框更新中");
                    for (int i = 0; i < 2; i++)
                    {
                        w.Present(changed, options, "XTRACE", TraceMode.All, "", "", refresh: true);
                        Assert.Null(w.CurrentPart);
                        Assert.False(w.Locate.IsEnabled);
                        Assert.Contains("重新选择", w.Message.Text);
                    }
                    w.Present(Example(), options, "XTRACE", TraceMode.All, "", "", refresh: true);
                    Assert.Equal(TraceKind.Bridge, w.CurrentPart.Kind);
                    Assert.Equal("B1", w.CurrentPart.Handle);
                    w.Present(changed, options, "XTRACE", TraceMode.All, "", "", refresh: true);
                    w.Frames.SelectedIndex = 1;
                    Assert.NotNull(w.CurrentPart);
                    w.Present(Example(), options, "XTRACE", TraceMode.All, "", "", refresh: true);
                    Assert.Equal("21D1", w.Current.Handle);
                    Assert.NotEqual("B1", w.CurrentPart.Handle);
                }
                finally { w.Close(); }
            });
        }

        [Fact]
        public void SearchNavigatesOnlyMatchedEvidenceButKeepsAllPartsAndVisibleFrames()
        {
            ReviewUiTest.Run(() =>
            {
                var w = XTraceWindow.Create();
                try
                {
                    var data = Example();
                    var located = new List<string>();
                    w.Requested += action =>
                    {
                        Assert.Equal(TraceAction.Locate, action);
                        located.Add(w.Current.Handle + "/" + w.CurrentPart.Handle);
                    };
                    w.Present(data, new TraceOptions(), "XTRACE", TraceMode.All, "", "");
                    ReviewUiTest.Show(w);
                    w.Query.Text = "Ｍ６０３ 桥架";
                    Assert.Equal(3, w.VisibleFrames.Count);
                    Assert.Same(data[0].Parts, w.Parts.ItemsSource);
                    Assert.Equal(TraceKind.Bridge, w.CurrentPart.Kind);
                    // WPF 合成按键仍读取真实键盘的 Shift，顺序断言显式给出修饰键。
                    for (int i = 0; i < 4; ++i)
                        Assert.True(w.TryNavigateKey(Key.F3, ModifierKeys.None));
                    Assert.Equal(new[] { "21AF/B1", "21D1/B1", "21E3/B1", "21AF/B1" }, located);
                    Assert.True(w.TryNavigateKey(Key.F3, ModifierKeys.Shift));
                    Assert.Equal("21E3/B1", located.Last());
                    Assert.True(w.TryNavigateKey(Key.F3, ModifierKeys.None));
                    Assert.Equal("21AF/B1", located.Last());
                    w.Query.Text = "Ｍ６０３";
                    Assert.Equal(TraceKind.Cable, w.CurrentPart.Kind);
                    w.Query.Text = "Ｍ６０３ 图面标注 ４２４００";
                    Assert.Same(data[0], Assert.Single(w.VisibleFrames));
                    Assert.Equal("B0", w.CurrentPart.Handle);
                    w.Query.Text = "M603 桥架 线管";
                    Assert.Equal(3, w.VisibleFrames.Count);
                    Assert.Equal(TraceKind.Bridge, w.CurrentPart.Kind);
                    w.Next.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    w.Next.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Assert.Equal(TraceKind.Conduit, w.CurrentPart.Kind);
                    w.Query.Text = "M603 业主预留";
                    Assert.Equal(TraceKind.Reserve, w.CurrentPart.Kind);
                    Assert.False(w.Next.IsEnabled || w.Locate.IsEnabled);
                    Assert.True(w.LocateFrame.IsEnabled && w.Export.IsEnabled);
                    int count = located.Count;
                    w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                        PresentationSource.FromVisual(w), 0, Key.F3) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    Assert.Equal(count, located.Count);
                }
                finally { w.Close(); }
            });
        }

        [Fact]
        public void NextIssueWrapsAndNoStaleResultCanBeHandedOff()
        {
            ReviewUiTest.Run(() =>
            {
                var w = XTraceWindow.Create();
                try
                {
                    var events = new List<TraceAction>();
                    var located = new List<string>();
                    w.Requested += a =>
                    {
                        events.Add(a);
                        if (a == TraceAction.Locate) located.Add(w.Current.Handle);
                    };
                    w.Present(Example(), new TraceOptions(), "XCHECK", TraceMode.Issues, "", "");
                    ReviewUiTest.Show(w);
                    void Press(Key key) => w.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,
                        PresentationSource.FromVisual(w), 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
                    Assert.All(w.VisibleFrames, f => Assert.True(f.HasIssues));
                    int count = w.VisibleFrames.Sum(f => f.Parts.Count(p => p.IsIssue && p.CanLocate));
                    Press(Key.F3); // 首次定位走真实窗口路由，后续固定向前。
                    for (int i = 0; i < count; ++i)
                        Assert.True(w.TryNavigateKey(Key.F3, ModifierKeys.None));
                    Assert.Contains("222B", located);
                    Assert.Contains("225F", located);
                    Assert.Equal(located.First(), located.Last());
                    w.SetAvailability("图纸已修改，请按 F5 刷新。", true, true);
                    Assert.False(w.Export.IsEnabled || w.Select.IsEnabled || w.Locate.IsEnabled ||
                        w.LocateFrame.IsEnabled || w.Next.IsEnabled);
                    Assert.True(w.Back.IsEnabled && w.Refresh.IsEnabled && w.Pick.IsEnabled);
                    Press(Key.F3);
                    Assert.Equal(count + 1, located.Count);
                    Press(Key.F5);
                    Assert.Equal(TraceAction.Refresh, events.Last());
                    w.SetBusy(true);
                    Assert.False(w.Query.IsEnabled || w.Back.IsEnabled || w.Refresh.IsEnabled);
                    w.SetAvailability("已切换图纸", false, false);
                    w.SetBusy(false);
                    Assert.False(w.Back.IsEnabled || w.Refresh.IsEnabled || w.Pick.IsEnabled);
                    w.SetAvailability("", true, false);
                    Assert.True(w.Export.IsEnabled);
                    w.Query.Text = "222B";
                    Press(Key.Escape);
                    Assert.Empty(w.Query.Text);
                    Assert.True(w.IsVisible);
                }
                finally { w.Close(); }
            });
        }
    }
}
