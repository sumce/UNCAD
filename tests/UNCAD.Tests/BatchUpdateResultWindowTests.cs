using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows.Threading;
using UNCAD.Core.Fill;
using UNCAD.Core.Submission;
using UNCAD.Features.Fill;
using UNCAD.UI;
using Xunit;
using Sta = UNCAD.Tests.FillOrbitPreviewWindowTests.WpfStaRunner;

namespace UNCAD.Tests
{
    /// <summary>
    /// U1U 批量结果窗（D-042，2026-11-03）：结构渲染 + 机台行备注去重/BOQ 状态。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class BatchUpdateResultWindowTests
    {
        [Fact]
        public void InvalidReserveIssuesAreVisibleAndNotCountedAsZeroOrLow()
        {
            Sta.Run(() =>
            {
                var machine = new BatchUpdateMachineRow("M1") { Frames = 3 };
                foreach (string raw in new[] { "100001", "0", "80" })
                    machine.ReserveIssues.Add(BatchReserveReminderStage.Create(
                        "M1", "C1", "UP1", "H" + raw, raw));
                var invalid = machine.ReserveIssues[0];
                Assert.NotNull(invalid);
                Assert.Null(invalid.Millimeters);
                Assert.Equal("预留无效", invalid.Kind);
                Assert.Contains("100000", invalid.Message);
                var window = new BatchUpdateResultWindow(new[] { machine }, 1, 3, 3, 3, 0, 0, "");
                try
                {
                    Assert.Contains("零预留 1 框、偏低 1 框、无效 1 框", window.ReserveSummary.Text);
                    window.ReserveToggle.IsChecked = true;
                    window.SearchBox.Text = "预留无效";
                    Assert.Single(window.ReserveGrid.Items);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void NoMeasuredCableProducesNoIssueAndPlainTextLegacyNotesStillNeedAttention()
        {
            var plan = new BatchFillUpdatePlan
            {
                Reserve = null,
                Review = new FillReviewData { RequireDeviceReserveMinimum = true, DeviceReserveMm = "0" }
            };
            BatchReserveReminderStage.Append(new[] { plan });
            Assert.Null(plan.ReserveIssue);
            Sta.Run(() =>
            {
                var machine = new BatchUpdateMachineRow("M") { BoqStatus = "已生成" };
                machine.AddNote(DeviceReserveMinimum.BuildReminder(80d));
                var window = new BatchUpdateResultWindow(new[] { machine }, 1, 1, 1, 1, 1, 0, "");
                try
                {
                    window.OnlyIssuesCheck.IsChecked = true;
                    Assert.Single(window.RowsGrid.Items);
                    Assert.DoesNotContain("结果全部正常", window.NextStep);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void FailedBatchShowsRecoveryBeforeRetryAndCopiesAffectedTargetsOnly()
        {
            Sta.Run(() =>
            {
                var rows = new[] { new BatchUpdateMachineRow("M1"), new BatchUpdateMachineRow("M2") };
                string advice = FillBoqOutputStage.MarkFailedBatch(CadBoqOutcome.CadCommittedBoqUnsafe,
                    @"C:\out", rows, new[] { "M1" }, new HashSet<string> { "M1" },
                    Array.Empty<string>(), new HashSet<string>());
                var window = new BatchUpdateResultWindow(rows, 2, 2, 2, 2, 0, 0, @"C:\out",
                    "图纸已更新，但 BOQ 输出失败。部分文件未能安全恢复。", advice);
                try
                {
                    UiShell.AdaptWindowToWorkArea(window, new System.Windows.Rect(0, 0, 911, 485));
                    window.Show();
                    Pump(3);
                    Assert.Contains("图纸已更新", window.Heading);
                    Assert.DoesNotContain("批量完成", window.Heading);
                    Assert.Contains("先核对受影响文件与保留备份", window.FailureText.Text);
                    Assert.DoesNotContain("重跑 U1S", window.NextStep);
                    Assert.True(window.RowsGrid.ActualHeight >= 95);
                    string copy = null;
                    window.CopyText = text => copy = text;
                    window.CopyCurrentPage();
                    Assert.Contains(rows[0].BoqPath, copy);
                    Assert.Contains("跳过", copy);
                    Assert.DoesNotContain("M2.xlsx", copy);
                }
                finally { window.Close(); }
            });
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void ReserveDetailsRetainEveryFrameAndCopyOnlyFilteredRows(bool generated)
        {
            Sta.Run(() =>
            {
                var machine = new BatchUpdateMachineRow("M1")
                {
                    Frames = 3, BoqStatus = generated ? "已生成" : "跳过（回路不全）"
                };
                foreach (int i in Enumerable.Range(1, 3))
                    machine.ReserveIssues.Add(BatchReserveReminderStage.Create(
                        "M1", "同名回路", "UP" + i, "AB" + i, i == 3 ? "80" : "0"));
                Assert.Null(BatchReserveReminderStage.Create("M1", "正常", "UP4", "AB4", "100"));
                var window = new BatchUpdateResultWindow(new[] { machine }, 3, 3, 3, 3,
                    generated ? 1 : 0, 0, generated ? @"C:\out" : "");
                try
                {
                    UiShell.AdaptWindowToWorkArea(window, new System.Windows.Rect(0, 0, 911, 485));
                    window.Show();
                    Pump(3);
                    Assert.Contains(generated ? "已生成 1 份" : "已生成 0 份", window.ReserveSummary.Text);
                    Assert.Contains("1 台 3 框需核对", window.ReserveSummary.Text);
                    Assert.Contains("零预留 2 框、偏低 1 框", window.ReserveSummary.Text);
                    Assert.DoesNotContain("结果全部正常", window.NextStep);
                    window.OnlyIssuesCheck.IsChecked = true;
                    Assert.Single(window.RowsGrid.Items);
                    Assert.Contains("AB1", machine.NoteText);
                    Assert.Contains("AB2", machine.NoteText);
                    window.ReserveToggle.IsChecked = true;
                    Pump(2);
                    Assert.Contains("上游", System.Windows.Automation.AutomationProperties.GetName(window.SearchBox));
                    Assert.Equal(3, window.ReserveGrid.Items.Count);
                    Assert.True(window.ReserveGrid.ActualHeight >= 125);
                    string tsv = null;
                    window.CopyText = text => tsv = text;
                    window.CopyCurrentPage();
                    Assert.Contains("AB1", tsv);
                    Assert.Contains("AB2", tsv);
                    Assert.Contains("AB3", tsv);
                    window.SearchBox.Text = "UP2";
                    Assert.Single(window.ReserveGrid.Items);
                    window.CopyCurrentPage();
                    Assert.Contains("同名回路\tUP2\tAB2\t0\t零预留", tsv);
                    Assert.DoesNotContain("AB1", tsv);
                    Assert.DoesNotContain("AB3", tsv);
                    window.ReserveToggle.IsChecked = false;
                    Assert.Equal("搜索批量结果", System.Windows.Automation.AutomationProperties.GetName(window.SearchBox));
                    Assert.Single(window.RowsGrid.Items);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void ReserveLocationUsesClickedHandleAndNeverReusesAHiddenSelection()
        {
            Sta.Run(() =>
            {
                var machine = new BatchUpdateMachineRow("M1") { Frames = 2 };
                machine.ReserveIssues.Add(BatchReserveReminderStage.Create("M1", "动力", "UP1", "AB1", "0"));
                machine.ReserveIssues.Add(BatchReserveReminderStage.Create("M1", "动力", "UP2", "AB2", "80"));
                var handles = new List<string>();
                var window = new BatchUpdateResultWindow(new[] { machine }, 2, 6, 2, 4, 1, 0, "")
                {
                    LocateRequested = handle => { handles.Add(handle); return handle == "AB2"; }
                };
                try
                {
                    UiShell.AdaptWindowToWorkArea(window, new System.Windows.Rect(0, 0, 911, 485));
                    window.Show();
                    Assert.False(window.LocateButton.IsVisible);
                    window.ReserveToggle.IsChecked = true;
                    Pump(3);
                    window.ReserveGrid.SelectedIndex = 0;
                    Assert.True(window.LocateButton.IsVisible && window.LocateButton.IsEnabled);
                    var second = window.ReserveGrid.ItemContainerGenerator.ContainerFromIndex(1);
                    Assert.NotNull(second);
                    window.ReserveGrid.RaiseEvent(new System.Windows.Input.MouseButtonEventArgs(
                        System.Windows.Input.Mouse.PrimaryDevice, 0, System.Windows.Input.MouseButton.Left)
                    {
                        RoutedEvent = System.Windows.Controls.Control.MouseDoubleClickEvent,
                        Source = second
                    });
                    Assert.Equal("AB2", Assert.Single(handles));
                    Assert.Contains("已定位到图框 AB2", window.OutputFeedback.Text);
                    window.SearchBox.Text = "UP1";
                    Assert.False(window.LocateButton.IsEnabled);
                    window.LocateSelectedFrame();
                    Assert.Single(handles);
                    window.ReserveGrid.SelectedIndex = 0;
                    window.LocateButton.RaiseEvent(new System.Windows.RoutedEventArgs(
                        System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Assert.Equal(new[] { "AB2", "AB1" }, handles);
                    Assert.Contains("无法定位图框 AB1", window.OutputFeedback.Text);
                    Assert.Single(window.ReserveGrid.Items);
                    window.ReserveToggle.IsChecked = false;
                    Assert.False(window.LocateButton.IsVisible);
                    window.LocateSelectedFrame();
                    Assert.Equal(new[] { "AB2", "AB1" }, handles);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void Window_ListsMachineRowsWithBoqStatus()
        {
            Sta.Run(() =>
            {
                var rows = new List<BatchUpdateMachineRow>
                {
                    new BatchUpdateMachineRow("MTTSA01")
                    {
                        Frames = 3, TableRows = 12, AttributeValues = 60,
                        BoqStatus = "已生成",
                        BoqPath = @"C:\out\MTTSA01\[BOQ]MTTSA01.xlsx"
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
                window.Show();
                Pump(4);

                Assert.Equal(2, window.RowsGrid.Items.Count);
                // D-056：新增「回路」列（按身份键去重计数）。
                Assert.Equal(8, window.RowsGrid.Columns.Count);
                Assert.Contains("4 个图框 / 2 个机台", window.Heading);
                Assert.Contains("表格写入 16 行", window.SummaryText);
                Assert.Contains("BOQ 新建 1 / 覆盖 0", window.SummaryText);
                var incomplete = (BatchUpdateMachineRow)window.RowsGrid.Items[1];
                Assert.Equal("跳过（回路不全）", incomplete.BoqStatus);
                window.RowsGrid.SelectedIndex = -1;
                Assert.False(window.OpenSelectedFolderButton.IsEnabled);
                window.RowsGrid.SelectedIndex = 0;
                Assert.True(window.OpenSelectedFolderButton.IsEnabled);
                window.RowsGrid.SelectedIndex = 1;
                Assert.False(window.OpenSelectedFolderButton.IsEnabled);
                // A missing root must be reported in the result window, without launching Explorer.
                var emptyRoot = new BatchUpdateResultWindow(rows, 4, 16, 30, 80,
                    1, 0, "");
                try
                {
                    emptyRoot.OpenFolderButton.RaiseEvent(new System.Windows.RoutedEventArgs(
                        System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Assert.Equal(System.Windows.Visibility.Visible, emptyRoot.OutputFeedback.Visibility);
                    Assert.Contains("未设置输出目录", emptyRoot.OutputFeedback.Text);
                }
                finally { emptyRoot.Close(); }
                Assert.True(window.CloseButton.IsDefault);
                Assert.True(window.CloseButton.IsCancel);
                window.Close();
            });
        }

        [Fact]
        public void NoteText_DeduplicatesRepeatedFrameNotes()
        {
            var row = new BatchUpdateMachineRow("M-1");
            row.AddNote("存在未启用或不完整的统计类别，仅这些类别保留旧值。");
            row.AddNote("存在未启用或不完整的统计类别，仅这些类别保留旧值。");
            row.AddNote("Downstream 状态: OK");
            row.AddNote("  ");
            row.AddNote(null);

            Assert.Equal("存在未启用或不完整的统计类别，仅这些类别保留旧值。；Downstream 状态: OK",
                row.NoteText);
        }

        private static void Pump(int rounds)
        {
            for (var i = 0; i < rounds; i++)
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
                    new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
                Thread.Sleep(30);
            }
        }
    }
}
