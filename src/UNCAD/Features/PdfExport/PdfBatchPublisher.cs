using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;

namespace UNCAD.Features.PdfExport
{
    /// <summary>
    /// 按调用方提供的图框顺序合并单页出图。原始分页由调用方管理，
    /// 合并件经逐页回读后才交给现有发布器原子替换。
    /// </summary>
    internal static class PdfBatchPublisher
    {
        internal static PdfRenderResult Publish(string finalPath, IReadOnlyList<string> pagePaths)
        {
            if (pagePaths == null || pagePaths.Count == 0)
                return PdfRenderResult.Fail("没有可合并的 PDF 页面。");

            return PdfOutputPublisher.RenderAndPublish(finalPath, temporary =>
                Merge(temporary, Path.GetFullPath(finalPath), pagePaths), pagePaths.Count);
        }

        private static PdfRenderResult Merge(string temporary, string target,
            IReadOnlyList<string> pagePaths)
        {
            var expected = new List<PageSignature>(pagePaths.Count);
            using (var output = new PdfDocument())
            {
                for (int i = 0; i < pagePaths.Count; i++)
                {
                    string path = pagePaths[i];
                    try
                    {
                        if (!PdfExportNaming.IsUsablePdf(path, out string error))
                            throw new InvalidDataException(error);
                        if (string.Equals(Path.GetFullPath(path), target,
                            StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("分页文件不能与合并目标同名同路径。");

                        using (var source = PdfReader.Open(path, PdfDocumentOpenMode.Import))
                        {
                            if (source.PageCount != 1)
                                throw new InvalidDataException(
                                    $"每个图框应恰好生成 1 页，实际为 {source.PageCount} 页。");
                            PdfPage page = source.Pages[0];
                            expected.Add(new PageSignature(page));
                            output.Version = Math.Max(output.Version, source.Version);
                            PdfPage imported = output.AddPage(page);
                            // PDFsharp 1.50 导入 MediaBox、CropBox、Rotate，但会漏掉纸张比例。
                            if (page.Elements.ContainsKey("/UserUnit"))
                                imported.Elements.SetReal("/UserUnit", page.Elements.GetReal("/UserUnit"));
                        }
                    }
                    catch (Exception ex)
                    {
                        return PdfRenderResult.Fail($"PDF 第 {i + 1} 页合并失败：{ex.Message}",
                            new[] { path });
                    }
                }
                Directory.CreateDirectory(Path.GetDirectoryName(temporary));
                output.Save(temporary);
            }

            using (var check = PdfReader.Open(temporary, PdfDocumentOpenMode.Import))
            {
                if (check.PageCount != expected.Count)
                    return PdfRenderResult.Fail(
                        $"合并 PDF 页数不符，应为 {expected.Count} 页，实际为 {check.PageCount} 页。");
                for (int i = 0; i < expected.Count; i++)
                {
                    if (!expected[i].Matches(new PageSignature(check.Pages[i])))
                        return PdfRenderResult.Fail($"合并 PDF 第 {i + 1} 页的纸张、方向或绘图内容发生变化。");
                }
            }
            return PdfRenderResult.Success(temporary, $"已合并并逐页校验 {expected.Count} 页。");
        }

        // CAD 进程内曾出现跨文档导入后内容流被截断、页数仍正确的白页。
        // 这里直接复制页面，不重绘。读取原始 /Contents 避免 PDFsharp 1.50 的
        // page.Contents 访问器解压并改写导入对象，按流顺序核对每页的原始数据。
        private sealed class PageSignature
        {
            private readonly PdfRectangle _media;
            private readonly PdfRectangle _crop;
            private readonly double _unit;
            private readonly int _rotation;
            private readonly List<string> _streams = new List<string>();

            internal PageSignature(PdfPage page)
            {
                _media = page.MediaBox;
                _crop = page.Elements.ContainsKey("/CropBox") ? page.CropBox : _media;
                _unit = page.Elements.ContainsKey("/UserUnit") ? page.Elements.GetReal("/UserUnit") : 1d;
                _rotation = page.Rotate;
                if (_media.Width <= 0 || _media.Height <= 0 || _crop.Width <= 0
                    || _crop.Height <= 0 || _unit <= 0 || _rotation % 90 != 0)
                    throw new InvalidDataException("PDF 页面的纸张尺寸或旋转角度无效。");

                PdfObject contents = page.Elements.GetObject("/Contents");
                using (var hash = SHA256.Create())
                {
                    if (contents is PdfArray array)
                    {
                        for (int i = 0; i < array.Elements.Count; i++)
                            AddStream(array.Elements.GetObject(i), hash);
                    }
                    else if (contents != null)
                        AddStream(contents, hash);
                }
                if (_streams.Count == 0)
                    throw new InvalidDataException("PDF 页面缺少绘图内容。");
            }

            private void AddStream(PdfObject item, SHA256 hash)
            {
                byte[] data = (item as PdfDictionary)?.Stream?.Value;
                if (data == null)
                    throw new InvalidDataException("PDF 页面内容流无法读取。");
                if (data.Length != 0)
                    _streams.Add(Convert.ToBase64String(hash.ComputeHash(data)));
            }

            internal bool Matches(PageSignature other)
                => _rotation == other._rotation && Math.Abs(_unit - other._unit) < 1e-6
                    && SameBox(_media, other._media) && SameBox(_crop, other._crop)
                    && _streams.SequenceEqual(other._streams);

            private static bool SameBox(PdfRectangle left, PdfRectangle right)
                => Math.Abs(left.X1 - right.X1) < 0.001 && Math.Abs(left.Y1 - right.Y1) < 0.001
                    && Math.Abs(left.X2 - right.X2) < 0.001 && Math.Abs(left.Y2 - right.Y2) < 0.001;
        }
    }
}
