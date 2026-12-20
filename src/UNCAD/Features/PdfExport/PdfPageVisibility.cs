using System;
using Docnet.Core;
using Docnet.Core.Models;
using ZwcadBatchPlot;

namespace UNCAD.Features.PdfExport
{
    /// <summary>只检查本次临时 PDF。有效内容流也可能完全落在可见区域之外。</summary>
    internal static class PdfPageVisibility
    {
        internal static bool TryCheck(string path, int expectedPages, out string error)
        {
            error = "";
            try
            {
                PdfRasterExport.EnsurePdfiumLoaded();
                // 固定预览尺寸上限，每次只保留一页位图。交付文件仍是原矢量 PDF。
                using (var reader = DocLib.Instance.GetDocReader(path, new PageDimensions(960, 960)))
                {
                    int count = reader.GetPageCount();
                    if (count != expectedPages || count < 1)
                    {
                        error = $"PDF 渲染页数不符，应为 {expectedPages} 页，实际为 {count} 页。";
                        return false;
                    }
                    for (int i = 0; i < count; i++)
                    using (var page = reader.GetPageReader(i))
                    {
                        byte[] pixels = page.GetImage();
                        if (HasInk(pixels)) continue;
                        error = $"PDF 第 {i + 1} 页为空白，已取消本份输出。请检查图框范围和图层的打印开关。";
                        return false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "无法检查 PDF 页面是否空白：" + ex.Message;
                return false;
            }
        }

        // 直接看 BGRA。Docnet 2.6 的白底转换会把完全透明区域写成 254，不能据此判断有墨迹。
        private static bool HasInk(byte[] pixels)
        {
            for (int i = 0; i + 3 < pixels.Length; i += 4)
                if (pixels[i + 3] != 0
                    && (pixels[i] != 255 || pixels[i + 1] != 255 || pixels[i + 2] != 255))
                    return true;
            return false;
        }
    }
}
