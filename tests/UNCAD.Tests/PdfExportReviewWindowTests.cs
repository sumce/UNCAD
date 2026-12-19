using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using UNCAD.Core.Submission;
using UNCAD.Features.PdfExport;
using UNCAD.UI;
using Xunit;
using Sta = UNCAD.Tests.FillOrbitPreviewWindowTests.WpfStaRunner;
using Row = UNCAD.UI.PdfExportReviewWindow.FrameRow;

namespace UNCAD.Tests
{
    [Collection("WpfUiSerial")]
    public sealed class PdfExportReviewWindowTests
    {
        [Fact]
        public void DefaultPlan_ShowsPerMachinePagesAndSkippedReason_CancelLeavesNoChanges()
        {
            Sta.Run(() =>
            {
                var targets = Frames();
                string root = NewRoot();
                var window = new PdfExportReviewWindow(targets, root, "合订", PdfOutputPlanner.Create);
                UiShell.AdaptWindowToWorkArea(window, new Rect(0, 0, 1366 / 1.5, 728 / 1.5));
                bool? result = RunDialog(window, () =>
                {
                    Assert.True(window.Width <= 1366 / 1.5 && window.Height <= 728 / 1.5);
                    Assert.True(window.FrameGrid.ActualHeight > 0);
                    Assert.True(window.CancelButton.IsCancel);
                    Assert.True(window.ExportButton.IsDefault);
                    Assert.False(window.NamePanel.IsEnabled);
                    Assert.True(window.AllCheck.IsChecked);
                    Assert.Equal("Auto", window.PaperBox.SelectedValue);
                    Assert.Equal("自动适配", window.ScaleBox.Text);
                    Row[] rows = Rows(window);
                    Assert.Equal(new int?[] { 1, 1, 2, null }, rows.Select(row => row.Page).ToArray());
                    Assert.Equal("M2.pdf", rows[0].Destination);
                    Assert.Contains(Path.Combine(root, "M2", "M2.pdf"), rows[0].Detail);
                    Assert.Equal("420 × 297", rows[0].Size);
                    Assert.Equal("横向", rows[0].Orientation);
                    Assert.Equal("纵向", rows[1].Orientation);
                    Assert.Equal("DP-07", rows[1].Upstream);
                    Assert.Empty(targets[1].UpstreamId);
                    Assert.False(rows[3].Eligible);
                    rows[3].Included = true;
                    Assert.False(rows[3].Included);
                    Assert.Contains("上游待确认", rows[3].Destination);
                    Assert.Contains("2 份 PDF", window.SummaryText.Text);
                    rows[0].Included = false;
                    Assert.Null(window.AllCheck.IsChecked);
                    Assert.Equal(1, rows[2].Page);
                    Click(window.CancelButton);
                });
                Assert.False(result);
                Assert.Null(window.OutputPlan);
                Assert.Null(window.OutputRoot);
                Assert.Null(window.PageOptions);
                AssertUntouched(root, targets);
            });
        }

        [Fact]
        public void Combined_UsesOriginalReferencesAndDrawingOrderDespiteSortAndSearch()
        {
            Sta.Run(() =>
            {
                var targets = Frames();
                string root = NewRoot();
                string changedRoot = Path.Combine(root, "另存");
                var window = new PdfExportReviewWindow(targets, root, "合订", PdfOutputPlanner.Create);
                bool? result = RunDialog(window, () =>
                {
                    window.ModeBox.SelectedValue = PdfOutputMode.Combined;
                    Assert.True(window.NamePanel.IsEnabled);
                    window.RootBox.Text = changedRoot;
                    window.CombinedNameBox.Text = "汇总.pdf";
                    window.PaperBox.SelectedValue = "A2";
                    window.ScaleBox.Text = "1：125.5";
                    window.FrameGrid.Items.SortDescriptions.Add(
                        new SortDescription(nameof(Row.Handle), ListSortDirection.Ascending));
                    Assert.Equal("A", Rows(window)[0].Handle);
                    window.SearchBox.Text = "FR-2";
                    Row only = Assert.Single(Rows(window));
                    Assert.Equal("汇总.pdf", only.Destination);
                    Assert.Equal(3, only.Page);
                    Click(window.AllCheck);
                    Assert.False(window.ExportButton.IsEnabled);
                    Assert.Contains("至少", window.ErrorText.Text);
                    Click(window.AllCheck);
                    Assert.True(window.ExportButton.IsEnabled);
                    Assert.Equal(3, only.Page);
                    Click(window.ExportButton);
                });
                Assert.True(result);
                Assert.Equal(changedRoot, window.OutputRoot);
                Assert.Equal("A2", window.PageOptions.Paper);
                Assert.Equal(125.5, window.PageOptions.ScaleDenominator);
                PdfOutputFile file = Assert.Single(window.OutputPlan.Files);
                Assert.Equal(Path.Combine(changedRoot, "汇总.pdf"), file.FilePath);
                Assert.Equal(3, file.Pages.Count);
                for (int i = 0; i < file.Pages.Count; ++i)
                    Assert.Same(targets[i], file.Pages[i]);
                AssertUntouched(root, targets);
            });
        }

        [Fact]
        public void InvalidEdits_BlockConfirmation_ThenPerFrameUsesActualNamesAndFit()
        {
            Sta.Run(() =>
            {
                var targets = Frames();
                string root = NewRoot();
                var window = new PdfExportReviewWindow(targets, root, "合订", PdfOutputPlanner.Create);
                bool? result = RunDialog(window, () =>
                {
                    window.ModeBox.SelectedValue = PdfOutputMode.Combined;
                    window.CombinedNameBox.Text = "错误/名称";
                    Click(window.ExportButton);
                    Assert.Null(window.OutputPlan);
                    Assert.Equal(Visibility.Visible, window.ErrorText.Visibility);
                    Assert.Null(Rows(window)[0].Page);
                    window.ModeBox.SelectedValue = PdfOutputMode.PerFrame;
                    window.RootBox.Text = "relative";
                    Click(window.ExportButton);
                    Assert.Null(window.OutputPlan);
                    Assert.Contains("目录", window.ErrorText.Text);
                    window.RootBox.Text = root;
                    window.ScaleBox.Text = "1:0";
                    Click(window.ExportButton);
                    Assert.True(window.IsVisible);
                    Assert.Contains("比例", window.ErrorText.Text);
                    window.ScaleBox.SelectedIndex = 0;
                    Row[] rows = Rows(window);
                    rows[1].Included = false;
                    Assert.NotEqual(rows[0].Destination, rows[2].Destination);
                    Assert.All(new[] { rows[0], rows[2] }, row => Assert.Equal(1, row.Page));
                    Click(window.ExportButton);
                    Assert.True(window.OutputPlan != null, window.ErrorText.Text + " / " + window.ScaleBox.Text);
                    Assert.Equal(rows[0].Destination, Path.GetFileName(window.OutputPlan.Files[0].FilePath));
                    Assert.Equal(rows[2].Destination, Path.GetFileName(window.OutputPlan.Files[1].FilePath));
                });
                Assert.True(result);
                Assert.Equal(PdfOutputMode.PerFrame, window.OutputPlan.Mode);
                Assert.Equal(2, window.OutputPlan.Files.Count);
                Assert.Equal("Auto", window.PageOptions.Paper);
                Assert.Equal(0d, window.PageOptions.ScaleDenominator);
                AssertUntouched(root, targets);
            });
        }

        [Fact]
        public void CombinedResult_CountsOneFileAndTwoPages()
        {
            Sta.Run(() =>
            {
                var targets = Frames().Take(2).ToArray();
                for (int i = 0; i < targets.Length; i++)
                {
                    targets[i].FilePath = @"C:\out\汇总.pdf";
                    targets[i].PageNumber = i + 1;
                }
                var window = new PdfExportResultWindow(targets, 2, 0, @"C:\out", PdfOutputMode.Combined);
                RunDialog(window, () =>
                {
                    Assert.Contains("已保存 1 个 PDF", window.Heading);
                    Assert.Contains("共 2 页", window.Heading);
                    Assert.Equal("页码", window.RowsGrid.Columns[0].Header);
                    Assert.Equal("2", ((PdfExportResultRow)window.RowsGrid.Items[1]).Page);
                });
            });
        }

        [Theory]
        [InlineData("")]
        [InlineData("1:")]
        [InlineData("1:0")]
        [InlineData("2:50")]
        [InlineData("1:-10")]
        [InlineData("1:1:2")]
        [InlineData("1:Infinity")]
        [InlineData("NaN")]
        public void InvalidScale_DoesNotSilentlyFallBackToFit(string text)
            => Assert.False(PdfExportReviewWindow.TryReadScale(text, out _));

        private static PdfExportTarget[] Frames()
        {
            var skipped = new PdfExportTarget { FrameHandle = "D" };
            skipped.MarkSkipped("上游待确认");
            return new[]
            {
                new PdfExportTarget { FrameHandle = "C", MachineId = "M2", CircuitName = "AC",
                    UpstreamId = "FR-1", FrameWidth = 420, FrameHeight = 297 },
                new PdfExportTarget { FrameHandle = "A", MachineId = "M1", CircuitName = "LP",
                    DisplayUpstream = "DP-07", FrameWidth = 297, FrameHeight = 420 },
                new PdfExportTarget { FrameHandle = "B", MachineId = "M2", CircuitName = "AC",
                    UpstreamId = "FR-2", FrameWidth = 420, FrameHeight = 297 },
                skipped
            };
        }

        private static string NewRoot()
            => Path.Combine(Path.GetTempPath(), "uncad-pdf-review-" + Guid.NewGuid().ToString("N"));

        private static void AssertUntouched(string root, PdfExportTarget[] targets)
        {
            Assert.False(Directory.Exists(root));
            Assert.All(targets, target =>
            {
                Assert.Empty(target.FilePath);
                Assert.Equal(0, target.PageNumber);
            });
            Assert.True(targets[3].Skipped);
            Assert.Equal("上游待确认", targets[3].LastError);
        }

        private static Row[] Rows(PdfExportReviewWindow window)
            => window.FrameGrid.Items.Cast<Row>().ToArray();

        private static void Click(ButtonBase button)
            => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));

        // 真正走 ShowDialog，验证 DialogResult 和关闭时序。断言失败也退出嵌套消息循环。
        private static bool? RunDialog(Window window, Action actions)
        {
            Exception failure = null;
            // 等待 WPF-UI 标题栏完成首帧回调，避免在同一 STA 的下一次 ShowDialog 中
            // 访问上一窗口已经销毁的 HWND。
            window.ContentRendered += (_, __) => window.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
            {
                try { actions(); }
                catch (Exception ex) { failure = ex; }
                finally { if (window.IsVisible) window.Close(); }
            }));
            bool? result = window.ShowDialog();
            if (failure != null) throw new InvalidOperationException("出图确认窗口测试失败", failure);
            return result;
        }
    }
}
