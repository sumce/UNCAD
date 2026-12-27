using System.Linq;
using System.Windows;
using UNCAD.Core.QuickLine;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class PlantAxisWindowTests
    {
        [Fact]
        public void TrialAndSearchAreTransientAndBadZonesLocateTheEditor()
        {
            ReviewUiTest.Run(() =>
            {
                var window = new SettingsWindow(1);
                try
                {
                    ReviewUiTest.Show(window);
                    var page = window.DrawPage;
                    window.SettingsSearchBox.Text = "厂房轴网";
                    Assert.Contains(window.SettingsSearchList.Items.Cast<SettingSearchEntry>(),
                        row => row.Title == "分段轴距（mm）" && row.PageIndex == 1);
                    window.SettingsSearchBox.Text = "";
                    page.AxisFrom.Text = "43/H";
                    page.AxisTo.Text = "43/J";
                    ReviewUiTest.Settle(window);
                    Assert.Equal(Visibility.Collapsed, window.DirtyBadge.Visibility);
                    page.LoadAxes(AxisLayoutDraft.Defaults);
                    Assert.Contains("4.8m", page.AxisExample.Text);
                    Assert.Contains("H J", page.AxisOrder.Text);
                    Assert.Contains("Y   AA AB AC", page.AxisOrder.Text);
                    page.AxisZones.Text = "1-5=9600;3-6=4m";
                    Assert.Equal(Visibility.Visible, window.DirtyBadge.Visibility);
                    Assert.Contains("重叠", page.AxisExample.Text);
                    window.ShowPage(0);
                    window.TryConfirm();
                    ReviewUiTest.Settle(window);
                    Assert.False(window.Confirmed);
                    Assert.True(window.Validation.IsOpen);
                    Assert.Equal(1, window.SelectedPageIndex);
                    Assert.Contains("第 2 段", window.Validation.Message);
                    Assert.Equal("1-5=9600;3-6=4m", page.AxisZones.Text);
                    Assert.Equal("error", SettingsSearchIndex.FindOwnerRow(page.AxisZones).HighlightKind);
                    page.AxisSkippedLetters.Text = "";
                    page.AxisZones.Text = "";
                    Assert.Contains("9.6m", page.AxisExample.Text);
                    ReviewUiTest.Click(page.ResetAxes);
                    Assert.Equal("IOZ", page.AxisSkippedLetters.Text);
                    Assert.Contains("4.8m", page.AxisExample.Text);
                    page.AxisFrom.Text = "43/I";
                    Assert.Contains("跳过", page.AxisExample.Text);
                    page.AxisFrom.Text = "";
                    window.MachinePage.FillExcelPath.Text = "";
                    window.TryConfirm();
                    Assert.True(window.Confirmed);
                }
                finally { window.Close(); }
            });
        }

        [Theory]
        [InlineData(1.0)]
        [InlineData(1.5)]
        [InlineData(2.0)]
        public void AxisFieldsStayInsideTheDrawingPage(double scale)
        {
            ReviewUiTest.Run(() =>
            {
                var window = new SettingsWindow(1);
                try
                {
                    ReviewUiTest.Show(window, scale);
                    var page = window.DrawPage;
                    page.LoadAxes(AxisLayoutDraft.Defaults);
                    page.AxisFrom.Text = "61/H";
                    page.AxisTo.Text = "65/J";
                    page.AxisNumberPitch.BringIntoView();
                    ReviewUiTest.Settle(window);
                    if (window.ActualWidth < 760)
                    {
                        Assert.False(window.Navigation.IsPaneOpen);
                        ReviewUiTest.Capture(window, "axis-editor-200", "UNCAD_AXIS_SHOTS");
                    }
                    page.ResetAxes.BringIntoView();
                    ReviewUiTest.Settle(window);
                    if (scale == 1) page.AxisGroup.BringIntoView();
                    ReviewUiTest.Settle(window);
                    Assert.Contains("38.4m", page.AxisExample.Text);
                    Assert.Contains("4.8m", page.AxisExample.Text);
                    foreach (var field in new FrameworkElement[] { page.AxisNumberPitch, page.AxisLetterPitch,
                        page.AxisSkippedLetters, page.AxisZones, page.AxisFrom, page.AxisTo,
                        page.AxisOrder, page.AxisExample, page.ResetAxes })
                    {
                        Assert.True(field.IsVisible && field.ActualWidth > 0, field.Name);
                        Point origin = field.TranslatePoint(new Point(), page);
                        Assert.True(origin.X >= -1 && origin.X + field.ActualWidth <= page.ActualWidth + 1,
                            field.Name + " at " + origin.X + " width " + field.ActualWidth + "/" + page.ActualWidth);
                    }
                    ReviewUiTest.Capture(window, "axis-" + (int)(scale * 100), "UNCAD_AXIS_SHOTS");
                }
                finally { window.Close(); }
            });
        }
    }
}
