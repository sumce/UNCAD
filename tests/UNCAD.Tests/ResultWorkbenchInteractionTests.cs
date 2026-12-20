using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using UNCAD.Core.Dwg;
using UNCAD.Core.Submission;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// UX-006/UX-009：结果页统一交互——状态徽章、下一步指引、搜索、仅看异常、
    /// 复制当前页（TSV）与反馈；筛选/复制只改界面，不改结果口径与输出。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class ResultWorkbenchInteractionTests
    {
        [Fact]
        public void BatchResult_ShowsBadgesNextStepAndFiltersWithCopy()
        {
            RunSta(() =>
            {
                var rows = new List<BatchUpdateMachineRow>
                {
                    new BatchUpdateMachineRow("MTTSA01")
                    {
                        Frames = 3, TableRows = 12, AttributeValues = 60,
                        BoqStatus = "已生成", BoqPath = @"C:\out\MTTSA01\[BOQ]MTTSA01.xlsx"
                    },
                    new BatchUpdateMachineRow("MEFMA01")
                    {
                        Frames = 1, TableRows = 4, AttributeValues = 20,
                        BoqStatus = "跳过（回路不全）"
                    }
                };
                rows[1].AddNote("回路不全：本次只更新图纸、不生成该机 BOQ。");
                var window = new BatchUpdateResultWindow(rows, 4, 16, 30, 80,
                    1, 0, @"C:\out");
                try
                {
                    window.Show();
                    Pump(3);
                    // UX-009：徽章与下一步指引随异常状态变化。
                    string badges = StatusBadgeBar.Summary(window.BadgeBar);
                    Assert.Contains("机台 2 台", badges, StringComparison.Ordinal);
                    Assert.Contains("跳过 BOQ 1 台", badges, StringComparison.Ordinal);
                    Assert.Contains("需关注 1 台", badges, StringComparison.Ordinal);
                    Assert.Contains("仅看异常 / 跳过", window.NextStep, StringComparison.Ordinal);
                    Assert.Contains("显示 2 / 2 台", window.FilterCountText.Text);

                    // 搜索：按机台/备注/路径匹配，只影响可见行。
                    window.SearchBox.Text = "MTTSA01";
                    Pump(2);
                    Assert.Equal(1, window.RowsGrid.Items.Count);
                    Assert.Contains("显示 1 / 2 台（已筛选）", window.FilterCountText.Text);

                    // 仅看异常 / 跳过：剩 MEFMA01；结果标题与源集合不变。
                    window.SearchBox.Text = "";
                    window.OnlyIssuesCheck.IsChecked = true;
                    Pump(2);
                    Assert.Equal(1, window.RowsGrid.Items.Count);
                    Assert.Equal("MEFMA01",
                        ((BatchUpdateMachineRow)window.RowsGrid.Items[0]).MachineId);
                    Assert.Equal(2, rows.Count);
                    Assert.Contains("4 个图框 / 2 个机台", window.Heading, StringComparison.Ordinal);

                    // 复制当前可见行（TSV 含表头）；反馈写在结果窗可见区域。
                    string copied = null;
                    window.CopyText = text => copied = text;
                    window.CopyButton.RaiseEvent(new System.Windows.RoutedEventArgs(
                        System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Pump(1);
                    Assert.NotNull(copied);
                    string[] lines = copied.Split(new[] { "\r\n" },
                        StringSplitOptions.RemoveEmptyEntries);
                    Assert.Equal(2, lines.Length);
                    Assert.StartsWith("机台 ID\t图框\t", lines[0]);
                    Assert.Contains("MEFMA01", lines[1]);
                    Assert.DoesNotContain("MTTSA01", copied);
                    Assert.Equal(Visibility.Visible, window.OutputFeedback.Visibility);
                    Assert.Contains("已复制当前页 1 行", window.OutputFeedback.Text);

                    // 全部正常时不再显示“异常/跳过”下一步。
                    var goodOnly = new BatchUpdateResultWindow(new[]
                    {
                        new BatchUpdateMachineRow("M1")
                        {
                            Frames = 1, TableRows = 2, AttributeValues = 4,
                            BoqStatus = "已生成"
                        }
                    }, 1, 2, 1, 4, 1, 0, @"C:\out");
                    try
                    {
                        Assert.Contains("结果全部正常", goodOnly.NextStep,
                            StringComparison.Ordinal);
                        Assert.DoesNotContain("异常", StatusBadgeBar.Summary(goodOnly.BadgeBar));
                    }
                    finally { goodOnly.Close(); }
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void BatchResult_GeneratedBoqWithDisabledCoverageNeedsAttentionWithoutCountingAsSkipped()
        {
            RunSta(() =>
            {
                var unverified = new BatchUpdateMachineRow("M1") { BoqStatus = "已生成" };
                unverified.AddNote("整机回路校验：未校验（已关闭整机回路校验）。");
                var verified = new BatchUpdateMachineRow("M2") { BoqStatus = "已生成" };
                verified.AddNote("整机回路校验：已通过。");
                var window = new BatchUpdateResultWindow(new[] { unverified, verified },
                    2, 4, 2, 8, 2, 0, @"C:\out");
                try
                {
                    window.Show();
                    Pump(3);
                    string badges = StatusBadgeBar.Summary(window.BadgeBar);
                    Assert.Contains("需关注 1 台", badges, StringComparison.Ordinal);
                    Assert.Contains("跳过 BOQ 0 台", badges, StringComparison.Ordinal);
                    Assert.Contains("未校验", window.NextStep, StringComparison.Ordinal);
                    Assert.Contains("U1SET", window.NextStep, StringComparison.Ordinal);
                    Assert.DoesNotContain("结果全部正常", window.NextStep);

                    window.OnlyIssuesCheck.IsChecked = true;
                    Pump(2);
                    Assert.Same(unverified, Assert.Single(window.RowsGrid.Items.Cast<object>()));
                    Assert.Equal("已生成", unverified.BoqStatus);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void PdfResult_FiltersFailureAndSkippedRowsAndCopiesVisibleOnly()
        {
            RunSta(() =>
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
                        MachineId = "M2", CircuitName = "AP9", DisplayUpstream = "DP-09",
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
                try
                {
                    window.Show();
                    Pump(3);
                    Assert.Contains("显示 3 / 3 框", window.FilterCountText.Text);
                    window.OnlyIssuesCheck.IsChecked = true;
                    Pump(2);
                    Assert.Equal(2, window.RowsGrid.Items.Count);
                    Assert.Contains("显示 2 / 3 框（已筛选）", window.FilterCountText.Text);
                    Assert.Contains("部分输出 · 已保存 1 个 PDF · 共 1 页",
                        window.Heading, StringComparison.Ordinal);

                    string copied = null;
                    window.CopyText = text => copied = text;
                    window.CopyCurrentPage();
                    string[] lines = copied.Split(new[] { "\r\n" },
                        StringSplitOptions.RemoveEmptyEntries);
                    Assert.Equal(3, lines.Length);
                    Assert.DoesNotContain("M1_AP1.pdf", copied);
                    Assert.Contains("M2", lines[1]);
                    Assert.Contains("DP-09", lines[1]);
                    Assert.Contains("M2_AP9.pdf（未写出）", lines[1]);
                    Assert.Contains("打印设备不可用", lines[1]);
                    Assert.Contains("无法识别机台", copied, StringComparison.Ordinal);
                    Assert.Contains("已复制当前页 2 行", window.OutputFeedback.Text);

                    window.OnlyIssuesCheck.IsChecked = false;
                    window.SearchBox.Text = "AP1";
                    Pump(2);
                    Assert.Equal(1, window.RowsGrid.Items.Count);
                    Assert.Contains("显示 1 / 3 框（已筛选）", window.FilterCountText.Text);
                    Assert.Equal(3, targets.Count);
                    Assert.Equal(Visibility.Visible, window.OutputFeedback.Visibility);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void DwgResult_SearchesAndCopiesMatchingMachines()
        {
            RunSta(() =>
            {
                var machines = new List<DwgExportMachine>
                {
                    new DwgExportMachine
                    {
                        MachineId = "MTTSA01", Frames = 3,
                        FilePath = @"C:\out\MTTSA01\MTTSA01.dwg",
                        Circuits = { "AP1", "AP2", "AP3" }
                    },
                    new DwgExportMachine
                    {
                        MachineId = "MEFMA01", Frames = 1,
                        FilePath = @"C:\out\MEFMA01\MEFMA01.dwg",
                        Circuits = { "主回路" }
                    }
                };
                var window = new DwgExportResultWindow(machines, 4, @"C:\out");
                try
                {
                    window.Show();
                    Pump(3);
                    Assert.Contains("显示 2 / 2 台", window.FilterCountText.Text);
                    window.SearchBox.Text = "主回路";
                    Pump(2);
                    Assert.Equal(1, window.RowsGrid.Items.Count);
                    Assert.Contains("显示 1 / 2 台（已筛选）", window.FilterCountText.Text);

                    string copied = null;
                    window.CopyText = text => copied = text;
                    window.CopyButton.RaiseEvent(new System.Windows.RoutedEventArgs(
                        System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Pump(1);
                    string[] lines = copied.Split(new[] { "\r\n" },
                        StringSplitOptions.RemoveEmptyEntries);
                    Assert.Equal(2, lines.Length);
                    Assert.StartsWith("机台 ID\t交付状态\t图框\t已确认回路\t回路 / 上游\t缺项 / 原因\tDWG 文件\t图框明细", lines[0]);
                    Assert.Contains("MEFMA01", lines[1]);
                    Assert.DoesNotContain("MTTSA01", copied);
                    Assert.Contains("已复制当前页 1 行", window.OutputFeedback.Text);
                    Assert.Equal(2, machines.Count);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void SourceContract_ResultWindowsUseUnifiedTableInteraction()
        {
            foreach (string file in new[]
                     {
                         "BatchUpdateResultWindow.xaml.cs", "PdfExportResultWindow.xaml.cs",
                         "DwgExportResultWindow.xaml.cs", "XstsWindow.xaml.cs"
                     })
            {
                string source = ReadSource("src", "UNCAD", "UI", "Wpf", file);
                Assert.Contains("TableInteraction.", source);
                Assert.Contains("TableInteraction.BuildTsv", source);
                if (file != "XstsWindow.xaml.cs")
                    Assert.Contains("TableInteraction.TryHandleShortcut", source);
            }
            string xaml = ReadSource("src", "UNCAD", "UI", "Wpf", "BatchUpdateResultWindow.xaml");
            Assert.Contains("BadgeBar", xaml);
            Assert.Contains("NextStep", xaml);
            Assert.Contains("OnlyIssuesCheck", xaml);
        }

        private static string ReadSource(params string[] parts)
            => System.IO.File.ReadAllText(System.IO.Path.Combine(new[]
            {
                System.IO.Path.GetFullPath(System.IO.Path.Combine(
                    AppContext.BaseDirectory, "..", "..", "..", "..", ".."))
            }.Concat(parts).ToArray()));

        private static void RunSta(Action action)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        private static void Pump(int rounds)
        {
            for (int i = 0; i < rounds; i++)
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
