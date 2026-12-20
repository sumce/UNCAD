using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using UNCAD.Core.Excel;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// 3.0 WPF 机台选择窗（D-038，P2 模式）：前缀优先相似建议（最多 8 个）、
    /// 精确命中即提交、回路列表/预览联动、无选择确认被拦。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class MachinePickerWindowTests
    {
        private static List<MachineRow> Rows()
            => new List<MachineRow>
            {
                new MachineRow
                {
                    Region = "LAB", MachineId = "M100", CircuitName = "设备A",
                    Cable = "ZB-YJVR-3*2.5", Dia = "25", Next = "插座盘",
                    Detail = "U220 1P3W 1P20A"
                },
                new MachineRow
                {
                    Region = "LAB", MachineId = "M100", CircuitName = "设备B",
                    Cable = "ZB-YJVR-5*6", Dia = "32", Next = "I-Line盘",
                    Detail = "N480 3P4W 3P100A"
                }
            };

        [Fact]
        public void SameNameCircuits_AreToldApartByTheUpstreamColumn()
        {
            // D-057：同机台两条同名回路（上游编号不同）——旧列表只有 设备/回路、
            // 盘柜类型、配电详情 三列，两行长得一模一样，要点中才在预览里看到 FR。
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var rows = new List<MachineRow>
                    {
                        new MachineRow
                        {
                            Region = "AMHS", MachineId = "MEDPC01", CircuitName = "AC Rack",
                            Fr = "3N-11B1A-PP-02", FacilitySwitch = "FS-A",
                            Next = "I-Line盘", Detail = "N480 3P4W 3P100A"
                        },
                        new MachineRow
                        {
                            Region = "AMHS", MachineId = "MEDPC01", CircuitName = "AC Rack",
                            Fr = "3N-31D2A-PP-03", FacilitySwitch = "FS-B",
                            Next = "I-Line盘", Detail = "N480 3P4W 3P100A"
                        }
                    };
                    var window = Window(
                        id => string.Equals(id, "MEDPC01", StringComparison.OrdinalIgnoreCase)
                            ? rows : new List<MachineRow>(),
                        machineIds: new[] { "MEDPC01" });
                    window.Show();
                    Pump(2);
                    window.MachineInput.Text = "MEDPC01";
                    Pump(2);
                    Assert.Equal("选中回路详情",
                        System.Windows.Automation.AutomationProperties.GetName(window.CircuitDetailBox));

                    Assert.Equal(5, window.CircuitGrid.Columns.Count);
                    Assert.Equal(26, window.CircuitGrid.RowHeight);
                    Assert.Equal(2, window.CircuitGrid.Items.Count);
                    var first = (MachinePickerWindow.CircuitRow)window.CircuitGrid.Items[0];
                    var second = (MachinePickerWindow.CircuitRow)window.CircuitGrid.Items[1];
                    Assert.Equal("AC Rack（上游 3N-11B1A-PP-02）", first.DisplayName);
                    Assert.Equal("AC Rack（上游 3N-31D2A-PP-03）", second.DisplayName);
                    Assert.Equal("FS-A", first.FacilitySwitch);
                    Assert.Equal("FS-B", second.FacilitySwitch);
                    Assert.Contains("同名回路", window.MachineSummary.Text);

                    // 筛选框认上游编号：直接筛出两条同名回路里的那一条。
                    window.CircuitFilterBox.Text = "PP-03";
                    Pump(2);
                    Assert.Equal(1, window.CircuitGrid.Items.Count);
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        private static MachinePickerWindow Window(
            Func<string, List<MachineRow>> lookup = null,
            Func<MachineRow, string> preview = null,
            IList<string> machineIds = null)
            => new MachinePickerWindow(
                machineIds ?? new[] { "M100", "M101", "M102", "M103", "M104",
                    "M105", "M106", "M107", "M108", "M109" },
                lookup ?? (id => new List<MachineRow>()),
                preview);

        [Fact]
        public void NormalizedMachineAliasesAndStaleSnapshot_AreHandledInPicker()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    bool stale = false;
                    var rows = new List<MachineRow>
                    {
                        new MachineRow { MachineId = "M 100", CircuitName = "设备 A", Fr = "PP-1" },
                        new MachineRow { MachineId = "M100", CircuitName = "设备A", Fr = "PP-2" }
                    };
                    var window = Window(id =>
                    {
                        if (stale) throw new MachineWorkbookSnapshotChangedException();
                        return rows;
                    }, machineIds: new[] { "M100" });
                    window.Show();
                    Pump(2);
                    window.MachineInput.Text = "M100";
                    Pump(2);
                    Assert.Equal(2, window.CircuitGrid.Items.Count);
                    Assert.True(window.ConfirmButton.IsEnabled);
                    Assert.Contains("上游 PP-1",
                        ((MachinePickerWindow.CircuitRow)window.CircuitGrid.Items[0]).DisplayName);
                    stale = true;
                    window.CommitMachine();
                    Assert.Empty(window.CircuitGrid.Items);
                    Assert.False(window.ConfirmButton.IsEnabled);
                    Assert.Contains("重新执行命令", window.MachineSummary.Text);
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
        public void Suggestions_PrefixFirstMaxEight_CommitOnExactMatch()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var window = Window(
                        id => string.Equals(id, "M100",
                            StringComparison.OrdinalIgnoreCase)
                                ? Rows() : new List<MachineRow>(),
                        row => row.CircuitName + " / " + row.Cable);
                    window.Show();
                    Pump(3);

                    window.MachineInput.Text = "M";
                    Pump(2);
                    Assert.Equal(System.Windows.Visibility.Visible,
                        window.MachineSuggest.Visibility);
                    Assert.Equal(8, window.MachineSuggest.Items.Count);
                    Assert.StartsWith("M100",
                        Convert.ToString(window.MachineSuggest.Items[0]));

                    // 精确命中 → 立即提交：回路加载、首行选中、确定可用。
                    window.MachineInput.Text = "M100";
                    Pump(2);
                    Assert.Equal(System.Windows.Visibility.Collapsed,
                        window.MachineSuggest.Visibility);
                    Assert.Equal(2, window.CircuitGrid.Items.Count);
                    Assert.Contains("共 2 个回路", window.MachineSummary.Text);
                    Assert.NotNull(window.Selected);
                    Assert.True(window.ConfirmButton.IsEnabled);
                    Assert.Equal("设备A / ZB-YJVR-3*2.5", window.PreviewBox.Text);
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
        public void CompactPicker_ShowsThirdCircuitAndPreviewAboveFooter()
        {
            ReviewUiTest.Run(() =>
            {
                var rows = Rows();
                rows.Add(new MachineRow { MachineId = "M100", CircuitName = "设备C" });
                var window = Window(id => rows, row => row.CircuitName);
                try
                {
                    ReviewUiTest.Show(window, 1.5);
                    window.MachineInput.Text = "M100";
                    window.CircuitGrid.SelectedIndex = 2;
                    window.LowerTabs.SelectedIndex = 1;
                    ReviewUiTest.Settle(window);
                    var row = Assert.IsType<System.Windows.Controls.DataGridRow>(
                        window.CircuitGrid.ItemContainerGenerator.ContainerFromIndex(2));
                    Assert.True(row.TranslatePoint(new System.Windows.Point(0, row.ActualHeight),
                        window.CircuitGrid).Y <= window.CircuitGrid.ActualHeight + 1);
                    Assert.True(window.PreviewBox.IsVisible);
                    Assert.True(window.PreviewBox.ActualHeight >= 46);
                    Assert.Contains("设备C", window.PreviewBox.Text);
                    Assert.True(window.PreviewBox.TranslatePoint(new System.Windows.Point(0,
                        window.PreviewBox.ActualHeight), window.ConfirmButton).Y <= 0);
                }
                finally { window.Close(); }
            });
        }

        [Fact]
        public void UnknownMachine_ShowsNotFoundSummary_AndKeepsConfirmDisabled()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    int lookups = 0;
                    var window = Window(id => { lookups++; return new List<MachineRow>(); });
                    window.Show();
                    Pump(3);

                    // 机台索引即可即时提示未命中，显式提交前不读取快照回路。
                    window.MachineInput.Text = "ZZZ9";
                    Pump(2);
                    Assert.Contains("未找到机台 ZZZ9", window.MachineSummary.Text);
                    Assert.Equal(0, lookups);
                    Assert.False(window.ConfirmButton.IsEnabled);
                    window.CommitMachineForTest("ZZZ9");
                    Pump(2);
                    Assert.Equal(1, lookups);
                    Assert.Contains("未找到机台 ZZZ9", window.MachineSummary.Text);
                    Assert.Empty(window.CircuitGrid.Items);
                    Assert.False(window.ConfirmButton.IsEnabled);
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
        public void CircuitSelection_UpdatesPreviewAndSelected()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var window = Window(
                        id => string.Equals(id, "M100",
                            StringComparison.OrdinalIgnoreCase)
                            ? Rows() : new List<MachineRow>(),
                        row => row.CircuitName + " / " + row.Cable);
                    window.Show();
                    Pump(3);

                    window.CommitMachineForTest("M100");
                    Pump(2);
                    window.CircuitGrid.SelectedIndex = 1;
                    Pump(2);
                    Assert.Equal("设备B", window.Selected.CircuitName);
                    Assert.Equal("设备B / ZB-YJVR-5*6", window.PreviewBox.Text);
                    Assert.Contains("N480 3P4W 3P100A", window.CircuitDetailBox.Text);
                    Assert.True(window.ConfirmButton.IsEnabled);

                    Click(window.ConfirmButton);
                    Pump(2);
                    Assert.True(window.Confirmed);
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
        public void Confirm_WithoutSelection_ShowsWarningInsteadOfClosing()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var window = Window();
                    window.Show();
                    Pump(3);

                    Click(window.ConfirmButton);
                    Pump(2);
                    Assert.False(window.Confirmed);
                    Assert.True(window.WarningBar.IsOpen);
                    Assert.Contains("请先在列表中选择", window.WarningBar.Message);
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
        public void ChangedMachine_ClearsOldSelectionAndPreview_UntilTheNextExactMatch()
        {
            ReviewUiTest.Run(() =>
            {
                var window = Window(id => id == "M101"
                    ? new List<MachineRow> { new MachineRow { MachineId = id, CircuitName = "新回路" } }
                    : Rows(), row => row.MachineId + row.CircuitName);
                try
                {
                    ReviewUiTest.Show(window);
                    foreach (string invalid in new[] { "M999", "", "M10" })
                    {
                        window.MachineInput.Text = "M100";
                        window.CircuitGrid.SelectedIndex = 1;
                        Assert.Equal("设备B", window.Selected.CircuitName);
                        window.MachineInput.Text = "m 100";
                        Assert.Equal("设备B", window.Selected.CircuitName);
                        window.MachineInput.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                            System.Windows.Input.Keyboard.PrimaryDevice,
                            System.Windows.PresentationSource.FromVisual(window), 0, System.Windows.Input.Key.Enter)
                        { RoutedEvent = System.Windows.Input.Keyboard.KeyDownEvent });
                        Assert.Equal("设备B", window.Selected.CircuitName);
                        window.MachineInput.Text = invalid;
                        Assert.False(window.ConfirmButton.IsEnabled);
                        Assert.Null(window.Selected);
                        Assert.Empty(window.CircuitGrid.Items);
                        Assert.DoesNotContain("M100", window.MachineSummary.Text);
                        Assert.DoesNotContain("M100", window.PreviewBox.Text);
                        Click(window.ConfirmButton);
                        Assert.False(window.Confirmed);
                    }
                    window.MachineInput.Text = "M101";
                    Assert.Equal("M101", window.Selected.MachineId);
                    Assert.True(window.ConfirmButton.IsEnabled);
                    Click(window.ConfirmButton);
                    Assert.True(window.Confirmed);
                }
                finally { if (window.IsVisible) window.Close(); }
            });
        }

        [Fact]
        public void EmptyMachineId_ResetsToPrompt()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    var window = Window();
                    window.Show();
                    Pump(3);

                    window.MachineInput.Text = "M10";
                    Pump(2);
                    window.MachineInput.Clear();
                    Pump(2);
                    Assert.Equal("请输入机台 ID", window.MachineSummary.Text);
                    Assert.Equal(System.Windows.Visibility.Collapsed,
                        window.MachineSuggest.Visibility);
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
            button.RaiseEvent(new System.Windows.RoutedEventArgs(
                System.Windows.Controls.Primitives.ButtonBase.ClickEvent, button));
        }

        private static void Pump(int rounds)
        {
            for (var i = 0; i < rounds; i++)
            {
                var frame = new System.Windows.Threading.DispatcherFrame();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Loaded,
                    new Action(() => frame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                System.Threading.Thread.Sleep(30);
            }
        }
    }

    internal static class MachinePickerWindowTestExtensions
    {
        /// <summary>测试辅助：直接设置机台输入并提交（等价于用户回车选中）。</summary>
        internal static void CommitMachineForTest(this MachinePickerWindow window,
            string machineId)
        {
            window.MachineInput.Text = machineId;
            window.CommitMachine();
        }
    }
}
