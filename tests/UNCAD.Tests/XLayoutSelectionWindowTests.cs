using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Geometry;
using UNCAD.UI;
using Xunit;
using Xunit.Abstractions;

namespace UNCAD.Tests
{
    /// <summary>
    /// 3.0 WPF XLAYOUT 选择窗（D-038，P2 模式）：两级树、复选框联动、
    /// 筛选只作用于可见项、空选择不得确认。
    /// #46：搜索只过滤显示；打开默认不勾选；勾选跨搜索保留；确定以全部已勾选为准。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class XLayoutSelectionWindowTests
    {
        private readonly ITestOutputHelper _output;

        public XLayoutSelectionWindowTests(ITestOutputHelper output) => _output = output;

        [Theory]
        [InlineData(640, 500)]
        [InlineData(840, 700)]
        public void MatrixMode_RestoresReadableChoiceAndKeepsFilteredSelection(int width, int height)
        {
            RunSta(() =>
            {
                var items = Items();
                var window = new XLayoutSelectionWindow(items, XLayoutArrangeMode.MachineByUpstream)
                {
                    Width = width, Height = height, ShowActivated = false, ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual, Left = -4000, Top = -3000
                };
                window.Show();
                try
                {
                    Pump(2);
                    var box = window.ArrangeModeBox;
                    Assert.Equal(new[] { XLayoutArrangeMode.MachineReadiness, XLayoutArrangeMode.MachineIdOrder,
                            XLayoutArrangeMode.Upstream, XLayoutArrangeMode.MachineByUpstream },
                        box.Items.Cast<ComboBoxItem>().Select(i => (XLayoutArrangeMode)i.Tag));
                    Assert.Equal(XLayoutArrangeMode.MachineByUpstream, window.ArrangeMode);
                    var current = Assert.IsType<ComboBoxItem>(box.SelectedItem);
                    Assert.Equal("XY · 机台行 × 上游列", current.Content);
                    var label = new TextBlock { Text = (string)current.Content, FontFamily = box.FontFamily,
                        FontWeight = box.FontWeight, FontSize = box.FontSize };
                    label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    Assert.True(label.DesiredSize.Width + 48 <= box.ActualWidth, "方案名称与下拉箭头需完整显示");
                    Assert.True(window.MatrixHint.IsVisible);
                    Assert.Contains("同一列", window.MatrixHint.Text);
                    Assert.Contains("留空", window.MatrixHint.Text);
                    Assert.Contains("同格多图并排", window.MatrixHint.Text);
                    Assert.Equal(window.MatrixHint.Text, AutomationProperties.GetHelpText(box));
                    Assert.True(window.Tree.ActualHeight >= 60, "小窗口必须保留可操作的回路列表");

                    window.Roots[0].Children[0].IsChecked = true;
                    window.ApplyFilter("MQBAN03");
                    box.SelectedIndex = 2;
                    Assert.Equal(XLayoutArrangeMode.Upstream, window.ArrangeMode);
                    Assert.Equal(Visibility.Collapsed, window.MatrixHint.Visibility);
                    Assert.DoesNotContain("同一列", AutomationProperties.GetHelpText(box));
                    box.SelectedIndex = 3;
                    Assert.Equal(Visibility.Visible, window.MatrixHint.Visibility);
                    Assert.Equal(2, window.VisibleCircuitCount);
                    Assert.Same(items[0], Assert.Single(window.ComputeSelectedItems()));
                    Click(window.ConfirmButton);
                    Assert.True(window.Confirmed);
                    Assert.Equal(XLayoutArrangeMode.MachineByUpstream, window.ArrangeMode);
                    Assert.Same(items[0], Assert.Single(window.SelectedItems));
                }
                finally { if (window.IsVisible) CloseAfterRendering(window); }
            });
        }

        [Fact]
        public void Window_OpensWithNothingChecked_AndSearchDoesNotAutoCheck()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(3);

                // #46：打开窗口默认不勾选任何回路（不再预勾选全部）。
                Assert.Equal(XLayoutArrangeMode.MachineReadiness, window.ArrangeMode);
                Assert.Equal(Visibility.Collapsed, window.MatrixHint.Visibility);
                Assert.Empty(window.ComputeSelectedItems());
                Assert.Equal(3, window.Roots.Count);
                Assert.Equal(2, window.Roots[0].Children.Count);
                Assert.All(window.Roots, node => Assert.False(node.IsChecked));
                Assert.All(window.Roots.SelectMany(MachineAndCircuits),
                    node => Assert.False(node.IsChecked));
                Assert.Contains("尚未勾选", window.SelectionCountText.Text,
                    StringComparison.Ordinal);
                Assert.Contains("5", window.SelectionCountText.Text, StringComparison.Ordinal);

                // 搜索只过滤显示：命中项不会因为被搜索到而自动勾选。
                window.ApplyFilter("MQBAN03");
                Assert.Equal(2, window.VisibleCircuitCount);
                Assert.Empty(window.ComputeSelectedItems());
                Assert.All(window.Roots[0].Children, node => Assert.False(node.IsChecked));

                Assert.Contains("MQBAN03", window.Roots[0].Header, StringComparison.Ordinal);
                Assert.Contains("2 个回路", window.Roots[0].Header, StringComparison.Ordinal);
                Assert.True(window.Resources.MergedDictionaries.Count >= 2,
                    "Fluent 主题字典必须按窗口合并");
                Assert.True(window.ConfirmButton.IsDefault);
                Assert.True(window.CancelButton.IsCancel);
                window.Close();
            });
        }

        [Fact]
        public void Filter_NarrowsVisibleCircuitsAndSelection()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);

                window.ApplyFilter("MQBAN03");
                Assert.Equal(2, window.VisibleCircuitCount);
                // 未勾选时只过滤显示，不产生排版选择。
                Assert.Empty(window.ComputeSelectedItems());
                Assert.Single(window.Roots);

                // 手动勾选可见的两条。
                window.SetVisibleChecked(true);
                Assert.Equal(2, window.ComputeSelectedItems().Count);

                window.ApplyFilter("mqban03 电脑");
                // 两个电脑插座都命中（机台ID 与回路名都参与匹配）。
                Assert.Equal(2, window.VisibleCircuitCount);
                Assert.Equal(2, window.ComputeSelectedItems().Count);

                window.ApplyFilter("电脑插座1");
                // #46：当前只显示一条，但已勾选的两条都保留在排版范围内。
                Assert.Single(window.Roots[0].Children);
                Assert.Equal(2, window.ComputeSelectedItems().Count);

                window.ApplyFilter("不存在");
                Assert.Equal(0, window.VisibleCircuitCount);
                // 搜索无结果不清掉勾选。
                Assert.Equal(2, window.ComputeSelectedItems().Count);
                // 空结果给一个提示节点（不可勾选），避免用户以为窗口坏了。
                XLayoutSelectionNode hint = Assert.Single(window.Roots);
                Assert.True(hint.IsPlaceholder);
                Assert.False(hint.ShowCheckBox);
                Assert.Contains("没有匹配", hint.Header, StringComparison.Ordinal);
                window.Close();
            });
        }

        [Fact]
        public void Checkboxes_OnlyAffectVisibleCircuitsAndSurviveFilterChanges()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);

                // 先全部取消，再只在"电脑"筛选下勾选：清空筛选后其它回路不应回来。
                window.SetVisibleChecked(false);
                Assert.Empty(window.ComputeSelectedItems());

                window.ApplyFilter("电脑");
                Assert.Equal(2, window.VisibleCircuitCount);
                window.SetVisibleChecked(true);
                Assert.Equal(2, window.ComputeSelectedItems().Count);

                window.ApplyFilter("");
                Assert.Equal(2, window.ComputeSelectedItems().Count);
                Assert.Equal(2, window.Roots.Sum(root => root.Children.Count(node => node.IsChecked)));
                window.Close();
            });
        }

        [Fact]
        public void MachineNodeCheckStateFollowsItsCircuits()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);

                XLayoutSelectionNode machine = window.Roots[0];
                Assert.False(machine.IsChecked);
                machine.IsChecked = true;
                Assert.All(machine.Children, node => Assert.True(node.IsChecked));
                Assert.Equal(2, window.ComputeSelectedItems().Count);

                machine.Children[0].IsChecked = false;
                Assert.False(machine.IsChecked);
                Assert.Single(window.ComputeSelectedItems());

                // 另一台机台整体勾选：共 1 + 2 = 3 条。
                window.Roots[1].IsChecked = true;
                Assert.Equal(3, window.ComputeSelectedItems().Count);
                window.Close();
            });
        }

        [Fact]
        public void Confirm_BlocksEmptySelectionAndPublishesSelectedItems()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);

                window.SetVisibleChecked(false);
                Click(window.ConfirmButton);
                Pump(2);
                Assert.False(window.Confirmed, "空选择不得确认");
                Assert.True(window.WarningBar.IsOpen);
                Assert.Contains("至少勾选一个回路", window.WarningBar.Message,
                    StringComparison.Ordinal);

                window.ApplyFilter("电脑插座1");
                window.SetVisibleChecked(true);
                Click(window.ConfirmButton);
                Pump(2);
                Assert.True(window.Confirmed);
                Assert.Single(window.SelectedItems);
                Assert.Equal("电脑插座1", window.SelectedItems[0].DeviceName);
                window.Close();
            });
        }

        [Fact]
        public void DuplicateFrames_UncheckOneLeaf_LeavesTheOtherSelected()
        {
            RunSta(() =>
            {
                // 同机台同回路的重复图框（XLAYOUT 明确支持）必须各自映射各自的
                // 图框：旧实现按 MachineId+DeviceName 反查，两个叶子共享第一个
                // item，取消勾选永远清不掉第二个（2026-11-04 回归）。
                var window = new XLayoutSelectionWindow(new[]
                {
                    Item("MQBAN01", "电脑插座1", 0),
                    Item("MQBAN01", "电脑插座1", 1)
                });
                window.Show();
                Pump(2);

                window.SetVisibleChecked(true);
                Assert.Equal(2, window.ComputeSelectedItems().Count);
                var circuits = window.Roots[0].Children;
                Assert.Equal(2, circuits.Count);

                circuits[0].IsChecked = false;
                var remaining = window.ComputeSelectedItems();
                Assert.Single(remaining);
                Assert.Equal("h1", remaining[0].Handle);

                circuits[1].IsChecked = false;
                Assert.Empty(window.ComputeSelectedItems());

                // “全不选/全选”按钮走可见项集合路径，重复图框同样必须清干净。
                window.SetVisibleChecked(true);
                Assert.Equal(2, window.ComputeSelectedItems().Count);
                window.SetVisibleChecked(false);
                Assert.Empty(window.ComputeSelectedItems());

                Click(window.ConfirmButton);
                Pump(2);
                Assert.False(window.Confirmed, "空选择不得确认");
                window.Close();
            });
        }

        [Fact]
        public void UncheckingOneCircuit_KeepsItsSiblingsSelected()
        {
            RunSta(() =>
            {
                // 取消一个回路不许机台级联连带取消兄弟回路（机台分支只应响应
                // 用户直接点机台复选框；自动回同步必须抑制级联，2026-11-04）。
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);

                window.SetVisibleChecked(true);
                Assert.Equal(5, window.ComputeSelectedItems().Count);
                window.Roots[0].Children[0].IsChecked = false;
                var remaining = window.ComputeSelectedItems();
                Assert.Equal(4, remaining.Count);
                Assert.Contains(remaining, item => item.DeviceName == "回路B");
                Assert.False(window.Roots[0].IsChecked,
                    "机台节点应如实反映部分选择");
                window.Close();
            });
        }

        [Fact]
        public void Region_NarrowsTreeSelection_AndCombinesWithKeywordFilter()
        {
            RunSta(() =>
            {
                var region = new Dictionary<string, string>(
                    UNCAD.Core.Text.IdentityTextNormalizer.Comparer)
                {
                    ["M651"] = "AMHS",
                    ["PSPM651"] = "Litho",
                    ["OHVC-M651"] = "Metal"
                };
                var window = new XLayoutSelectionWindow(RegionItems(),
                    Core.Dwg.XLayoutArrangeMode.MachineReadiness, region);
                window.Show();
                Pump(2);

                // 全部区域：三台都在，节点标题带区域前缀。
                Assert.Equal(3, window.Roots.Count);
                Assert.Contains("AMHS · M651", window.Roots[0].Header,
                    StringComparison.Ordinal);

                // 选 AMHS：只剩 M651，其余（含同号双胞胎）整组隐藏。
                window.ApplyRegion("AMHS");
                Assert.Single(window.Roots);
                Assert.Equal("M651", window.Roots[0].MachineId);
                Assert.Empty(window.ComputeSelectedItems());
                window.SetVisibleChecked(true);
                Assert.Equal(2, window.ComputeSelectedItems().Count);

                // 区域 + 关键词 AND：AMHS 里再按回路名筛（已勾选两条都保留）。
                window.ApplyFilter("RCM");
                Assert.Single(window.Roots[0].Children);
                Assert.Equal(2, window.ComputeSelectedItems().Count);
                Assert.Contains("1 个已勾选回路不在当前筛选中",
                    window.SelectionCountText.Text, StringComparison.Ordinal);

                // 换 Litho：PSPM651 出现，M651 隐藏。
                window.ApplyFilter("");
                window.ApplyRegion("Litho");
                Assert.Single(window.Roots);
                Assert.Equal("PSPM651", window.Roots[0].MachineId);
                window.Close();
            });
        }

        [Fact]
        public void Region_WithoutRegionData_HidesComboBoxAndKeepsLegacyBehaviour()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(RegionItems());
                window.Show();
                Pump(2);

                // 没传区域映射：下拉隐藏（不可用），全部机台可见。
                Assert.Equal(System.Windows.Visibility.Collapsed,
                    window.RegionBox.Visibility);
                Assert.Empty(window.RegionBox.Items);
                Assert.Equal(3, window.Roots.Count);
                Assert.DoesNotContain("·", window.Roots[0].Header, StringComparison.Ordinal);
                window.Close();
            });
        }

        [Fact]
        public void ImportedFilter_PrechecksMatchesAndUnchecksTheRest()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);
                var list = new XLayoutFilterList(new[]
                {
                    new XLayoutFilterEntry("MQBAN01", "回路A"),
                    new XLayoutFilterEntry("MQIMA02", ""),   // 机台级：整台命中
                    new XLayoutFilterEntry("M999", "Ghost")  // 图上没有
                }, "list.csv");

                window.ApplyImportedList(list);
                Pump(2);

                Assert.Same(list, window.ImportedFilter);
                // D-055 预勾选语义：命中=勾选，其余取消；清单不是硬过滤。
                string[] selected = window.ComputeSelectedItems()
                    .Select(item => item.MachineId + "/" + item.DeviceName)
                    .OrderBy(text => text, StringComparer.Ordinal).ToArray();
                Assert.Equal(new[] { "MQBAN01/回路A", "MQIMA02/主机" }, selected);
                // XL-009：选择窗只能核对本次选择范围，措辞不能声称全图找不到。
                Assert.Contains("本次选择范围未找到 1", window.WarningBar.Message,
                    StringComparison.Ordinal);
                Assert.Contains("M999", window.WarningBar.Message,
                    StringComparison.Ordinal);
                Assert.Contains("预勾选", window.WarningBar.Message,
                    StringComparison.Ordinal);
                window.Close();
            });
        }

        [Fact]
        public void ReimportingList_ReplacesChecks_AcrossMultipleImports()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);
                var first = new XLayoutFilterList(new[]
                {
                    new XLayoutFilterEntry("MQBAN01", "回路A")
                }, "first.csv");
                var second = new XLayoutFilterList(new[]
                {
                    new XLayoutFilterEntry("MQIMA02", "主机")
                }, "second.csv");

                window.ApplyImportedList(first);
                Pump(1);
                string[] selectedFirst = window.ComputeSelectedItems()
                    .Select(item => item.MachineId + "/" + item.DeviceName).ToArray();
                Assert.Equal(new[] { "MQBAN01/回路A" }, selectedFirst);
                Assert.Same(first, window.ImportedFilter);

                // 第二次导入清单：按新清单重新预勾选（导入是显式动作，旧勾选清掉）。
                window.ApplyImportedList(second);
                Pump(1);
                string[] selectedSecond = window.ComputeSelectedItems()
                    .Select(item => item.MachineId + "/" + item.DeviceName).ToArray();
                Assert.Equal(new[] { "MQIMA02/主机" }, selectedSecond);
                Assert.Same(second, window.ImportedFilter);
                Assert.Contains("已导入清单 1 条", window.WarningBar.Message,
                    StringComparison.Ordinal);
                window.Close();
            });
        }

        [Fact]
        public void ImportedFilter_WithDesignatedUpstream_UsesLedgerContextLikeArrangeAndReport()
        {
            RunSta(() =>
            {
                // 旧模板图框没有记录上游；台账唯一回路名给出上游 PP-02。
                // 选择窗与排列/报表同口径：清单指定 PP-02 能预勾选到这张框。
                var frame = Item("M700", "LP", 0);
                var context = new XLayoutArrangeContext();
                context.AddRow(new MachineRow
                    { MachineId = "M700", CircuitName = "LP", Fr = "3U-LP-02" }, 0);
                var window = new XLayoutSelectionWindow(new[] { frame },
                    XLayoutArrangeMode.MachineReadiness, null, context);
                window.Show();
                Pump(2);

                Assert.Contains("上游 3U-LP-02",
                    window.Roots[0].Children[0].Detail, StringComparison.Ordinal);
                var list = new XLayoutFilterList(new[]
                {
                    new XLayoutFilterEntry("M700", "LP", "3U-LP-02")
                }, "list.csv");
                window.ApplyImportedList(list);
                Pump(1);

                Assert.Single(window.ComputeSelectedItems());
                Assert.Contains("全部命中", window.WarningBar.Message,
                    StringComparison.Ordinal);
                window.Close();
            });
        }

        [Fact]
        public void ImportCallback_ErrorShowsMessageAndKeepsChecks()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);
                window.SetVisibleChecked(true);
                window.ImportListRequested =
                    () => new XLayoutFilterImportResult(null, "清单文件不存在：x.csv");

                Click(window.ImportListButton);
                Pump(1);

                // 解析失败不动现有勾选；错误进提示条。
                Assert.Equal(5, window.ComputeSelectedItems().Count);
                Assert.Contains("清单文件不存在", window.WarningBar.Message,
                    StringComparison.Ordinal);
                Assert.Null(window.ImportedFilter);
                window.Close();
            });
        }

        [Fact]
        public void ImportCallback_CancelledKeepsEverythingUntouched()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);
                window.SetVisibleChecked(true);
                window.ImportListRequested =
                    () => new XLayoutFilterImportResult(null, "");

                Click(window.ImportListButton);
                Pump(1);

                Assert.Equal(5, window.ComputeSelectedItems().Count);
                Assert.False(window.WarningBar.IsOpen);
                Assert.Null(window.ImportedFilter);
                window.Close();
            });
        }

        [Fact]
        public void SmartFilter_AndExclusion_SyncTreeAndSelection_AndWarnHiddenChecked()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(RegionItems());
                window.Show();
                Pump(2);
                window.SetVisibleChecked(true);

                // M651 !PUMP：树只显示 M651/RCM；已勾选的 4 条都保留（搜索只过滤显示）。
                window.ApplyFilter("M651 !PUMP");
                Assert.Single(window.Roots);
                Assert.Single(window.Roots[0].Children);
                Assert.Equal("RCM", window.Roots[0].Children[0].DeviceName);
                Assert.Equal(4, window.ComputeSelectedItems().Count);
                // 其余 3 个已勾选但被隐藏的回路应在底部提示
                Assert.Contains("3 个已勾选回路不在当前筛选中", window.SelectionCountText.Text,
                    StringComparison.Ordinal);

                // 状态胶囊：仅已选 / 仅未选
                window.ApplyFilter("");
                window.Roots[0].Children[0].IsChecked = false; // M651/RCM 取消
                window.ApplyCheckStateFilter(2); // 仅未选
                Assert.Equal(1, window.VisibleCircuitCount);
                Assert.Equal("RCM", window.Roots[0].Children[0].DeviceName);

                window.ApplyCheckStateFilter(0);
                Assert.Equal(4, window.VisibleCircuitCount);
                window.Close();
            });
        }

        [Fact]
        public void Confirm_UsesAllCheckedItems_EvenWhenCurrentSearchShowsOnlySome()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);

                // 验收场景 1：搜索 A 只是显示，不会自动勾选。
                window.ApplyFilter("MQBAN01");
                Assert.Equal(2, window.VisibleCircuitCount);
                Assert.Empty(window.ComputeSelectedItems());

                // 验收场景 2：勾选 A 的一条 → 清空 → 搜索 B → 勾选 B。
                window.Roots[0].Children.Single(node => node.DeviceName == "回路A").IsChecked = true;
                Assert.Single(window.ComputeSelectedItems());
                window.ApplyFilter("");
                Assert.Single(window.ComputeSelectedItems());
                window.ApplyFilter("MQIMA02");
                Assert.Single(window.Roots[0].Children);
                window.Roots[0].Children[0].IsChecked = true;
                Assert.Equal(2, window.ComputeSelectedItems().Count);
                Assert.Contains("另有 1 个已勾选回路不在当前筛选中",
                    window.SelectionCountText.Text, StringComparison.Ordinal);
                Assert.Contains("仍会参与排版", window.SelectionCountText.Text,
                    StringComparison.Ordinal);

                // 验收场景 3：搜索框仍为 B 时直接确定 → 生效的是 A + B。
                Click(window.ConfirmButton);
                Pump(2);
                Assert.True(window.Confirmed);
                string[] selected = window.SelectedItems
                    .Select(item => item.MachineId + "/" + item.DeviceName)
                    .OrderBy(text => text, StringComparer.Ordinal).ToArray();
                Assert.Equal(new[] { "MQBAN01/回路A", "MQIMA02/主机" }, selected);
                window.Close();
            });
        }

        [Fact]
        public void KeywordChangesAndClears_DoNotChangeCheckState()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);

                // 勾选 MQBAN03 的两条。
                window.ApplyFilter("MQBAN03");
                window.SetVisibleChecked(true);
                Assert.Equal(2, window.ComputeSelectedItems().Count);

                // 多次切换、清空、再搜索：未操作复选框的条目勾选状态不变。
                window.ApplyFilter("MQBAN01");
                Assert.Equal(2, window.ComputeSelectedItems().Count);
                Assert.All(window.Roots[0].Children, node => Assert.False(node.IsChecked));
                window.ApplyFilter("");
                Assert.Equal(2, window.ComputeSelectedItems().Count);
                Assert.Equal(2, window.Roots.Sum(root =>
                    root.Children.Count(node => node.IsChecked)));
                window.ApplyFilter("不存在");
                Assert.Equal(2, window.ComputeSelectedItems().Count);
                window.ApplyFilter("");
                Assert.Equal(2, window.ComputeSelectedItems().Count);
                window.Close();
            });
        }

        [Fact]
        public void CheckAllUncheckAllAndInvert_OperateOnVisibleItemsOnly()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);

                // 搜索 MQBAN03 全选：只勾选可见的两条。
                window.ApplyFilter("MQBAN03");
                Click(window.CheckAllButton);
                Pump(1);
                Assert.Equal(2, window.ComputeSelectedItems().Count);
                Assert.All(window.Roots[0].Children, node => Assert.True(node.IsChecked));

                // 搜索 MQIMA02 再全选：加上主机，共 3 条；之前勾选不丢。
                window.ApplyFilter("MQIMA02");
                Click(window.CheckAllButton);
                Pump(1);
                Assert.Equal(3, window.ComputeSelectedItems().Count);
                window.ApplyFilter("");
                Assert.Equal(3, window.ComputeSelectedItems().Count);

                // 反选只作用当前可见：MQBAN03 两条取消，隐藏的主机保持勾选。
                window.ApplyFilter("MQBAN03");
                Click(window.InvertButton);
                Pump(1);
                Assert.Single(window.ComputeSelectedItems());
                Assert.Equal("主机", window.ComputeSelectedItems()[0].DeviceName);

                // 全不选只清当前可见项。
                window.ApplyFilter("");
                Click(window.UncheckAllButton);
                Pump(1);
                Assert.Empty(window.ComputeSelectedItems());
                window.Close();
            });
        }

        [Fact]
        public void CheckStateFilter_IsOnlyAView_AndDoesNotRestrictConfirmScope()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                Pump(2);

                // 只勾选 MQBAN03 两条。
                window.ApplyFilter("MQBAN03");
                window.SetVisibleChecked(true);
                window.ApplyFilter("");
                Assert.Equal(2, window.ComputeSelectedItems().Count);

                // “仅未选”只是查看未勾选项：可见 3 条，已勾选 2 条不受影响。
                window.ApplyCheckStateFilter(2);
                Assert.Equal(3, window.VisibleCircuitCount);
                Assert.Equal(2, window.ComputeSelectedItems().Count);
                Click(window.ConfirmButton);
                Pump(2);
                Assert.True(window.Confirmed);
                Assert.Equal(2, window.SelectedItems.Count);
                Assert.All(window.SelectedItems,
                    item => Assert.Equal("MQBAN03", item.MachineId));
                window.Close();
            });
        }

        [Fact]
        public void ImmediateBulkActionsFlushPendingSearchAndPreserveHiddenChecks()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                window.Show();
                try
                {
                    window.FilterBox.Text = "MQBAN03";
                    Click(window.CheckAllButton);
                    Assert.Equal(2, window.VisibleCircuitCount);
                    Assert.Equal("全选当前 2 条", window.CheckAllButton.Content);
                    Assert.Equal(new[] { "h2", "h3" },
                        window.ComputeSelectedItems().Select(item => item.Handle));
                    window.FilterBox.Text = "MQIMA02";
                    Click(window.InvertButton);
                    Assert.Equal(3, window.ComputeSelectedItems().Count);
                    window.FilterBox.Text = "电脑插座1";
                    Click(window.UncheckAllButton);
                    Assert.Equal(new[] { "h3", "h4" },
                        window.ComputeSelectedItems().Select(item => item.Handle));
                    window.FilterBox.Text = "不存在";
                    Click(window.CheckAllButton);
                    Assert.Equal(0, window.VisibleCircuitCount);
                    Assert.Equal(2, window.ComputeSelectedItems().Count);
                }
                finally { CloseAfterRendering(window); }
            });
        }

        [Fact]
        public void StateFilterRefreshesOnceForBatchAndAfterMachineAndLeafChecks()
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                try
                {
                    window.ApplyCheckStateFilter(2);
                    Click(window.CheckAllButton);
                    Assert.Equal(5, window.ComputeSelectedItems().Count);
                    Assert.Equal(0, window.VisibleCircuitCount);
                    window.ApplyCheckStateFilter(1);
                    window.Roots[0].Children[0].IsChecked = false;
                    Assert.Equal(4, window.VisibleCircuitCount);
                    window.Roots[0].IsChecked = false;
                    Assert.Equal(3, window.VisibleCircuitCount);
                    Click(window.InvertButton);
                    Assert.Equal(0, window.VisibleCircuitCount);
                    Assert.Empty(window.ComputeSelectedItems());
                }
                finally { CloseAfterRendering(window); }
            });
        }

        [Theory]
        [InlineData(1.0)]
        [InlineData(1.25)]
        [InlineData(1.5)]
        public void WorkAreaKeepsTreeAndActionsUsable(double scale)
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(Items());
                UiShell.AdaptWindowToWorkArea(window, new Rect(0, 0, 1366 / scale, 728 / scale));
                window.Show();
                try
                {
                    window.SetVisibleChecked(true);
                    window.ApplyFilter("主机");
                    window.UpdateLayout();
                    Assert.True(window.Tree.ActualHeight >= 130,
                        "可用树高度仅 " + window.Tree.ActualHeight + " DIP");
                    Assert.True(window.ConfirmButton.TranslatePoint(
                        new Point(0, window.ConfirmButton.ActualHeight), window).Y <= window.ActualHeight);
                    Assert.Equal(5, window.ComputeSelectedItems().Count);
                    Assert.Contains("4 个已勾选回路不在当前筛选中", window.SelectionCountText.Text);
                    window.WarningBar.Message = string.Concat(Enumerable.Repeat("清单中还有待核对的机台和回路。", 30));
                    window.WarningBar.IsOpen = true;
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    window.UpdateLayout();
                    Assert.True(window.Tree.ActualHeight >= 110,
                        "长提醒后可用树高度仅 " + window.Tree.ActualHeight + " DIP");
                    Assert.True(window.WarningHost.ActualHeight <= window.WarningHost.MaxHeight);
                }
                finally { CloseAfterRendering(window); }
            });
        }

        [Theory]
        [InlineData(Wpf.Ui.Appearance.ApplicationTheme.Dark)]
        [InlineData(Wpf.Ui.Appearance.ApplicationTheme.Light)]
        public void TreeTemplatesExposeNamesAndUseThemeForBothLevels(
            Wpf.Ui.Appearance.ApplicationTheme theme)
        {
            RunSta(() =>
            {
                var window = new XLayoutSelectionWindow(new[]
                {
                    new XLayoutFrameItem("M001", "主电源",
                        new FrameRectangle("4B1", 0, 0, 800, 400), "4B1", "DP-03")
                });
                UiShell.ApplyFluentTheme(window, theme);
                window.Show();
                try
                {
                    Pump(2);
                    Assert.Contains("回路", AutomationProperties.GetName(window.FilterBox));
                    Assert.Contains("回路",
                        UIElementAutomationPeer.CreatePeerForElement(window.FilterBox).GetName());
                    var machine = Assert.IsType<TreeViewItem>(
                        window.Tree.ItemContainerGenerator.ContainerFromIndex(0));
                    var leaf = Assert.IsType<TreeViewItem>(
                        machine.ItemContainerGenerator.ContainerFromIndex(0));
                    var primary = (SolidColorBrush)window.Resources["UncadTextPrimaryBrush"];
                    var selected = (SolidColorBrush)window.Resources["UncadRowSelectedBgBrush"];
                    foreach (var row in new[] { machine, leaf })
                    {
                        row.IsSelected = true;
                        window.UpdateLayout();
                        string name = AutomationProperties.GetName(row);
                        Assert.Contains("M001", name);
                        Assert.Equal(name, UIElementAutomationPeer.CreatePeerForElement(row).GetName());
                        if (row == leaf)
                            foreach (string part in new[] { "主电源", "DP-03", "4B1" })
                                Assert.Contains(part, name);
                        var header = (ContentPresenter)row.Template.FindName("PART_Header", row);
                        var panel = (StackPanel)VisualTreeHelper.GetChild(header, 0);
                        var check = (CheckBox)panel.Children[0];
                        Assert.Equal(name, AutomationProperties.GetName(check));
                        var peer = UIElementAutomationPeer.CreatePeerForElement(check);
                        Assert.Equal(name, peer.GetName());
                        Assert.NotNull(peer.GetPattern(PatternInterface.Toggle));
                        var title = (TextBlock)panel.Children[1];
                        Assert.Equal(primary.Color, ((SolidColorBrush)title.Foreground).Color);
                        var surface = (Border)row.Template.FindName("Row", row);
                        Assert.Equal(selected.Color, ((SolidColorBrush)surface.Background).Color);
                    }
                }
                finally { CloseAfterRendering(window); }
            });
        }

        [Theory]
        [InlineData(1000)]
        [InlineData(5000)]
        public void SmartQueries_KeepSelectionsAndReportWarmSynchronousMedians(int frames)
        {
            RunSta(() =>
            {
                var items = Enumerable.Range(1, frames).Select(i =>
                    new XLayoutFrameItem("M" + ((i - 1) % 50 + 1).ToString("D3"),
                        "C" + i.ToString("D4"), new FrameRectangle(i.ToString("X"),
                            i * 2500, 0, i * 2500 + 2200, 1200), i.ToString("X"),
                        "UP" + i.ToString("D4"))).ToList();
                var window = new XLayoutSelectionWindow(items)
                {
                    ShowActivated = false, ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -4000, Top = -3000
                };
                window.Show();
                try
                {
                    window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                    window.Roots[0].Children[0].IsChecked = true;
                    var queries = new[] { "M001", "C0001", "C00*", "UP0001", "M0* !M001", "" };
                    var expected = new[] { frames / 50, 1, 99, 1, frames - frames / 50, frames };
                    var times = queries.Select(_ => new List<double>()).ToArray();
                    for (int iteration = -1; iteration < 5; iteration++)
                        for (int i = 0; i < queries.Length; i++)
                        {
                            var timer = System.Diagnostics.Stopwatch.StartNew();
                            window.ApplyFilter(queries[i]);
                            timer.Stop();
                            if (iteration >= 0) times[i].Add(timer.Elapsed.TotalMilliseconds);
                            Assert.Equal(expected[i], window.VisibleCircuitCount);
                            Assert.Same(items[0], Assert.Single(window.ComputeSelectedItems()));
                            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
                        }
                    for (int i = 0; i < queries.Length; i++)
                        _output.WriteLine("XLAYOUT {0} frames, '{1}', {2} hits, median {3:F2} ms",
                            frames, queries[i], expected[i], times[i].OrderBy(v => v).ElementAt(2));
                }
                finally { CloseAfterRendering(window); }
            });
        }

        private static void CloseAfterRendering(Window window)
        {
            window.Dispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            window.Close();
        }

        private static IReadOnlyList<XLayoutFrameItem> RegionItems() => new[]
        {
            Item("M651", "RCM", 0),
            Item("M651", "PUMP", 1),
            Item("PSPM651", "RCM", 2),
            Item("OHVC-M651", "RCM", 3)
        };

        private static IEnumerable<XLayoutSelectionNode> MachineAndCircuits(
            XLayoutSelectionNode machine)
        {
            yield return machine;
            foreach (XLayoutSelectionNode child in machine.Children) yield return child;
        }

        private static IReadOnlyList<XLayoutFrameItem> Items() => new[]
        {
            Item("MQBAN01", "回路A", 0),
            Item("MQBAN01", "回路B", 1),
            Item("MQBAN03", "电脑插座1", 2),
            Item("MQBAN03", "电脑插座2", 3),
            Item("MQIMA02", "主机", 4)
        };

        private static XLayoutFrameItem Item(string machineId, string circuit, int index)
            => new XLayoutFrameItem(machineId, circuit,
                new FrameRectangle("h" + index, index * 1000, 0, index * 1000 + 800, 400),
                "h" + index);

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
            Assert.True(thread.Join(60000), "XLAYOUT 窗体测试超过 60 秒");
            if (failure != null) throw failure;
        }

        private static void Click(System.Windows.Controls.Primitives.ButtonBase button)
        {
            // Wpf.Ui 的 Button 不是原生 Button，AutomationPeer 不认；
            // 直接抬 ClickEvent 路由事件，与用户点击走同一条处理链。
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
                Thread.Sleep(30);
            }
        }
    }
}
