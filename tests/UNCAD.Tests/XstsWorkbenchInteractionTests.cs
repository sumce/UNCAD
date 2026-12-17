using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using UNCAD.Core.Stat;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// UX-006/UX-007：XSTS 工程工作台交互——搜索、仅看异常、复制当前页 TSV、
    /// 键盘快捷键、图框定位回调与上一/下一异常。筛选只改界面，不改 report 内容。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class XstsWorkbenchInteractionTests
    {
        [Fact]
        public void Search_FilterEachTabAndUpdateCountWithoutChangingReport()
        {
            RunSta(() =>
            {
                XstsReport report = BuildReport();
                var window = BuildWindow(report);
                try
                {
                    Assert.Equal(2, window.MachineGrid.Items.Count);
                    Assert.Equal(3, window.FrameGrid.Items.Count);
                    Assert.Equal(2, window.IssueGrid.Items.Count);
                    Assert.Contains("显示 2 / 2 条", window.FilterCountText.Text);

                    window.SearchBox.Text = "M1";
                    Pump(2);
                    Assert.Equal(1, window.MachineGrid.Items.Count);
                    Assert.Contains("显示 1 / 2 条（已筛选）", window.FilterCountText.Text);
                    // 其余页签同样按关键词过滤，但不改 report 源集合。
                    window.ReportTabs.SelectedItem = window.FrameTab;
                    Pump(2);
                    Assert.Equal(2, window.FrameGrid.Items.Count);
                    Assert.Contains("显示 2 / 3 条（已筛选）", window.FilterCountText.Text);
                    window.ReportTabs.SelectedItem = window.IssueTab;
                    Pump(2);
                    Assert.Equal(1, window.IssueGrid.Items.Count);
                    Assert.Contains("显示 1 / 2 条（已筛选）", window.FilterCountText.Text);

                    // 多词 AND：同时匹配机台与缺失回路。
                    window.ReportTabs.SelectedIndex = 0;
                    window.SearchBox.Text = "M1 C3";
                    Pump(2);
                    Assert.Equal(1, window.MachineGrid.Items.Count);
                    Assert.Contains("C3",
                        ((XstsMachineSummary)window.MachineGrid.Items[0]).MissingText);

                    // 清空恢复；report 源集合始终未被修改。
                    window.SearchBox.Text = "";
                    Pump(2);
                    Assert.Equal(2, window.MachineGrid.Items.Count);
                    Assert.Equal(2, report.Machines.Count);
                    Assert.Equal(3, report.Frames.Count);
                    Assert.Equal(2, report.Issues.Count);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void OnlyIssues_ShowsAnomalousMachinesAndFramesAndUpdatesHeaders()
        {
            RunSta(() =>
            {
                XstsReport report = BuildReport();
                var window = BuildWindow(report);
                try
                {
                    window.OnlyIssuesCheck.IsChecked = true;
                    Pump(2);
                    // 机台：M1 缺回路 → 保留；M2 完整 → 隐藏。
                    Assert.Equal(1, window.MachineGrid.Items.Count);
                    Assert.Equal("M1", window.MachineGrid.Items[0].GetType()
                        .GetProperty("MachineId")?.GetValue(window.MachineGrid.Items[0]));
                    // 图框：A1 在异常图框里 → 保留；A2 正常、A3 正常 → 隐藏。
                    window.ReportTabs.SelectedItem = window.FrameTab;
                    Pump(2);
                    Assert.Equal(1, window.FrameGrid.Items.Count);
                    Assert.Contains("1 / 3 框", (string)window.FrameTab.Header);
                    // 异常页签本身全是异常，只受搜索影响。
                    window.ReportTabs.SelectedItem = window.IssueTab;
                    Pump(2);
                    Assert.Equal(2, window.IssueGrid.Items.Count);
                    Assert.Contains("异常图框 (2 / 2)", (string)window.IssueTab.Header);

                    window.OnlyIssuesCheck.IsChecked = false;
                    Pump(2);
                    Assert.Contains("图框明细 (3 框)", (string)window.FrameTab.Header);
                    Assert.Contains("异常图框 (2)", (string)window.IssueTab.Header);
                    Assert.Equal(2, report.Machines.Count);
                    Assert.Equal(3, report.Frames.Count);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void CopyCurrentPage_BuildsExcelReadyTsvForVisibleRowsOnly()
        {
            RunSta(() =>
            {
                XstsReport report = BuildReport();
                var window = BuildWindow(report);
                try
                {
                    string copied = null;
                    window.CopyText = text => copied = text;
                    window.CopyButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Pump(1);
                    Assert.NotNull(copied);
                    string[] lines = copied.Split(new[] { "\r\n" },
                        StringSplitOptions.RemoveEmptyEntries);
                    // 表头 + 2 条机台。
                    Assert.Equal(3, lines.Length);
                    Assert.StartsWith("机台 ID\t批次\t", lines[0]);
                    Assert.Contains("M1", lines[1]);
                    Assert.Contains("M2", lines[2]);
                    Assert.Contains("已复制当前页 2 行", window.ActionFeedbackText.Text);

                    // 仅看异常 + 搜索后复制：只含可见行，且源 report 不变。
                    window.OnlyIssuesCheck.IsChecked = true;
                    window.SearchBox.Text = "M1";
                    Pump(2);
                    copied = null;
                    window.CopyCurrentPage();
                    lines = copied.Split(new[] { "\r\n" },
                        StringSplitOptions.RemoveEmptyEntries);
                    Assert.Equal(2, lines.Length);
                    Assert.Contains("M1", lines[1]);
                    Assert.DoesNotContain("M2", copied);

                    // 复制图框明细（含动态列 Cells[i].Model / Cells[i].Quantity 与明细）。
                    window.OnlyIssuesCheck.IsChecked = false;
                    window.SearchBox.Text = "";
                    window.ReportTabs.SelectedItem = window.FrameTab;
                    Pump(2);
                    copied = null;
                    window.CopyCurrentPage();
                    Assert.Contains("机台 ID\t回路名称\t上游编号\t图框ID\r\n", copied);
                    Assert.Contains("A1", copied);
                    Assert.Contains("A2", copied);
                    Assert.Contains("A3", copied);
                    Assert.Equal(4, copied.Split(new[] { "\r\n" },
                        StringSplitOptions.RemoveEmptyEntries).Length);
                    Assert.Equal(2, report.Machines.Count);
                    Assert.Equal(3, report.Frames.Count);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void KeyboardShortcuts_FocusSearchAndCopyOutsideTextInput()
        {
            RunSta(() =>
            {
                XstsReport report = BuildReport();
                var window = BuildWindow(report);
                try
                {
                    window.SearchBox.Text = "M1";
                    bool handled = window.HandleShortcut(Key.F, ModifierKeys.Control);
                    Assert.True(handled);
                    Assert.Equal(window.SearchBox.Text.Length, window.SearchBox.SelectionLength);

                    string copied = null;
                    window.CopyText = text => copied = text;
                    // 文本框内 Ctrl+C 保留原生复制，不触发“复制当前页”。
                    Assert.False(window.HandleShortcut(Key.C, ModifierKeys.Control,
                        textInputFocused: true));
                    Assert.Null(copied);
                    Assert.True(window.HandleShortcut(Key.C, ModifierKeys.Control,
                        textInputFocused: false));
                    Assert.NotNull(copied);
                    // 无 Ctrl 的其他键不拦截。
                    Assert.False(window.HandleShortcut(Key.C, ModifierKeys.None));
                    Assert.False(window.HandleShortcut(Key.F, ModifierKeys.Alt));
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void Locate_UsesSelectedHandleAndSurfacesFailureWithoutCrashing()
        {
            RunSta(() =>
            {
                XstsReport report = BuildReport();
                var window = BuildWindow(report);
                try
                {
                    // 未注入定位回调：按钮禁用，直接调用给可见原因。
                    Assert.False(window.LocateButton.IsEnabled);
                    window.ReportTabs.SelectedItem = window.IssueTab;
                    window.IssueGrid.SelectedIndex = 0;
                    Pump(2);
                    Assert.Contains("当前环境无法定位", window.LocateSelectedFrame());

                    string captured = null;
                    bool result = true;
                    window.LocateRequested = handle => { captured = handle; return result; };
                    window.ApplyFilter();
                    Pump(2);
                    Assert.True(window.LocateButton.IsEnabled);
                    window.LocateButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Pump(1);
                    Assert.Equal("A1", captured);
                    Assert.Contains("已定位到图框 A1", window.ActionFeedbackText.Text);

                    // 句柄已删除/图纸切换：回调返回 false → 可见失败原因，不抛异常。
                    result = false;
                    window.LocateSelectedFrame();
                    Assert.Contains("定位失败：图框 A1", window.ActionFeedbackText.Text);

                    // 回调抛异常也必须被兜住并显示失败（命令/窗口不崩）。
                    window.LocateRequested = _ => throw new InvalidOperationException("图形已关闭");
                    window.LocateSelectedFrame();
                    Assert.Contains("定位失败", window.ActionFeedbackText.Text);

                    // 异常行无句柄：按钮禁用，不触发回调。
                    int calls = 0;
                    window.LocateRequested = _ => { calls++; return true; };
                    window.IssueGrid.SelectedIndex = 1; // 空句柄异常
                    Pump(2);
                    Assert.False(window.LocateButton.IsEnabled);
                    Assert.Contains("没有图框句柄", window.LocateSelectedFrame());
                    Assert.Equal(0, calls);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void MachineRowLocate_TargetsFirstFrameOfSelectedMachine()
        {
            RunSta(() =>
            {
                XstsReport report = BuildReport();
                var window = BuildWindow(report);
                try
                {
                    string captured = null;
                    window.LocateRequested = handle => { captured = handle; return true; };
                    window.ReportTabs.SelectedIndex = 0;
                    window.ApplyFilter();
                    Pump(2);
                    Assert.True(window.LocateButton.IsEnabled);
                    window.LocateSelectedFrame();
                    Assert.Equal("A1", captured);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void PreviousNextIssue_CyclesVisibleIssuesAndWraps()
        {
            RunSta(() =>
            {
                XstsReport report = BuildReport();
                var window = BuildWindow(report);
                try
                {
                    window.NextIssueButton.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Pump(2);
                    Assert.Same(window.IssueTab, window.ReportTabs.SelectedItem);
                    Assert.Equal(0, window.IssueGrid.SelectedIndex);
                    Assert.Contains("异常 1 / 2", window.ActionFeedbackText.Text);

                    window.NavigateIssue(1);
                    Assert.Equal(1, window.IssueGrid.SelectedIndex);
                    Assert.Contains("异常 2 / 2", window.ActionFeedbackText.Text);
                    window.NavigateIssue(1);
                    Assert.Equal(0, window.IssueGrid.SelectedIndex);
                    Assert.Contains("异常 1 / 2", window.ActionFeedbackText.Text);
                    window.NavigateIssue(-1);
                    Assert.Equal(1, window.IssueGrid.SelectedIndex);

                    // 筛选后没有可见异常：给出提示而不是抛异常或跳到隐藏行。
                    window.SearchBox.Text = "不存在的关键词";
                    Pump(2);
                    window.NavigateIssue(1);
                    Assert.Contains("没有可见的异常图框", window.ActionFeedbackText.Text);
                    Assert.Equal(0, window.IssueGrid.Items.Count);
                    Assert.Equal(2, report.Issues.Count);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void SourceContract_LocateUsesExistingXLayoutPatternAndNoWritePath()
        {
            string window = ReadSource("src", "UNCAD", "UI", "Wpf", "XstsWindow.xaml.cs");
            Assert.Contains("public Func<string, bool> LocateRequested", window);
            Assert.Contains("UiShell.TrySelectDoubleClickedRow(FrameGrid, e)", window);
            Assert.Contains("UiShell.TrySelectDoubleClickedRow(IssueGrid, e)", window);
            string feature = ReadSource("src", "UNCAD", "Features", "Stat", "XstsFeature.cs");
            Assert.Contains("LocateRequested = handle => frameCenters.TryGetValue", feature);
            Assert.Contains("QuickLineCadService.TryCenterView(ctx, center)", feature);
            string locateTail = feature.Substring(
                feature.LastIndexOf("LocateRequested", StringComparison.Ordinal));
            Assert.DoesNotContain("TransactionManager.StartTransaction", locateTail);
            Assert.DoesNotContain("Commit()", locateTail);
            string xaml = ReadSource("src", "UNCAD", "UI", "Wpf", "XstsWindow.xaml");
            Assert.Contains("OnlyIssuesCheck", xaml);
            Assert.Contains("CopyButton", xaml);
            Assert.Contains("LocateButton", xaml);
            Assert.Contains("PreviousIssueButton", xaml);
            Assert.Contains("NextIssueButton", xaml);
        }

        private static XstsWindow BuildWindow(XstsReport report)
        {
            var window = new XstsWindow(report, null);
            window.Show();
            Pump(3);
            return window;
        }

        private static XstsReport BuildReport()
        {
            var report = new XstsReport { FrameCount = 3 };
            var m1 = new XstsMachineSummary("M1")
            {
                ExpectedDataAvailable = true,
                SelectedCircuitCount = 2,
                ExpectedCircuitCount = 3,
                MissingCircuitCount = 1,
                Batch = "B1",
                Seq = "1"
            };
            m1.SelectedCircuits.AddRange(new[] { "C1", "C2" });
            m1.MissingCircuits.Add("C3");
            var m2 = new XstsMachineSummary("M2")
            {
                ExpectedDataAvailable = true,
                SelectedCircuitCount = 1,
                ExpectedCircuitCount = 1,
                Batch = "B2",
                Seq = "2"
            };
            m2.SelectedCircuits.Add("C1");
            report.Machines.Add(m1);
            report.Machines.Add(m2);
            report.Frames.Add(new XstsFrameDetail
            { FrameHandle = "A1", MachineId = "M1", CircuitName = "C1" });
            report.Frames.Add(new XstsFrameDetail
            { FrameHandle = "A2", MachineId = "M1", CircuitName = "C2" });
            report.Frames.Add(new XstsFrameDetail
            { FrameHandle = "A3", MachineId = "M2", CircuitName = "C1" });
            report.Issues.Add(new XstsFrameIssue
            {
                FrameNumber = 1, FrameHandle = "A1", MachineId = "M1",
                CircuitName = "C1", Description = "缺少回路：C3"
            });
            report.Issues.Add(new XstsFrameIssue
            {
                FrameNumber = 2, FrameHandle = "", MachineId = "",
                CircuitName = "", Description = "缺少机台ID和回路名称"
            });
            return report;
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
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Loaded,
                    new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(30);
            }
        }
    }
}
