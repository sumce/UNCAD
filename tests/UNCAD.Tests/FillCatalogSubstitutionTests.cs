using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Stat;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// D-060：U1U 沿用用户已确认的固定清单替代项——纯 Core 行为。
    /// 链路：确认时标记 FillReviewItem.IsSubstitution → 写盘
    /// （FillCatalogSubstitution.FromReview / frameinfo_json 的 substitutions）→
    /// U1U 重新规划后 FillCatalogSubstitution.Restore 沿用。
    /// 母线插接箱不在此机制内：它只走专用字段 cable.busPlugBoxCode 和更严的
    /// RestoreBusPlugBoxChoice（D-015：上游类型与配电信息都不变才沿用）。
    /// </summary>
    public sealed class FillCatalogSubstitutionTests
    {
        private const string MachineId = "MECTT03";
        private const string CircuitName = "AC Rack 2-1";
        /// <summary>清单里没有的电缆型号：规划出未匹配电缆行，也推不出软管直径。</summary>
        private const string UnknownCable = "UNKNOWN-CABLE";
        /// <summary>清单里的电缆写法（别名 3*2.5）：自然匹配，并推出 20mm 软管。</summary>
        private const string KnownCable = "ZB-YJVR-3*2.5";
        /// <summary>清单里没有的线管规格：规划器给出兜底文本的未匹配行。</summary>
        private const string Rigid16 = "镀锌穿线管16mm";
        private const string Rigid16Identity = Rigid16 + "|1.名称:" + Rigid16;
        private static readonly DateTime Now = new DateTime(2026, 11, 29, 8, 0, 0,
            DateTimeKind.Utc);

        /// <summary>让已保存的替代项不能沿用的六种原因（D-060：一律不猜，照旧询问）。</summary>
        public enum RestoreBlocker
        {
            NoPreviousRecord,
            NoSavedSubstitutions,
            NoCatalog,
            ChangedSpec,
            DeletedCatalogItem,
            RecategorizedCatalogItem
        }

        // ------------------------------------------------------------------ A. 标记

        [Fact]
        public void ReplaceWithCatalogItem_OnUnmatchedRow_MarksSubstitutionWithOriginalIdentity()
        {
            // D-060：原本未匹配的行被选了固定清单项目 = 一条替代。记住的是替换**之前**的
            // 原始行身份（规划器的兜底文本，带着未匹配的规格）——替换后行本身已是匹配行。
            BoqCatalogIndex catalog = CreateCatalog();
            FillReviewData review = Replan(catalog, Machine(), Rigid16);
            FillReviewItem conduit = SingleRow(review, TableFillCategory.RigidConduit);
            Assert.False(conduit.CatalogMatched);
            Assert.False(conduit.Included);
            Assert.False(conduit.IsSubstitution);
            Assert.Equal(Rigid16Identity, FillCatalogSubstitution.SourceKey(conduit));

            review.ReplaceWithCatalogItem(conduit, catalog.FindByCode("3.1"), catalog);

            Assert.Equal(Rigid16Identity, conduit.SubstitutionSource);
            Assert.True(conduit.IsSubstitution);
            Assert.True(conduit.CatalogMatched);
            Assert.True(conduit.Included);
            Assert.Equal("3.1", conduit.Code);
            Assert.Equal("镀锌穿线管", conduit.Name);
        }

        [Fact]
        public void ReplaceWithCatalogItem_OnNaturallyMatchedRow_IsNotASubstitution()
        {
            // 规划器本来就匹配上的行（38mm 线管在清单里）换成别的项目：不算替代、不落盘。
            BoqCatalogIndex catalog = CreateCatalog();
            FillReviewData review = Replan(catalog, Machine(), "镀锌穿线管38mm");
            FillReviewItem conduit = SingleRow(review, TableFillCategory.RigidConduit);
            Assert.True(conduit.CatalogMatched);
            Assert.Equal("3.3", conduit.Code);

            review.ReplaceWithCatalogItem(conduit, catalog.FindByCode("3.4"), catalog);

            Assert.Equal("3.4", conduit.Code);
            Assert.True(conduit.CatalogMatched);
            Assert.False(conduit.IsSubstitution);
            Assert.Equal("", conduit.SubstitutionSource);
            Assert.Empty(FillCatalogSubstitution.FromReview(review));
        }

        [Fact]
        public void SetCableModel_OnUnmatchedCableRow_MarksSubstitutionWithOriginalIdentity()
        {
            // 电缆没有更严的专用守卫，走同一套替代机制：从清单里选到型号即标记。
            BoqCatalogIndex catalog = CreateCatalog();
            FillReviewData review = Replan(catalog, Machine());
            FillReviewItem cable = review.CableItem();
            Assert.True(cable.RequiresCatalogConfirmation);
            string originalIdentity = "电缆|" + string.Format(FillTemplates.CableDesc,
                UnknownCable);
            Assert.Equal(originalIdentity, FillCatalogSubstitution.SourceKey(cable));

            review.SetCableModel("3*6", catalog);

            Assert.True(cable.CatalogMatched);
            Assert.True(cable.Included);
            Assert.Equal("1.7", cable.Code);
            Assert.True(cable.IsSubstitution);
            Assert.Equal(originalIdentity, cable.SubstitutionSource);
        }

        [Fact]
        public void ReplaceWithCatalogItem_SecondReplacementOnSameRow_KeepsOriginalSource()
        {
            // 同一条原始行改选别的项目：替代项仍是「原始行 → 编码」，原始身份不变，
            // 只换编码（落盘一条，以后一次的选择为准）。
            BoqCatalogIndex catalog = CreateCatalog();
            FillReviewData review = Replan(catalog, Machine(), Rigid16);
            FillReviewItem conduit = SingleRow(review, TableFillCategory.RigidConduit);
            review.ReplaceWithCatalogItem(conduit, catalog.FindByCode("3.1"), catalog);
            review.ReplaceWithCatalogItem(conduit, catalog.FindByCode("3.2"), catalog);

            Assert.Equal("3.2", conduit.Code);
            Assert.True(conduit.IsSubstitution);
            Assert.Equal(Rigid16Identity, conduit.SubstitutionSource);

            FrameInfoJsonSubstitution saved = Assert.Single(
                FillCatalogSubstitution.FromReview(review));
            Assert.Equal("RigidConduit", saved.Category);
            Assert.Equal(Rigid16Identity, saved.Source);
            Assert.Equal("3.2", saved.Code);
        }

        [Fact]
        public void Snapshot_CopiesSubstitutionMarkerAndSource()
        {
            BoqCatalogIndex catalog = CreateCatalog();
            FillReviewData review = Replan(catalog, Machine(), Rigid16);
            FillReviewItem conduit = SingleRow(review, TableFillCategory.RigidConduit);
            review.ReplaceWithCatalogItem(conduit, catalog.FindByCode("3.1"), catalog);

            FillReviewData snapshot = review.Snapshot();

            FillReviewItem copy = SingleRow(snapshot, TableFillCategory.RigidConduit);
            Assert.NotSame(conduit, copy);
            Assert.Equal(conduit.Code, copy.Code);
            Assert.True(copy.IsSubstitution);
            Assert.Equal(Rigid16Identity, copy.SubstitutionSource);
            // 没被替代的行照旧没有标记。
            FillReviewItem cable = snapshot.CableItem();
            Assert.False(cable.IsSubstitution);
            Assert.Equal("", cable.SubstitutionSource);
        }

        [Fact]
        public void SetFlexibleConduitDiameter_OnExistingSubstitutedHoseRow_ClearsSubstitutionMarker()
        {
            // 直径变了就是另一条原始行：按旧直径确认的替代不能挂到新直径上。
            BoqCatalogIndex catalog = CreateCatalog();
            FillReviewData review = Replan(catalog, Machine(KnownCable));
            FillReviewItem hose = review.FlexibleConduitItem();
            Assert.NotNull(hose);
            Assert.True(hose.RequiresCatalogConfirmation);
            review.ReplaceWithCatalogItem(hose, catalog.FindByCode("3.6"), catalog);
            Assert.True(hose.IsSubstitution);
            Assert.NotEqual("", hose.SubstitutionSource);

            FillReviewItem same = review.SetFlexibleConduitDiameter("38", catalog,
                FillPlanningOptions.Default);

            Assert.Same(hose, same);
            Assert.Equal("3.7", hose.Code);
            Assert.True(hose.CatalogMatched);
            Assert.False(hose.IsSubstitution);
            Assert.Equal("", hose.SubstitutionSource);
        }

        // ------------------------------------------------------------------ B. FromReview

        [Fact]
        public void FromReview_ReturnsOnlyConfirmedSubstitutionsWithEnumCategoryNames()
        {
            // 只收「原为未匹配、用户选了固定清单项目」的行；类别用枚举名（稳定、与界面
            // 语言无关）。自然匹配行、未匹配行、手动添加的行都不算。
            BoqCatalogIndex catalog = CreateCatalog();
            FillReviewData review = FillReviewData.Create(Machine(), new[]
            {
                // 自然匹配的线管（38mm 在清单里）。
                Row(TableFillCategory.RigidConduit, "镀锌穿线管",
                    "1.名称:镀锌穿线管\\P2.规格:38mm", "3.3", true),
                // 未匹配、也没被用户替代的线管。
                Row(TableFillCategory.RigidConduit, Rigid16, "1.名称:" + Rigid16, "", false),
                // 未匹配、随后被用户选了固定清单项目的四行。
                Row(TableFillCategory.RigidConduit, "镀锌穿线管25mm",
                    "1.名称:镀锌穿线管25mm", "", false),
                Row(TableFillCategory.FlexibleConduit, "包塑金属软管",
                    string.Format(FillTemplates.ConduitDesc, "20"), "", false),
                Row(TableFillCategory.Outlet, "插座", "1.名称:插座\\P2.额定电流:63A", "", false),
                Row(TableFillCategory.Breaker, "断路器", "1.名称:断路器 3P63A(I-LINE)", "",
                    false)
            }, FillPlanningOptions.Default);
            review.ReplaceWithCatalogItem(SingleRow(review, TableFillCategory.RigidConduit,
                "镀锌穿线管25mm"), catalog.FindByCode("3.2"), catalog);
            review.ReplaceWithCatalogItem(review.FlexibleConduitItem(),
                catalog.FindByCode("3.6"), catalog);
            review.ReplaceWithCatalogItem(SingleRow(review, TableFillCategory.Outlet),
                catalog.FindByCode("8.1"), catalog);
            review.ReplaceWithCatalogItem(SingleRow(review, TableFillCategory.Breaker),
                catalog.FindByCode("6.8"), catalog);
            // 手动添加：行是清单项目，但不是对某条未匹配行的替代。
            review.AddCatalogItem(catalog.FindByCode("3.4"), "2");

            List<FrameInfoJsonSubstitution> entries =
                FillCatalogSubstitution.FromReview(review);

            Assert.Equal(new[] { "RigidConduit", "FlexibleConduit", "Outlet", "Breaker" },
                entries.Select(entry => entry.Category));
            Assert.Equal(new[] { "3.2", "3.6", "8.1", "6.8" },
                entries.Select(entry => entry.Code));
            Assert.Equal(new[]
            {
                "镀锌穿线管25mm|1.名称:镀锌穿线管25mm",
                "包塑金属软管|" + string.Format(FillTemplates.ConduitDesc, "20"),
                "插座|1.名称:插座\\P2.额定电流:63A",
                "断路器|1.名称:断路器 3P63A(I-LINE)"
            }, entries.Select(entry => entry.Source));
        }

        [Fact]
        public void FromReview_RequiresMatchedRowWithCodeAndSource()
        {
            // 四个条件缺一不收：IsSubstitution、CatalogMatched、编码非空、原始身份非空。
            // 前两行是构造出来的状态（正常操作到不了），只为逐个钉住条件；第三行走
            // 真实替代流程作对照，说明 FromReview 本身是生效的。
            BoqCatalogIndex catalog = CreateCatalog();
            FillReviewData review = FillReviewData.Create(Machine(), new[]
            {
                // 行未匹配——即使还带着编码与标记，也没有可落盘的清单身份。
                Row(TableFillCategory.RigidConduit, Rigid16, "1.名称:" + Rigid16, "3.1",
                    false),
                // 没有原始身份：无从知道它替代的是哪一行。
                Row(TableFillCategory.Outlet, "插座", "1.名称:插座\\P2.额定电流:10~16A",
                    "8.1", true),
                Row(TableFillCategory.RigidConduit, "镀锌穿线管25mm", "1.名称:镀锌穿线管25mm",
                    "", false)
            }, FillPlanningOptions.Default);
            FillReviewItem unmatched = review.Items[0];
            unmatched.IsSubstitution = true;
            unmatched.SubstitutionSource = Rigid16Identity;
            FillReviewItem sourceless = review.Items[1];
            sourceless.IsSubstitution = true;
            sourceless.SubstitutionSource = "";
            review.ReplaceWithCatalogItem(review.Items[2], catalog.FindByCode("3.2"),
                catalog);

            List<FrameInfoJsonSubstitution> entries =
                FillCatalogSubstitution.FromReview(review);

            FrameInfoJsonSubstitution entry = Assert.Single(entries);
            Assert.Equal("RigidConduit", entry.Category);
            Assert.Equal("镀锌穿线管25mm|1.名称:镀锌穿线管25mm", entry.Source);
            Assert.Equal("3.2", entry.Code);
        }

        [Fact]
        public void FromReview_SkipsBusPlugBox_WhichKeepsItsDedicatedField()
        {
            // 母线插接箱不进 substitutions：它有专用字段 cable.busPlugBoxCode，沿用条件
            // 也更严（D-015：上游类型与配电信息都不变才沿用）。替代标记照打，只是
            // FromReview 不收、改由专用字段落盘。
            BoqCatalogIndex catalog = CreateCatalog();
            FillReviewData review = Replan(catalog, BusPlugBoxMachine("63A"), Rigid16);
            FillReviewItem box = review.BusPlugBoxItem();
            Assert.True(box.RequiresCatalogConfirmation);
            review.ReplaceWithCatalogItem(box, catalog.FindByCode("5.6"), catalog);
            Assert.True(box.IsSubstitution);
            // 对照：同一次确认里的线管替代项照常进 substitutions。
            review.ReplaceWithCatalogItem(SingleRow(review, TableFillCategory.RigidConduit),
                catalog.FindByCode("3.1"), catalog);

            FrameInfoJsonSubstitution saved = Assert.Single(
                FillCatalogSubstitution.FromReview(review));
            Assert.Equal("RigidConduit", saved.Category);
            Assert.Equal("3.1", saved.Code);

            FrameInfoJsonRecord next = FrameInfoJsonRecordUpdater.Update(null,
                review.Machine, review, "U1F", Now);
            Assert.Equal("5.6", next.BoqBusPlugBoxCode);
            FrameInfoJsonSubstitution stored = Assert.Single(next.Substitutions);
            Assert.Equal("RigidConduit", stored.Category);
        }

        [Fact]
        public void FromReview_SameCategoryAndSource_CollapsesToLatestCode()
        {
            // 同一条原始行（同类别、同名称、同描述）被替换了两次：只落一条，编码是
            // 后一次的选择。
            BoqCatalogIndex catalog = CreateCatalog();
            FillReviewData review = FillReviewData.Create(Machine(), new[]
            {
                Row(TableFillCategory.RigidConduit, Rigid16, "1.名称:" + Rigid16, "", false),
                Row(TableFillCategory.RigidConduit, Rigid16, "1.名称:" + Rigid16, "", false)
            }, FillPlanningOptions.Default);
            review.ReplaceWithCatalogItem(review.Items[0],
                catalog.FindByCode("3.1"), catalog);
            review.ReplaceWithCatalogItem(review.Items[1],
                catalog.FindByCode("3.2"), catalog);

            FrameInfoJsonSubstitution entry = Assert.Single(
                FillCatalogSubstitution.FromReview(review));

            Assert.Equal("RigidConduit", entry.Category);
            Assert.Equal(Rigid16Identity, entry.Source);
            Assert.Equal("3.2", entry.Code);
        }

        [Fact]
        public void FromReview_CapsEntriesAtMaxSubstitutions()
        {
            Assert.Equal(12, FrameInfoJsonCodec.MaxSubstitutions);

            BoqCatalogIndex catalog = CreateCatalog();
            var rows = new List<TableFillRow>();
            for (int index = 0; index < FrameInfoJsonCodec.MaxSubstitutions + 3; index++)
            {
                string spec = "镀锌穿线管" + (100 + index) + "mm";
                rows.Add(Row(TableFillCategory.RigidConduit, spec, "1.名称:" + spec, "",
                    false));
            }
            FillReviewData review = FillReviewData.Create(Machine(), rows,
                FillPlanningOptions.Default);
            foreach (FillReviewItem item in review.Items)
                review.ReplaceWithCatalogItem(item, catalog.FindByCode("3.1"), catalog);
            AssertCount(FrameInfoJsonCodec.MaxSubstitutions + 3,
                review.Items.Where(item => item.IsSubstitution).ToList());

            List<FrameInfoJsonSubstitution> entries =
                FillCatalogSubstitution.FromReview(review);

            // 截到上限；留下的每条都对应一条确认过的替代（不重复、不凭空多出）。
            AssertCount(FrameInfoJsonCodec.MaxSubstitutions, entries);
            AssertCount(entries.Count, entries.Select(entry => entry.Source).Distinct().ToList());
            Assert.All(entries, entry => Assert.Equal("RigidConduit", entry.Category));
            Assert.All(entries, entry => Assert.Contains(entry.Source,
                review.Items.Select(item => item.SubstitutionSource)));
        }

        // ------------------------------------------------------------------ C. Restore

        [Fact]
        public void Restore_ReplacesReplannedUnmatchedRowWithSavedCatalogItem()
        {
            // U1F：线管 16mm 不在清单里，用户选了 3.1（20mm 镀锌穿线管），写入 frameinfo_json。
            BoqCatalogIndex catalog = CreateCatalog();
            FrameInfoJsonRecord saved = SavedRecord(ConfirmRigidConduit(catalog, Rigid16, "3.1"));
            FrameInfoJsonSubstitution savedEntry = Assert.Single(saved.Substitutions);
            Assert.Equal("RigidConduit", savedEntry.Category);
            Assert.Equal(Rigid16Identity, savedEntry.Source);
            Assert.Equal("3.1", savedEntry.Code);

            // U1U：同样的输入重新规划出同一条未匹配行 → 直接沿用，不再让用户重选。
            FillReviewData review = Replan(catalog, Machine(), Rigid16);
            FillReviewItem conduit = SingleRow(review, TableFillCategory.RigidConduit);
            Assert.True(conduit.RequiresCatalogConfirmation);

            List<FillReviewItem> restored = FillCatalogSubstitution.Restore(review, saved,
                catalog);

            Assert.Same(conduit, Assert.Single(restored));
            Assert.True(conduit.CatalogMatched);
            Assert.True(conduit.Included);
            Assert.Equal("3.1", conduit.Code);
            Assert.True(conduit.IsSubstitution);
            Assert.Equal(Rigid16Identity, conduit.SubstitutionSource);

            // 沿用回来的替代项带着标记原样续写：下次 U1U 仍然沿用。
            FrameInfoJsonRecord rewritten = FrameInfoJsonRecordUpdater.Update(saved,
                review.Machine, review, "U1U", Now);
            Assert.Equal(Triplets(saved.Substitutions), Triplets(rewritten.Substitutions));
        }

        [Theory]
        [InlineData(RestoreBlocker.NoPreviousRecord)]
        [InlineData(RestoreBlocker.NoSavedSubstitutions)]
        [InlineData(RestoreBlocker.NoCatalog)]
        [InlineData(RestoreBlocker.ChangedSpec)]
        [InlineData(RestoreBlocker.DeletedCatalogItem)]
        [InlineData(RestoreBlocker.RecategorizedCatalogItem)]
        public void Restore_ReturnsEmptyWhenSavedSubstitutionCannotBeReused(
            RestoreBlocker blocker)
        {
            // D-060：记录缺失、没有替代项、规格变了、清单项目已删除或改了类别——
            // 一律不沿用、照旧询问，不猜。
            BoqCatalogIndex catalog = CreateCatalog();
            FrameInfoJsonRecord saved = SavedRecord(ConfirmRigidConduit(catalog, Rigid16, "3.1"));
            string spec = Rigid16;
            switch (blocker)
            {
                case RestoreBlocker.NoPreviousRecord:
                    saved = null;
                    break;
                case RestoreBlocker.NoSavedSubstitutions:
                    saved.Substitutions.Clear();
                    break;
                case RestoreBlocker.NoCatalog:
                    catalog = null;
                    break;
                case RestoreBlocker.ChangedSpec:
                    // 图上规格变了：重新规划出的未匹配行与记录里的原始身份对不上。
                    spec = "镀锌穿线管17mm";
                    break;
                case RestoreBlocker.DeletedCatalogItem:
                    catalog = CatalogWithout("3.1");
                    break;
                case RestoreBlocker.RecategorizedCatalogItem:
                    catalog = CatalogWithCategory("3.1", "软管");
                    break;
            }

            FillReviewData review = Replan(catalog ?? CreateCatalog(), Machine(), spec);
            FillReviewItem conduit = SingleRow(review, TableFillCategory.RigidConduit);
            string identity = FillCatalogSubstitution.SourceKey(conduit);
            Assert.True(conduit.RequiresCatalogConfirmation);

            List<FillReviewItem> restored = FillCatalogSubstitution.Restore(review, saved,
                catalog);

            Assert.Empty(restored);
            Assert.Equal(identity, FillCatalogSubstitution.SourceKey(conduit));
            Assert.False(conduit.CatalogMatched);
            Assert.False(conduit.Included);
            Assert.Equal("", conduit.Code);
            Assert.False(conduit.IsSubstitution);
        }

        [Theory]
        [InlineData("PANEL-A", "PANEL-B", true, false)]
        [InlineData("", "PANEL-B", true, false)]
        [InlineData("", "", true, false)]
        [InlineData("panel-b 1-2(41/Ab)", "PANEL-B", true, true)]
        [InlineData("PANEL-A", "PANEL-B", false, true)]
        [InlineData("", "PANEL-B", false, true)]
        public void Restore_UsesUpstreamUnlessWorkbookNameIsUnique(string previousFeed,
            string selectedFeed, bool sameNamePeer, bool shouldReuse)
        {
            var catalog = CreateCatalog();
            var saved = SavedRecord(ConfirmRigidConduit(catalog, Rigid16, "3.1"));
            saved.Fr = previousFeed;
            var selected = Machine();
            selected.Fr = selectedFeed;
            var peer = Machine();
            peer.Fr = "PANEL-A";
            if (!sameNamePeer) peer.MachineId = "OTHER";
            var review = Replan(catalog, selected, Rigid16);

            var restored = FillCatalogSubstitution.Restore(review, saved, catalog,
                new[] { peer, selected });
            Assert.Equal(shouldReuse, restored.Any());
            Assert.Equal(!shouldReuse, SingleRow(review, TableFillCategory.RigidConduit)
                .RequiresCatalogConfirmation);
        }

        [Theory]
        [InlineData("OTHER-MACHINE", CircuitName, false)]
        [InlineData(MachineId, "Different circuit", false)]
        [InlineData("MECTT 03", "ac rack 2-1", true)]
        public void Restore_OnlyReusesRecordOfThisMachineAndCircuit(string recordMachineId,
            string recordDeviceName, bool reused)
        {
            // D-060：记录必须属于本机台/本回路（与母线插接箱恢复同口径——
            // IdentityTextNormalizer：忽略空白与大小写）；他机台/他回路的记录即使
            // 条目对得上也不沿用。
            BoqCatalogIndex catalog = CreateCatalog();
            FrameInfoJsonRecord saved = SavedRecord(ConfirmRigidConduit(catalog, Rigid16, "3.1"));
            saved.MachineId = recordMachineId;
            saved.DeviceName = recordDeviceName;
            FillReviewData review = Replan(catalog, Machine(), Rigid16);
            FillReviewItem conduit = SingleRow(review, TableFillCategory.RigidConduit);

            List<FillReviewItem> restored = FillCatalogSubstitution.Restore(review, saved,
                catalog);

            if (reused)
            {
                Assert.Same(conduit, Assert.Single(restored));
                Assert.True(conduit.CatalogMatched);
                Assert.Equal("3.1", conduit.Code);
                Assert.True(conduit.IsSubstitution);
            }
            else
            {
                Assert.Empty(restored);
                Assert.False(conduit.CatalogMatched);
                Assert.Equal("", conduit.Code);
                Assert.False(conduit.IsSubstitution);
            }
        }

        [Fact]
        public void Restore_CableSubstitutionRebuildsDerivedHoseRowAndReusesItsSubstitution()
        {
            // U1F：电缆型号不在清单里 → 未匹配电缆行、没有软管行。用户选了 1.1（3*2.5），
            // 电缆随之推出的 20mm 软管行清单里也没有 → 用户又为它选了 3.6（25mm）。
            BoqCatalogIndex catalog = CreateCatalog();
            FillReviewData confirmed = Replan(catalog, Machine());
            Assert.Null(confirmed.FlexibleConduitItem());
            confirmed.ReplaceWithCatalogItem(confirmed.CableItem(),
                catalog.FindByCode("1.1"), catalog);
            FillReviewItem hose = confirmed.FlexibleConduitItem();
            Assert.NotNull(hose);
            Assert.True(hose.RequiresCatalogConfirmation);
            confirmed.ReplaceWithCatalogItem(hose, catalog.FindByCode("3.6"), catalog);
            FrameInfoJsonRecord saved = SavedRecord(confirmed);
            Assert.Equal(new[] { "Cable", "FlexibleConduit" },
                saved.Substitutions.Select(entry => entry.Category));

            // U1U：同样的输入重新规划——仍是未匹配电缆行，仍然没有软管行。
            FillReviewData review = Replan(catalog, Machine());
            FillReviewItem cable = review.CableItem();
            Assert.Null(review.FlexibleConduitItem());

            // 一次 Restore：先沿用电缆，随之生成的软管行在同一次调用里接着沿用。
            List<FillReviewItem> restored = FillCatalogSubstitution.Restore(review, saved,
                catalog);

            FillReviewItem restoredHose = review.FlexibleConduitItem();
            Assert.NotNull(restoredHose);
            Assert.Equal(new[] { cable, restoredHose }, restored);
            Assert.Equal("1.1", cable.Code);
            Assert.True(cable.CatalogMatched);
            Assert.True(cable.Included);
            Assert.True(cable.IsSubstitution);
            Assert.Equal("3.6", restoredHose.Code);
            Assert.True(restoredHose.CatalogMatched);
            Assert.True(restoredHose.Included);
            Assert.True(restoredHose.IsSubstitution);
            Assert.Equal(hose.SubstitutionSource, restoredHose.SubstitutionSource);
        }

        [Fact]
        public void Restore_IsIdempotent_SecondCallReturnsEmpty()
        {
            // 每恢复一行它就不再是未匹配行：对已沿用过的清单再调用一次没有可恢复的行，
            // 不会重复恢复、不会循环。
            BoqCatalogIndex catalog = CreateCatalog();
            FrameInfoJsonRecord saved = SavedRecord(ConfirmRigidConduit(catalog, Rigid16, "3.1"));
            FillReviewData review = Replan(catalog, Machine(), Rigid16);
            FillReviewItem conduit = SingleRow(review, TableFillCategory.RigidConduit);
            AssertCount(1, FillCatalogSubstitution.Restore(review, saved, catalog));

            List<FillReviewItem> second = FillCatalogSubstitution.Restore(review, saved,
                catalog);

            Assert.Empty(second);
            Assert.Equal("3.1", conduit.Code);
            Assert.Equal(Rigid16Identity, conduit.SubstitutionSource);
            AssertCount(1, FillCatalogSubstitution.FromReview(review));
        }

        [Fact]
        public void Restore_IgnoresSavedEntryWithoutUnmatchedCounterpart()
        {
            BoqCatalogIndex catalog = CreateCatalog();
            // 上次确认了两条替代：电缆 UNKNOWN-CABLE→1.7（3*6）、线管 16mm→3.2。
            FillReviewData confirmed = Replan(catalog, Machine(), Rigid16);
            confirmed.ReplaceWithCatalogItem(confirmed.CableItem(),
                catalog.FindByCode("1.7"), catalog);
            confirmed.ReplaceWithCatalogItem(
                SingleRow(confirmed, TableFillCategory.RigidConduit),
                catalog.FindByCode("3.2"), catalog);
            FrameInfoJsonRecord saved = SavedRecord(confirmed);
            AssertCount(2, saved.Substitutions);

            // 情况一：这两行现在都能自然匹配（工作簿电缆改成清单里的写法，图上规格
            // 变成清单里有的 20mm → 3.1，与记录里的替代 3.2 不同）——替代项没有对应的
            // 未匹配行，不碰这两行。
            FillReviewData matched = Replan(catalog, Machine("ZB-YJVR-3*6"), "镀锌穿线管20mm");
            FillReviewItem naturalCable = matched.CableItem();
            FillReviewItem naturalConduit = SingleRow(matched, TableFillCategory.RigidConduit);
            Assert.True(naturalCable.CatalogMatched);
            Assert.True(naturalConduit.CatalogMatched);
            Assert.Equal("3.1", naturalConduit.Code);

            List<FillReviewItem> restored = FillCatalogSubstitution.Restore(matched, saved,
                catalog);

            Assert.Empty(restored);
            Assert.Equal("1.7", naturalCable.Code);
            Assert.Equal("3.1", naturalConduit.Code);
            Assert.All(matched.Items, item => Assert.False(item.IsSubstitution));

            // 情况二：记录里那条类别的行这次根本没规划出来（统计里没有线管）。
            FrameInfoJsonRecord conduitOnly = SavedRecord(
                ConfirmRigidConduit(catalog, Rigid16, "3.2"));
            FillReviewData noConduit = Replan(catalog, Machine());
            FillReviewItem cable = noConduit.CableItem();
            Assert.Null(SingleRowOrNull(noConduit, TableFillCategory.RigidConduit));

            List<FillReviewItem> ignored = FillCatalogSubstitution.Restore(noConduit,
                conduitOnly, catalog);

            Assert.Empty(ignored);
            Assert.True(cable.RequiresCatalogConfirmation);
        }

        [Fact]
        public void Restore_NeverRestoresBusPlugBoxRow()
        {
            // 母线插接箱只由 RestoreBusPlugBoxChoice 按专用字段和 D-015 的更严条件恢复。
            // 即便记录的 substitutions 里带着一条类别与原始身份都对得上的条目，
            // 这里也不沿用——否则会绕过那道更严的守卫。
            BoqCatalogIndex catalog = CreateCatalog();
            FillReviewData review = Replan(catalog, BusPlugBoxMachine("63A"), Rigid16);
            FillReviewItem box = review.BusPlugBoxItem();
            FillReviewItem conduit = SingleRow(review, TableFillCategory.RigidConduit);
            Assert.True(box.RequiresCatalogConfirmation);
            Assert.True(conduit.RequiresCatalogConfirmation);
            var saved = new FrameInfoJsonRecord { MachineId = MachineId, DeviceName = CircuitName };
            saved.Substitutions.Add(new FrameInfoJsonSubstitution
            {
                Category = "BusPlugBox",
                Source = FillCatalogSubstitution.SourceKey(box),
                Code = "5.6"
            });
            saved.Substitutions.Add(new FrameInfoJsonSubstitution
            {
                Category = "RigidConduit", Source = Rigid16Identity, Code = "3.1"
            });

            List<FillReviewItem> restored = FillCatalogSubstitution.Restore(review, saved,
                catalog);

            // 对照：同一次调用里的线管替代项照常沿用——说明这次 Restore 是生效的，
            // 母线插接箱行是被专门跳过的，不是被别的守卫整体挡掉。
            Assert.Same(conduit, Assert.Single(restored));
            Assert.Equal("3.1", conduit.Code);
            Assert.False(box.CatalogMatched);
            Assert.False(box.Included);
            Assert.Equal("", box.Code);
            Assert.False(box.IsSubstitution);
        }

        // ------------------------------------------------------------------ D. 编解码与记录

        [Fact]
        public void RoundTrip_PreservesSubstitutionsOnTheV2WireShape()
        {
            var source = new FrameInfoJsonRecord { MachineId = MachineId, DeviceName = CircuitName };
            source.Substitutions.Add(new FrameInfoJsonSubstitution
            {
                Category = "Cable",
                Source = "电缆|1.名称:" + UnknownCable + "mm²单芯电缆\\P2.配线形式:穿管或桥架敷设",
                Code = "1.1"
            });
            source.Substitutions.Add(new FrameInfoJsonSubstitution
            {
                Category = "RigidConduit", Source = Rigid16Identity, Code = "3.1"
            });
            source.Substitutions.Add(new FrameInfoJsonSubstitution
            {
                Category = "FlexibleConduit",
                Source = "包塑金属软管|1.名称:20mm(1-1/2\")包塑金属软管",
                Code = "3.6"
            });

            string json = FrameInfoJsonCodec.Serialize(source);

            // 线上形状：顶层 substitutions 数组，元素键名 category / from / code。
            var root = (IDictionary<string, object>)new JavaScriptSerializer()
                .DeserializeObject(json);
            List<object> wired = ((IEnumerable)root["substitutions"]).Cast<object>().ToList();
            AssertCount(3, wired);
            var first = (IDictionary<string, object>)wired[0];
            Assert.Equal(new[] { "category", "code", "from" }, first.Keys.OrderBy(key => key));
            Assert.Equal("Cable", first["category"]);
            Assert.Equal("1.1", first["code"]);

            FrameInfoJsonRecord actual = FrameInfoJsonCodec.Parse(json);

            Assert.NotNull(actual);
            Assert.Equal(Triplets(source.Substitutions), Triplets(actual.Substitutions));
        }

        [Fact]
        public void Parse_V2PayloadWithoutSubstitutionsKey_ReadsEmptyListAndKeepsEveryOtherField()
        {
            // D-060 之前写入的 v2 载荷没有 substitutions 键：照常解析，替代项读成空列表
            // （首次 U1U 照旧询问一次），其余字段一个不少。
            var source = new FrameInfoJsonRecord
            {
                MachineId = MachineId,
                DeviceName = CircuitName,
                Region = "A区",
                OriginalCableModel = "OLD",
                BoqCableModel = "NEW",
                BoqBusPlugBoxCode = "5.6",
                Fr = "FR-01",
                Detail = "N208",
                Seq = "2",
                HoseDiameter = "20",
                Next = "母线插接口",
                UpstreamAxis = "U1",
                DownstreamAxis = "D1",
                DeviceFloor = "F1",
                PanelFloor = "F2",
                FacilitySwitch = "SW",
                MeasuredCableM = "10",
                PanelReserveMm = "1200",
                DeviceReserveMm = "500",
                TotalCableM = "11.7",
                LastModifiedUtc = "2026-11-01T08:00:00Z",
                LastModifiedUser = "tester",
                FilledUtc = "2026-11-01T08:00:00Z",
                LastCommand = "U1U",
                FrameHandle = "ABC"
            };
            source.Substitutions.Add(new FrameInfoJsonSubstitution
            {
                Category = "Outlet", Source = "插座|1.名称:插座", Code = "8.1"
            });
            source.Changes.Add(new FrameInfoJsonChange
            {
                Field = "BoqCableModel", Before = "OLD", After = "NEW", Command = "U1U"
            });
            // 从真实载荷里把 substitutions 键去掉 = 老版本插件写出的 v2 载荷。
            var root = (IDictionary<string, object>)new JavaScriptSerializer()
                .DeserializeObject(FrameInfoJsonCodec.Serialize(source));
            root.Remove("substitutions");
            string legacy = new JavaScriptSerializer().Serialize(root);
            Assert.DoesNotContain("substitutions", legacy);

            FrameInfoJsonRecord actual = FrameInfoJsonCodec.Parse(legacy);

            Assert.NotNull(actual);
            Assert.Equal("2", actual.SchemaVersion);
            Assert.Empty(actual.Substitutions);
            Assert.Equal(MachineId, actual.MachineId);
            Assert.Equal(CircuitName, actual.DeviceName);
            Assert.Equal("A区", actual.Region);
            Assert.Equal("OLD", actual.OriginalCableModel);
            Assert.Equal("NEW", actual.BoqCableModel);
            Assert.Equal("5.6", actual.BoqBusPlugBoxCode);
            Assert.Equal("FR-01", actual.Fr);
            Assert.Equal("N208", actual.Detail);
            Assert.Equal("2", actual.Seq);
            Assert.Equal("20", actual.HoseDiameter);
            Assert.Equal("母线插接口", actual.Next);
            Assert.Equal("U1", actual.UpstreamAxis);
            Assert.Equal("D1", actual.DownstreamAxis);
            Assert.Equal("F1", actual.DeviceFloor);
            Assert.Equal("F2", actual.PanelFloor);
            Assert.Equal("SW", actual.FacilitySwitch);
            Assert.Equal("10", actual.MeasuredCableM);
            Assert.Equal("1200", actual.PanelReserveMm);
            Assert.Equal("500", actual.DeviceReserveMm);
            Assert.Equal("11.7", actual.TotalCableM);
            Assert.Equal("2026-11-01T08:00:00Z", actual.LastModifiedUtc);
            Assert.Equal("tester", actual.LastModifiedUser);
            Assert.Equal("2026-11-01T08:00:00Z", actual.FilledUtc);
            Assert.Equal("U1U", actual.LastCommand);
            Assert.Equal("ABC", actual.FrameHandle);
            FrameInfoJsonChange change = Assert.Single(actual.Changes);
            Assert.Equal("BoqCableModel", change.Field);
            Assert.Equal("OLD", change.Before);
            Assert.Equal("NEW", change.After);
        }

        [Fact]
        public void Parse_SkipsMalformedSubstitutionEntriesWithoutFailing()
        {
            // 残缺条目跳过、整份载荷照常解析：非对象元素、缺 category / from、
            // category 或 from 为空。类别与原始身份俱全的条目保留。
            const string json = @"{""schemaVersion"":""2"",
""identity"":{""machineId"":""MECTT03"",""deviceName"":""AC Rack 2-1"",""region"":""""},
""substitutions"":[
  ""not-an-object"", 42, null, [""x""],
  {""from"":""s1"",""code"":""3.1""},
  {""category"":""RigidConduit"",""code"":""3.1""},
  {""category"":"" "",""from"":""s"",""code"":""3.1""},
  {""category"":""RigidConduit"",""from"":"""",""code"":""3.1""},
  {""category"":""RigidConduit"",""from"":""镀锌穿线管16mm|1.名称:镀锌穿线管16mm"",""code"":""3.1""},
  {""category"":""Outlet"",""from"":""插座|1.名称:插座\\P2.额定电流:63A"",""code"":""8.1""}],
""changes"":[{""ts"":""2026-11-29T08:00:00Z"",""cmd"":""U1F"",""field"":""Substitutions"",""from"":"""",""to"":""线管 3.1；插座 8.1""}]}";

            FrameInfoJsonRecord actual = FrameInfoJsonCodec.Parse(json);

            Assert.NotNull(actual);
            Assert.Equal("MECTT03", actual.MachineId);
            Assert.Equal(new[] { "RigidConduit", "Outlet" },
                actual.Substitutions.Select(entry => entry.Category));
            Assert.Equal(new[]
            {
                "镀锌穿线管16mm|1.名称:镀锌穿线管16mm",
                "插座|1.名称:插座\\P2.额定电流:63A"
            }, actual.Substitutions.Select(entry => entry.Source));
            Assert.Equal(new[] { "3.1", "8.1" },
                actual.Substitutions.Select(entry => entry.Code));
            FrameInfoJsonChange change = Assert.Single(actual.Changes);
            Assert.Equal("线管 3.1；插座 8.1", change.After);
        }

        [Fact]
        public void ParseAndRestore_IgnoreSavedEntryWithoutCatalogCode()
        {
            // 没有清单编码的条目不是替代项：解析时丢弃；内存记录里带着它也不拿空编码
            // 去查清单（FindByCode("") 可能撞上无编码的清单行，替换随之抛异常）。
            const string json = @"{""schemaVersion"":""2"",
""identity"":{""machineId"":""MECTT03"",""deviceName"":""AC Rack 2-1"",""region"":""""},
""substitutions"":[
  {""category"":""RigidConduit"",""from"":""镀锌穿线管16mm|1.名称:镀锌穿线管16mm""},
  {""category"":""RigidConduit"",""from"":""插座|1.名称:插座"",""code"":"" ""}]}";
            FrameInfoJsonRecord parsed = FrameInfoJsonCodec.Parse(json);

            Assert.NotNull(parsed);
            Assert.Empty(parsed.Substitutions);

            BoqCatalogIndex catalog = CreateCatalog();
            var saved = new FrameInfoJsonRecord { MachineId = MachineId, DeviceName = CircuitName };
            saved.Substitutions.Add(new FrameInfoJsonSubstitution
            {
                Category = "RigidConduit", Source = Rigid16Identity, Code = "  "
            });
            FillReviewData review = Replan(catalog, Machine(), Rigid16);

            Assert.Empty(FillCatalogSubstitution.Restore(review, saved, catalog));
        }

        [Fact]
        public void Serialize_EmitsAtMostMaxSubstitutionsEntries()
        {
            FrameInfoJsonRecord source = CrowdedRecord("", FrameInfoJsonCodec.MaxSubstitutions + 3,
                0);

            string json = FrameInfoJsonCodec.Serialize(source);

            var root = (IDictionary<string, object>)new JavaScriptSerializer()
                .DeserializeObject(json);
            List<object> wired = ((IEnumerable)root["substitutions"]).Cast<object>().ToList();
            AssertCount(FrameInfoJsonCodec.MaxSubstitutions, wired);
            AssertCount(FrameInfoJsonCodec.MaxSubstitutions,
                FrameInfoJsonCodec.Parse(json).Substitutions);
        }

        [Fact]
        public void Serialize_TrimsOldestHistoryBeforeNewestSubstitutions()
        {
            // 固定字段（含 detail）几乎占满上限，余量按实际条目宽度定，载荷形状变了也不用改数字。
            int empty = Length(CrowdedRecord("", 0, 0));
            int sixSubstitutions = Length(CrowdedRecord("", 6, 0)) - empty;
            int threeSubstitutions = Length(CrowdedRecord("", 3, 0)) - empty;

            // 余量 = 6 条替代项 + 10 个字符：替代项放得下，任何一条变更历史都放不下。
            string roomForSubstitutions = new string('x',
                FrameInfoJsonCodec.MaxPayloadLength - empty - sixSubstitutions - 10);
            FrameInfoJsonRecord crowded = CrowdedRecord(roomForSubstitutions, 6, 3);

            string json = FrameInfoJsonCodec.Serialize(crowded);
            FrameInfoJsonRecord actual = FrameInfoJsonCodec.Parse(json);

            // 先丢最旧的历史：变更历史丢光，替代项一条不少——不是先丢替代项。
            Assert.True(json.Length <= FrameInfoJsonCodec.MaxPayloadLength);
            Assert.Equal(MachineId, actual.MachineId);
            Assert.Equal(roomForSubstitutions.Length, actual.Detail.Length);
            Assert.Empty(actual.Changes);
            Assert.Equal(Enumerable.Range(1, 6).Select(index => "3." + index),
                actual.Substitutions.Select(entry => entry.Code));

            // 余量 = 3 条替代项 + 10 个字符（第 4 条放不下）：历史丢光后仍超长，
            // 才从最新一条开始丢替代项——仍然写得出，不抛异常。
            string roomForThree = new string('x',
                FrameInfoJsonCodec.MaxPayloadLength - empty - threeSubstitutions - 10);
            string tighter = FrameInfoJsonCodec.Serialize(CrowdedRecord(roomForThree, 6, 2));
            FrameInfoJsonRecord trimmed = FrameInfoJsonCodec.Parse(tighter);

            Assert.True(tighter.Length <= FrameInfoJsonCodec.MaxPayloadLength);
            Assert.Empty(trimmed.Changes);
            AssertCount(3, trimmed.Substitutions);
            Assert.All(trimmed.Substitutions, entry => Assert.Contains(entry.Code,
                Enumerable.Range(1, 6).Select(index => "3." + index)));
        }

        [Fact]
        public void Serialize_ThrowsWhenFixedFieldsAloneExceedLimit()
        {
            // 没有历史也没有替代项可丢：固定字段本身超长就明确失败，不写超长属性。
            var oversized = new FrameInfoJsonRecord { Detail = new string('x', 7000) };

            InvalidDataException error = Assert.Throws<InvalidDataException>(
                () => FrameInfoJsonCodec.Serialize(oversized));

            Assert.Contains("6000", error.Message);
        }

        [Fact]
        public void Update_StoresConfirmedSubstitutionsFromReviewAndRecordsReadableChange()
        {
            // 以本次确认的清单为准：旧记录里的替代项不保留（U1F 重定义 = 从头建立）。
            BoqCatalogIndex catalog = CreateCatalog();
            var previous = new FrameInfoJsonRecord { MachineId = MachineId, DeviceName = CircuitName };
            previous.Substitutions.Add(new FrameInfoJsonSubstitution
            {
                Category = "RigidConduit", Source = Rigid16Identity, Code = "3.2"
            });
            FillReviewData review = Replan(catalog, Machine(KnownCable), Rigid16);
            review.ReplaceWithCatalogItem(SingleRow(review, TableFillCategory.RigidConduit),
                catalog.FindByCode("3.1"), catalog);
            review.ReplaceWithCatalogItem(review.FlexibleConduitItem(),
                catalog.FindByCode("3.6"), catalog);

            FrameInfoJsonRecord next = FrameInfoJsonRecordUpdater.Update(previous,
                review.Machine, review, "U1F", Now);

            Assert.Equal(Triplets(FillCatalogSubstitution.FromReview(review)),
                Triplets(next.Substitutions));
            Assert.Equal(new[] { "RigidConduit", "FlexibleConduit" },
                next.Substitutions.Select(entry => entry.Category));
            Assert.Equal("线管 3.1；软管 3.6",
                FrameInfoJsonRecordUpdater.GetFieldValue(next, "Substitutions"));
            Assert.Equal("", FrameInfoJsonRecordUpdater.GetFieldValue(
                new FrameInfoJsonRecord(), "Substitutions"));
            FrameInfoJsonChange change = Assert.Single(next.Changes,
                entry => entry.Field == "Substitutions");
            Assert.Equal("线管 3.2", change.Before);
            Assert.Equal("线管 3.1；软管 3.6", change.After);
            Assert.Equal(FrameInfoJsonRecordUpdater.GetFieldValue(next, "Substitutions"),
                change.After);
            Assert.Equal("U1F", change.Command);
        }

        [Fact]
        public void Update_WithoutReview_KeepsPreviousSubstitutionsAsIndependentCopies()
        {
            var previous = new FrameInfoJsonRecord { MachineId = MachineId, DeviceName = CircuitName };
            previous.Substitutions.Add(new FrameInfoJsonSubstitution
            {
                Category = "Outlet", Source = "插座|1.名称:插座\\P2.额定电流:63A", Code = "8.1"
            });
            previous.Substitutions.Add(new FrameInfoJsonSubstitution
            {
                Category = "Cable", Source = "电缆|1.名称:" + UnknownCable, Code = "1.1"
            });
            var machine = new MachineRow { MachineId = MachineId, CircuitName = CircuitName };

            FrameInfoJsonRecord next = FrameInfoJsonRecordUpdater.Update(previous,
                machine, null, "U1U", Now);

            AssertCount(2, next.Substitutions);
            for (int index = 0; index < previous.Substitutions.Count; index++)
            {
                Assert.NotSame(previous.Substitutions[index], next.Substitutions[index]);
                Assert.Equal(previous.Substitutions[index].Category,
                    next.Substitutions[index].Category);
                Assert.Equal(previous.Substitutions[index].Source,
                    next.Substitutions[index].Source);
                Assert.Equal(previous.Substitutions[index].Code,
                    next.Substitutions[index].Code);
            }
            // 没有变化就不进变更历史；改新记录不回写旧记录。
            Assert.DoesNotContain(next.Changes, change => change.Field == "Substitutions");
            next.Substitutions[0].Code = "changed";
            Assert.Equal("8.1", previous.Substitutions[0].Code);
        }

        // ------------------------------------------------------------------ 测试数据

        /// <summary>
        /// 小型固定清单。线管 20/25/38/51mm（3.1–3.4）；软管只有 25/38mm（3.6/3.7）——
        /// 3*2.5 电缆推出的 20mm 软管因此是未匹配行；电缆 3*2.5（1.1，→20mm 软管）与
        /// 3*6（1.7，不在电缆-软管对照表里）；插座、断路器、母线插接箱各一项。
        /// </summary>
        private static BoqCatalogIndex CreateCatalog()
            => new BoqCatalogIndex(new[]
            {
                Item("电缆", "1.1", "多芯电缆 XLPE", "1.名称:0.6/1kV-YJVR-2.5mm2*3C 多芯电缆", "m", "3*2.5"),
                Item("电缆", "1.7", "多芯电缆 XLPE", "1.名称:0.6/1kV-YJVR-6mm2*3C 多芯电缆", "m", "3*6"),
                Item("线管", "3.1", "镀锌穿线管", "1.名称:镀锌穿线管\\P2.规格:20mm", "m", "20mm"),
                Item("线管", "3.2", "镀锌穿线管", "1.名称:镀锌穿线管\\P2.规格:25mm", "m", "25mm"),
                Item("线管", "3.3", "镀锌穿线管", "1.名称:镀锌穿线管\\P2.规格:38mm", "m", "38mm"),
                Item("线管", "3.4", "镀锌穿线管", "1.名称:镀锌穿线管\\P2.规格:51mm", "m", "51mm"),
                Item("软管", "3.6", "包塑金属软管(波纹管)", "1.名称:25mm包塑金属软管(波纹管)", "m", "25mm"),
                Item("软管", "3.7", "包塑金属软管(波纹管)", "1.名称:38mm包塑金属软管(波纹管)", "m", "38mm"),
                Item("插座", "8.1", "插座", "1.名称:插座\\P2.额定电流:10~16A", "个", "10~16A"),
                Item("断路器", "6.8", "断路器", "1.名称:断路器 3P20~50A", "个", "3P20~50A"),
                Item("母线插接箱", "5.6", "母线插接箱", "SQ-D PLUG-IN 400A 母线插接开关箱", "个", "400A")
            });

        private static ListItem Item(string category, string code, string name,
            string feature, string unit, string alias)
            => new ListItem
            {
                Category = category,
                Code = code,
                Name = name,
                Feature = feature,
                Unit = unit,
                Alias = alias
            };

        /// <summary>清单里少了某个项目（被删除）。</summary>
        private static BoqCatalogIndex CatalogWithout(string code)
            => new BoqCatalogIndex(CreateCatalog().Items.Where(item => item.Code != code));

        /// <summary>某个清单项目改了类别（别名不变）。</summary>
        private static BoqCatalogIndex CatalogWithCategory(string code, string category)
        {
            List<ListItem> items = CreateCatalog().Items;
            items.Single(item => item.Code == code).Category = category;
            return new BoqCatalogIndex(items);
        }

        private static MachineRow Machine(string cable = UnknownCable)
            => new MachineRow { MachineId = MachineId, CircuitName = CircuitName, Cable = cable };

        /// <summary>上游为母线插接口、配电信息里的额定电流不在清单里 → 未匹配母线插接箱行。</summary>
        private static MachineRow BusPlugBoxMachine(string amps)
            => new MachineRow
            {
                MachineId = MachineId,
                CircuitName = CircuitName,
                Next = "母线插接口",
                Detail = "N208 3P4W 3P" + amps
            };

        /// <summary>
        /// 用真实规划器按机台与线管统计重新规划一次清单——U1F 与 U1U 走的是同一段口径，
        /// 未匹配行的名称/描述就是这里产生的兜底文本。
        /// </summary>
        private static FillReviewData Replan(BoqCatalogIndex catalog, MachineRow machine,
            params string[] conduitSpecs)
        {
            var statistics = new CableStatResult();
            foreach (string spec in conduitSpecs)
                statistics.Conduits.Add(new ConduitStat { Spec = spec });
            return FillReviewData.Create(machine,
                TableFillPlanner.Build(machine, catalog, statistics,
                    FillPlanningOptions.Default),
                FillPlanningOptions.Default);
        }

        /// <summary>U1F 里用户为未匹配的线管行选了固定清单项目之后的清单。</summary>
        private static FillReviewData ConfirmRigidConduit(BoqCatalogIndex catalog,
            string spec, string code)
        {
            FillReviewData review = Replan(catalog, Machine(), spec);
            review.ReplaceWithCatalogItem(SingleRow(review, TableFillCategory.RigidConduit),
                catalog.FindByCode(code), catalog);
            return review;
        }

        /// <summary>U1F 写盘后的记录：经 Update → Serialize → Parse，与图框上读回的一致。</summary>
        private static FrameInfoJsonRecord SavedRecord(FillReviewData review)
            => FrameInfoJsonCodec.Parse(FrameInfoJsonCodec.Serialize(
                FrameInfoJsonRecordUpdater.Update(null, review.Machine, review, "U1F", Now)));

        private static TableFillRow Row(TableFillCategory category, string name,
            string description, string code, bool matched)
            => new TableFillRow
            {
                Category = category,
                Name = name,
                Description = description,
                Unit = "M",
                Quantity = "1",
                Code = code,
                CatalogMatched = matched
            };

        private static FillReviewItem SingleRow(FillReviewData review,
            TableFillCategory category, string name = null)
            => Assert.Single(review.Items, item => item.Category == category
                && (name == null || item.Name == name));

        private static FillReviewItem SingleRowOrNull(FillReviewData review,
            TableFillCategory category)
            => review.Items.SingleOrDefault(item => item.Category == category);

        /// <summary>带 n 条替代项、m 条变更历史的记录（detail 可控）。</summary>
        private static FrameInfoJsonRecord CrowdedRecord(string detail, int substitutions,
            int changes)
        {
            var frameRecord = new FrameInfoJsonRecord
            {
                MachineId = MachineId,
                DeviceName = CircuitName,
                Detail = detail
            };
            for (int index = 0; index < substitutions; index++)
            {
                string spec = "镀锌穿线管" + (100 + index) + "mm";
                frameRecord.Substitutions.Add(new FrameInfoJsonSubstitution
                {
                    Category = "RigidConduit",
                    Source = spec + "|1.名称:" + spec,
                    Code = "3." + (index + 1)
                });
            }
            for (int index = 0; index < changes; index++)
            {
                frameRecord.Changes.Add(new FrameInfoJsonChange
                {
                    TimestampUtc = "2026-11-29T08:00:00Z",
                    Command = "U1U",
                    Field = "Substitutions",
                    Before = "线管 3." + index,
                    After = "线管 3." + (index + 1)
                });
            }
            return frameRecord;
        }

        private static int Length(FrameInfoJsonRecord frameRecord)
            => FrameInfoJsonCodec.Serialize(frameRecord).Length;

        private static List<Tuple<string, string, string>> Triplets(
            IEnumerable<FrameInfoJsonSubstitution> substitutions)
            => substitutions.Select(substitution => Tuple.Create(substitution.Category,
                substitution.Source, substitution.Code)).ToList();

        /// <summary>xUnit 对 Assert.Equal(n, list.Count) 报 xUnit2013，统一在这里数个数。</summary>
        private static void AssertCount<T>(int expected, ICollection<T> collection)
            => Assert.True(collection.Count == expected,
                "期望 " + expected + " 项，实际 " + collection.Count + " 项。");
    }
}
