using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Controls;
using System.Windows.Media;
using UNCAD.Features.PdfExport;
using System.Threading;
using System.Windows.Threading;
using UNCAD.Core.Dwg;
using UNCAD.Core.Submission;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// U1DWG / U1PDF 结果窗（D-042 UI 信息完整性，2026-11-03）：按机台/按回路
    /// 汇报产物与状态，徽章行 + 打开输出目录；命令行只留一行摘要。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class ExportResultWindowTests
    {
        [Fact]
        public void DwgWindow_ListsMachineRowsWithBadges()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var machines = new List<DwgExportMachine>
                    {
                        new DwgExportMachine
                        {
                            MachineId = "MTTSA01", Frames = 3, FilePath = @"C:\out\MTTSA01\MTTSA01.dwg",
                            Circuits = { "AP1", "AP2", "AP3" }
                        },
                        new DwgExportMachine
                        {
                            MachineId = "MEFMA01", Frames = 1, FilePath = @"C:\out\MEFMA01\MEFMA01.dwg",
                            Circuits = { "主回路" }
                        }
                    };
                    var window = new DwgExportResultWindow(machines, 4, @"C:\out");
                    window.Show();
                    Pump(4);

                    Assert.Equal(2, window.RowsGrid.Items.Count);
                    Assert.Equal(8, window.RowsGrid.Columns.Count);
                    Assert.Contains("4 个图框 / 2 个机台文件", window.Heading,
                        StringComparison.Ordinal);
                    string badges = StatusBadgeBar.Summary(window.BadgeBar);
                    Assert.Contains("机台 2 台", badges, StringComparison.Ordinal);
                    Assert.Contains("DWG 2 份", badges, StringComparison.Ordinal);
                    var first = (DwgExportMachineRow)window.RowsGrid.Items[0];
                    Assert.Equal(3, first.CircuitCount);
                    Assert.Contains("AP1、AP2、AP3", first.CircuitsText,
                        StringComparison.Ordinal);
                    Assert.True(window.CloseButton.IsDefault);
                    Assert.True(window.CloseButton.IsCancel);
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        [Fact]
        public void DwgSmallScreen_ShowsThreeRowsAndFilenames_CopiesFullPathsAndMissingCircuits()
        {
            ReviewUiTest.Run(() =>
            {
                var machines = Enumerable.Range(0, 4).Select(i => new DwgExportMachine
                {
                    MachineId = "M" + i, Frames = 1,
                    FilePath = i == 3 ? "" : $@"C:\交付目录\电气工程\M{i}\M{i}.dwg",
                    DeliveryStatus = i == 3 ? "本次跳过" : "已核验导出",
                    CoverageDetails = i == 3 ? "A、B、C、D、E、F、G、H" : "—",
                    FrameDetails = "A" + i + " · 主电源 / DP-0" + i
                }).ToList();
                var window = new DwgExportResultWindow(machines, 3, @"C:\交付目录");
                try
                {
                    ReviewUiTest.Show(window, 1.5);
                    var grid = window.RowsGrid;
                    var third = Assert.IsAssignableFrom<System.Windows.FrameworkElement>(
                        grid.ItemContainerGenerator.ContainerFromIndex(2));
                    double bottom = third.TranslatePoint(new System.Windows.Point(0, third.ActualHeight), grid).Y;
                    Assert.True(bottom <= grid.ActualHeight, $"第三行底部 {bottom}，列表高 {grid.ActualHeight}");
                    var file = grid.Columns.Single(c => Equals(c.Header, "DWG 文件"));
                    var cell = Assert.IsType<TextBlock>(file.GetCellContent(grid.Items[0]));
                    Assert.Equal("M0.dwg", cell.Text);
                    Assert.Equal(machines[0].FilePath, cell.ToolTip);
                    Assert.Contains("3 个机台文件", window.Heading);
                    string copied = "";
                    window.CopyText = text => copied = text;
                    window.CopyCurrentPage();
                    Assert.Contains(machines[0].FilePath, copied);
                    Assert.Contains("本次跳过", copied);
                    Assert.Contains("G、H", copied);
                    Assert.Contains("A3 · 主电源 / DP-03", copied);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void PdfWindow_ListsPerSheetStatusAndFailureReason()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var targets = new List<PdfExportTarget>
                    {
                        new PdfExportTarget
                        {
                            MachineId = "M1", CircuitName = "AP1",
                            FilePath = @"C:\out\M1\M1_AP1.pdf"
                        },
                        new PdfExportTarget
                        {
                            MachineId = "M2", CircuitName = "AP9",
                            FilePath = @"C:\out\M2\M2_AP9.pdf",
                            LastError = "出图失败：打印设备不可用"
                        },
                        new PdfExportTarget
                        {
                            FrameHandle = "ABC", Skipped = true,
                            LastError = "无法识别机台"
                        }
                    };
                    var window = new PdfExportResultWindow(targets, 1, 1, @"C:\out");
                    window.Show();
                    Pump(4);

                    Assert.Equal(3, window.RowsGrid.Items.Count);
                    Assert.Equal(7, window.RowsGrid.Columns.Count);
                    Assert.Contains("部分输出 · 已保存 1 个 PDF · 共 1 页", window.Heading,
                        StringComparison.Ordinal);
                    string badges = StatusBadgeBar.Summary(window.BadgeBar);
                    Assert.Contains("成功 1 页", badges, StringComparison.Ordinal);
                    Assert.Contains("失败 1 页", badges, StringComparison.Ordinal);
                    var failed = (PdfExportResultRow)window.RowsGrid.Items[1];
                    Assert.Equal("失败", failed.Status);
                    Assert.Contains("打印设备不可用", failed.Error, StringComparison.Ordinal);
                    Assert.Contains("资格不足 1 框", badges, StringComparison.Ordinal);
                    var skipped = (PdfExportResultRow)window.RowsGrid.Items[2];
                    Assert.Equal("资格不足", skipped.Status);
                    Assert.Equal("ABC", skipped.FrameHandle);
                    Assert.Equal("无法识别机台", skipped.Error);
                    Assert.Empty(skipped.FilePath);
                    // 下一步指引随失败状态变化。
                    Assert.Contains("修复后重跑", window.NextStep, StringComparison.Ordinal);
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        [Fact]
        public void PdfSubset_IsNeutralAndNeverRequestsRepairs()
        {
            UNCAD.Tests.FillOrbitPreviewWindowTests.WpfStaRunner.Run(() =>
            {
                var targets = new List<PdfExportTarget>();
                for (int i = 0; i < 7; i++)
                    targets.Add(new PdfExportTarget { MachineId = "M1", CircuitName = "AC",
                        FrameHandle = "A" + i, DisplayUpstream = "DP-0" + i });
                string root = Path.Combine(Path.GetTempPath(), "uncad-subset-" + Guid.NewGuid().ToString("N"));
                var plan = PdfOutputPlanner.Create(PdfOutputMode.PerMachine, root, "", new[] { targets[0] });
                try
                {
                    PdfOutputPlanner.PrepareTargetPaths(plan, targets);
                    var runner = new PdfBatchRunner((_, path) =>
                    {
                        File.WriteAllText(path, "test");
                        return PdfRenderResult.Success(path);
                    }, null);
                    int issueCount = -1;
                    runner.Run(plan, targets, issues: (skipped, failed) => issueCount = skipped + failed);
                    Assert.Equal(0, issueCount);
                    var summary = new PdfDeliverySummary(targets);
                    Assert.Equal("成功 1 页 · 主动未选 6 页 · 失败 0 页", summary.Totals);
                    var window = new PdfExportResultWindow(summary, root, PdfOutputMode.PerMachine);
                    try
                    {
                        window.Show();
                        Pump(2);
                        var unselected = (PdfExportResultRow)window.RowsGrid.Items[1];
                        Assert.False(unselected.IsIssue);
                        Assert.Empty(unselected.Error);
                        Assert.Empty(unselected.FilePath);
                        var status = window.RowsGrid.Columns.Single(c => Equals(c.Header, "状态"));
                        var cell = Assert.IsType<TextBlock>(status.GetCellContent(unselected));
                        var neutral = (SolidColorBrush)window.FindResource("UncadTextSecondaryBrush");
                        Assert.Equal(neutral.Color, ((SolidColorBrush)cell.Foreground).Color);
                        var file = window.RowsGrid.Columns.Single(c => Equals(c.Header, "PDF 文件"));
                        var output = Assert.IsType<TextBlock>(file.GetCellContent(window.RowsGrid.Items[0]));
                        Assert.Equal("M1.pdf", output.Text);
                        Assert.Equal(targets[0].FilePath, output.ToolTip);
                        string copied = "";
                        window.CopyText = text => copied = text;
                        window.CopyCurrentPage();
                        Assert.Contains("DP-00", copied);
                        Assert.Contains("主动未选", copied);
                        Assert.Contains("M1.pdf", copied);
                        Assert.Contains(targets[0].FilePath, copied);
                        Assert.DoesNotContain("修复", window.NextStep);
                        window.OnlyIssuesCheck.IsChecked = true;
                        Assert.Empty(window.RowsGrid.Items);
                    }
                    finally { window.Close(); }
                }
                finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
            });
        }

        [Fact]
        public void PdfOutputPreparation_ReturnsCreatedRootForResultWindow()
        {
            string folder = Path.Combine(Path.GetTempPath(), "uncad-pdf-" + Guid.NewGuid().ToString("N"));
            try
            {
                string configured = folder + Path.DirectorySeparatorChar + ".";
                string saved = null;
                bool ok = PdfExportFeature.TryPrepareOutputDirectory(
                    () => configured, value => saved = value,
                    out string root, out string outputDirectory, out string error);

                Assert.True(ok, error);
                Assert.Equal(Path.GetFullPath(configured), root);
                Assert.Equal(root, outputDirectory);
                Assert.Equal(root, saved);
                Assert.True(Directory.Exists(outputDirectory));
                Assert.Empty(error);
            }
            finally
            {
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        private static void Pump(int rounds)
        {
            for (var i = 0; i < rounds; i++)
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                    new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(30);
            }
        }
    }
}
