using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    /// 现场日志（2026-11-29/30，机台 MQSIC01「接地」）：台账这一行没填 U_电缆型号，
    /// U1F 三次停在“找不到对应型号的电缆：电缆型号为空”——电缆行的待选页按类别
    /// 只列电缆项目，8.5「设备接地独立连接」没有类别，根本选不到；图框填不上身份，
    /// XLAYOUT 便把它算作“缺 接地”，机台标签标红。这里锁定：电缆行可以在待选页里
    /// 指定为设备接地，指定随 frameinfo_json 落盘，U1U（单框与批量）沿用。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class GroundingDesignationTests
    {
        private const string MachineId = "MQSIC01";
        private const string CircuitName = "接地";
        private static readonly DateTime Now = new DateTime(2026, 11, 30, 8, 0, 0,
            DateTimeKind.Utc);

        // ------------------------------------------------------------------ Core

        [Fact]
        public void DesignateGrounding_TurnsUnmatchedCableRowWithEmptyModelIntoRow85()
        {
            BoqCatalogIndex catalog = Catalog();
            FillReviewData review = PlanWithEmptyCableModel(catalog);
            FillReviewItem cable = review.CableItem();
            Assert.Equal("1.名称:电缆", cable.Description);
            Assert.True(cable.RequiresCatalogConfirmation, "现场的第一步：空型号 + 图上有电缆米数");
            string source = FillCatalogSubstitution.SourceKey(cable);

            bool applied = review.TryApplyGroundingCable(cable, catalog.FindByCode("8.5"));

            Assert.True(applied);
            Assert.Equal("8.5", cable.Code);
            Assert.Equal("设备接地独立连接", cable.Name);
            Assert.True(cable.CatalogMatched);
            Assert.True(cable.Included);
            // 行的类别仍是电缆：电缆米数、预留和长度输入都还认这一行。
            Assert.Same(cable, review.CableItem());
            Assert.Equal("设备接地独立连接", review.BoqCableModel);
            // 指定记为替代项，原始身份是被指定前那条未匹配行。
            Assert.True(cable.IsSubstitution);
            Assert.Equal(source, cable.SubstitutionSource);
            Assert.DoesNotContain(review.Items, item => item.RequiresCatalogConfirmation);
            TableFillRow written = Assert.Single(review.SelectedRows());
            Assert.Equal("8.5", written.Code);
        }

        [Fact]
        public void DesignateGrounding_RemovesTheHoseRowOfTheFormerCable()
        {
            BoqCatalogIndex catalog = Catalog();
            FillReviewData review = Plan(catalog, "UNKNOWN-CABLE");
            // 先按普通电缆处理：3*2.5 自然匹配并推出 20mm 软管行。
            review.SetCableModel("3*2.5", catalog);
            FillReviewItem cable = review.CableItem();
            Assert.NotNull(review.FlexibleConduitItem());
            Assert.Equal("20", review.Machine.Dia);

            Assert.True(review.TryApplyGroundingCable(cable, catalog.FindByCode("8.5")));

            Assert.Null(review.FlexibleConduitItem());
            Assert.Equal("", review.Machine.Dia);
        }

        [Fact]
        public void DesignateGrounding_RejectsAnyOtherCatalogItem()
        {
            BoqCatalogIndex catalog = Catalog();
            FillReviewData review = PlanWithEmptyCableModel(catalog);
            FillReviewItem cable = review.CableItem();

            Assert.False(review.TryApplyGroundingCable(cable, catalog.FindByCode("1.1")));
            Assert.False(review.TryApplyGroundingCable(cable, null));

            Assert.True(cable.RequiresCatalogConfirmation);
            Assert.False(cable.IsSubstitution);
        }

        [Fact]
        public void AfterDesignatingGrounding_TheRowCanBeSwitchedBackToANormalCable()
        {
            BoqCatalogIndex catalog = Catalog();
            FillReviewData review = Plan(catalog, "UNKNOWN-CABLE");
            review.TryApplyGroundingCable(review.CableItem(), catalog.FindByCode("8.5"));

            review.SetCableModel("3*2.5", catalog);

            FillReviewItem cable = review.CableItem();
            Assert.Equal("1.1", cable.Code);
            Assert.True(cable.CatalogMatched);
            Assert.Equal("3*2.5", review.BoqCableModel);
        }

        [Fact]
        public void DesignatedGrounding_IsPersistedAndReusedByTheNextUpdate()
        {
            BoqCatalogIndex catalog = Catalog();
            FillReviewData designated = PlanWithEmptyCableModel(catalog);
            FillReviewItem cable = designated.CableItem();
            string source = FillCatalogSubstitution.SourceKey(cable);
            designated.TryApplyGroundingCable(cable, catalog.FindByCode("8.5"));

            // 写事务落盘的就是这一步，读回同理。
            FrameInfoJsonRecord saved = FrameInfoJsonCodec.Parse(
                FrameInfoJsonCodec.Serialize(FrameInfoJsonRecordUpdater.Update(
                    null, designated.Machine, designated, "U1F", Now)));
            FrameInfoJsonSubstitution stored = Assert.Single(saved.Substitutions);
            Assert.Equal("Cable", stored.Category);
            Assert.Equal("8.5", stored.Code);
            Assert.Equal(source, stored.Source);

            // U1U：台账还是空型号，重新规划出的仍是那条未匹配电缆行。
            FillReviewData replanned = PlanWithEmptyCableModel(catalog);
            Assert.True(replanned.CableItem().RequiresCatalogConfirmation);

            List<FillReviewItem> restored = FillCatalogSubstitution.Restore(replanned, saved,
                catalog);

            Assert.Same(replanned.CableItem(), Assert.Single(restored));
            Assert.Equal("8.5", replanned.CableItem().Code);
            Assert.Equal("设备接地独立连接", replanned.CableItem().Name);
            Assert.DoesNotContain(replanned.Items, item => item.RequiresCatalogConfirmation);
        }

        [Fact]
        public void DesignatedGrounding_OnANaturallyMatchedCableRow_SurvivesTheNextUpdate()
        {
            // 把一条自然匹配的电缆行改成接地：U1U 重新规划出的还是那条匹配行，
            // 要靠记录才知道用户已把它指定为接地。
            BoqCatalogIndex catalog = Catalog();
            FillReviewData designated = Plan(catalog, "ZB-YJVR-3*2.5");
            Assert.True(designated.CableItem().CatalogMatched);
            designated.TryApplyGroundingCable(designated.CableItem(),
                catalog.FindByCode("8.5"));
            FrameInfoJsonRecord saved = FrameInfoJsonCodec.Parse(
                FrameInfoJsonCodec.Serialize(FrameInfoJsonRecordUpdater.Update(
                    null, designated.Machine, designated, "U1F", Now)));

            FillReviewData replanned = Plan(catalog, "ZB-YJVR-3*2.5");
            Assert.True(replanned.CableItem().CatalogMatched);
            Assert.Equal("1.1", replanned.CableItem().Code);

            Assert.Single(FillCatalogSubstitution.Restore(replanned, saved, catalog));

            Assert.Equal("8.5", replanned.CableItem().Code);
        }

        [Fact]
        public void DesignateGrounding_KeepsTheOriginalIdentityOfAnEarlierSubstitution()
        {
            // 行上已带着替代标记（先前为别的电缆选过替代）时沿用最初的原始身份。
            BoqCatalogIndex catalog = Catalog();
            FillReviewData review = Plan(catalog, "UNKNOWN-CABLE");
            FillReviewItem cable = review.CableItem();
            string original = FillCatalogSubstitution.SourceKey(cable);
            review.ReplaceWithCatalogItem(cable, catalog.FindByCode("1.1"), catalog);
            Assert.Equal(original, cable.SubstitutionSource);

            review.TryApplyGroundingCable(cable, catalog.FindByCode("8.5"));

            Assert.Equal(original, cable.SubstitutionSource);
            Assert.Equal("8.5", Assert.Single(
                FillCatalogSubstitution.FromReview(review)).Code);
        }

        // ------------------------------------------------------------------ 待选页 / 确认窗

        [Fact]
        public void ReplacementPicker_ForACableRow_OffersTheGroundingItem()
        {
            RunOnSta(() =>
            {
                BoqCatalogIndex catalog = Catalog();
                var cablePicker = new ManualListItemWindow(catalog.Items, true, "电缆");
                try
                {
                    Assert.Equal("电缆", cablePicker.SelectedCategory);
                    Assert.Contains(cablePicker.CatalogGrid.Items
                        .Cast<ManualListItemWindow.CatalogRow>(),
                        row => row.Item.Code == "8.5");
                }
                finally { cablePicker.Close(); }

                // 别的类别不放开：桥架行仍然只能选桥架。
                var bridgePicker = new ManualListItemWindow(catalog.Items, true, "桥架");
                try
                {
                    Assert.DoesNotContain(bridgePicker.CatalogGrid.Items
                        .Cast<ManualListItemWindow.CatalogRow>(),
                        row => TableFillPlanner.IsGroundingCatalogItem(row.Item));
                }
                finally { bridgePicker.Close(); }
            });
        }

        [Fact]
        public void U1F_OnACableRowWithEmptyCableModel_CanBeConfirmedAfterDesignatingGrounding()
        {
            RunOnSta(() =>
            {
                BoqCatalogIndex catalog = Catalog();
                FillReviewData review = PlanWithEmptyCableModel(catalog);
                FillReviewItem cable = review.CableItem();
                var window = new FillReviewWindow(review, catalog, FillPlanningOptions.Default);
                try
                {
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
                    // 现场卡住的地方：确认被拦、提示找不到对应型号、弹出电缆待选页。
                    Assert.False(window.Confirmed);
                    Assert.Contains("找不到对应型号", window.ErrorBar.Message);
                    Assert.NotNull(opened);
                    // 现在待选页里有 8.5「设备接地独立连接」。
                    Assert.Contains(opened.CatalogGrid.Items
                        .Cast<ManualListItemWindow.CatalogRow>(),
                        row => row.Item.Code == "8.5");

                    // 用户在待选页里选了 8.5（确认窗拿到选择后走的就是这个入口）。
                    window.ApplyCatalogReplacement(cable, "电缆", catalog.FindByCode("8.5"));
                    ManualListItemWindow openedAgain = null;
                    window.ShowNestedPicker = picker =>
                    {
                        openedAgain = (ManualListItemWindow)picker;
                        picker.Close();
                    };
                    Click(window.ConfirmButton);
                    Pump(2);

                    Assert.True(window.Confirmed, "指定接地后 U1F 应能确认");
                    Assert.Null(openedAgain);
                    Assert.False(window.ErrorBar.IsOpen);
                    Assert.Equal("8.5", Assert.Single(window.Data.SelectedRows()).Code);
                }
                finally { window.Close(); }
            });
        }

        // ------------------------------------------------------------------ 批量

        [Fact]
        public void BatchCatalogRequest_ForACableRow_OffersTheGroundingItem()
        {
            BoqCatalogIndex catalog = Catalog();

            var cableRequest = new BatchCatalogRequest("H1:电缆:0", MachineId, CircuitName,
                "电缆", "", catalog.Items);
            var conduitRequest = new BatchCatalogRequest("H2:线管:0", MachineId, CircuitName,
                "线管", "镀锌穿线管17mm", catalog.Items);

            Assert.Contains(cableRequest.Candidates,
                item => item.Code == "8.5" && item.Name == "设备接地独立连接");
            Assert.All(cableRequest.Candidates.Where(item => item.Code != "8.5"),
                item => Assert.Equal("电缆", item.Category));
            Assert.DoesNotContain(conduitRequest.Candidates,
                item => TableFillPlanner.IsGroundingCatalogItem(item));
        }

        [Fact]
        public void BatchStage_RoutesAGroundingChoiceThroughTheGroundingRule()
        {
            string stage = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdateCatalogStage.cs");
            int cableLoop = stage.IndexOf("item.Item?.Category == TableFillCategory.Cable))",
                StringComparison.Ordinal);
            int grounding = stage.IndexOf(
                "plan.Review.TryApplyGroundingCable(assignment.Item, selected);",
                cableLoop, StringComparison.Ordinal);
            int ordinary = stage.IndexOf(
                "plan.Review.ReplaceWithCatalogItem(assignment.Item, selected,",
                grounding, StringComparison.Ordinal);

            Assert.True(cableLoop >= 0);
            Assert.InRange(grounding, cableLoop, ordinary);
        }

        [Fact]
        public void UpdateCableResolution_StaysQuietWhenTheRecordHoldsACableChoice()
        {
            // 记录里存着这条电缆行的替代/接地指定时，规划阶段会按记录沿用——
            // 不得再打“暂未匹配固定清单…将在确认窗口中选择”的假警告。
            string stage = Read("src", "UNCAD", "Features", "Fill", "FillMachinePickStage.cs");
            int method = stage.IndexOf("internal static void ResolveUpdateCableFromExistingTable(",
                StringComparison.Ordinal);
            int quietReturn = stage.IndexOf("nameof(TableFillCategory.Cable)", method,
                StringComparison.Ordinal);
            int warning = stage.IndexOf("电缆型号暂未匹配固定清单：", quietReturn,
                StringComparison.Ordinal);

            Assert.True(method >= 0);
            Assert.InRange(quietReturn, method, warning);
        }

        // ------------------------------------------------------------------ helpers

        private static BoqCatalogIndex Catalog()
            => new BoqCatalogIndex(ListItemReader.ReadEmbedded());

        /// <summary>现场情形：台账 U_电缆型号 为空，图上量到了电缆米数 → 未匹配的「电缆」行。</summary>
        private static FillReviewData PlanWithEmptyCableModel(BoqCatalogIndex catalog)
            => Plan(catalog, "");

        private static FillReviewData Plan(BoqCatalogIndex catalog, string cable)
        {
            var machine = new MachineRow
            {
                MachineId = MachineId,
                CircuitName = CircuitName,
                Cable = cable
            };
            var statistics = new CableStatResult { CableSum = 7d };
            return FillReviewData.Create(machine,
                TableFillPlanner.Build(machine, catalog, statistics,
                    FillPlanningOptions.Default),
                FillPlanningOptions.Default);
        }

        private static void RunOnSta(Action body)
        {
            Exception failure = null;
            var thread = new Thread(() =>
            {
                try { body(); }
                catch (Exception ex) { failure = ex; }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure != null) throw failure;
        }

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

        private static string Read(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return File.ReadAllText(Path.Combine(root, Path.Combine(parts)));
        }
    }
}
