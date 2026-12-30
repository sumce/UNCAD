using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Media3D;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.QuickLine;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class ReviewPaneLayoutTests
    {
        internal static QuickLineOrbitPreviewModel Route()
        {
            var a = new QuickLineSpatialPoint(0, 0, 4900);
            var b = new QuickLineSpatialPoint(10600, 0, 4900);
            var c = new QuickLineSpatialPoint(10600, -12600, 4900);
            var d = new QuickLineSpatialPoint(10600, -12600, 7800);
            var e = new QuickLineSpatialPoint(15400, -12600, 7800);
            var f = new QuickLineSpatialPoint(15400, -7800, 7800);
            var tray = new QuickLineOrbitPreviewChannel(400, false, false);
            var pipe = new QuickLineOrbitPreviewChannel(null, false, true);
            return new QuickLineOrbitPreviewModel(new[]
            {
                new QuickLineOrbitPreviewSegment("1", a, b, QuickLineSpatialAxis.X, 10600, true, "10600mm", tray),
                new QuickLineOrbitPreviewSegment("2", b, c, QuickLineSpatialAxis.Y, 12600, true, "12600mm", tray),
                new QuickLineOrbitPreviewSegment("3", c, d, QuickLineSpatialAxis.Z, 2900, true, "2900mm"),
                new QuickLineOrbitPreviewSegment("4", d, e, QuickLineSpatialAxis.X, 4800, true, "4800mm", pipe),
                new QuickLineOrbitPreviewSegment("5", e, f, QuickLineSpatialAxis.Y, 4800, true, "4800mm")
            }, "上游 8/F → 设备 10/J", Array.Empty<string>(), "8/F", "10/J", a, f, directionResolved: true,
                recognitionSummary: "已识别 5 段 · 桥架 23.2 m · 线管 9.6 m",
                floors: PreviewFloorPlan.Plan("2F", "3F", null,
                    PreviewReferenceLevels.Parse(PreviewReferenceLevels.DefaultList)),
                cabinetKind: PreviewCabinetKind.BusPlugBox, location: UpstreamLocationTests.Match());
        }

        private static FillReviewWindow Review(bool update = true)
        {
            TableFillRow Item(TableFillCategory category, string name, string spec, string qty, string code, string unit)
                => new TableFillRow { Category = category, Name = name, Description = spec, Code = code,
                    Unit = unit, Quantity = qty, CatalogMatched = true };
            var data = FillReviewData.Create(new MachineRow
            {
                MachineId = "DEMO-01", CircuitName = "主电源", Fr = "2N-11A1A-83(8/F)", Next = "母线插接口",
                PanelFloor = "2F", DeviceFloor = "3F", UpstreamAxis = "8/F", DownstreamAxis = "10/J"
            }, new List<TableFillRow> {
                Item(TableFillCategory.Cable, "电力电缆", "YJV 4×25+1×16", "43.1", "1.01", "m"),
                Item(TableFillCategory.Bridge, "梯形桥架", "400W × 200H", "23.2", "2.01", "m"),
                Item(TableFillCategory.RigidConduit, "镀锌钢管", "DN50", "9.6", "3.03", "m"),
                Item(TableFillCategory.BusPlugBox, "母线插接箱", "3P 100A", "1", "5.01", "个")
            });
            data.MeasuredCableMeters = "35.7";
            data.PanelReserveMm = "3400";
            data.DeviceReserveMm = "1000";
            data.OwnerReserveMm = "3000";
            data.CableReserveEditable = true;
            data.SyncCableReserveMeters();
            return new FillReviewWindow(data, new BoqCatalogIndex(null), FillPlanningOptions.Default,
                update, null, location: update ? Route().Location : null, directionResolved: update);
        }

        [Fact]
        public void ClearanceRequiresU1UConfirmation()
        {
            ReviewUiTest.Run(() =>
            {
                var update = Review();
                var redefine = Review(false);
                var batch = new BatchFillConfirmationWindow(new[]
                {
                    new BatchFillConfirmationRow("A", "DEMO-01", "主电源", "", 4, "已连通", "2N-11A1A-83")
                });
                try
                {
                    Assert.False(update.AvoidAnnotations);
                    Assert.False(batch.AvoidAnnotations);
                    update.AvoidRouteLabels.IsChecked = true;
                    Assert.True(update.AvoidAnnotations);
                    batch.AvoidRouteLabels.IsChecked = true;
                    Assert.True(batch.AvoidAnnotations);
                    Assert.Equal(Visibility.Collapsed, redefine.AvoidRouteLabels.Visibility);
                    redefine.AvoidRouteLabels.IsChecked = true;
                    Assert.False(redefine.AvoidAnnotations);
                    ReviewUiTest.Show(batch, 1.5);
                    Assert.True(batch.AvoidRouteLabels.IsVisible);
                    Assert.True(batch.ConfirmButton.TranslatePoint(new Point(batch.ConfirmButton.ActualWidth, 0),
                        batch).X <= batch.ActualWidth);
                    ReviewUiTest.Capture(batch, "batch-actions-150", "UNCAD_POSITION_SHOTS");
                }
                finally { batch.Close(); update.Close(); redefine.Close(); }
            });
        }

        [Theory]
        [InlineData(1.0)]
        [InlineData(1.5)]
        public void WebButtonLeavesFullWidthForTheList(double scale)
        {
            ReviewUiTest.Run(() =>
            {
                var update = Review();
                var redefine = Review(false);
                try
                {
                    ReviewUiTest.Show(update, scale);
                    Assert.True(update.OpenRouteWeb.IsVisible);
                    Assert.Equal(Visibility.Collapsed, redefine.OpenRouteWeb.Visibility);
                    Assert.True(update.LocationStrip.IsVisible);
                    Assert.Null(update.FindName("PreviewHost"));
                    Assert.Null(update.FindName("OrbitPreview"));
                    Assert.Equal(1, update.ReviewTabs.SelectedIndex);
                    Assert.True(update.ReviewTabs.ActualWidth >= update.BodyGrid.ActualWidth - 2);
                    Assert.True(update.ReviewGrid.IsVisible);
                    ReviewUiTest.Capture(update, "web-review-" + scale, "UNCAD_POSITION_SHOTS");
                }
                finally { update.Close(); redefine.Close(); }
            });
        }

        [Fact]
        public void SelectionUsesTheOriginalFrameEvenAfterSorting()
        {
            ReviewUiTest.Run(() =>
            {
                var rows = new List<BatchFillConfirmationRow>
                {
                    new BatchFillConfirmationRow("B","M","同名回路","",3,upstreamId:"UP2"),
                    new BatchFillConfirmationRow("A","M","同名回路","",2,upstreamId:"UP1")
                };
                var window = new BatchFillConfirmationWindow(rows);
                try
                {
                    var changes = new List<string>();
                    window.RouteSelectionChanged += () => changes.Add(window.SelectedFrame?.FrameHandle);
                    ReviewUiTest.Show(window);
                    Assert.True(window.OpenRouteWeb.IsVisible);
                    Assert.Null(window.FindName("PreviewHost"));
                    Assert.True(window.BatchGrid.ActualWidth >= window.BodyGrid.ActualWidth - 2);
                    window.BatchGrid.Items.SortDescriptions.Add(new System.ComponentModel.SortDescription(
                        "FrameHandle",System.ComponentModel.ListSortDirection.Ascending));
                    window.BatchGrid.SelectedIndex = 0;
                    Assert.Same(rows[1], window.SelectedFrame);
                    Assert.Equal("A", changes.Last());
                    window.NextFrame.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Same(rows[0], window.SelectedFrame);
                    Assert.Contains("UP2", window.DetailText.Text);
                    Assert.Equal("2 / 2",window.FrameIndex.Text);
                    ReviewUiTest.Capture(window, "web-batch", "UNCAD_POSITION_SHOTS");
                }
                finally { window.Close(); }
            });
        }
    }
}
