using System;
using System.Threading;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Stat;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// D-060 端到端重放（用户报告：U1F 已经选好“找不到的清单”替代项，U1U 又让选）。
    /// 这里用**真实内嵌清单 + 真实规划器 + 真实清单确认窗（WPF）+ 真实 frameinfo_json
    /// 写读**，把用户的操作步骤原样走一遍：
    ///   U1F：点“确认填充”→ 被拦（“找不到对应型号”）并弹出待选页 → 选替代项 →
    ///        确认 → 写 frameinfo_json；
    ///   U1U：同样的输入重新规划 → 按记录沿用 → 打开确认窗 → 点“确认填充”→
    ///        不再被拦、不再弹待选页，直接确认。
    /// 没有走到的只有 AutoCAD 读写（FRAMEINFO 属性、清单表）和阶段类的接线——接线由
    /// U1uRecordReuseWiringTests / FillCatalogSubstitutionContractTests 钉住。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class U1fThenU1uSubstitutionFlowTests
    {
        private const string MachineId = "MECTT03";
        private const string CircuitName = "AC Rack 2-1";
        /// <summary>清单 1.1（别名 3*2.5）；推出的 20mm 软管在清单里是 3.5。</summary>
        private const string Cable = "ZB-YJVR-3*2.5";
        /// <summary>清单里的线管只有 20/25/32/38/51mm——17mm 必然找不到。</summary>
        private const string UnmatchedConduit = "镀锌穿线管17mm";
        private static readonly DateTime Now = new DateTime(2026, 11, 29, 8, 0, 0,
            DateTimeKind.Utc);

        [Fact]
        public void U1F_PickedSubstitute_U1UConfirmsWithoutAsking()
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                FillReviewWindow u1f = null;
                FillReviewWindow u1u = null;
                try
                {
                    BoqCatalogIndex catalog = new BoqCatalogIndex(ListItemReader.ReadEmbedded());
                    FillReviewData planned = Replan(catalog);
                    FillReviewItem conduit = SingleRow(planned, TableFillCategory.RigidConduit);
                    Assert.Equal(UnmatchedConduit, conduit.Name);
                    Assert.True(conduit.RequiresCatalogConfirmation);
                    // 这个场景里唯一“找不到”的是线管；电缆、软管都自然匹配。
                    Assert.True(planned.CableItem().CatalogMatched);
                    Assert.True(planned.FlexibleConduitItem().CatalogMatched);

                    // ---------------- U1F：真实的清单确认窗 ----------------
                    u1f = new FillReviewWindow(planned, catalog, FillPlanningOptions.Default);
                    ManualListItemWindow opened = null;
                    // 接缝替身：记下自动弹出的待选页并模拟用户先取消（不依赖 AutoCAD 宿主）。
                    u1f.ShowNestedPicker = picker =>
                    {
                        opened = (ManualListItemWindow)picker;
                        picker.Close();
                    };
                    u1f.Show();
                    Pump(3);

                    Click(u1f.ConfirmButton);
                    Pump(2);
                    // 未匹配行没处理：确认被拦、提示“找不到对应型号”、弹出该类别的待选页。
                    Assert.False(u1f.Confirmed, "未匹配行未处理不得确认");
                    Assert.True(u1f.ErrorBar.IsOpen);
                    Assert.Contains("找不到对应型号", u1f.ErrorBar.Message);
                    Assert.NotNull(opened);
                    Assert.Equal("线管", opened.SelectedCategory);

                    // 用户在待选页里选了 3.1（20mm 镀锌穿线管）——确认窗拿到选择后走的就是
                    // 这个入口。
                    u1f.ApplyCatalogReplacement(conduit, "线管", catalog.FindByCode("3.1"));
                    Click(u1f.ConfirmButton);
                    Pump(2);
                    Assert.True(u1f.Confirmed, "选好替代项后 U1F 应能确认");
                    Assert.Equal("3.1", conduit.Code);
                    Assert.Equal("3.1", Assert.Single(u1f.Data.SelectedRows(),
                        row => row.Category == TableFillCategory.RigidConduit).Code);
                    u1f.Close();

                    // 写事务里落盘的就是这一步
                    // （FrameInfoJsonBlockWriter.FillOrMigrate → Update → Serialize），读回同理。
                    FrameInfoJsonRecord saved = FrameInfoJsonCodec.Parse(
                        FrameInfoJsonCodec.Serialize(FrameInfoJsonRecordUpdater.Update(
                            null, u1f.Data.Machine, u1f.Data, "U1F", Now)));
                    FrameInfoJsonSubstitution stored = Assert.Single(saved.Substitutions);
                    Assert.Equal("RigidConduit", stored.Category);
                    Assert.Equal("3.1", stored.Code);

                    // ---------------- U1U：同样的输入重新规划 ----------------
                    FillReviewData replanned = Replan(catalog);
                    Assert.True(SingleRow(replanned, TableFillCategory.RigidConduit)
                        .RequiresCatalogConfirmation,
                        "修复前 U1U 重新规划出的线管行必然又是未匹配——这正是重复询问的来源");
                    // FillPlanningStage.Build / BatchFillUpdatePreflight.Build 在 updateMode
                    // 下的同一串调用，先后次序相同。
                    replanned.RestoreBusPlugBoxChoice(saved, catalog);
                    Assert.Single(FillCatalogSubstitution.Restore(replanned, saved, catalog));
                    // 没有任何未匹配行：批量 U1U 的预检只为未匹配行登记选择请求——
                    // 所以也不会有批量选择窗。
                    Assert.DoesNotContain(replanned.Items, item => item.RequiresCatalogConfirmation);

                    // 单框 U1U：真实确认窗，点“确认填充”——不得被拦、不得弹待选页。
                    u1u = new FillReviewWindow(replanned, catalog, FillPlanningOptions.Default,
                        true);
                    ManualListItemWindow openedAgain = null;
                    u1u.ShowNestedPicker = picker =>
                    {
                        openedAgain = (ManualListItemWindow)picker;
                        picker.Close();
                    };
                    u1u.Show();
                    Pump(3);
                    Assert.False(u1u.CatalogWarningBar.IsOpen, "沿用的替代项不该再显示“找不到”警告");

                    Click(u1u.ConfirmButton);
                    Pump(2);
                    Assert.True(u1u.Confirmed, "U1U 不该再让用户选替代项");
                    Assert.Null(openedAgain);
                    Assert.False(u1u.ErrorBar.IsOpen);
                    Assert.Equal("3.1", SingleRow(u1u.Data,
                        TableFillCategory.RigidConduit).Code);
                    u1u.Close();
                }
                catch (Exception ex) { failure = ex; }
                finally
                {
                    u1u?.Close();
                    u1f?.Close();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        [Fact]
        public void RecordWithoutSubstitutions_U1UStillAsksOnce()
        {
            // 修复前写入的图框没有 substitutions：首次 U1U 仍会被拦一次（D-060 已写明）。
            // 这条同时证明上面那条“不被拦”的断言不是空转——没有记录可沿用时，确认窗
            // 确实会拦、会弹待选页。
            Exception failure = null;
            var thread = new Thread(() =>
            {
                FillReviewWindow window = null;
                try
                {
                    BoqCatalogIndex catalog = new BoqCatalogIndex(ListItemReader.ReadEmbedded());
                    FillReviewData replanned = Replan(catalog);
                    var legacy = new FrameInfoJsonRecord
                    {
                        MachineId = MachineId,
                        DeviceName = CircuitName,
                        BoqCableModel = "3*2.5"
                    };

                    replanned.RestoreBusPlugBoxChoice(legacy, catalog);
                    Assert.Empty(FillCatalogSubstitution.Restore(replanned, legacy, catalog));
                    Assert.Single(replanned.Items, item => item.RequiresCatalogConfirmation);

                    window = new FillReviewWindow(replanned, catalog,
                        FillPlanningOptions.Default, true);
                    ManualListItemWindow opened = null;
                    window.ShowNestedPicker = picker =>
                    {
                        opened = (ManualListItemWindow)picker;
                        picker.Close();
                    };
                    window.Show();
                    Pump(3);
                    Click(window.ConfirmButton);
                    Pump(2);

                    Assert.False(window.Confirmed);
                    Assert.Contains("找不到对应型号", window.ErrorBar.Message);
                    Assert.NotNull(opened);
                    Assert.Equal("线管", opened.SelectedCategory);
                    window.Close();
                }
                catch (Exception ex) { failure = ex; }
                finally { window?.Close(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

        /// <summary>U1F 与 U1U 共用的同一段规划：真实清单、真实规划器、同一份线管统计。</summary>
        private static FillReviewData Replan(BoqCatalogIndex catalog)
        {
            var machine = new MachineRow
            {
                MachineId = MachineId,
                CircuitName = CircuitName,
                Cable = Cable
            };
            var statistics = new CableStatResult();
            statistics.Conduits.Add(new ConduitStat { Spec = UnmatchedConduit });
            return FillReviewData.Create(machine,
                TableFillPlanner.Build(machine, catalog, statistics,
                    FillPlanningOptions.Default),
                FillPlanningOptions.Default);
        }

        private static FillReviewItem SingleRow(FillReviewData review,
            TableFillCategory category)
            => Assert.Single(review.Items, item => item.Category == category);

        private static void Click(ButtonBase button)
        {
            Assert.NotNull(button);
            button.RaiseEvent(new System.Windows.RoutedEventArgs(ButtonBase.ClickEvent, button));
        }

        private static void Pump(int rounds)
        {
            for (int round = 0; round < rounds; round++)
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
