using System;
using System.IO;
using System.Linq;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// 2.10.0 输出安全契约：BOQ/DWG/PDF 统一输出布局、写盘前占用预检、
    /// 整机回路校验、去掉云端上传；U1S/U1DWG/U1PDF 失败路径有明确中文提示。
    /// 这些是源码接线断言（行为细节由 OutputLayoutTests/PdfExportTests 覆盖）。
    /// </summary>
    public sealed class OutputSafetyContractTests
    {
        [Fact]
        public void UploadInfrastructure_IsGone()
        {
            Assert.False(File.Exists(Repo("src", "UNCAD", "Infra",
                "BackgroundUploadQueue.cs")));
            Assert.False(File.Exists(Repo("src", "UNCAD", "Infra",
                "ClientSubmissionUploader.cs")));
            Assert.False(File.Exists(Repo("src", "UNCAD", "Infra",
                "MachineLedgerReporter.cs")));
        }

        [Theory]
        [InlineData("src", "UNCAD", "Features", "DwgExport", "DwgExportFeature.cs")]
        [InlineData("src", "UNCAD", "Features", "DwgExport", "DwgFrameExportService.cs")]
        [InlineData("src", "UNCAD", "Features", "PdfExport", "PdfExportFeature.cs")]
        [InlineData("src", "UNCAD", "Features", "PdfExport", "PdfExportService.cs")]
        [InlineData("src", "UNCAD", "Features", "Submit", "SubmitFeature.cs")]
        [InlineData("src", "UNCAD", "Features", "Submit", "AutomaticSubmissionService.cs")]
        public void ExportAndSubmitPaths_ContainNoUploadCode(params string[] parts)
        {
            string source = File.ReadAllText(Repo(parts));
            Assert.DoesNotContain("ClientSubmissionUploader", source);
            Assert.DoesNotContain("BackgroundUploadQueue", source);
            Assert.DoesNotContain("MachineLedgerReporter", source);
            Assert.DoesNotContain("ThreadPool", source);
            Assert.DoesNotContain("UploadPdf", source);
            Assert.DoesNotContain("UploadDwgFile", source);
            Assert.DoesNotContain("ReportDwgExport", source);
        }

        [Fact]
        public void BoqDwgPdf_AllUseOutputLayoutAndPrecheckBeforeWriting()
        {
            string submit = File.ReadAllText(Repo("src", "UNCAD", "Features", "Submit",
                "AutomaticSubmissionService.cs"));
            Assert.Contains("OutputLayout.ValidateNotLocked(targets)", submit);
            Assert.Contains("OutputLayout.ValidateNotLocked(new[] { target })", submit);
            // D-042：机台文件夹布局，无图纸/类别分层，也不再有两个布局开关。
            Assert.DoesNotContain("ConfigKeys.OutputByDrawing", submit);
            Assert.DoesNotContain("ConfigKeys.OutputSeparateKinds", submit);

            string dwg = File.ReadAllText(Repo("src", "UNCAD", "Features", "DwgExport",
                "DwgFrameExportService.cs"));
            Assert.Contains("OutputLayout.ComposeDwgPath(", dwg);
            Assert.Contains("OutputLayout.ValidateNotLocked(paths)", dwg);
            Assert.DoesNotContain("ConfigKeys.OutputByDrawing", dwg);
            Assert.DoesNotContain("ConfigKeys.OutputSeparateKinds", dwg);

            string pdf = File.ReadAllText(Repo("src", "UNCAD", "Features", "PdfExport",
                "PdfExportFeature.cs"));
            string planner = File.ReadAllText(Repo("src", "UNCAD", "Features", "PdfExport",
                "PdfOutputPlanner.cs"));
            Assert.Contains("OutputLayout.ComposePdfPath(", planner);
            Assert.Contains("OutputLayout.ComposeCombinedPdfPath(", planner);
            Assert.Contains("OutputLayout.ValidateNotLocked(", pdf);
        }

        [Fact]
        public void U1S_RequiresCompleteMachineCoverageBeforeWritingBoq()
        {
            string submit = File.ReadAllText(Repo("src", "UNCAD", "Features", "Submit",
                "SubmitFeature.cs"));
            int coverage = submit.IndexOf("CircuitCoverageGuard.Ensure(", StringComparison.Ordinal);
            int prepare = submit.IndexOf("AutomaticSubmissionService.PrepareTargetPath(",
                StringComparison.Ordinal);
            Assert.True(coverage >= 0, "U1S 必须做整机回路校验");
            Assert.True(prepare > coverage, "整机回路校验必须在 BOQ 写入之前");
            Assert.Contains("提交已中止", submit);

            string guard = File.ReadAllText(Repo("src", "UNCAD", "Features", "Shared",
                "CircuitCoverageGuard.cs"));
            Assert.Contains("FillCoverageGate.EvaluateCoverage(", guard);
            Assert.Contains("FillCoverageGate.WriteSubmitBlocked(", guard);
            Assert.Contains("MachineWorkbookSource.TryGetSnapshot(", guard);
            Assert.Contains("FillWorkbookSnapshot.Load(source)", guard);
            // 只读快照，绝不刷新/下载源 Excel。
            Assert.DoesNotContain("MachineWorkbookSource.Refresh", guard);
        }

        [Fact]
        public void U1Dwg_RespectsPerMachineCoverageWithForceGui()
        {
            // D-047（2026-11-04）：U1DWG 不再"一台缺回路整条命令中止"（旧实现把
            // 完整机台也扣住不出图）。改为按机台评估：缺回路默认跳过、完整机台
            // 照常导出，选择窗可勾选强制导出；取消不出任何文件。U1S 仍是硬拦截。
            string dwg = File.ReadAllText(Repo("src", "UNCAD", "Features", "DwgExport",
                "DwgExportFeature.cs"));
            int coverage = dwg.IndexOf("CircuitCoverageGuard.EvaluateCoverage(",
                StringComparison.Ordinal);
            int export = dwg.IndexOf("DwgFrameExportService.Export(",
                StringComparison.Ordinal);
            Assert.True(coverage >= 0, "U1DWG 必须做整机回路评估");
            Assert.True(export > coverage, "按机台过滤必须发生在 DWG 写盘之前");
            Assert.Contains("new UNCAD.UI.DwgExportSelectionWindow(", dwg);
            Assert.Contains("frames.Where(frame => chosen.Contains(", dwg);
            Assert.Contains("已取消，未生成文件", dwg);
            // 旧的"整条命令硬中止"入口不得回流（Ensure 只属于 U1S）。
            Assert.DoesNotContain("CircuitCoverageGuard.Ensure(", dwg);
        }

        [Fact]
        public void OutputsAreRegisteredInTheOperationLog()
        {
            string submit = File.ReadAllText(Repo("src", "UNCAD", "Features", "Submit",
                "SubmitFeature.cs"));
            // D-056：identities 换 CircuitSelection（带回路身份键），取值随之改名。
            Assert.Contains("CircuitCoverageGuard.RecordSelection(ctx.Operation, identities, coverage)", submit);
            Assert.Contains("Operation?.Output(\"BOQ\"", submit);

            string dwg = File.ReadAllText(Repo("src", "UNCAD", "Features", "DwgExport",
                "DwgExportFeature.cs"));
            Assert.Contains("CircuitCoverageGuard.RecordSelection(ctx.Operation, identities, coverage)", dwg);
            Assert.Contains("Operation?.Output(\"DWG\"", dwg);

            string pdf = File.ReadAllText(Repo("src", "UNCAD", "Features", "PdfExport",
                "PdfExportFeature.cs"));
            Assert.Contains("RecordResult(ctx.Operation, result)", pdf);
            Assert.Contains("operation.Output(\"PDF\"", pdf);
            Assert.Contains("Operation?.Cancel(\"已取消出图确认", pdf);
            Assert.Contains("Operation?.Fail(\"打印设备预检失败", pdf);
            Assert.Contains("Operation?.Cancel(\"未选择图框", dwg);
            Assert.Contains("Operation?.Fail(\"图框识别失败", dwg);
        }

        [Fact]
        public void RemoteWorkbookDownloadIsExplicitAndLedgerStaysDeleted()
        {
            // D-041：恢复只下载的网络机台数据源；上传/台账/启动自动刷新保持移除。
            string source = File.ReadAllText(Repo("src", "UNCAD", "Core", "Excel",
                "MachineWorkbookSource.cs"));
            Assert.Contains("WebRequest.CreateHttp", source);
            Assert.Contains("request.Method = \"GET\"", source);
            Assert.DoesNotContain("UploadValues", source);
            Assert.DoesNotContain("PostAsync", source);
            Assert.DoesNotContain("MachineLedgerReporter", source);

            string coordinator = File.ReadAllText(Repo("src", "UNCAD", "Infra",
                "MachineDataRefreshCoordinator.cs"));
            Assert.DoesNotContain("TryStartStartupRefresh", coordinator);
            Assert.DoesNotContain("MachineLedgerReporter", coordinator);

            string bootstrap = File.ReadAllText(Repo("src", "UNCAD", "Bootstrap.cs"));
            Assert.DoesNotContain("MachineDataRefreshCoordinator", bootstrap);
            Assert.DoesNotContain("MachineWorkbookSource.Refresh", bootstrap);
        }

        [Fact]
        public void U1U_PartialCoverage_UpdatesDrawingAndSkipsOnlyBoq()
        {
            // D-033 修订（2026-11-01）：U1U 缺回路不再拦整条命令——图框照常更新，
            // 只跳过该机 BOQ（部分回路的 BOQ 会丢未选回路的工程量）。
            // D-044（2026-11-03）：U1F 与 U1U 同口径——缺回路照常填写图框、只跳
            // BOQ（边画边填；每框数据只依赖自己的统计与机台行）。
            // U1S/U1DWG 仍是硬拦截（缺回路不出清单/图）。
            string fill = File.ReadAllText(Repo("src", "UNCAD", "Features", "Fill",
                "FillFeature.cs"));
            Assert.Contains("boqBlockedByCoverage", fill);
            Assert.Contains("本次照常填写图框数据、", fill);
            Assert.Contains("不生成 BOQ；全部回路画完后", fill);
            Assert.Contains("EvaluateCircuitCoverage", fill);
            Assert.Contains("CoverageIncompleteMachines", fill);
            // 旧的 U1F 硬拦截文案不得回流。
            Assert.DoesNotContain("回路不全不生成 BOQ/DWG，", fill);
            // U1F 的 BOQ 路径准备同样按门禁跳过（ !updateMode && !boqBlockedByCoverage ）。
            Assert.Contains("!updateMode && !boqBlockedByCoverage", fill);

            string batch = File.ReadAllText(Repo("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdateCoordinator.cs"));
            // D-048：批量改用带明细的评估版（缺回路明细进强制选择窗）。
            Assert.Contains("EvaluateAndReport(", batch);
            Assert.Contains("ctx, workbook, CommandIds.FillUpdate", batch);
            Assert.Contains("boqPlans", batch);
            Assert.Contains("不生成该机 BOQ", batch);
            // 旧的"整批取消"路径不得回流。
            Assert.DoesNotContain("本次批量更新已取消", batch);
        }

        [Fact]
        public void U1U_ForceBoq_RequiresExplicitUserConfirmation()
        {
            // D-048（2026-11-04）：U1U 缺回路机台默认跳过 BOQ（D-034/D-044 不变），
            // 但经 FillCoverageGate.OfferForceBoq 弹窗让用户逐台确认强制生成
            // （仅含已画回路）。单框与批量共用同一实现，且都发生在 BOQ 准备之前。
            string gate = File.ReadAllText(Repo("src", "UNCAD", "Features", "Shared",
                "FillCoverageGate.cs"));
            Assert.Contains("new UNCAD.UI.BoqForceSelectionWindow(", gate);
            Assert.Contains("仅含已画回路", gate);

            string fill = File.ReadAllText(Repo("src", "UNCAD", "Features", "Fill",
                "FillFeature.cs"));
            int coverage = fill.IndexOf("boqBlockedByCoverage = coverageFailures.Count > 0",
                StringComparison.Ordinal);
            int offer = fill.IndexOf("FillCoverageGate.OfferForceBoq(",
                StringComparison.Ordinal);
            int prepare = fill.IndexOf("PrepareTargetPath(", StringComparison.Ordinal);
            Assert.True(coverage >= 0 && offer > coverage,
                "单框 U1U 必须在覆盖评估之后询问强制 BOQ");
            Assert.True(prepare > offer, "BOQ 路径准备必须在强制确认之后");
            Assert.Contains("boqForcedByUser", fill);
            // 只对 U1U（updateMode）提供强制，U1F 边画边填不提供。
            Assert.Contains("if (boqBlockedByCoverage && updateMode", fill);

            string batch = File.ReadAllText(Repo("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdateCoordinator.cs"));
            int batchOffer = batch.IndexOf("FillCoverageGate.OfferForceBoq(",
                StringComparison.Ordinal);
            int batchPrepare = batch.IndexOf("PrepareTargetPath(", StringComparison.Ordinal);
            Assert.True(batchOffer >= 0, "批量 U1U 必须询问强制 BOQ");
            Assert.True(batchPrepare > batchOffer,
                "批量 BOQ 计划必须在强制确认之后确定");
            Assert.Contains("已强制生成（回路不全，仅含已画回路）", batch);
            // 结果窗必须区分"已强制生成"与"跳过"。
            Assert.Contains("已强制生成（缺回路）", batch);
        }

        [Fact]
        public void CoverageStates_AreExplicitAndUnverifiedNeverRecordedAsSuccess()
        {
            // #32：显式状态集齐、空期望不算通过、读取失败/未知机台默认阻止、
            // 无快照/关闭设置按历史约定放行但标记"未校验"；命令行/操作记录区分。
            string gate = File.ReadAllText(Repo("src", "UNCAD", "Features", "Shared",
                "FillCoverageGate.cs"));
            Assert.Contains("CircuitCoverageState.VerifiedPass", gate);
            Assert.Contains("CircuitCoverageState.IncompleteCircuits", gate);
            Assert.Contains("CircuitCoverageState.UnknownMachine", gate);
            Assert.Contains("CircuitCoverageState.NoSnapshot", gate);
            Assert.Contains("CircuitCoverageState.ReadFailure", gate);
            Assert.Contains("CircuitCoverageState.SnapshotStale", gate);
            Assert.Contains("CircuitCoverageState.DisabledBySetting", gate);
            Assert.Contains("ConfigKeys.FillRequireAllCircuits", gate);
            Assert.Contains("未校验", gate);
            Assert.Contains("整机回路校验通过", gate);
            // 空期望绝不算通过：UnknownMachine 分支不能回退成"完整"。
            Assert.Contains("expected.Count == 0", gate);
            Assert.Contains("CircuitCoverageResult.UnknownMachine(", gate);

            string guard = File.ReadAllText(Repo("src", "UNCAD", "Features", "Shared",
                "CircuitCoverageGuard.cs"));
            Assert.Contains("CircuitCoverageState.NoSnapshot", guard);
            Assert.Contains("CircuitCoverageReport.ReadFailure", guard);
            Assert.Contains("LoadSource(", guard);
            Assert.Contains("AllowsFormalSubmit", guard);
            Assert.Contains("WriteSubmitBlocked(", guard);

            // U1S：阻止/异常不得落成成功；成功带覆盖状态与提交边界。
            string submit = File.ReadAllText(Repo("src", "UNCAD", "Features", "Submit",
                "SubmitFeature.cs"));
            Assert.Contains("CircuitCoverageReport coverage", submit);
            Assert.Contains("out coverage", submit);
            Assert.Contains("ctx.Operation?.Fail(coverage.LogDetail", submit);
            Assert.Contains("ctx.Operation?.Complete(coverage.LogDetail", submit);
            Assert.Contains("提交边界=", submit);

            // U1F/U1U 单框：显式报告 + 跨资源结果映射；失败分支不得只 return。
            string fill = File.ReadAllText(Repo("src", "UNCAD", "Features", "Fill",
                "FillFeature.cs"));
            Assert.Contains("FillCoverageGate.EvaluateAndReport(", fill);
            Assert.Contains("coverage.AbortsBeforeWrite", fill);
            Assert.Contains("CadBoqOutcome.CadCommittedBoqRestored", fill);
            Assert.Contains("CadBoqOutcome.CadCommittedBoqUnsafe", fill);
            Assert.Contains("CadBoqOutcome.CadCommittedBoqSkipped", fill);
            Assert.Contains("CadBoqOutcome.CadCommittedBoqWritten", fill);
            Assert.Contains("CadBoqOutcome.CadCommittedBoqUnverified", fill);
            Assert.Contains("ctx.Operation?.Fail(CrossResourceOutcomeText.Detail(", fill);
            Assert.Contains("ctx.Operation?.Fail(finalDetail)", fill);
            Assert.Contains("ctx.Operation?.Complete(finalDetail)", fill);

            // 批量 U1U：未校验/读取失败与缺回路分开，结果窗备注可见。
            string batch = File.ReadAllText(Repo("src", "UNCAD", "Features", "Fill",
                "BatchFillUpdateCoordinator.cs"));
            Assert.Contains("coverage.AbortsBeforeWrite", batch);
            Assert.Contains("unverifiedSet", batch);
            Assert.Contains("跳过（未校验）", batch);
            Assert.Contains("CadBoqOutcome.CadCommittedBoqRestored", batch);
            Assert.Contains("CadBoqOutcome.CadCommittedBoqUnsafe", batch);
            Assert.Contains("CadBoqOutcome.CadCommittedBoqUnverified", batch);
            Assert.Contains("ctx.Operation?.Fail(CrossResourceOutcomeText.Detail(", batch);
            Assert.Contains("ctx.Operation?.Fail(finalDetail)", batch);
            Assert.Contains("ctx.Operation?.Complete(finalDetail)", batch);

            // U1DWG：未校验/读取失败/未知机台进选择窗，失败/取消不再记成功。
            string dwg = File.ReadAllText(Repo("src", "UNCAD", "Features", "DwgExport",
                "DwgExportFeature.cs"));
            Assert.Contains("coverage.AbortsBeforeWrite", dwg);
            Assert.Contains("BuildDwgExportChoice(", dwg);
            Assert.Contains("ctx.Operation?.Fail(coverage.LogDetail", dwg);
            Assert.Contains("ctx.Operation?.Complete(coverage.LogDetail", dwg);
            Assert.Contains("ctx.Operation?.Cancel(", dwg);
        }

        private static string Repo(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return Path.Combine(new string[] { root }.Concat(parts).ToArray());
        }
    }
}
