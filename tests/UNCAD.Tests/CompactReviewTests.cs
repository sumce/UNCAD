using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>提交前必须能看到待处理数据，不以窗口外框尺寸替代可见行数。</summary>
    [Collection("WpfUiSerial")]
    public sealed class CompactReviewTests
    {
        private static FillReviewData Data(bool update)
        {
            var data = FillReviewData.Create(new MachineRow
            {
                MachineId = "M001", CircuitName = "主电源", Fr = "DP-01", Cable = "C1"
            }, new[]
            {
                new TableFillRow { Category = TableFillCategory.Cable, Name = "C1", Quantity = "29.4" },
                new TableFillRow { Category = TableFillCategory.Bridge, Name = "桥架", Quantity = "1" },
                new TableFillRow { Category = TableFillCategory.Outlet, Name = "插座", Quantity = "1" }
            }.ToList());
            data.MeasuredCableMeters = "23";
            data.OwnerReserveMm = "3000";
            data.PanelReserveMm = "3400";
            data.DeviceReserveMm = "0";
            data.CableReserveEditable = true;
            data.RequireDeviceReserveMinimum = update;
            data.SyncCableReserveMeters();
            return data;
        }

        [Theory]
        [InlineData(1.0, true)]
        [InlineData(1.25, true)]
        [InlineData(1.5, true)]
        [InlineData(1.5, false)]
        public void UnmatchedList_ThreeRowsReachable_AndPreviewKeepsInput(double scale, bool update)
        {
            ReviewUiTest.Run(() =>
            {
                var window = new FillReviewWindow(Data(update), new BoqCatalogIndex(null),
                    FillPlanningOptions.Default, update, update ? PreviewLookScreenshotTests.SampleModel() : null,
                    "图层校正 · 2 个标注调整为 U_CABLE", hasReserveMarker: true);
                try
                {
                    ReviewUiTest.Show(window, scale);
                    Assert.Equal("设备内预留（毫米）",
                        System.Windows.Automation.AutomationProperties.GetName(window.DeviceReserveBox));
                    Assert.Equal("上游编号 FR",
                        System.Windows.Automation.AutomationProperties.GetName(window.FrBox));
                    Assert.True(window.CatalogWarningBar.IsOpen);
                    Assert.True(window.CompactMissingText.IsVisible);
                    Assert.Contains("DP-01", window.LiveIdentityText.Text);
                    Assert.Contains("删除", window.CommitImpact.Text);
                    Assert.Contains(update ? "更新" : "重定义", window.ConfirmButton.Content.ToString());
                    Assert.Equal(1, window.ReviewTabs.SelectedIndex);
                    Assert.True(window.ReviewGrid.IsVisible);
                    Assert.Equal(update && scale > 1, window.SwitchPreviewButton.IsVisible);
                    Assert.Equal(update && scale == 1, window.PreviewHost.IsVisible);
                    Assert.True(window.ReviewGrid.ActualHeight >= 3 * window.ReviewGrid.RowHeight + 26,
                        "清单高度 " + window.ReviewGrid.ActualHeight);
                    var row = window.ReviewGrid.ItemContainerGenerator.ContainerFromIndex(2) as DataGridRow;
                    Assert.NotNull(row);
                    Assert.True(row.TranslatePoint(new Point(0, row.ActualHeight), window.ReviewGrid).Y
                        <= window.ReviewGrid.ActualHeight + 1);
                    if (window.SwitchPreviewButton.IsVisible)
                    {
                        window.DeviceReserveBox.Text = "80";
                        ReviewUiTest.Click(window.SwitchPreviewButton);
                        ReviewUiTest.Settle(window);
                        Assert.True(window.PreviewHost.IsVisible);
                        Assert.False(window.ReviewGrid.IsVisible);
                        ReviewUiTest.Click(window.SwitchPreviewButton);
                        ReviewUiTest.Settle(window);
                        Assert.Equal("80", window.DeviceReserveBox.Text);
                        Assert.True(window.ReviewGrid.IsVisible);
                        Assert.False(window.PreviewHost.IsVisible);
                    }
                    window.ReviewTabs.SelectedIndex = 0;
                    ReviewUiTest.Settle(window);
                    var editor = Assert.IsAssignableFrom<System.Windows.Controls.TextBox>(
                        window.PanelBox.Template.FindName("PART_EditableTextBox", window.PanelBox));
                    Assert.Equal("盘柜类型", System.Windows.Automation.Peers.UIElementAutomationPeer
                        .CreatePeerForElement(editor).GetName());
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void ReviewBlock_ShowsReasonBeforeClosing_AndCanCopyUnsavedValues()
        {
            ReviewUiTest.Run(() =>
            {
                var window = new FillReviewWindow(Data(false), new BoqCatalogIndex(null),
                    FillPlanningOptions.Default, false, null, null, true);
                var reason = FillReviewBlock.CommandBusy;
                string copied = null;
                window.ReviewStatus.Check = () => reason;
                window.ReviewStatus.CopyText = text => copied = text;
                try
                {
                    ReviewUiTest.Show(window, 1.5);
                    Assert.Contains("将吸收并删除", window.CommitImpact.Text);
                    Assert.Contains("M001", (string)window.ConfirmButton.Content);
                    Assert.Contains("业主 3000 mm", window.LiveFormulaText.Text);
                    window.MachineBox.Text = "M002";
                    window.DeviceReserveBox.Text = "3210";
                    ReviewUiTest.Click(window.ConfirmButton);
                    ReviewUiTest.Settle(window);
                    Assert.True(window.IsVisible);
                    Assert.False(window.Confirmed);
                    Assert.True(window.ConfirmButton.IsEnabled);
                    Assert.Contains("结束当前 CAD 命令", window.ReviewStatus.StatusText.Text);
                    reason = FillReviewBlock.None;
                    Assert.True(window.ReviewStatus.CanSubmit());
                    Assert.False(window.ReviewStatus.IsVisible);
                    reason = FillReviewBlock.DrawingChanged;
                    ReviewUiTest.Click(window.ConfirmButton);
                    ReviewUiTest.Settle(window);
                    Assert.True(window.IsVisible);
                    Assert.True(window.ReviewStatus.IsVisible);
                    Assert.Contains("图纸内容已变化", window.ReviewStatus.StatusText.Text);
                    Assert.False(window.ConfirmButton.IsEnabled);
                    Assert.True(window.ReviewStatus.CopyButton.IsVisible);
                    ReviewUiTest.Click(window.ReviewStatus.CopyButton);
                    Assert.Contains("M002", copied);
                    Assert.Contains("3210", copied);
                    Assert.Contains("DP-01", copied);
                    Assert.Contains("桥架", copied);
                    Assert.Equal("M001", window.Data.Machine.MachineId);
                    reason = FillReviewBlock.None;
                    Assert.False(window.ReviewStatus.CanSubmit());
                    Assert.False(window.Confirmed);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void InvalidBatch_CannotBeReenabledByAcknowledgingClear_AndSummaryIncludesAllFrames()
        {
            ReviewUiTest.Run(() =>
            {
                var rows = new[]
                {
                    new BatchFillConfirmationRow("AF1", "M1", "主电源", "", 0,
                        upstreamId: "DP-A", rowsToClear: 2, boqPlan: "跳过 BOQ", reserveMm: "0"),
                    new BatchFillConfirmationRow("AF2", "M1", "主电源", "", 2,
                        upstreamId: "DP-B", reserveMm: "80")
                };
                var window = new BatchFillConfirmationWindow(rows);
                string copied = null;
                window.ReviewStatus.CopyText = text => copied = text;
                try
                {
                    ReviewUiTest.Show(window, 1.5);
                    window.ReviewStatus.Display(FillReviewBlock.WorkbookChanged);
                    window.ClearOnlyToggle.IsChecked = true;
                    window.ClearAcknowledged.IsChecked = true;
                    ReviewUiTest.Settle(window);
                    Assert.False(window.ConfirmButton.IsEnabled);
                    Assert.Contains("机台数据", window.ReviewStatus.StatusText.Text);
                    ReviewUiTest.Click(window.ConfirmButton);
                    Assert.False(window.Confirmed);
                    Assert.True(window.IsVisible);
                    ReviewUiTest.Click(window.ReviewStatus.CopyButton);
                    foreach (string part in new[] { "DP-A", "DP-B", "AF1", "AF2", "清空 2 行", "80mm", "跳过 BOQ" })
                        Assert.Contains(part, copied);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void BatchReview_ShowsOptionalFieldsInDetailsAndRestoresColumnsOnResize()
        {
            ReviewUiTest.Run(() =>
            {
                var window = new BatchFillConfirmationWindow(new[]
                {
                    new BatchFillConfirmationRow("AF1", "M1", "主电源", "已识别", 2,
                        "一条链", "DP-A", "合", "34.8", "+3.1m", true)
                });
                try
                {
                    ReviewUiTest.Show(window, 1.5);
                    Assert.Equal(Visibility.Collapsed, window.DeviceColumn.Visibility);
                    Assert.Contains("图纸写入失败整批回滚", window.Footer);
                    Assert.Contains("BOQ 输出失败不回退图纸", window.Footer);
                    Assert.Equal(Visibility.Visible, window.ReferenceColumn.Visibility);
                    Assert.True(window.ReferenceColumn.ActualWidth >= 76);
                    Assert.All(new[] { "已识别", "DP-A", "厂务开关 合", "34.8", "+3.1m" },
                        field => Assert.Contains(field, window.DetailText.Text));
                    window.MaxWidth = 1440;
                    window.Width = 1200;
                    ReviewUiTest.Settle(window);
                    Assert.All(window.BatchGrid.Columns, col => Assert.Equal(Visibility.Visible, col.Visibility));
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void InvalidReserve_FocusesReserveBeforeRecalculatingLength()
        {
            ReviewUiTest.Run(() =>
            {
                var data = Data(true);
                var window = new FillReviewWindow(data, new BoqCatalogIndex(null), FillPlanningOptions.Default, true);
                try
                {
                    ReviewUiTest.Show(window, 1.5);
                    string original = data.CableMeters;
                    foreach (string invalid in new[] { "NaN", "Infinity", "-1", "100001" })
                    {
                        window.DeviceReserveBox.Text = invalid;
                        ReviewUiTest.Click(window.ConfirmButton);
                        Assert.False(window.Confirmed);
                        Assert.Equal(0, window.ReviewTabs.SelectedIndex);
                        Assert.Equal("U1U", window.ErrorBar.Title);
                        Assert.Contains("设备内预留", window.ErrorBar.Message);
                        Assert.Equal(original, data.CableMeters);
                    }
                    window.DeviceReserveBox.Text = "80";
                    Assert.Equal("29.48", data.CableMeters);
                    window.CableMetersBox.Text = "31.5";
                    Assert.Contains("总长 31.5 m", window.LiveFormulaText.Text);
                    Assert.DoesNotContain("=", window.LiveFormulaText.Text);
                }
                finally { window.Close(); }
            });
        }
    }
}
