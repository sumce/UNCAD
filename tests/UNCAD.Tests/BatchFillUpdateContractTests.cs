using System;
using System.IO;
using UNCAD.Features.Fill;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    [Collection("OperationLogDirectory")]
    public sealed class BatchFillUpdateContractTests
    {
        [Theory]
        [InlineData("图框分区", "FAILED")]
        [InlineData("确认", "FAILED")]
        [InlineData("预检", "FAILED")]
        [InlineData("全部跳过", "CANCELLED")]
        [InlineData("部分跳过", "SUCCESS")]
        public void BatchPreflightDoesNotDiscardOtherPlansForASkippedFrame(string stage, string expected)
        {
            string folder = Path.Combine(Path.GetTempPath(), "uncad-preflight-" + Guid.NewGuid().ToString("N"));
            OperationLog.SetDirectoryForTests(folder);
            try
            {
                using (var operation = OperationLog.Begin("U1U"))
                {
                    var frames = new[] { "图框 A", "图框 B" };
                    // 跳过的框不能阻止已解析的图框继续复核。真正的错误仍须整批中止。
                    if (stage == "全部跳过")
                        Assert.False(BatchFillUpdateCoordinator.HasResolvedPlans(operation, 0, frames));
                    else if (stage == "部分跳过")
                        Assert.True(BatchFillUpdateCoordinator.HasResolvedPlans(operation, 1, frames));
                    else
                        BatchFillUpdateCoordinator.RecordPreflightIssues(operation, stage, frames);
                    // 模拟未进入非模态主评审时 CommandBase 的收尾，不能把提前退出改记成成功。
                    operation.Complete();
                }
                var entry = Assert.Single(OperationLog.ReadRecent());
                Assert.Equal(expected, entry.Result);
                if (stage == "部分跳过") return;
                Assert.Contains("图框 A", entry.Detail);
                Assert.Contains("图框 B", entry.Detail);
                Assert.Contains(expected == "FAILED" ? stage + "失败" : "取消同名回路选择", entry.Detail);
            }
            finally
            {
                OperationLog.ResetDirectoryForTests();
                if (Directory.Exists(folder)) Directory.Delete(folder, true);
            }
        }

        [Theory]
        [InlineData("if (!picker.Confirmed)", "Cancel")]
        [InlineData("if (!hosePicker.Confirmed)", "Cancel")]
        [InlineData("!FillFeature.ApplyRuanguanLength(", "Fail")]
        [InlineData("if (request.Candidates.Count == 0)", "Fail")]
        public void BatchCatalogStopsAreRecordedBeforeReturning(string branch, string outcome)
        {
            string source = Read("src", "UNCAD", "Features", "Fill", "BatchFillUpdateCatalogStage.cs");
            int start = source.IndexOf(branch, StringComparison.Ordinal);
            Assert.True(start >= 0);
            int end = source.IndexOf("return false;", start, StringComparison.Ordinal);
            Assert.True(end > start);
            Assert.Contains("ctx.Operation?." + outcome + "(", source.Substring(start, end - start));
        }

        [Fact]
        public void BatchUpdateRecordsSourceDialogCancellationAndValidationFailures()
        {
            string source = Read("src", "UNCAD", "Features", "Fill", "BatchFillUpdateCoordinator.cs");
            Assert.Contains("options.MachineWorkbookPath, out bool cancelledSource", source);
            int start = source.IndexOf("if (path == null)", StringComparison.Ordinal);
            Assert.True(start >= 0);
            string blocked = source.Substring(start, source.IndexOf("return;", start,
                StringComparison.Ordinal) - start);
            Assert.Contains("if (cancelledSource)", blocked);
            Assert.Contains("ctx.Operation?.Cancel(", blocked);
            Assert.Contains("ctx.Operation?.Fail(", blocked);
            Assert.Contains("RecordPreflightIssues(ctx.Operation, \"图框分区\", regions.Errors)", source);
            Assert.Contains("RecordPreflightIssues(ctx.Operation, \"预检\", errors)", source);
            int skip = source.IndexOf("if (resolved == null)", StringComparison.Ordinal);
            int next = source.IndexOf("continue;", skip, StringComparison.Ordinal);
            string branch = source.Substring(skip, next - skip);
            Assert.Contains("PendingFrame(", branch);
            Assert.DoesNotContain("errors.Add(", branch);
            int gate = source.IndexOf("HasResolvedPlans(ctx.Operation, plans.Count, skippedHandles)", StringComparison.Ordinal);
            Assert.True(gate > next && source.IndexOf("FillCoverageGate.EvaluateAndReport(", StringComparison.Ordinal) > gate);
            Assert.Contains("plans.Select(plan =>", source.Substring(gate));
            int capacity = source.IndexOf("if (plan.Rows.Count > capacity)", StringComparison.Ordinal);
            Assert.True(capacity >= 0);
            Assert.Contains("RecordPreflightIssues(ctx.Operation, \"确认\", errors)",
                source.Substring(capacity, source.IndexOf("return;", capacity,
                    StringComparison.Ordinal) - capacity));
        }

        [Fact]
        public void LateReviewCancellationAndFailureRecordDistinctOutcomes()
        {
            string single = Read("src", "UNCAD", "Features", "Fill", "FillFeature.cs");
            string review = Read("src", "UNCAD", "Features", "Fill", "FillReviewStage.cs");
            Assert.Contains("ctx.Operation?.Cancel(\"已取消更新对比", single);
            Assert.Contains("ctx.Operation?.Cancel(\"已取消新的 BOQ 目标", single);
            Assert.Contains("ctx.Operation?.Fail(\"更新对比读取失败", single);
            Assert.Contains("ctx.Operation?.Cancel(\"已取消清空模板数据区", review);
            Assert.Contains("ctx.Operation?.Fail(\"清单表格容量不足", review);
        }

        [Theory]
        [InlineData("if (selection.IsEmpty)", "Cancel")]
        [InlineData("if (!selection.HasWriteTargets)", "Fail")]
        [InlineData("if (selection.TableIds.Length > 1", "Fail")]
        [InlineData("if (path == null)", "Cancel", "cancelledSource")]
        [InlineData("if (workbook == null)", "Fail")]
        [InlineData("if (!FillSelectionCollector.TryReadExistingIdentity(", "Fail")]
        [InlineData("if (picked == null)", "Cancel", "cancelledChoice")]
        [InlineData("if (!FillRuanguanStage.Apply(", "Fail")]
        public void SingleFramePreflightStopsBeforeCommandBaseCanRecordSuccess(
            string branch, string outcome, string cancellationFlag = null)
        {
            string source = Read("src", "UNCAD", "Features", "Fill", "FillFeature.cs");
            int start = source.IndexOf(branch, StringComparison.Ordinal);
            Assert.True(start >= 0);
            int end = source.IndexOf("return;", start, StringComparison.Ordinal);
            Assert.True(end > start);
            string stop = source.Substring(start, end - start);
            Assert.Contains("ctx.Operation?." + outcome + "(", stop);
            if (cancellationFlag != null)
            {
                Assert.Contains("out bool " + cancellationFlag, source.Substring(0, start));
                Assert.Contains("if (" + cancellationFlag + ")", stop);
                Assert.Contains("ctx.Operation?.Fail(", stop);
            }
        }

        [Fact]
        public void ForcedBoqOnlyClaimsSuccessAfterPublication()
        {
            string single = Read("src", "UNCAD", "Features", "Fill", "FillFeature.cs");
            string batch = Read("src", "UNCAD", "Features", "Fill", "BatchFillUpdateCoordinator.cs");
            foreach (string source in new[] { single, batch })
            {
                int planned = source.IndexOf("计划生成部分 BOQ", StringComparison.Ordinal);
                int write = source.IndexOf("AutomaticSubmissionService.Write(", StringComparison.Ordinal);
                int complete = source.IndexOf("outputBatch.Complete()", write, StringComparison.Ordinal);
                int done = source.IndexOf(source == single ? "本 BOQ 为强制生成" : "已强制生成（缺回路）",
                    StringComparison.Ordinal);
                Assert.True(planned >= 0 && planned < write && write < complete && complete < done);
            }
        }

        [Fact]
        public void BatchUpdate_ShowsAtMostOneCompareDialog()
        {
            string source = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdateCoordinator.cs");
            Assert.Equal(1, Count(source, "new FillUpdateCompareWindow("));
        }

        [Fact]
        public void BatchUpdate_CatalogPickerCoversEveryUnmatchedItemOfAnyCategory()
        {
            // D-052-A（2026-11-10，现场报告“选完了还警告未匹配、整批跳过”）：
            // 批量预检必须为**每一个**未匹配固定清单的清单项建替代选择请求
            // （不再只收集电缆/母线插接箱各一条——桥架/线管/软管/第二条电缆行
            // 以前无处可选，确认后落入“未匹配固定清单”整批取消）。
            string preflight = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdatePreflight.cs");
            Assert.Contains("foreach (FillReviewItem item in review.Items.Where(item =>",
                preflight);
            Assert.Contains("item.RequiresCatalogConfirmation", preflight);
            Assert.Contains("FillReviewData.CategoryName(item.Category)", preflight);
            Assert.Contains("workbook.Catalog.SelectableItems", preflight);
            Assert.Contains("cableChoicePending", preflight);
            Assert.Contains("item.Category == TableFillCategory.FlexibleConduit",
                preflight);
            Assert.DoesNotContain("FirstOrDefault(item =>", preflight
                .Substring(preflight.IndexOf("D-052-A", StringComparison.Ordinal)));
            Assert.Contains("固定清单没有可选择的\" + category + \"规格", preflight);

            string catalogStage = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdateCatalogStage.cs");
            // 确认后逐项应用回清单；软管联动只在电缆被替换时触发。
            Assert.Contains("foreach (BatchCatalogAssignment assignment in",
                catalogStage);
            Assert.Contains("picker.Selections.TryGetValue(assignment.RequestKey",
                catalogStage);
            Assert.Contains("plan.Review.ReplaceWithCatalogItem(assignment.Item, selected,",
                catalogStage);
            Assert.Contains("cableReplacementPlans.Add(plan)", catalogStage);
            Assert.Contains("hoseRequests", catalogStage);
            Assert.Contains("item.Description, workbook.Catalog.SelectableItems",
                catalogStage);
            Assert.Contains("Category == TableFillCategory.FlexibleConduit",
                catalogStage);
            Assert.Contains("BatchFillUpdateCatalogStage.Resolve(ctx, plans, catalogRequests,",
                Read("src", "UNCAD", "Features", "Fill",
                    "BatchFillUpdateCoordinator.cs"));

            string hose = Read("src", "UNCAD", "Features", "Fill",
                "FillRuanguanStage.cs");
            Assert.Contains("flexible.Quantity = meters", hose);
            Assert.DoesNotContain("review.RemoveItem(flexible)", hose);
        }

        [Fact]
        public void BatchUpdate_CopiedFrameReserveIsPrefilledNotRestartedAtZero()
        {
            // D-052-B（2026-11-10，现场报告“图上明明有预留、弹窗却默认 0”）：
            // 复制图框的预留弹窗行用源框 CABLE_INFO 解析值预填并标注来源；
            // 恢复本身仍被守卫跳过（3.0.0.8 不静默继承的语义不变）。
            string preflight = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdatePreflight.cs");
            Assert.Contains("plan_DeviceReserveHintMm = copiedReserveHint;", preflight);
            Assert.Contains("DeviceReserveHintMm = plan_DeviceReserveHintMm", preflight);
            Assert.Contains("（复制源，请在弹窗核对后确认）", preflight);

            string coordinator = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdateCoordinator.cs");
            Assert.Contains("new DeviceReserveRow(plan.Machine?.MachineId ?? \"\",",
                coordinator);
            Assert.Contains("plan.DeviceReserveHintMm.HasValue", coordinator);
            Assert.Contains("\"复制源预填，请核对\"", coordinator);
        }

        [Fact]
        public void BatchUpdate_UnmatchedDefaultsIdentifyAffectedMachineAndImpact()
        {
            string source = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdateCoordinator.cs");
            int start = source.IndexOf("List<Tuple<BatchFillUpdatePlan, FillReviewItem>> unresolvedDefaults",
                StringComparison.Ordinal);
            int end = source.IndexOf("foreach (BatchFillUpdatePlan plan in plans)", start,
                StringComparison.Ordinal);

            Assert.True(start >= 0 && end > start);
            string prompt = source.Substring(start, end - start);
            Assert.Contains("entry.Item1.Machine.MachineId", prompt);
            Assert.Contains("entry.Item1.Machine.CircuitName", prompt);
            Assert.Contains("entry.Item1.Region.Handle", prompt);
            Assert.Contains("entry.Item1.Machine.Detail", prompt);
            Assert.Contains("批量更新已取消", prompt);
        }

        [Fact]
        public void SingleUpdate_CompareFailureStopsInsteadOfWritingBlindly()
        {
            string source = Read("src", "UNCAD", "Features", "Fill", "FillFeature.cs");
            int marker = source.IndexOf("U1U 更新对比读取失败，已停止更新",
                StringComparison.Ordinal);

            Assert.True(marker >= 0);
            Assert.Contains("return false;", source.Substring(marker, 240));
        }

        [Fact]
        public void SingleUpdate_CompareShowsFinalRowsAfterReviewEditing()
        {
            // 设备内预留/电缆米数在清单确认窗里编辑：对比窗必须在确认窗之后、
            // 用确认后的最终行构建，否则用户改完预留，先弹的变更记录就是假数据。
            string source = Read("src", "UNCAD", "Features", "Fill", "FillFeature.cs");
            int review = source.IndexOf("FillReviewStage.ShowReview(",
                StringComparison.Ordinal);
            int compareCall = source.IndexOf("ShowUpdateCompare(ctx",
                StringComparison.Ordinal);
            int metersOverride = source.IndexOf("ApplyCableLengthOverride(statistics",
                StringComparison.Ordinal);
            int write = source.IndexOf("new FileBatchRollback(",
                StringComparison.Ordinal);
            Assert.True(review >= 0 && compareCall > review,
                "对比窗必须在清单确认窗之后弹出");
            Assert.True(metersOverride >= 0 && compareCall > metersOverride,
                "对比窗必须在米数覆盖之后构建");
            Assert.True(compareCall >= 0 && compareCall < write,
                "对比窗必须在写表之前");
            Assert.Contains("ShowUpdateCompare(ctx, selection, picked, tableRows,",
                source);
        }

        [Fact]
        public void UpdateFlows_RecheckBoqAfterConfirmationBeforeCadWrite()
        {
            string single = Read("src", "UNCAD", "Features", "Fill", "FillFeature.cs");
            int singleCapture = single.IndexOf("CaptureTargetRevisions(",
                StringComparison.Ordinal);
            int singleCompare = single.IndexOf("ShowUpdateCompare(",
                StringComparison.Ordinal);
            int singleValidate = single.IndexOf("ValidateTargetRevisions(",
                StringComparison.Ordinal);
            int singleWrite = single.IndexOf("new FileBatchRollback(",
                StringComparison.Ordinal);
            int singleFinalValidate = single.LastIndexOf("ValidateTargetRevisions(",
                StringComparison.Ordinal);
            Assert.True(singleCapture >= 0 && singleCapture < singleCompare);
            Assert.True(singleValidate > singleCompare && singleValidate < singleWrite);
            Assert.True(singleFinalValidate > singleWrite);

            string batch = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdateCoordinator.cs");
            int batchCapture = batch.IndexOf("CaptureTargetRevisions(",
                StringComparison.Ordinal);
            int batchCompare = batch.IndexOf("new FillUpdateCompareWindow(",
                StringComparison.Ordinal);
            int batchValidate = batch.IndexOf("ValidateTargetRevisions(",
                StringComparison.Ordinal);
            int batchWrite = batch.IndexOf("new FileBatchRollback(",
                StringComparison.Ordinal);
            int batchFinalValidate = batch.LastIndexOf("ValidateTargetRevisions(",
                StringComparison.Ordinal);
            Assert.True(batchCapture >= 0 && batchCapture < batchCompare);
            Assert.True(batchValidate > batchCompare && batchValidate < batchWrite);
            Assert.True(batchFinalValidate > batchWrite);
        }

        [Fact]
        public void Review_UsesFinalCoverageAndRechecksOccupancyBeforeCad()
        {
            string single = Read("src", "UNCAD", "Features", "Fill", "FillFeature.cs");
            int capture = single.IndexOf("CaptureTargetRevisions(", StringComparison.Ordinal);
            int review = single.IndexOf("FillReviewStage.ShowReview(", StringComparison.Ordinal);
            int identity = single.IndexOf("initialCircuit.CircuitKey != CircuitIdentityKey.Of(picked)",
                StringComparison.Ordinal);
            int coverage = single.LastIndexOf("FillCoverageGate.EvaluateAndReport(", StringComparison.Ordinal);
            int target = single.IndexOf("ResolveReviewedTarget(", StringComparison.Ordinal);
            Assert.True(capture >= 0 && capture < review && review < identity
                && identity < coverage && coverage < target);
            Assert.Contains("boqBlockedByCoverage = !coverage.AllowsAutomaticBoq", single);
            foreach (var source in new[] { single,
                Read("src", "UNCAD", "Features", "Fill", "BatchFillUpdateCoordinator.cs") })
            {
                int snapshot = source.IndexOf("new FileBatchRollback(", StringComparison.Ordinal);
                int writable = source.IndexOf("requireWritable: true", StringComparison.Ordinal);
                int write = source.IndexOf("StartTransaction()", snapshot, StringComparison.Ordinal);
                Assert.True(snapshot >= 0 && writable > snapshot && writable < write);
            }
        }

        [Fact]
        public void FillFlows_SurfaceBatchRollbackFailures()
        {
            string single = Read("src", "UNCAD", "Features", "Fill", "FillFeature.cs");
            Assert.Contains("outputBatch.Rollback();", single);
            Assert.Contains("图纸和 BOQ 修改均已回滚", single);
            Assert.Contains("new AggregateException(", single);
            Assert.Contains("BOQ 文件回滚不完整", single);

            string batch = Read("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdateCoordinator.cs");
            Assert.Contains("outputBatch.Rollback();", batch);
            Assert.Contains("所有图框和 BOQ 修改均已回滚", batch);
            Assert.Contains("new AggregateException(", batch);
            Assert.Contains("部分 BOQ 文件无法安全恢复", batch);
        }

        private static string Read(params string[] parts)
            => File.ReadAllText(PathOf(parts));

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
