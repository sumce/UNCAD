using System;
using System.IO;
using System.Linq;
using System.Text;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using UNCAD.Features.PdfExport;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class PdfBatchPublisherTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(),
            "uncad-pdf-batch-" + Guid.NewGuid().ToString("N"));

        public PdfBatchPublisherTests() => Directory.CreateDirectory(_root);

        public void Dispose() => Directory.Delete(_root, true);

        [Fact]
        public void Publish_ReplacesOldFileInRequestedOrderAndKeepsDrawingAndPageGeometry()
        {
            string first = WriteDrawing("z", 1190.55, 841.89, 0, compressed: true);
            string second = WriteDrawing("a", 420, 595, 90, unit: 2);
            string third = WriteDrawing("b", 420, 595, 270);
            string[] pages = { first, second, third };
            byte[][] original = pages.Select(File.ReadAllBytes).ToArray();
            string target = WriteDrawing("旧成果");

            PdfRenderResult result = PdfBatchPublisher.Publish(target, pages);

            Assert.True(result.Ok, result.Error);
            Assert.Equal(target, result.FilePath);
            Assert.True(PdfExportNaming.IsUsablePdf(target, out string error), error);
            using (var merged = PdfReader.Open(target, PdfDocumentOpenMode.Import))
            {
                Assert.Equal(3, merged.PageCount);
                AssertPage(merged.Pages[0], "z", 1190.55, 841.89, 0);
                AssertPage(merged.Pages[1], "a", 420, 595, 90);
                Assert.Equal(2d, merged.Pages[1].Elements.GetReal("/UserUnit"));
                AssertPage(merged.Pages[2], "b", 420, 595, 270);
            }
            for (int i = 0; i < pages.Length; i++)
                Assert.Equal(original[i], File.ReadAllBytes(pages[i]));
            AssertFiles(target, first, second, third);
        }

        [Theory]
        [InlineData(1)]
        [InlineData(2)]
        public void Publish_FirstOutputKeepsEveryRequestedPageEvenWhenTheSourceRepeats(int count)
        {
            string input = WriteDrawing("P", 595, 842, 180);
            string target = Path.Combine(_root, "新建", "图册.PDF");
            var result = PdfBatchPublisher.Publish(target, Enumerable.Repeat(input, count).ToArray());

            Assert.True(result.Ok, result.Error);
            using (var merged = PdfReader.Open(target, PdfDocumentOpenMode.Import))
            {
                Assert.Equal(count, merged.PageCount);
                foreach (PdfPage page in merged.Pages)
                    AssertPage(page, "P", 595, 842, 180);
            }
            AssertFiles(input, target);
        }

        [Theory]
        [InlineData("missing")]
        [InlineData("truncated")]
        [InlineData("fake")]
        [InlineData("multipage")]
        [InlineData("blank")]
        public void Publish_BadMiddlePagePreservesExistingDeliveryAndInputs(string fault)
        {
            string first = WriteDrawing("one");
            string bad = Path.Combine(_root, "bad.pdf");
            string last = WriteDrawing("three");
            string target = WriteDrawing("previous");
            byte[] old = File.ReadAllBytes(target);
            if (fault == "multipage") WriteDrawing("bad", pageCount: 2);
            if (fault == "blank") WriteDrawing("bad", blank: true);
            if (fault == "truncated" || fault == "fake")
                File.WriteAllText(bad, "%PDF-1.7\n" + new string('x', 1300)
                    + (fault == "fake" ? "\n%%EOF" : ""), Encoding.ASCII);
            if (fault == "fake" || fault == "blank" || fault == "multipage")
                Assert.True(PdfExportNaming.IsUsablePdf(bad, out string error), error);
            string[] before = Directory.GetFiles(_root);

            var result = PdfBatchPublisher.Publish(target, new[] { first, bad, last });

            Assert.False(result.Ok);
            Assert.Contains("第 2 页", result.Error);
            Assert.Equal(bad, Assert.Single(result.Details));
            Assert.Equal(old, File.ReadAllBytes(target));
            AssertFiles(before);
        }

        [Theory]
        [InlineData(false, "1 1 1 RG 25 25 m 200 500 l S")]
        [InlineData(true, "1 0 0 RG 9000 9000 m 9200 9500 l S")]
        public void InvisibleDrawingWithContentStreamCannotReplaceOldPdf(bool merge, string commands)
        {
            string target = WriteDrawing("previous");
            byte[] old = File.ReadAllBytes(target);
            string source = Path.Combine(_root, "不可见.pdf");
            using (var drawing = new PdfDocument())
            {
                drawing.Info.Subject = new string('x', 1500);
                drawing.AddPage().Contents.AppendContent().CreateStream(Encoding.ASCII.GetBytes(commands));
                drawing.Save(source);
            }
            Assert.True(PdfExportNaming.IsUsablePdf(source, out string error), error);
            string first = WriteDrawing("first");
            var result = merge
                ? PdfBatchPublisher.Publish(target, new[] { first, source })
                : PdfOutputPublisher.RenderAndPublish(target, temporary =>
                {
                    File.Copy(source, temporary);
                    return PdfRenderResult.Success(temporary);
                });

            Assert.False(result.Ok);
            Assert.Contains(merge ? "第 2 页为空白" : "第 1 页为空白", result.Error);
            Assert.Equal(old, File.ReadAllBytes(target));
            AssertFiles(target, first, source);
        }

        [Fact]
        public void Publish_LockedTargetCleansValidatedTemporaryAndKeepsPreviousDelivery()
        {
            string page = WriteDrawing("new");
            string target = WriteDrawing("old");
            byte[] original = File.ReadAllBytes(target);
            using (File.Open(target, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var result = PdfBatchPublisher.Publish(target, new[] { page });
                Assert.False(result.Ok);
                Assert.NotEmpty(result.Error);
            }
            Assert.Equal(original, File.ReadAllBytes(target));
            AssertFiles(page, target);
        }

        [Fact]
        public void Publish_RefusesToReplaceOneOfTheInputs()
        {
            string first = WriteDrawing("first");
            string target = WriteDrawing("second");
            byte[] old = File.ReadAllBytes(target);
            string alias = Path.Combine(_root, ".", "second.pdf");

            var result = PdfBatchPublisher.Publish(target, new[] { first, alias });

            Assert.False(result.Ok);
            Assert.Contains("第 2 页", result.Error);
            Assert.Equal(old, File.ReadAllBytes(target));
            AssertFiles(first, target);
        }

        [Fact]
        public void Publish_InvalidPlanOrMissingPageLeavesNoFirstOutput()
        {
            string first = WriteDrawing("first");
            string target = Path.Combine(_root, "book.pdf");
            Assert.False(PdfBatchPublisher.Publish(target, null).Ok);
            Assert.False(PdfBatchPublisher.Publish(target, Array.Empty<string>()).Ok);
            Assert.False(PdfBatchPublisher.Publish(target + ".txt", new[] { first }).Ok);
            Assert.False(PdfBatchPublisher.Publish(target, new[] { first, null }).Ok);
            Assert.False(PdfBatchPublisher.Publish(target, new[] { first, " " }).Ok);
            AssertFiles(first);
        }

        private string WriteDrawing(string name, double width = 595, double height = 842,
            int rotation = 0, double unit = 1d, bool compressed = false,
            int pageCount = 1, bool blank = false)
        {
            string path = Path.Combine(_root, name + ".pdf");
            using (var document = new PdfDocument())
            {
                document.Version = 17;
                document.Options.CompressContentStreams = compressed;
                // 空白样本也应越过头尾和最小长度校验，考察真实页面内容。
                if (blank) document.Info.Subject = new string('x', 1500);
                for (int i = 0; i < pageCount; i++)
                {
                    PdfPage page = document.AddPage();
                    page.MediaBox = new PdfRectangle(new XPoint(0, 0), new XPoint(width, height));
                    page.CropBox = new PdfRectangle(new XPoint(5, 10), new XPoint(width - 5, height - 10));
                    page.Rotate = rotation;
                    if (unit != 1d) page.Elements.SetReal("/UserUnit", unit);
                    if (blank) continue;

                    // 纯 PDF 矢量线条，不依赖 CAD、系统字体或图纸。覆盖单流和多流两种页面。
                    var drawing = new StringBuilder("%DRAW-").Append(name).Append("\n1 0 0 RG\n");
                    for (int line = 0; line < 320; line++)
                        drawing.Append($"{line} 20 m {line * 13 % 330} {line + 20} l S\n");
                    page.Contents.AppendContent().CreateStream(Encoding.ASCII.GetBytes(drawing.ToString()));
                    if (compressed)
                        page.Elements["/Contents"] = page.Contents.Elements[0];
                    else
                        page.Contents.AppendContent().CreateStream(
                            Encoding.ASCII.GetBytes("0 0 1 RG\n10 10 m 30 30 l S\n"));
                }
                document.Save(path);
            }
            return path;
        }

        private static void AssertPage(PdfPage page, string name, double width, double height, int rotation)
        {
            Assert.Equal(width, page.MediaBox.Width, 3);
            Assert.Equal(height, page.MediaBox.Height, 3);
            Assert.Equal(5d, page.CropBox.X1, 3);
            Assert.Equal(10d, page.CropBox.Y1, 3);
            Assert.Equal(width - 5, page.CropBox.X2, 3);
            Assert.Equal(height - 10, page.CropBox.Y2, 3);
            Assert.Equal(rotation, page.Rotate);
            var streams = page.Contents.Elements;
            var content = (PdfDictionary)streams.GetObject(0);
            string drawing = Encoding.ASCII.GetString(content.Stream.UnfilteredValue);
            Assert.Contains("%DRAW-" + name, drawing);
            Assert.Contains("319 20 m", drawing);
            if (streams.Count > 1)
                Assert.Contains("0 0 1 RG", Encoding.ASCII.GetString(
                    ((PdfDictionary)streams.GetObject(1)).Stream.UnfilteredValue));
        }

        private void AssertFiles(params string[] paths)
            => Assert.Equal(paths.OrderBy(path => path), Directory.GetFiles(_root, "*",
                SearchOption.AllDirectories).OrderBy(path => path));
    }
}
