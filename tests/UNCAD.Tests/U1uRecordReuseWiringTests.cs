using System;
using System.IO;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// U1U「沿用图框记录」的接线契约（源码钉串，这些阶段类依赖 CadContext/事务，
    /// 无法做行为测试）：D-060 的软管直径沿用/替代项沿用必须发生在任何选择窗之前、
    /// 单框与批量口径一致；批量链的 FrameRedefineGuard 丢弃别机记录之后，CABLE_INFO
    /// 恢复不得把它从暗道救回。
    /// </summary>
    public sealed class U1uRecordReuseWiringTests
    {
        [Fact]
        public void SingleFrame_RestoresHoseDiameterThenSubstitutions_BeforeAnyPrompt()
        {
            string planning = Read("src", "UNCAD", "Features", "Fill",
                "FillPlanningStage.cs");
            int declared = planning.IndexOf("bool restoredHoseDiameter = false;",
                StringComparison.Ordinal);
            int updateBranch = planning.IndexOf("if (updateMode)", declared,
                StringComparison.Ordinal);
            int hose = planning.IndexOf("restoredHoseDiameter = RestoreHoseDiameter(",
                updateBranch, StringComparison.Ordinal);
            int substitutions = planning.IndexOf(
                "WriteRestoredSubstitutions(ctx, review, saved, catalog, machineRows);",
                hose, StringComparison.Ordinal);
            // 软管直径沿用、替代项沿用都在 if (updateMode) { … } 之内，且都早于
            // 「固定清单找不到电缆型号」的询问（ResolveMissingCableCatalog）。
            int branchEnd = planning.IndexOf("if (cableReserve != null)", substitutions,
                StringComparison.Ordinal);

            Assert.True(declared >= 0);
            Assert.InRange(updateBranch, declared, hose);
            Assert.InRange(hose, updateBranch, substitutions);
            Assert.InRange(substitutions, hose, branchEnd);
            // U1SET 关闭软管自动填充时不出软管行，也就不沿用。
            Assert.Contains(
                "if (review == null || !review.AutoFill.FlexibleConduit) return false;",
                planning);
        }

        [Fact]
        public void SingleFrame_NamesTheReusedDiameterOnlyAfterTheHoseLengthSync()
        {
            string feature = Read("src", "UNCAD", "Features", "Fill", "FillFeature.cs");
            int sync = feature.IndexOf(
                "if (!FillRuanguanStage.Apply(ctx, selection, plan.Review, catalog,",
                StringComparison.Ordinal);
            int note = feature.IndexOf(
                "FillPlanningStage.WriteRestoredHoseDiameter(ctx, plan.Review);",
                sync, StringComparison.Ordinal);

            Assert.True(sync >= 0);
            Assert.True(note > sync);
            // 图框没有 Ruanguan 块时软管行已被同步移除——那种情况不说明。
            Assert.Contains(
                "if (plan.RestoredHoseDiameter && plan.Review.FlexibleConduitItem() != null)",
                feature);
            Assert.Equal(1, Count(feature,
                "FillPlanningStage.WriteRestoredHoseDiameter(ctx, plan.Review);"));
        }

        [Fact]
        public void Batch_RestoresHoseDiameterThenSubstitutions_BeforeTheBatchPicker()
        {
            string preflight = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdatePreflight.cs");
            int busPlugBox = preflight.IndexOf(
                "review.RestoreBusPlugBoxChoice(previousRecord, workbook.Catalog);",
                StringComparison.Ordinal);
            int hose = preflight.IndexOf("FillPlanningStage.RestoreHoseDiameter(review,",
                busPlugBox, StringComparison.Ordinal);
            int substitutions = preflight.IndexOf(
                ".WriteRestoredSubstitutions(ctx, review, previousRecord,",
                hose, StringComparison.Ordinal);
            int sync = preflight.IndexOf(
                "FillFeature.ApplyRuanguanLength(ctx, selection, review,",
                substitutions, StringComparison.Ordinal);
            int note = preflight.IndexOf(
                "FillPlanningStage.WriteRestoredHoseDiameter(ctx, review);",
                sync, StringComparison.Ordinal);

            Assert.True(busPlugBox >= 0);
            Assert.InRange(hose, busPlugBox, substitutions);
            Assert.InRange(substitutions, hose, sync);
            Assert.InRange(sync, substitutions, note);
            Assert.Contains(
                "if (restoredHoseDiameter && review.FlexibleConduitItem() != null)",
                preflight);
        }

        [Fact]
        public void Batch_DoesNotRecoverReserveFromCableInfoAfterTheGuardDroppedTheRecord()
        {
            // 单框链是「先从 CABLE_INFO 恢复、后过 FrameRedefineGuard」，守卫丢掉的
            // 别机预留不会回来；批量链顺序相反——守卫刚说“已丢弃其设备内预留”，
            // 紧接着的 CABLE_INFO 恢复又把同一份（别机的）数值救回，以本机台名义
            // 静默落盘。守卫丢弃后必须跳过恢复。
            string preflight = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdatePreflight.cs");
            int guard = preflight.IndexOf("UNCAD.Core.Fill.FrameRedefineGuard.Apply(",
                StringComparison.Ordinal);
            int flag = preflight.IndexOf(
                "bool guardDroppedRecord = previousRecord == null && guardNote.Length > 0;",
                guard, StringComparison.Ordinal);
            int recovery = preflight.IndexOf(
                "if (foreignJsonNote.Length == 0 && !guardDroppedRecord",
                flag, StringComparison.Ordinal);
            int cableInfo = preflight.IndexOf(
                "UNCAD.Core.Fill.CableReserveReview.TryParseDeviceReserveMillimeters(",
                recovery, StringComparison.Ordinal);

            Assert.True(guard >= 0);
            Assert.InRange(flag, guard, recovery);
            Assert.InRange(recovery, flag, cableInfo);
        }

        private static string Read(params string[] parts)
            => File.ReadAllText(PathOf(parts));

        private static int Count(string text, string token)
        {
            int count = 0;
            int offset = 0;
            while ((offset = text.IndexOf(token, offset, StringComparison.Ordinal)) >= 0)
            {
                count++;
                offset += token.Length;
            }
            return count;
        }

        private static string PathOf(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return Path.Combine(root, Path.Combine(parts));
        }
    }
}
