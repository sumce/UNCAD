using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UNCAD.Core.Submission;
using UNCAD.Features.Fill;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class FillBoqOutputStageTests
    {
        [Fact]
        public void EmptyBoqPlanNeverPreparesOutputOrFingerprintsEvenWithDisconnectedRoot()
        {
            var prepared = FillBoqOutputStage.PrepareBatch(Array.Empty<string>(),
                ids => throw new DirectoryNotFoundException("共享盘断开"),
                (root, ids) => throw new IOException("不应读取任何文件"));
            Assert.Null(prepared.Root);
            Assert.Empty(prepared.Revisions);
            Assert.Throws<DirectoryNotFoundException>(() => FillBoqOutputStage.PrepareBatch(
                new[] { "M1" }, ids => throw new DirectoryNotFoundException("共享盘断开"),
                (root, ids) => throw new IOException("无目录时不应捕获指纹")));
        }

        [Fact]
        public void MixedBatchPreparesAndFingerprintsOnlyOutputMachinesOncePerFile()
        {
            var prepared = FillBoqOutputStage.PrepareBatch(new[] { "M1", "M1", "M3" }, ids =>
            {
                Assert.Equal(new[] { "M1", "M3" }, ids);
                return @"C:\out";
            }, (root, ids) =>
            {
                Assert.Equal(@"C:\out", root);
                Assert.Equal(new[] { "M1", "M3" }, ids);
                return ids.Select(id => new BoqWorkbookRevision(
                    BoqWorkbookWriter.ComposeTargetPath(root, id), id == "M1", null)).ToList();
            });
            var files = prepared.Revisions.Select(r => r.FullPath).ToList();
            Assert.Equal(1, FillBoqOutputStage.CreatedFileCount(files, 1));
            Assert.Equal(0, FillBoqOutputStage.CreatedFileCount(new[] { files[0] }, 1));
            Assert.Equal(1, FillBoqOutputStage.CreatedFileCount(new[] { files[0] }, 0));
        }

        [Theory]
        [InlineData(CadBoqOutcome.CadCommittedBoqRestored)]
        [InlineData(CadBoqOutcome.CadCommittedBoqUnsafe)]
        public void PartialBoqFailureGivesTheSameActionInWindowAndLog(CadBoqOutcome outcome)
        {
            var rows = new[] { new BatchUpdateMachineRow("M1"), new BatchUpdateMachineRow("M2") };
            string advice = FillBoqOutputStage.MarkFailedBatch(outcome, @"C:\out", rows,
                new[] { "M1" }, new HashSet<string> { "M1" }, Array.Empty<string>(),
                new HashSet<string>());
            Assert.Equal(advice, rows[0].NoteText);
            Assert.Contains("扩大选集", advice);
            Assert.Contains("重跑 U1U", advice);
            Assert.Contains("再次确认强制生成", advice);
            Assert.DoesNotContain("重跑 U1S", advice);
            Assert.Contains("失败", rows[0].BoqStatus);
            Assert.Contains("跳过", rows[1].BoqStatus);
            Assert.Empty(rows[1].BoqPath);
            if (outcome == CadBoqOutcome.CadCommittedBoqUnsafe)
                Assert.StartsWith("先核对受影响文件与保留备份", advice);
            string log = CrossResourceOutcomeText.Detail(outcome,
                affectedFiles: new[] { rows[0].BoqPath }, nextStepOverride: advice);
            Assert.Contains("CAD 图纸已提交", log);
            Assert.Contains(rows[0].BoqPath, log);
            Assert.Contains(advice, log);
            Assert.DoesNotContain("重跑 U1S", log);
        }

        [Fact]
        public void FailedBatchExplainsCompletePartialAndEmptyOutputsSeparately()
        {
            var rows = Enumerable.Range(1, 4).Select(n => new BatchUpdateMachineRow("M" + n)).ToList();
            string advice = FillBoqOutputStage.MarkFailedBatch(CadBoqOutcome.CadCommittedBoqRestored,
                @"C:\out", rows, new[] { "M1", "M2", "M3" }, new HashSet<string> { "M2" },
                new[] { "M3" }, new HashSet<string> { "M4" });
            Assert.Contains("重跑 U1S", rows[0].NoteText);
            Assert.Contains("部分清单", rows[1].NoteText);
            Assert.Contains("同步空清单", rows[2].NoteText);
            Assert.DoesNotContain("重跑 U1S", rows[2].NoteText);
            Assert.Contains("未校验", rows[3].BoqStatus);
            Assert.All(rows.Take(3), row => Assert.Contains(row.NoteText, advice));
        }
    }
}
