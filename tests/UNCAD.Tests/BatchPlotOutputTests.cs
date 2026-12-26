using System;
using System.IO;
using System.Linq;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;
using ZwcadBatchPlot;

namespace UNCAD.Tests
{
    public sealed class BatchPlotOutputTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(),
            "uncad-plot-test-" + Guid.NewGuid().ToString("N"));
        private string Target => Path.Combine(_root, "图纸 01.pdf");

        public BatchPlotOutputTests()
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(Target, "原始文件");
        }

        [Theory]
        [InlineData(".pdf")]
        [InlineData(".png")]
        [InlineData(".jpg")]
        [InlineData(".dwf")]
        public void RenderPublishesOnlyAfterValidationAndKeepsFileType(string extension)
        {
            var output = Path.ChangeExtension(Target, extension);
            File.WriteAllText(output, "上次输出");
            Assert.True(BatchPlotHost.HostedByUncad);
            BatchPlotHost.PublishOutput(output, stage =>
            {
                Assert.NotEqual(output, stage);
                Assert.Equal(extension, Path.GetExtension(stage));
                Assert.Equal(_root, Path.GetDirectoryName(stage));
                File.WriteAllText(stage, "已完成");
                File.WriteAllText(stage + ".bak", "签章前临时文件");
                Assert.Equal("上次输出", File.ReadAllText(output));
            });
            Assert.Equal("已完成", File.ReadAllText(output));
            AssertClean(output, Target);
        }

        [Fact]
        public void LongPlotNamesKeepStagingAndDisplacedFilesWithinTheCadPathLimit()
        {
            string target = Path.Combine(_root, new string('Q', 240 - _root.Length - 5) + ".pdf");
            File.WriteAllText(target, "上次交付");
            BatchPlotHost.PublishOutput(target, stage =>
            {
                Assert.Equal(".pdf", Path.GetExtension(stage));
                Assert.Equal(_root, Path.GetDirectoryName(stage));
                Assert.True(stage.Length + ".bak".Length < 260, stage);
                File.WriteAllText(stage, "本次交付");
            });
            Assert.Equal("本次交付", File.ReadAllText(target));
            AssertClean(Target, target);
        }

        [Fact]
        public void InvalidOrCancelledPrintLeavesPreviousResultAndNoStagingFile()
        {
            Assert.Throws<InvalidDataException>(() => BatchPlotHost.PublishOutput(Target,
                stage => File.WriteAllBytes(stage, Array.Empty<byte>())));
            Assert.Throws<OperationCanceledException>(() => BatchPlotHost.PublishOutput(Target, stage =>
            {
                File.WriteAllText(stage, "未完成");
                throw new OperationCanceledException();
            }));
            Assert.Equal("原始文件", File.ReadAllText(Target));
            AssertClean(Target);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void FileCreatedOrEditedDuringRenderingIsNeverOverwritten(bool existed)
        {
            if (!existed) File.Delete(Target);
            Assert.ThrowsAny<IOException>(() => BatchPlotHost.PublishOutput(Target, stage =>
            {
                File.WriteAllText(stage, "打印结果");
                File.WriteAllText(Target, "其他程序");
            }));
            Assert.Equal("其他程序", File.ReadAllText(Target));
            AssertClean(Target);
        }

        [Fact]
        public void MergeUsesValidPdfAndNeverReplacesAnInputPage()
        {
            string first = MakePage("01.pdf"), second = MakePage("02.pdf");
            PdfDocumentService.Merge(new[] { first, second }, Target);
            using (var pdf = PdfReader.Open(Target, PdfDocumentOpenMode.Import))
                Assert.Equal(2, pdf.PageCount);
            var expected = File.ReadAllBytes(Target);
            Assert.Throws<InvalidOperationException>(() => PdfDocumentService.Merge(new[] { first, Target }, Target));
            Assert.Equal(expected, File.ReadAllBytes(Target));
            AssertClean(first, second, Target);
        }

        [Fact]
        public void SinglePlotRefusesNonPdfTargetsAndHandlesMissingExtension()
        {
            Assert.Equal(Target, FileNameSanitizer.RequirePdfPath(Path.ChangeExtension(Target, null)));
            Assert.Equal(Target, FileNameSanitizer.RequirePdfPath(" \"" + Target + "\" "));
            Assert.Throws<ArgumentException>(() => FileNameSanitizer.RequirePdfPath(Path.ChangeExtension(Target, ".dwg")));
            Assert.Throws<ArgumentException>(() => FileNameSanitizer.RequirePdfPath(""));
        }

        [Fact]
        public void ConsecutiveDiagnosticsPreserveBothReportsAndHandleAnUnwritableDirectory()
        {
            Assert.True(BatchPlotHost.TryWriteReport("zbp-", "第一份", out var first, out var error, _root), error);
            Assert.True(BatchPlotHost.TryWriteReport("zbp-", "第二份", out var second, out error, _root), error);
            Assert.NotEqual(first, second);
            Assert.Equal("第一份", File.ReadAllText(first));
            Assert.Equal("第二份", File.ReadAllText(second));
            Assert.False(BatchPlotHost.TryWriteReport("zbp-", "不可写", out var absent, out error, Target));
            Assert.Empty(absent);
            Assert.Contains("未保存", error);
            Assert.Equal("原始文件", File.ReadAllText(Target));
            AssertClean(Target, first, second);
        }

        private string MakePage(string file)
        {
            var path = Path.Combine(_root, file);
            using var doc = new PdfDocument();
            doc.AddPage();
            doc.Save(path);
            return path;
        }

        private void AssertClean(params string[] files) => Assert.Equal(
            files.Distinct().OrderBy(path => path), Directory.GetFiles(_root).OrderBy(path => path));

        public void Dispose()
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, true);
        }
    }
}
