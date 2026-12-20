using System;
using System.Collections.Generic;
using System.IO;
using UNCAD.Core.Submission;
using UNCAD.Features.PdfExport;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class PdfPreflightTests
    {
        [Fact]
        public void Preflight_PreservesEveryFrameAndSkipsOnlyInvalidTargets()
        {
            string root = Path.Combine(Path.GetTempPath(), "uncad-pdf-preflight-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                File.WriteAllText(Path.Combine(root, "BLOCKED"), "not a directory");
                var unresolved = new PdfExportTarget { FrameHandle = "A" };
                unresolved.MarkSkipped("无法识别回路");
                var invalid = new PdfExportTarget { FrameHandle = "B", MachineId = "..", CircuitName = "LP" };
                var blocked = new PdfExportTarget { FrameHandle = "C", MachineId = "BLOCKED", CircuitName = "LP" };
                var valid = new PdfExportTarget { FrameHandle = "D", MachineId = "M1", CircuitName = "LP" };
                var failed = new PdfExportTarget { FrameHandle = "E", MachineId = "M1", CircuitName = "AP" };
                var targets = new[] { unresolved, invalid, blocked, valid, failed };

                PdfOutputPlanner.CheckIdentities(targets);
                var plan = PdfOutputPlanner.Create(PdfOutputMode.PerFrame, root, "", targets);
                Assert.Empty(plan.Error);
                PdfOutputPlanner.PrepareTargetPaths(plan, targets);
                var calls = new List<string>();
                var coordinator = new PdfExportCoordinator(target =>
                {
                    calls.Add(target.FrameHandle);
                    return target == failed ? PdfRenderResult.Fail("打印失败")
                        : PdfRenderResult.Success(target.PlannedPath);
                }, _ => { });
                PdfExportRun run = coordinator.Run(targets);

                Assert.Equal(new[] { "D", "E" }, calls);
                Assert.Equal(5, run.Total);
                Assert.Equal(1, run.Rendered);
                Assert.Equal(2, run.Failed);
                Assert.Equal(2, run.Skipped);
                Assert.Equal(PdfPageOutcome.Failed, blocked.Outcome);
                Assert.Equal(PdfPageOutcome.Ineligible, unresolved.Outcome);
                Assert.Equal(run.Total, run.Rendered + run.Failed + run.Skipped);
                Assert.Equal("无法识别回路", unresolved.LastError);
                Assert.All(new[] { unresolved, invalid, blocked }, target =>
                {
                    Assert.True(target.Skipped);
                    Assert.NotEmpty(target.LastError);
                    Assert.Empty(target.FilePath);
                });
                Assert.Equal(Path.Combine(root, "M1", "M1_LP.pdf"), valid.PlannedPath);
                Assert.Contains("跳过 2 份", run.BuildSummary());
            }
            finally { Directory.Delete(root, true); }
        }

        [Fact]
        public void Coordinator_AllSkipped_DoesNotInvokeRendererOrReportDelivery()
        {
            var target = new PdfExportTarget { FrameHandle = "A" };
            target.MarkSkipped("无法识别回路");
            var coordinator = new PdfExportCoordinator(_ => throw new InvalidOperationException("must not render"), _ => { });
            PdfExportRun run = coordinator.Run(new[] { target });

            Assert.Equal(1, run.Total);
            Assert.Equal(1, run.Skipped);
            Assert.Equal(0, run.Rendered);
            Assert.Equal(0, run.Failed);
            Assert.DoesNotContain("PDF 已保存", run.BuildSummary());
        }
    }
}
