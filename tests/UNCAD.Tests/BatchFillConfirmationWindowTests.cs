using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using UNCAD.UI;
using UNCAD.Core.Fill;
using UNCAD.Core.QuickLine;
using Xunit;
using Sta = UNCAD.Tests.FillOrbitPreviewWindowTests.WpfStaRunner;

namespace UNCAD.Tests
{
    /// <summary>
    /// 3.0 WPF 批量确认窗（D-038 首个迁移窗体）：结构、数据、主题与
    /// 确认/取消路径。无头环境用 STA 线程 + Dispatcher 泵驱动布局。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class BatchFillConfirmationWindowTests
    {
        [Fact]
        public void EmptyPlanCountsOnlyOccupiedRowsFromTheConfiguredSixColumnRange()
        {
            string Cell(int row, int column)
            {
                if (row == 0 || row == 3) return "范围外";
                if (row == 1 && column >= 4) return "手填内容";
                return column == 6 ? "第七列" : " ";
            }
            Assert.Equal(1, TableClearPolicy.CountOccupiedRows(1, 4, 2, Cell));
            Assert.Equal(0, TableClearPolicy.CountOccupiedRows(2, 4, 1, Cell));
            Assert.Equal(2, TableClearPolicy.CountOccupiedRows(1, 4, 99, Cell));
            Assert.Equal(0, TableClearPolicy.CountOccupiedRows(-1, 4, 1, Cell));
        }

        [Fact]
        public void ClearingOldRowsRequiresSeparateAcknowledgementAndDoesNotChangeBatchScope()
        {
            Sta.Run(() =>
            {
                var rows = new[]
                {
                    new BatchFillConfirmationRow("A", "M1", "同名回路", "", 2, upstreamId: "U1"),
                    new BatchFillConfirmationRow("B", "M1", "同名回路", "", 0, upstreamId: "U2",
                        rowsToClear: 3, boqPlan: "计划生成部分 BOQ", reserveMm: "80"),
                    new BatchFillConfirmationRow("C", "M2", "空表", "", 0),
                    new BatchFillConfirmationRow("D", "M2", "手填", "", 0, rowsToClear: 1)
                };
                var window = new BatchFillConfirmationWindow(rows,
                    new Dictionary<string, QuickLineOrbitPreviewModel> { ["B"] = null });
                try
                {
                    UiShell.AdaptWindowToWorkArea(window, new Rect(0, 0, 911, 485));
                    window.Show();
                    Pump(3);
                    Assert.Contains("2 个图框", window.ClearSummary.Text);
                    Assert.Contains("4 行", window.ClearSummary.Text);
                    Assert.False(window.ConfirmButton.IsEnabled);
                    Assert.True(window.CancelButton.IsDefault);
                    Click(window.ConfirmButton);
                    Assert.False(window.Confirmed);
                    Assert.Equal(Visibility.Visible, window.PreviewToggle.Visibility);
                    Assert.True(window.BatchGrid.ActualHeight >= 120);
                    Assert.True(window.BatchGrid.ActualWidth > 590);
                    window.ClearOnlyToggle.IsChecked = true;
                    Assert.Equal(new[] { "B", "D" }, window.BatchGrid.Items.Cast<BatchFillConfirmationRow>()
                        .Select(row => row.FrameHandle));
                    Assert.Equal("清空 3 行", rows[1].RowsDisplay);
                    Assert.Contains("上游 U2", window.BuildReviewSummary());
                    Assert.Contains("设备预留 80mm", window.BuildReviewSummary());
                    Assert.Contains("计划生成部分 BOQ", window.BuildReviewSummary());
                    Assert.Contains("图框 C", window.BuildReviewSummary());
                    window.PreviewToggle.IsChecked = true;
                    Assert.Equal(Visibility.Visible, window.PreviewHost.Visibility);
                    window.PreviewToggle.IsChecked = false;
                    Assert.Same(rows[1], window.BatchGrid.SelectedItem);
                    window.ClearAcknowledged.IsChecked = true;
                    Assert.True(window.ConfirmButton.IsEnabled);
                    Assert.Contains("全部 4 框", window.ConfirmButton.Content.ToString());
                    Click(window.ConfirmButton);
                    Assert.True(window.Confirmed);
                }
                finally { window.Close(); }
                var cancel = new BatchFillConfirmationWindow(rows);
                cancel.Show();
                Pump(2);
                Click(cancel.CancelButton);
                Assert.False(cancel.Confirmed);
                var blank = new BatchFillConfirmationWindow(new[] { rows[2] });
                try
                {
                    Assert.Equal(Visibility.Collapsed, blank.ClearStrip.Visibility);
                    Assert.True(blank.ConfirmButton.IsEnabled);
                    Assert.True(blank.ConfirmButton.IsDefault);
                }
                finally { blank.Close(); }
            });
        }

        [Fact]
        public void Window_ShowsEveryFrameWithFluentThemeAndExplicitButtons()
        {
            Sta.Run(() =>
            {
                var rows = Enumerable.Range(1, 54).Select(index =>
                    new BatchFillConfirmationRow("H" + index, "M" + index,
                        "设备" + index, index % 2 == 0 ? "有" : "无", index + 1))
                    .ToList();
                var window = new BatchFillConfirmationWindow(rows);
                window.Show();
                Pump(5);

                // 主题按窗口合并（D-038：绝不进 Application 级资源）。
                Assert.True(window.Resources.MergedDictionaries.Count >= 2,
                    "Fluent 主题字典必须按窗口合并");

                Assert.Equal(54, window.BatchGrid.Items.Count);
                // 3.3.0（D-054 特性②）「连通性」；D-056 新增「上游编号」「厂务开关」；
                // 3.8.x 新增「领线(m)」「领线偏差」。
                Assert.Equal(10, window.BatchGrid.Columns.Count);
                Assert.Equal("M1",
                    ((BatchFillConfirmationRow)window.BatchGrid.Items[0]).MachineId);
                Assert.Equal("确认更新", window.ConfirmButton.Content);
                Assert.True(window.ConfirmButton.IsDefault, "确认必须是默认按钮（Enter 触发）");
                Assert.True(window.CancelButton.IsCancel, "取消必须是取消按钮（Esc 触发）");
                Assert.True(window.ActualWidth >= 940);
                Assert.True(window.ActualHeight >= 600);
                Assert.False(window.Confirmed);
                window.Close();
            });
        }

        [Fact]
        public void ConfirmButton_SetsConfirmed_AndCancelKeepsItFalse()
        {
            Sta.Run(() =>
            {
                var window = new BatchFillConfirmationWindow(new List<BatchFillConfirmationRow>
                {
                    new BatchFillConfirmationRow("3A5F", "M-2F-01", "注塑机", "Running", 42)
                });
                window.Show();
                Pump(3);

                Click(window.ConfirmButton);
                Pump(3);
                Assert.True(window.Confirmed);

                var cancelWindow = new BatchFillConfirmationWindow(
                    new List<BatchFillConfirmationRow>());
                cancelWindow.Show();
                Pump(3);
                Click(cancelWindow.CancelButton);
                Pump(3);
                Assert.False(cancelWindow.Confirmed);
            });
        }

        private static void Click(System.Windows.Controls.Primitives.ButtonBase button)
        {
            // Wpf.Ui 的 Button 不是原生 Button，AutomationPeer 不认；
            // 直接抬 ClickEvent 路由事件，与用户点击走同一条处理链。
            Assert.NotNull(button);
            button.RaiseEvent(new RoutedEventArgs(
                System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));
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
