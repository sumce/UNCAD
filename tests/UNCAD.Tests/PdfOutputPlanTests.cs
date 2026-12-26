using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UNCAD.Core.Submission;
using UNCAD.Features.PdfExport;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class PdfOutputPlanTests : IDisposable
    {
        private readonly string root = Path.Combine(Path.GetTempPath(), "uncad-plan-" + Guid.NewGuid().ToString("N"));

        private static PdfExportTarget Page(string machine, string id)
            => new PdfExportTarget { MachineId = machine, FrameHandle = id, CircuitName = "LP", UpstreamId = id };

        [Fact]
        public void Preview_GroupsByCanonicalMachineId_AndDoesNotWriteFilesOrMutatePages()
        {
            var pages = new[] { Page("M 01", "A"), Page("M2", "B"), Page("m　01", "C") };
            var perMachine = PdfOutputPlanner.Create(PdfOutputMode.PerMachine, root, "", pages);
            Assert.Empty(perMachine.Error);
            Assert.Equal(2, perMachine.Files.Count);
            Assert.Equal(Path.Combine(root, "M 01", "M 01.pdf"), perMachine.Files[0].FilePath);
            Assert.Equal(new[] { pages[0], pages[2] }, perMachine.Files[0].Pages);
            Assert.Equal(new[] { pages[1] }, perMachine.Files[1].Pages);
            var combined = PdfOutputPlanner.Create(PdfOutputMode.Combined, root, "全图.PDF", pages);
            Assert.Equal(pages, Assert.Single(combined.Files).Pages);
            Assert.Equal(Path.Combine(root, "全图.pdf"), combined.Files[0].FilePath);
            var individual = PdfOutputPlanner.Create(PdfOutputMode.PerFrame, root, "", pages);
            Assert.Equal(3, individual.Files.Count);
            Assert.EndsWith("M 01_LP_A.pdf", individual.Files[0].FilePath);
            Assert.False(Directory.Exists(root));
            Assert.All(pages, p => Assert.Empty(p.FilePath));
        }

        [Theory]
        [InlineData("../escape")]
        [InlineData(@"..\escape.pdf")]
        [InlineData(@"C:\a.pdf")]
        [InlineData("CON.pdf")]
        [InlineData(".pdf")]
        [InlineData("")]
        public void CombinedName_MustStayWithinOutputRoot(string name)
        {
            var result = PdfOutputPlanner.Create(PdfOutputMode.Combined, root, name, new[] { Page("M1", "A") });
            Assert.NotEmpty(result.Error);
            Assert.Empty(result.Files);
            Assert.False(Directory.Exists(root));
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(false, true)]
        [InlineData(true, false)]
        [InlineData(true, true)]
        public void Publish_DoesNotOverwriteExternalChangesDuringFirstPage(bool existed, bool multi)
        {
            var pages = new List<PdfExportTarget> { Page("M1", "A"), Page("M2", "B") };
            if (multi) pages.Add(Page("M1", "C"));
            var plan = PdfOutputPlanner.Create(PdfOutputMode.PerMachine, root, "", pages);
            PdfOutputPlanner.PrepareTargetPaths(plan, pages);
            string target = plan.Files[0].FilePath;
            if (existed) File.WriteAllText(target, "previous");
            var runner = new PdfBatchRunner((page, path) =>
            {
                if (page.FrameHandle == "A") File.WriteAllText(target, "external");
                File.WriteAllText(path, page.FrameHandle);
                return PdfRenderResult.Success(path);
            }, null, (file, paths) =>
            {
                File.WriteAllText(file, string.Concat(paths.Select(File.ReadAllText)));
                return PdfRenderResult.Success(file);
            });
            var run = runner.Run(plan, pages);
            Assert.Equal("external", File.ReadAllText(target));
            Assert.Equal(1, run.Rendered);
            Assert.Equal(multi ? 2 : 1, run.Failed);
            Assert.All(plan.Files[0].Pages, page => Assert.Equal(PdfPageOutcome.Failed, page.Outcome));
            Assert.Equal("B", File.ReadAllText(pages[1].FilePath));
            Assert.Equal(target, Assert.Single(Directory.GetFiles(Path.GetDirectoryName(target))));
        }

        [Fact]
        public void FailedPage_RetainsOldMachineFile_CleansStaging_ContinuesOtherMachines()
        {
            var pages = new[] { Page("M1", "A"), Page("M2", "B"), Page("M1", "C"), Page("M3", "D") };
            var plan = PdfOutputPlanner.Create(PdfOutputMode.PerMachine, root, "", pages.Take(3).ToArray());
            PdfOutputPlanner.PrepareTargetPaths(plan, pages);
            string old = plan.Files[0].FilePath;
            File.WriteAllText(old, "first edition");
            Assert.Equal(0, new PdfDeliverySummary(pages).FileCount);
            Assert.Equal(old, pages[0].PlannedPath);
            var staging = new List<string>();
            bool mergeAttempted = false;
            var runner = new PdfBatchRunner((page, path) =>
            {
                if (page.MachineId == "M1") staging.Add(path);
                File.WriteAllText(path, page.FrameHandle);
                return page.FrameHandle == "C" ? PdfRenderResult.Fail("比例超界") : PdfRenderResult.Success(path);
            }, null, (file, paths) => { mergeAttempted = true; return PdfRenderResult.Success(file); });
            var run = runner.Run(plan, pages);
            Assert.False(mergeAttempted);
            Assert.Equal(1, run.Rendered);
            Assert.Equal(2, run.Failed);
            Assert.Equal(0, run.Skipped);
            Assert.Equal(1, run.NotSelected);
            Assert.Equal("first edition", File.ReadAllText(old));
            Assert.Empty(pages[0].FilePath);
            Assert.Equal(1, new PdfDeliverySummary(pages).FileCount);
            Assert.Equal("B", File.ReadAllText(pages[1].FilePath));
            Assert.Contains("比例超界", pages[0].LastError);
            Assert.Contains("比例超界", pages[2].LastError);
            Assert.Equal(2, pages[2].PageNumber);
            Assert.True(pages[3].Skipped);
            Assert.Equal(PdfPageOutcome.NotSelected, pages[3].Outcome);
            Assert.All(staging, path => Assert.False(File.Exists(path)));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Combined_ReportsOnlyPublishedPages_AndRemovesTemporaryFiles(bool publishOk)
        {
            var pages = new[] { Page("M2", "A"), Page("M1", "B"), Page("M2", "C") };
            var plan = PdfOutputPlanner.Create(PdfOutputMode.Combined, root, "总图", pages);
            PdfOutputPlanner.PrepareTargetPaths(plan, pages);
            string[] contents = null;
            var staging = new List<string>();
            var runner = new PdfBatchRunner((page, path) =>
            {
                staging.Add(path);
                File.WriteAllText(path, page.FrameHandle);
                return PdfRenderResult.Success(path);
            }, null, (file, paths) =>
            {
                contents = paths.Select(File.ReadAllText).ToArray();
                if (!publishOk) throw new IOException("合并失败");
                File.WriteAllText(file, string.Concat(contents));
                return PdfRenderResult.Success(file);
            });
            var run = runner.Run(plan, pages);
            Assert.Equal(new[] { "A", "B", "C" }, contents);
            Assert.Equal(new[] { 1, 2, 3 }, pages.Select(p => p.PageNumber));
            Assert.Single(pages.Select(p => p.FilePath).Distinct());
            Assert.Equal(publishOk ? 3 : 0, run.Rendered);
            Assert.Equal(publishOk ? 0 : 3, run.Failed);
            Assert.Equal(publishOk, File.Exists(plan.Files[0].FilePath));
            Assert.Equal(publishOk ? 1 : 0, new PdfDeliverySummary(pages).FileCount);
            Assert.All(pages, page => Assert.Equal(publishOk, page.LastError.Length == 0));
            Assert.All(staging, path => Assert.False(File.Exists(path)));
        }

        public void Dispose()
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
