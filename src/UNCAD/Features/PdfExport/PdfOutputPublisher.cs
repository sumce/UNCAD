using System;
using System.IO;
using UNCAD.Core.IO;

namespace UNCAD.Features.PdfExport
{
    /// <summary>
    /// 先出图到同目录唯一临时 PDF，确认产物有效后才替换正式文件。
    /// 失败仅清理本次临时文件，不删除用户此前的交付成果。
    /// </summary>
    internal static class PdfOutputPublisher
    {
        internal static PdfRenderResult RenderAndPublish(string target,
            Func<string, PdfRenderResult> render, int expectedPages = 1)
        {
            if (string.IsNullOrWhiteSpace(target) || !PdfExportNaming.HasPdfExtension(target))
                return PdfRenderResult.Fail("缺少有效的 PDF 输出路径。");
            string temporary = null;
            try
            {
                string directory = Path.GetDirectoryName(Path.GetFullPath(target));
                temporary = Path.Combine(directory, ".uncad-pdf-" + Guid.NewGuid().ToString("N") + ".pdf");
                PdfRenderResult result = render(temporary);
                if (!result.Ok) return result;
                if (!PdfExportNaming.IsUsablePdf(temporary, out string error)
                    || !PdfPageVisibility.TryCheck(temporary, expectedPages, out error))
                    return PdfRenderResult.Fail(error, result.Details);

                // PDF 重出不允许非原子移动回退；若文件系统不支持安全替换，报错保留原成果。
                AtomicFileWriter.Replace(target, temporary, allowMoveFallback: false);
                return PdfRenderResult.Success(target, string.Join(" | ", result.Details));
            }
            catch (Exception ex)
            {
                return PdfRenderResult.Fail("PDF 出图或发布失败：" + ex.Message);
            }
            finally
            {
                FileCleanup.TryDelete(temporary);
            }
        }
    }
}
