using System.Collections.Generic;
using System.Linq;
using System.Windows;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class UpstreamPositionUiTests
    {
        [Fact]
        public void SwitchingFramesClearsAllPreviousLocationInformation()
        {
            ReviewUiTest.Run(() =>
            {
                var strip = new UpstreamLocationStrip();
                strip.Show(UpstreamLocationTests.Match(), true);
                Assert.Equal(Visibility.Visible, strip.Visibility);
                Assert.Contains("BL+4.90", strip.PositionText.Text);
                Assert.StartsWith("定位表 · ", strip.SourceText.Text);
                Assert.Contains("UP011", strip.SourceText.Text);
                strip.Show(UpstreamLocationTests.Match(false), true);
                Assert.Contains("柜心", strip.PositionText.Text);
                Assert.DoesNotContain("UP011", strip.SourceText.Text);
                strip.Show(null, false);
                Assert.Equal(Visibility.Collapsed, strip.Visibility);
                Assert.Empty(strip.SourceText.Text);
                Assert.Null(strip.ToolTip);
            });
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ReviewEditsCannotLeaveOldPositionOnScreen(bool withRoute)
        {
            ReviewUiTest.Run(() =>
            {
                var machine = new MachineRow
                {
                    MachineId = "DEMO", CircuitName = "测试回路", Fr = "2N-11A1A-83(8/F)",
                    Next = "母线插接口", PanelFloor = "2F", UpstreamAxis = "8/F", DownstreamAxis = "8/F"
                };
                var location = UpstreamLocationTests.Match();
                var preview = withRoute ? UpstreamLocationTests.Model(location, 0, 2900) : null;
                var data = FillReviewData.Create(machine, new List<TableFillRow>());
                var window = new FillReviewWindow(data, new BoqCatalogIndex(null), FillPlanningOptions.Default,
                    true, null, location: location, directionResolved: preview?.DirectionResolved == true);
                try
                {
                    ReviewUiTest.Show(window);
                    Assert.Equal(Visibility.Collapsed, window.StaleLocationHint.Visibility);
                    Assert.Equal(Visibility.Visible, window.LocationStrip.Visibility);
                    Assert.Equal("图框上游轴位", window.UpstreamAxisLabel.Text);
                    window.UpstreamBox.Text = "99F 61/I";
                    Assert.Equal(Visibility.Collapsed, window.StaleLocationHint.Visibility);
                    Assert.Equal(Visibility.Visible, window.LocationStrip.Visibility);
                    Assert.Equal("8/F", machine.UpstreamAxis);
                    window.UpstreamBox.Text = "8/F";
                    ReviewUiTest.Capture(window, withRoute ? "preview" : "position-only", "UNCAD_POSITION_SHOTS");
                    string original = window.FrBox.Text;
                    window.FrBox.Text = "2N-11A1A-85(8/F)";
                    Assert.Equal(Visibility.Visible, window.StaleLocationHint.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.LocationStrip.Visibility);
                    Assert.True(window.RouteInputsChanged);
                    window.FrBox.Text = original;
                    Assert.Equal(Visibility.Collapsed, window.StaleLocationHint.Visibility);
                    Assert.False(window.RouteInputsChanged);
                    window.PanelBox.Text = "插座盘";
                    Assert.Equal(Visibility.Visible, window.StaleLocationHint.Visibility);
                    window.PanelBox.Text = "母线插接口";
                    window.DownstreamBox.Text = "6/A";
                    Assert.Equal(Visibility.Visible, window.StaleLocationHint.Visibility);
                    window.DownstreamBox.Text = "8/F";
                    Assert.Equal(Visibility.Collapsed, window.StaleLocationHint.Visibility);
                }
                finally { window.Close(); }
            });
        }
    }
}
