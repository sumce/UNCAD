using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// 3.0 WPF 设备内预留窗（D-038，P3 模式）：逐行输入、统一值快捷填充、
    /// 权威校验在“确定”按钮（无头环境不依赖任何单元格事件）。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class DeviceReserveWindowTests
    {
        [Fact]
        public void Window_ShowsOneEditableRowPerFrame()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var rows = Enumerable.Range(1, 6).Select(index =>
                        new DeviceReserveRow("M-" + index, "设备" + index)).ToList();
                    var window = new DeviceReserveWindow(rows);
                    window.Show();
                    Pump(4);

                    Assert.Equal(6, window.ReserveGrid.Items.Count);
                    Assert.Contains(window.ReserveGrid.Columns,
                        column => Equals("上游编号", column.Header) && column.IsReadOnly);
                    Assert.Equal(6, window.ReserveGrid.Columns.Count);
                    // 只有“设备内预留”列可编辑，其余五列只读。
                    Assert.Equal(5, window.ReserveGrid.Columns.Count(c => c.IsReadOnly));
                    Assert.Equal(1, window.ReserveGrid.Columns.Count(c => !c.IsReadOnly));
                    Assert.All(rows, row => Assert.Equal("0", row.ReserveMm));
                    Assert.True(window.Resources.MergedDictionaries.Count >= 2,
                        "Fluent 主题必须按窗口合并");
                    Assert.True(window.ConfirmButton.IsDefault);
                    Assert.True(window.CancelButton.IsCancel);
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
        public void ApplyAll_FillsEveryRowAndKeepsPerRowValues()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var rows = new List<DeviceReserveRow>
                    {
                        new DeviceReserveRow("M-1", "注塑机"),
                        new DeviceReserveRow("M-2", "模温机"),
                        new DeviceReserveRow("M-3", "组装线")
                    };
                    var window = new DeviceReserveWindow(rows);
                    window.Show();
                    Pump(3);

                    window.UniformBox.Text = "2000";
                    Click(window.ApplyAllButton);
                    Pump(2);
                    Assert.All(rows, row => Assert.Equal("2000", row.ReserveMm));
                    Assert.False(window.MinReserveBar.IsOpen);

                    // 应用后仍可逐行覆盖。
                    rows[2].ReserveMm = "500";
                    Assert.Equal("2000", rows[0].ReserveMm);
                    Assert.Equal("500", rows[2].ReserveMm);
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
        public void InvalidInput_BlocksConfirmUntilFixed()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var rows = new List<DeviceReserveRow>
                    {
                        new DeviceReserveRow("M-1", "注塑机"),
                        new DeviceReserveRow("M-2", "模温机")
                    };
                    var window = new DeviceReserveWindow(rows);
                    window.Show();
                    Pump(3);

                    rows[1].ReserveMm = "abc";
                    Click(window.ConfirmButton);
                    Pump(2);
                    Assert.False(window.Confirmed, "坏值不得通过确认");
                    Assert.True(window.ErrorBar.IsOpen, "必须给出可见错误");
                    Assert.Contains("M-2", window.ErrorBar.Message);

                    rows[1].ReserveMm = "1500";
                    Click(window.ConfirmButton);
                    Pump(2);
                    Assert.True(window.Confirmed);
                    Assert.Equal(1500d, window.ReserveMillimeters(1));
                    Assert.Equal(0d, window.ReserveMillimeters(0));
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        [Theory]
        [InlineData("", null)]
        [InlineData("0", null)]
        [InlineData("2500.5", null)]
        [InlineData("100000", null)]
        [InlineData("-1", "必须是 0~100000 的毫米数。")]
        [InlineData("100001", "必须是 0~100000 的毫米数。")]
        [InlineData("abc", "必须是 0~100000 的毫米数。")]
        public void ReserveError_FollowsFieldRange(string input, string expected)
        {
            Assert.Equal(expected, DeviceReserveWindow.ReserveError(input));
        }

        [Fact]
        public void CopiedFramePrefill_RowStartsAtHintWithSourceNote()
        {
            // D-052-B：复制图框的行用源框 CABLE_INFO 解析值预填并带来源标注；
            // 常规行（无预填）保持默认 0、备注为空。
            var prefilled = new DeviceReserveRow("M-1", "注塑机", "3000",
                "复制源预填，请核对");
            var plain = new DeviceReserveRow("M-2", "模温机");
            var blankHint = new DeviceReserveRow("M-3", "组装线", "   ", "x");
            Assert.Equal("3000", prefilled.ReserveMm);
            Assert.Equal("复制源预填，请核对", prefilled.Note);
            Assert.Equal("0", plain.ReserveMm);
            Assert.Equal("", plain.Note);
            Assert.Equal("0", blankHint.ReserveMm);
        }

        [Fact]
        public void BelowMinimumReserve_ShowsWarningAndClearsAt100()
        {
            // 2026-12-08 用户口径：设备内预留最少 100mm；留空按 0，低于最少值
            // 的行在窗口里黄字点名；只提醒、不阻止确认。
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var rows = new List<DeviceReserveRow>
                    {
                        new DeviceReserveRow("M-1", "注塑机"),
                        new DeviceReserveRow("M-2", "模温机")
                    };
                    var window = new DeviceReserveWindow(rows);
                    window.Show();
                    Pump(3);

                    Assert.True(window.MinReserveBar.IsOpen);
                    Assert.Contains("2 行", window.MinReserveBar.Message);
                    Assert.Contains("100mm", window.MinReserveBar.Message);
                    Assert.Contains("100mm", window.Heading);

                    rows[0].ReserveMm = "50";
                    rows[1].ReserveMm = " ";
                    Assert.False(rows[0].IsZero);
                    Assert.True(rows[1].IsZero);
                    Assert.Contains("1 行设备内预留为 0", window.MinReserveBar.Message);
                    Assert.Contains("1 行已填写", window.MinReserveBar.Message);

                    rows[0].ReserveMm = "100";
                    Pump(2);
                    Assert.True(window.MinReserveBar.IsOpen);
                    Assert.Contains("1 行", window.MinReserveBar.Message);

                    rows[1].ReserveMm = "100";
                    Pump(2);
                    Assert.False(window.MinReserveBar.IsOpen);
                    Assert.Equal("", window.MinReserveBar.Message);

                    // 低于最少值仍可确认（提醒不阻止写入）。
                    rows[0].ReserveMm = "50";
                    Click(window.ConfirmButton);
                    Pump(2);
                    Assert.True(window.Confirmed);
                    Assert.Equal(50d, window.ReserveMillimeters(0));
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        private static void Click(System.Windows.Controls.Primitives.ButtonBase button)
        {
            Assert.NotNull(button);
            button.RaiseEvent(new RoutedEventArgs(
                System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));
        }

        private static void Pump(int rounds)
        {
            for (var i = 0; i < rounds; i++)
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
