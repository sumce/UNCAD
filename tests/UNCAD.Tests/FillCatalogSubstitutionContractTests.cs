using System;
using System.IO;
using System.Text.RegularExpressions;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// D-060：U1U 在任何弹窗之前沿用已确认的清单替代项——源码契约。
    /// 本机没有 AutoCAD，跑不了完整命令；这里锁定单框/批量 U1U 的调用位置：
    /// 母线插接箱恢复之后、「固定清单找不到电缆型号」提示 / 批量选择窗收集之前，
    /// 且只在 U1U（updateMode）分支里——U1F 是重定义模式（D-052 附录 7），从不沿用。
    /// 行为由 FillCatalogSubstitutionTests 覆盖。
    /// </summary>
    public sealed class FillCatalogSubstitutionContractTests
    {
        [Fact]
        public void SingleUpdate_RestoresSubstitutionsBeforeAnyPromptAndOnlyInUpdateMode()
        {
            string build = Section(Read("src", "UNCAD", "Features", "Fill", "FillPlanningStage.cs"),
                "internal static FillPlanResult Build(",
                "internal static List<TableFillRow> ApplyReviewedOutlets(");

            int busPlugBox = IndexOf(build, "review.RestoreBusPlugBoxChoice(saved, catalog);");
            int restore = IndexOf(build,
                "WriteRestoredSubstitutions(ctx, review, saved, catalog, machineRows);");
            int cablePrompt = IndexOf(build, "ResolveMissingCableCatalog(review, catalog);");
            // 顺序：母线插接箱恢复 → 全类别替代项沿用 → 「固定清单找不到电缆型号」提示。
            // 上次替代过的电缆先沿用回来，再判断还要不要问。
            Assert.True(busPlugBox < restore,
                "全类别替代项必须在母线插接箱恢复之后沿用");
            Assert.True(restore < cablePrompt,
                "全类别替代项必须在电缆型号异常提示之前沿用");

            // Build 里只有这一处调用——没有绕过守卫的第二入口。
            Assert.Equal(1, Count(build, "WriteRestoredSubstitutions("));

            // 守卫：调用在 if (updateMode) { ... } 块内（花括号之间到调用没有嵌套块，
            // 调用之后直接闭合）——U1F（updateMode=false）从不沿用。
            Match guard = Regex.Match(build,
                @"if \(updateMode\)\s*\{[^{}]*WriteRestoredSubstitutions\(ctx, review, saved, catalog, machineRows\);[^{}]*\}");
            Assert.True(guard.Success,
                "WriteRestoredSubstitutions 必须在 if (updateMode) { ... } 块内");
            Assert.Contains("review.RestoreBusPlugBoxChoice(saved, catalog);", guard.Value);
        }

        [Fact]
        public void BatchUpdate_RestoresSubstitutionsBeforeCatalogRequestsAreCollected()
        {
            string preflight = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdatePreflight.cs");

            // 调用跨两行（与单框 U1U 共用 FillPlanningStage.WriteRestoredSubstitutions）：
            //   FillPlanningStage
            //       .WriteRestoredSubstitutions(ctx, review, previousRecord,
            //           workbook.Catalog);
            Match restore = Regex.Match(preflight,
                @"FillPlanningStage\s+\.WriteRestoredSubstitutions\(ctx, review, previousRecord,\s*workbook\.Catalog, machineRows\);");
            Assert.True(restore.Success,
                "批量预检必须经 FillPlanningStage.WriteRestoredSubstitutions(ctx, review, previousRecord, workbook.Catalog, machineRows) 沿用替代项");

            int busPlugBox = IndexOf(preflight,
                "review.RestoreBusPlugBoxChoice(previousRecord, workbook.Catalog);");
            int collect = IndexOf(preflight,
                "foreach (FillReviewItem item in review.Items.Where(item =>", restore.Index);
            int picker = IndexOf(preflight, "catalogRequests.Add(request);", collect);
            // 顺序：母线插接箱恢复 → 替代项沿用 → 收集仍未匹配的行进批量选择窗。
            // 沿用后已匹配的行不再是 RequiresCatalogConfirmation，不会进选择窗。
            Assert.True(busPlugBox >= 0 && busPlugBox < restore.Index,
                "批量预检的替代项沿用必须在母线插接箱恢复之后");
            Assert.True(collect > restore.Index + restore.Length,
                "批量预检的替代项沿用必须在收集未匹配行之前");
            Assert.True(picker > collect,
                "批量预检必须在收集未匹配行之后才登记选择请求");
        }

        [Fact]
        public void FrameInfoJsonWrite_PersistsTheReviewSubstitutions()
        {
            string fillOrMigrate = Section(
                Read("src", "UNCAD", "Features", "Fill", "FrameInfoJsonBlockWriter.cs"),
                "internal static FillWriteResult FillOrMigrate(CadContext ctx, Transaction transaction,",
                "/// <summary>写 JSON 到图框块的 FRAMEINFO 属性");

            // Update(previous, machine, review, ...)：把 review 传进去，本次确认/沿用的
            // 替代项才落盘（review 传 null 只会保留旧值）。
            Assert.True(Regex.IsMatch(fillOrMigrate,
                @"FrameInfoJsonRecordUpdater\.Update\(previous,\s*machine,\s*review,\s*commandName,"),
                "写 JSON 时必须把 review 传给 FrameInfoJsonRecordUpdater.Update");
            Assert.Equal(1, Count(fillOrMigrate, "FrameInfoJsonRecordUpdater.Update("));
        }

        [Fact]
        public void UpdateCompareWindow_LabelsSubstitutionField()
        {
            // 历史与对比窗共用字段名，实际显示值另由 FillUpdateCompareWindowTests 渲染验证。
            Assert.Equal("清单替代项", Core.Fill.FrameFieldDisplay.Label("Substitutions"));
            Assert.Contains("FrameFieldDisplay.Label(change.Field)",
                Read("src", "UNCAD", "UI", "Wpf", "FillUpdateCompareWindow.xaml.cs"));
        }

        // ------------------------------------------------------------------ helpers

        /// <summary>读源码；换行统一成 \n，断言不依赖检出的行尾风格。</summary>
        private static string Read(params string[] parts)
            => File.ReadAllText(PathOf(parts)).Replace("\r\n", "\n");

        /// <summary>从 startMarker 起到 endMarker 之前的一段源码（如一个方法的主体）。</summary>
        private static string Section(string source, string startMarker, string endMarker)
        {
            int start = IndexOf(source, startMarker);
            int end = IndexOf(source, endMarker, start);
            Assert.True(end > start, "源码片段顺序不对：{" + startMarker + "} 必须在 {" + endMarker + "} 之前");
            return source.Substring(start, end - start);
        }

        private static int IndexOf(string source, string value, int startIndex = 0)
        {
            int index = source.IndexOf(value, startIndex, StringComparison.Ordinal);
            Assert.True(index >= 0, "源码里找不到：" + value);
            return index;
        }

        private static int Count(string value, string token)
        {
            int count = 0;
            int offset = 0;
            while ((offset = value.IndexOf(token, offset,
                StringComparison.Ordinal)) >= 0)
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
