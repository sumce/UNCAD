using System;
using System.Drawing;
using System.IO;
using PdfSharp.Pdf;
using Xunit;
using ZwcadBatchPlot;

namespace UNCAD.Tests
{
    public sealed class BatchPlotRasterTests : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "uncad-raster-" + Guid.NewGuid().ToString("N"));
        private string TemporaryPage => Path.Combine(_root, "临时页.pdf");

        public BatchPlotRasterTests() => Directory.CreateDirectory(_root);

        [Theory]
        [InlineData(".png", false)]
        [InlineData(".jpg", false)]
        [InlineData(".jpg", true)]
        public void FailedConversionRemovesOnlyTemporaryPdfAndReportsTheOriginalDestination(string extension, bool plotFailed)
        {
            string target = Path.Combine(_root, "已交付" + extension);
            var previous = new byte[] { 32, 20, 3, 20, 7 };
            File.WriteAllBytes(target, previous);
            File.WriteAllBytes(TemporaryPage, Array.Empty<byte>());
            var result = new PlotterService.PlotJobResult();
            result.Job.OutputPath = TemporaryPage;
            if (plotFailed) result.Error = new OperationCanceledException();
            PdfRasterExport.FinishImage(result, TemporaryPage, target, 72, 90);
            Assert.False(result.Succeeded);
            if (plotFailed) Assert.IsType<OperationCanceledException>(result.Error);
            else Assert.Contains("临时 PDF 为空", result.Error.Message);
            Assert.Equal(target, result.Job.OutputPath);
            Assert.Equal(previous, File.ReadAllBytes(target));
            Assert.Equal(target, Assert.Single(Directory.GetFiles(_root)));
        }

        [Theory]
        [InlineData(".png")]
        [InlineData(".jpg")]
        public void ValidPageRendersAnActualBitmapBeforeReplacingPriorImage(string extension)
        {
            string target = Path.Combine(_root, "图纸" + extension);
            File.WriteAllText(target, "原始文件");
            using (var pdf = new PdfDocument())
            {
                pdf.AddPage();
                pdf.Save(TemporaryPage);
            }
            var result = new PlotterService.PlotJobResult();
            PdfRasterExport.EnsurePdfiumLoaded();
            PdfRasterExport.FinishImage(result, TemporaryPage, target, 72, 90);
            Assert.Null(result.Error);
            Assert.Equal(target, result.Job.OutputPath);
            using var bitmap = new Bitmap(target);
            Assert.True(bitmap.Width > 0 && bitmap.Height > 0);
            Assert.Equal(72d, (double)bitmap.HorizontalResolution, 0);
            Assert.Equal(target, Assert.Single(Directory.GetFiles(_root)));
        }

        public void Dispose() => Directory.Delete(_root, true);
    }
}
