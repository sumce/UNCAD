using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.PlottingServices;
using Autodesk.AutoCAD.Runtime;
using Docnet.Core;
using Docnet.Core.Models;
using UNCAD.Cad;
using UNCAD.Core.Geometry;
using UNCAD.Core.Submission;
using UNCAD.Features.PdfExport;

namespace UNCAD.CadIntegration
{
    /// <summary>
    /// U1PDF 打印内核的真机自检（在 AutoCAD Core Console 中运行）。
    ///
    /// 构造两个"图框"（横向 420×297、纵向 297×420，都**远离原点**插入），
    /// 用 <see cref="PdfExportService"/> 逐个出图，然后断言：
    ///
    /// 1. 真的生成了带 <c>%PDF-</c> / <c>%%EOF</c> 的 PDF，页数 ≥ 1；
    /// 2. 默认纸张是 A3，指定 A4 和 1:2 时使用 A4，1:1 放不下时保留之前的 PDF；
    /// 3. 内容流里有**非灰度**颜色算子 —— 证明"彩色"没有退化成黑白；
    /// 4. 出图**没有改动用户布局的打印设置**、结束后打印引擎状态回到 NotPlotting。
    ///
    /// PDF 副本会保存到 %UNCAD_PLOT_KEEP_DIR%（便于人工打开确认），并把设备列表、
    /// 介质列表、每一步诊断写成 dump 文本。
    /// </summary>
    public sealed class PdfExportSelfTestCommand
    {
        private const string FixtureBlockName = "uncad_pdf_selftest_frame";
        /// <summary>A3 横向的 PDF 页面尺寸（pt）：420mm × 297mm。</summary>
        private const double A3WidthPoints = 1190.5512d;
        private const double A3HeightPoints = 841.8898d;

        private static readonly Regex MediaBoxPattern = new Regex(
            @"/MediaBox\s*\[\s*(-?[0-9.]+)\s+(-?[0-9.]+)\s+(-?[0-9.]+)\s+(-?[0-9.]+)\s*\]",
            RegexOptions.Compiled);
        private static readonly Regex PagePattern = new Regex(
            @"/Type\s*/Page(?![s])", RegexOptions.Compiled);
        private static readonly Regex ColorPattern = new Regex(
            @"(-?[0-9]*\.?[0-9]+)\s+(-?[0-9]*\.?[0-9]+)\s+(-?[0-9]*\.?[0-9]+)\s+(RG|rg)",
            RegexOptions.Compiled);

        private static readonly Encoding Latin1 = Encoding.GetEncoding(28591);
        private readonly List<string> _log = new List<string>();

        [CommandMethod("UNCAD_U1PDF_SELFTEST")]
        public void Run()
        {
            string tempRoot = Path.Combine(Path.GetTempPath(),
                "uncad-u1pdf-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            try
            {
                Document document = Application.DocumentManager.MdiActiveDocument;
                var ctx = new CadContext(document);
                Info("设备列表：" + Join(Devices()));
                Info("规范介质列表（" + PdfExportNaming.DeviceName + "）：");
                foreach (string media in MediaNames()) Info("    " + media);

                string before;
                using (Transaction transaction = document.Database.TransactionManager
                    .StartTransaction())
                {
                    before = SnapshotLayout(document.Database, transaction);
                    transaction.Commit();
                }
                Info("出图前 布局打印设置：" + before);

                PlotOne(ctx, tempRoot, 50000d, 30000d, 420d, 297d, "SELFTEST-LANDSCAPE");
                PlotOne(ctx, tempRoot, 56000d, 30000d, 297d, 420d, "SELFTEST-PORTRAIT");
                // 另一个图框再出一遍：确认可重复出图（不会第二次就卡住/报错）。
                PlotOne(ctx, tempRoot, 62000d, 30000d, 420d, 297d, "SELFTEST-REPEAT");
                // 2.10.0：PDF 直接写输出目录（不再每次用新的 %TEMP% 子目录），
                // 所以必须验证"同一目标路径已存在文件时再出图"真的能覆盖。
                PlotSamePathTwice(ctx, tempRoot, 68000d, 30000d);
                PlotNarrowMargins(ctx, tempRoot);
                PlotFixedScale(ctx, tempRoot);
                MergeMixedPages(tempRoot);
                PlotWithShiftedView(ctx, tempRoot);

                using (Transaction transaction = document.Database.TransactionManager
                    .StartTransaction())
                {
                    string after = SnapshotLayout(document.Database, transaction);
                    transaction.Commit();
                    Require(after == before,
                        "出图改动了布局打印设置！before=" + before + " after=" + after);
                }
                Info("出图后 布局打印设置：" + before + "（未改动 ✔）"
                    + "  ※ StdScale=" + StdScale(document.Database)
                    + " 是 AutoCAD 按出图窗口重算的派生缓存，用户看不到（比例选项本身已还原）");

                string state;
                try { state = PlotFactory.ProcessPlotState.ToString(); }
                catch (System.Exception ex) { state = "读取失败：" + ex.Message; }
                Info("打印引擎状态：" + state);
                Require(state.IndexOf("NotPlotting", StringComparison.OrdinalIgnoreCase) >= 0,
                    "出图结束后打印引擎仍处于 " + state);

                Pass(document);
            }
            catch (System.Exception ex)
            {
                WriteResult("FAIL\r\n" + ex);
                throw;
            }
            finally
            {
                Dump();
                try { Directory.Delete(tempRoot, true); } catch { }
            }
        }

        private void PlotOne(CadContext ctx, string directory, double x, double y,
            double width, double height, string circuit)
        {
            FrameRegionGroup region = CreateRegion(ctx, x, y, width, height, circuit);
            RenderRegion(ctx, region, circuit, OutputFile(directory, circuit), circuit);
        }

        /// <summary>自检产物文件名：与命令层同一套"机台+回路"命名，扩展名固定 .pdf。</summary>
        private static string OutputFile(string directory, string circuit)
            => Path.Combine(directory, PdfExportNaming.BuildFileName("SELFTEST", circuit));

        /// <summary>插入自检图框并读出边界（一个图框 = 一个回路）。</summary>
        private FrameRegionGroup CreateRegion(CadContext ctx, double x, double y,
            double width, double height, string circuit)
        {
            ObjectId frameId;
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                frameId = InsertFixtureFrame(ctx.Db, transaction, x, y, width, height, circuit);
                transaction.Commit();
            }

            FrameRectangle boundary;
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                var block = transaction.GetObject(frameId, OpenMode.ForRead) as BlockReference;
                Require(block != null, "自检图框插入失败。");
                boundary = FrameRegionCollector.ReadBoundary(transaction, block);
                transaction.Commit();
            }
            Info("图框 " + circuit + " 边界：" + Describe(boundary));

            var region = new FrameRegionGroup
            {
                FrameId = frameId,
                Handle = frameId.Handle.ToString(),
                Boundary = boundary
            };
            region.EntityIds.Add(frameId);
            return region;
        }

        private void PlotWithShiftedView(CadContext ctx, string directory)
        {
            using (ViewTableRecord original = ctx.Ed.GetCurrentView())
            using (ViewTableRecord shifted = ctx.Ed.GetCurrentView())
            {
                try
                {
                    shifted.ViewDirection = Vector3d.ZAxis;
                    shifted.Target = new Point3d(79700d, 29800d, 0d);
                    shifted.CenterPoint = new Point2d(500d, 350d);
                    shifted.ViewTwist = 0d;
                    ctx.Ed.SetCurrentView(shifted);
                    using (ViewTableRecord active = ctx.Ed.GetCurrentView())
                    {
                        Info("偏移视图目标=" + active.Target + " 中心=" + active.CenterPoint);
                        Require(active.Target.DistanceTo(Point3d.Origin) > 1000d, "未建立偏移视图。");
                    }
                    PlotOne(ctx, directory, 80000d, 30000d, 420d, 297d, "SELFTEST-SHIFT");
                    string path = OutputFile(directory, "SELFTEST-SHIFT");
                    byte[] originalPdf = File.ReadAllBytes(path);
                    var empty = new FrameRegionGroup
                    {
                        Boundary = new FrameRectangle("empty", 160000d, 60000d, 160420d, 60297d)
                    };
                    var rejected = PdfExportService.Render(ctx, empty, "SELFTEST-EMPTY", path);
                    Require(!rejected.Ok && rejected.Error.Contains("空白"),
                        "未识别无可见图形的 PDF。" + rejected.Error);
                    Require(originalPdf.SequenceEqual(File.ReadAllBytes(path)), "空白页覆盖了原 PDF。");
                    Info("空白页拦截 PASS，已有 PDF 未改变。");

                    shifted.ViewTwist = Math.PI / 6d;
                    ctx.Ed.SetCurrentView(shifted);
                    var oblique = CreateRegion(ctx, 83000d, 30000d, 420d, 297d, "SELFTEST-30");
                    FrameRectangle bounds = CadDisplayCoordinates.PlotWindow(ctx, oblique, true);
                    Require(Math.Abs(bounds.Width - (420d * Math.Cos(Math.PI / 6d) + 148.5d)) < 0.001d
                        && Math.Abs(bounds.Height - (297d * Math.Cos(Math.PI / 6d) + 210d)) < 0.001d,
                        "30 度视图未覆盖图框的四个角。");
                    RenderRegion(ctx, oblique, "SELFTEST-30", OutputFile(directory, "SELFTEST-30"), "30");

                    shifted.ViewTwist = Math.PI / 2d;
                    ctx.Ed.SetCurrentView(shifted);
                    PlotOne(ctx, directory, 86000d, 30000d, 420d, 297d, "SELFTEST-TWIST");
                }
                finally { ctx.Ed.SetCurrentView(original); }
            }
        }

        private void PlotNarrowMargins(CadContext ctx, string directory)
        {
            const string circuit = "SELFTEST-A4-FIT";
            var region = CreateRegion(ctx, 71000d, 30000d, 420d, 297d, circuit);
            string file = OutputFile(directory, circuit);
            RenderRegion(ctx, region, circuit, file, "A4-Fit", new PdfPageOptions { Paper = "A4" });
            CheckFrameMargins(file, 0, 297d, 210d);
            CheckFrameMargins(OutputFile(directory, "SELFTEST-LANDSCAPE"), 0, 420d, 297d);
            CheckFrameMargins(OutputFile(directory, "SELFTEST-PORTRAIT"), 0, 297d, 420d);
        }

        // 从实际渲染的红色图框读四边留白，不能用介质名或 PDF 纸张尺寸代替画面。
        private void CheckFrameMargins(string path, int index, double paperWidth, double paperHeight,
            bool fixedHalf = false)
        {
            using (var doc = DocLib.Instance.GetDocReader(path, new PageDimensions(1680, 1680)))
            using (var page = doc.GetPageReader(index))
            {
                int width = page.GetPageWidth(), height = page.GetPageHeight();
                byte[] image = page.GetImage();
                int left = width, right = -1, top = height, bottom = -1;
                int[] horizontal = new int[2], vertical = new int[2];
                for (int i = 0; i < image.Length; i += 4)
                {
                    if (image[i + 3] == 0 || image[i + 2] <= image[i] || image[i + 2] <= image[i + 1])
                        continue;
                    int x = (i / 4) % width, y = (i / 4) / width;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                    if (x > width / 4 && x < width * 3 / 4) horizontal[y < height / 2 ? 0 : 1]++;
                    if (y > height / 4 && y < height * 3 / 4) vertical[x < width / 2 ? 0 : 1]++;
                }
                Require(right > left && bottom > top, "未渲染出红色图框。");
                double[] margins =
                {
                    left * paperWidth / width, (width - 1 - right) * paperWidth / width,
                    top * paperHeight / height, (height - 1 - bottom) * paperHeight / height
                };
                string report = Path.GetFileName(path) + " 第 " + (index + 1) + " 页，左/右/上/下边距 (mm) "
                    + string.Join(" / ", margins.Select(Num));
                Info(report);
                Require(Math.Abs(margins[0] - margins[1]) < 0.6d
                    && Math.Abs(margins[2] - margins[3]) < 0.6d, "图框未居中。" + report);
                if (fixedHalf)
                    Require(Math.Abs(margins[0] - 43.5d) < 0.6d && Math.Abs(margins[2] - 30.75d) < 0.6d,
                        "A4 的 1:2 实际出图比例改变。" + report);
                else
                {
                    Require(margins.All(value => value >= 1.4d && value <= 3.5d),
                        "自动适配未保留窄边距。" + report);
                    Require(horizontal.Min() > width * 0.45d && vertical.Min() > height * 0.45d,
                        "图框边线不完整。" + report);
                }
            }
        }

        private void PlotFixedScale(CadContext ctx, string directory)
        {
            const string circuit = "SELFTEST-A4";
            FrameRegionGroup region = CreateRegion(ctx, 74000d, 30000d, 420d, 297d, circuit);
            string file = OutputFile(directory, circuit);
            // 外层事务只用于模拟用户原有的自定义比例，退出时撤销夹具改动。
            using (Transaction setup = ctx.Db.TransactionManager.StartTransaction())
            {
                Require(PdfExportService.TryResolvePlotLayout(ctx.Db, setup, out ObjectId layoutId,
                    out _, out _, out string error), error);
                var layout = (Layout)setup.GetObject(layoutId, OpenMode.ForWrite);
                PlotSettingsValidator validator = PlotSettingsValidator.Current;
                validator.SetUseStandardScale(layout, false);
                validator.SetCustomPrintScale(layout, new CustomScale(1d, 17d));
                CustomScale before = layout.CustomPrintScale;

                var options = new PdfPageOptions { Paper = "A4", ScaleDenominator = 2d };
                RenderRegion(ctx, region, circuit, file, "A4-1to2", options);
                RequireCustomScale(layout, before);
                byte[] original = File.ReadAllBytes(file);
                options.ScaleDenominator = 1d;
                PdfRenderResult rejected = PdfExportService.Render(ctx, region, circuit, file, options);
                Require(!rejected.Ok && rejected.Error.Contains("超出可打印范围"),
                    "未拒绝超出 A4 可打印范围的 1:1 图框。" + rejected.Error);
                Require(original.SequenceEqual(File.ReadAllBytes(file)),
                    "超出可打印范围后改写了已有 PDF。");
                RequireCustomScale(layout, before);
                setup.Abort();
            }
            Info("固定比例 PASS，超界重出保留原 PDF 和用户自定义比例。");
        }

        private static void RequireCustomScale(Layout layout, CustomScale before)
        {
            CustomScale after = layout.CustomPrintScale;
            Require(!layout.UseStandardScale && after.Numerator == before.Numerator
                && after.Denominator == before.Denominator, "用户的自定义打印比例没有还原。");
        }

        private void MergeMixedPages(string directory)
        {
            string a3 = OutputFile(directory, "SELFTEST-LANDSCAPE");
            string a4 = OutputFile(directory, "SELFTEST-A4");
            string merged = OutputFile(directory, "SELFTEST-A3-A4");
            byte[] first = File.ReadAllBytes(a3);
            byte[] second = File.ReadAllBytes(a4);
            PdfRenderResult result = PdfBatchPublisher.Publish(merged, new[] { a3, a4 });
            Require(result.Ok, "A3、A4 合并或逐页校验失败：" + result.Error);
            Require(first.SequenceEqual(File.ReadAllBytes(a3)) && second.SequenceEqual(File.ReadAllBytes(a4)),
                "合并改动了输入 PDF。");
            byte[] bytes = File.ReadAllBytes(merged);
            // 独立检查页数，不访问可能触发内容流改写的 PDFsharp page.Contents。
            int count = PagePattern.Matches(Latin1.GetString(bytes)).Count;
            Require(count == 2, "A3、A4 合并后应为 2 页，实际为 " + count + " 页。");
            Keep("SELFTEST-A3-A4", bytes);
            CheckFrameMargins(merged, 0, 420d, 297d);
            CheckFrameMargins(merged, 1, 297d, 210d, fixedHalf: true);
            Info("合并 PASS，A3、A4 两页通过逐页校验，输入 PDF 字节未改变。");
        }

        /// <summary>对指定最终路径出图，并校验产物（%PDF- / %%EOF / 纸张 / 彩色）。</summary>
        private void RenderRegion(CadContext ctx, FrameRegionGroup region, string circuit,
            string filePath, string label, PdfPageOptions options = null)
        {
            PdfRenderResult result = options == null
                ? PdfExportService.Render(ctx, region, circuit, filePath)
                : PdfExportService.Render(ctx, region, circuit, filePath, options);
            foreach (string line in result.Details) Info("    诊断 | " + line);
            Require(result.Ok, label + "出图失败：" + result.Error);
            Require(string.Equals(Path.GetFullPath(result.FilePath),
                    Path.GetFullPath(filePath), StringComparison.OrdinalIgnoreCase),
                label + "出图写到了意外路径：" + result.FilePath + "（期望 " + filePath + "）");
            Require(PdfExportNaming.IsUsablePdf(result.FilePath, out string pdfError),
                label + "：" + pdfError);

            byte[] bytes = File.ReadAllBytes(result.FilePath);
            Info("  " + label + " " + circuit + " → " + bytes.Length + " 字节");
            Keep(label + "-" + circuit, bytes);
            Inspect(label + " " + circuit, bytes, options?.Paper == "A4",
                region.Boundary.Height > region.Boundary.Width || circuit == "SELFTEST-TWIST");
        }

        /// <summary>
        /// 2.10.0 覆盖行为自检：PDF 直接写最终输出目录后，同一目标路径可能已有上一次的
        /// 出图产物。这里先放一段哨兵文本，再用真实 PlotEngine 对同一路径出图，断言
        /// AutoCAD 确实覆盖了它（文件头变成 %PDF-、内容可解析）。
        /// 如果真机拒绝覆盖，PdfExportService.Render 会失败，本自检直接报出原因。
        /// </summary>
        private void PlotSamePathTwice(CadContext ctx, string directory, double x, double y)
        {
            const string circuit = "SELFTEST-OVERWRITE";
            FrameRegionGroup region = CreateRegion(ctx, x, y, 420d, 297d, circuit);
            string file = OutputFile(directory, circuit);
            RenderRegion(ctx, region, circuit, file, "首次");
            long firstLength = new FileInfo(file).Length;

            const string sentinel = "UNCAD-OVERWRITE-SENTINEL";
            File.WriteAllText(file, sentinel, Encoding.ASCII);
            Info("覆盖测试：把 " + file + " 改成哨兵内容后，再对同一路径出第二份图");

            RenderRegion(ctx, region, circuit, file, "第二次");
            long secondLength = new FileInfo(file).Length;
            byte[] bytes = File.ReadAllBytes(file);
            int headLength = Math.Min(5, bytes.Length);
            string head = Encoding.ASCII.GetString(bytes, 0, headLength);
            Require(head.StartsWith("%PDF-", StringComparison.Ordinal),
                "同一路径第二次出图后文件头不是 %PDF-（旧文件未被覆盖）：" + head);
            Require(secondLength > sentinel.Length,
                "同一路径第二次出图后文件仍是哨兵大小（未写入 PDF）：" + secondLength + " 字节");
            Info("覆盖测试 PASS：同一路径重复出图成功，长度 " + firstLength + " → "
                + secondLength + " 字节，旧内容已被真正的 PDF 替换");
        }

        /// <summary>解析 PDF 内容：页数、纸张尺寸（MediaBox）、颜色算子。</summary>
        private void Inspect(string circuit, byte[] bytes, bool expectA4, bool portrait)
        {
            string latin = Latin1.GetString(bytes);
            int pages = PagePattern.Matches(latin).Count;
            int images = Count(latin, "/Subtype /Image") + Count(latin, "/Subtype/Image");
            Match box = MediaBoxPattern.Match(latin);
            double boxWidth = 0d;
            double boxHeight = 0d;
            if (box.Success)
            {
                boxWidth = Num(box.Groups[3].Value) - Num(box.Groups[1].Value);
                boxHeight = Num(box.Groups[4].Value) - Num(box.Groups[2].Value);
            }
            Info("  页数=" + pages + "  图片对象=" + images
                + "  MediaBox=" + boxWidth.ToString("0.##", CultureInfo.InvariantCulture)
                + "×" + boxHeight.ToString("0.##", CultureInfo.InvariantCulture) + "pt");

            Require(pages >= 1, circuit + "：PDF 里没有页面对象。");
            double expectedWidth = expectA4 ? 297d * 72d / 25.4d : A3WidthPoints;
            double expectedHeight = expectA4 ? 210d * 72d / 25.4d : A3HeightPoints;
            if (portrait)
                (expectedWidth, expectedHeight) = (expectedHeight, expectedWidth);
            Require(Math.Abs(boxWidth - expectedWidth) <= 2d
                && Math.Abs(boxHeight - expectedHeight) <= 2d,
                circuit + "：纸张尺寸不符（MediaBox=" + boxWidth.ToString("0.##",
                    CultureInfo.InvariantCulture) + "×" + boxHeight.ToString("0.##",
                    CultureInfo.InvariantCulture) + "pt，期望 " + expectedWidth.ToString("0.##")
                    + "×" + expectedHeight.ToString("0.##") + "pt）");

            string content = ExtractStreams(bytes, latin);
            int colors = 0;
            var palette = new List<string>();
            foreach (Match match in ColorPattern.Matches(content))
            {
                double red = Num(match.Groups[1].Value);
                double green = Num(match.Groups[2].Value);
                double blue = Num(match.Groups[3].Value);
                bool gray = Math.Abs(red - green) < 0.02d && Math.Abs(green - blue) < 0.02d;
                if (gray) continue;
                colors++;
                string entry = red.ToString("0.##", CultureInfo.InvariantCulture) + ","
                    + green.ToString("0.##", CultureInfo.InvariantCulture) + ","
                    + blue.ToString("0.##", CultureInfo.InvariantCulture);
                if (!palette.Contains(entry) && palette.Count < 6) palette.Add(entry);
            }
            Info("  内容流 非灰度颜色算子=" + colors
                + (palette.Count == 0 ? "" : "  颜色=" + string.Join(" / ", palette.ToArray())));
            Require(colors > 0, circuit + "：PDF 内容里没找到任何非灰度颜色（可能被当成黑白打印了）。");
        }

        /// <summary>把 PDF 里所有 stream 解压后拼起来（解压失败就按原始文本处理）。</summary>
        private static string ExtractStreams(byte[] bytes, string latin)
        {
            var text = new StringBuilder();
            int index = 0;
            while (index < latin.Length)
            {
                int start = latin.IndexOf("stream", index, StringComparison.Ordinal);
                if (start < 0) break;
                if (start >= 3 && string.CompareOrdinal(latin, start - 3, "end", 0, 3) == 0)
                {
                    index = start + 6;
                    continue;
                }
                int dataStart = start + 6;
                if (dataStart < latin.Length && latin[dataStart] == '\r') dataStart++;
                if (dataStart < latin.Length && latin[dataStart] == '\n') dataStart++;
                int end = latin.IndexOf("endstream", dataStart, StringComparison.Ordinal);
                if (end < 0) break;
                var raw = new byte[end - dataStart];
                Array.Copy(bytes, dataStart, raw, 0, raw.Length);
                text.Append(TryInflate(raw));
                index = end + 9;
            }
            return text.ToString();
        }

        private static string TryInflate(byte[] raw)
        {
            if (raw.Length > 2 && raw[0] == 0x78)
            {
                try
                {
                    using (var input = new MemoryStream(raw, 2, raw.Length - 2))
                    using (var inflate = new DeflateStream(input, CompressionMode.Decompress))
                    using (var output = new MemoryStream())
                    {
                        inflate.CopyTo(output);
                        return Latin1.GetString(output.ToArray());
                    }
                }
                catch (System.Exception) { }
            }
            return Latin1.GetString(raw);
        }

        private void Keep(string circuit, byte[] bytes)
        {
            string directory = Environment.GetEnvironmentVariable("UNCAD_PLOT_KEEP_DIR");
            if (string.IsNullOrWhiteSpace(directory)) return;
            try
            {
                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, circuit + ".pdf");
                File.WriteAllBytes(path, bytes);
                Info("  已保存副本：" + path);
            }
            catch (System.Exception ex) { Info("  保存副本失败：" + ex.Message); }
        }

        private static ObjectId InsertFixtureFrame(Database database, Transaction transaction,
            double x, double y, double width, double height, string label)
        {
            var blocks = (BlockTable)transaction.GetObject(database.BlockTableId, OpenMode.ForRead);
            ObjectId definitionId;
            string blockName = FixtureBlockName + "_" + label;
            if (blocks.Has(blockName))
            {
                definitionId = blocks[blockName];
            }
            else
            {
                blocks.UpgradeOpen();
                var record = new BlockTableRecord { Name = blockName };
                definitionId = blocks.Add(record);
                transaction.AddNewlyCreatedDBObject(record, true);
                AddLine(transaction, record, 0d, 0d, width, 0d, 1);
                AddLine(transaction, record, width, 0d, width, height, 1);
                AddLine(transaction, record, width, height, 0d, height, 1);
                AddLine(transaction, record, 0d, height, 0d, 0d, 1);
                var circle = new Circle(new Point3d(width / 2d, height / 2d, 0d),
                    Vector3d.ZAxis, Math.Min(width, height) / 6d) { ColorIndex = 3 };
                record.AppendEntity(circle);
                transaction.AddNewlyCreatedDBObject(circle, true);
                var text = new DBText
                {
                    TextString = label,
                    Position = new Point3d(width / 3d, height / 2d, 0d),
                    Height = 9d,
                    ColorIndex = 5
                };
                record.AppendEntity(text);
                transaction.AddNewlyCreatedDBObject(text, true);
            }

            var space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId,
                OpenMode.ForWrite);
            var reference = new BlockReference(new Point3d(x, y, 0d), definitionId);
            space.AppendEntity(reference);
            transaction.AddNewlyCreatedDBObject(reference, true);
            return reference.ObjectId;
        }

        private static void AddLine(Transaction transaction, BlockTableRecord record,
            double x1, double y1, double x2, double y2, short color)
        {
            var line = new Line(new Point3d(x1, y1, 0d), new Point3d(x2, y2, 0d))
            {
                ColorIndex = color
            };
            record.AppendEntity(line);
            transaction.AddNewlyCreatedDBObject(line, true);
        }

        private static string SnapshotLayout(Database database, Transaction transaction)
        {
            var layouts = (DBDictionary)transaction.GetObject(database.LayoutDictionaryId,
                OpenMode.ForRead);
            foreach (DBDictionaryEntry entry in layouts)
            {
                var layout = transaction.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                if (layout == null || !layout.ModelType) continue;
                Extents2d area = layout.PlotWindowArea;
                Point2d origin = layout.PlotOrigin;
                Point2d paper = layout.PlotPaperSize;
                return string.Join("|", new[]
                {
                    layout.LayoutName ?? "",
                    layout.PlotConfigurationName ?? "",
                    layout.CanonicalMediaName ?? "",
                    layout.PlotPaperUnits.ToString(),
                    layout.PlotType.ToString(),
                    layout.PlotRotation.ToString(),
                    layout.PlotCentered.ToString(),
                    layout.UseStandardScale.ToString(),
                    layout.StdScaleType.ToString(),
                    layout.PlotPlotStyles.ToString(),
                    layout.ShowPlotStyles.ToString(),
                    layout.CurrentStyleSheet ?? "<null>",
                    layout.PlotViewName ?? "<null>",
                    Fmt(area.MinPoint.X) + "," + Fmt(area.MinPoint.Y) + ","
                        + Fmt(area.MaxPoint.X) + "," + Fmt(area.MaxPoint.Y),
                    Fmt(paper.X) + "x" + Fmt(paper.Y),
                    Fmt(origin.X) + "," + Fmt(origin.Y),
                    layout.PrintLineweights.ToString(),
                    layout.ScaleLineweights.ToString(),
                    layout.DrawViewportsFirst.ToString(),
                    layout.PlotViewportBorders.ToString(),
                    layout.PlotHidden.ToString(),
                    layout.PlotTransparency.ToString(),
                    layout.ShadePlot.ToString()
                });
            }
            return "(未找到模型空间布局)";
        }

        private static string Fmt(double value)
            => value.ToString("0.####", CultureInfo.InvariantCulture);

        /// <summary>派生值：AutoCAD 按当前窗口/纸张重算的比例因子缓存（不是用户设置）。</summary>
        private static double StdScale(Database database)
        {
            using (Transaction transaction = database.TransactionManager.StartTransaction())
            {
                var layouts = (DBDictionary)transaction.GetObject(database.LayoutDictionaryId,
                    OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in layouts)
                {
                    var layout = transaction.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                    if (layout == null || !layout.ModelType) continue;
                    double scale = layout.StdScale;
                    transaction.Commit();
                    return scale;
                }
                transaction.Commit();
            }
            return 0d;
        }

        private static string[] Devices()
        {
            try
            {
                var list = PlotSettingsValidator.Current.GetPlotDeviceList();
                if (list == null) return Array.Empty<string>();
                var values = new string[list.Count];
                list.CopyTo(values, 0);
                return values;
            }
            catch (System.Exception ex) { return new[] { "读取失败：" + ex.Message }; }
        }

        private static string[] MediaNames()
        {
            try
            {
                var settings = new PlotSettings(true);
                PlotSettingsValidator validator = PlotSettingsValidator.Current;
                validator.SetPlotConfigurationName(settings, PdfExportNaming.DeviceName, null);
                validator.SetPlotPaperUnits(settings, PlotPaperUnit.Millimeters);
                validator.RefreshLists(settings);
                var media = validator.GetCanonicalMediaNameList(settings);
                if (media == null) return Array.Empty<string>();
                var values = new string[media.Count];
                media.CopyTo(values, 0);
                return values;
            }
            catch (System.Exception ex) { return new[] { "读取失败：" + ex.Message }; }
        }

        private static string Describe(FrameRectangle boundary)
            => boundary == null
                ? "(null)"
                : "min=(" + Num(boundary.MinX.ToString(CultureInfo.InvariantCulture)) + ","
                    + Num(boundary.MinY.ToString(CultureInfo.InvariantCulture)) + ") max=("
                    + Num(boundary.MaxX.ToString(CultureInfo.InvariantCulture)) + ","
                    + Num(boundary.MaxY.ToString(CultureInfo.InvariantCulture)) + ") 宽="
                    + Num(boundary.Width.ToString(CultureInfo.InvariantCulture)) + " 高="
                    + Num(boundary.Height.ToString(CultureInfo.InvariantCulture));

        private static double Num(string value)
            => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture,
                out double parsed) ? parsed : 0d;

        private static string Num(double value)
            => value.ToString("0.###", CultureInfo.InvariantCulture);

        private static int Count(string text, string token)
        {
            int count = 0;
            int index = 0;
            while (true)
            {
                index = text.IndexOf(token, index, StringComparison.Ordinal);
                if (index < 0) return count;
                count++;
                index += token.Length;
            }
        }

        private static string Join(string[] values)
            => values == null || values.Length == 0 ? "(空)" : string.Join("、", values);

        private void Info(string line) => _log.Add(line);

        private void Dump()
        {
            string path = Environment.GetEnvironmentVariable("UNCAD_PLOT_PROBE_DUMP");
            if (string.IsNullOrWhiteSpace(path)) return;
            try { File.WriteAllText(path, string.Join("\r\n", _log.ToArray()), Encoding.UTF8); }
            catch { }
        }

        private static void WriteResult(string text)
        {
            string path = Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT");
            if (!string.IsNullOrWhiteSpace(path)) File.WriteAllText(path, text);
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException("U1PDF self-test: " + message);
        }

        private void Pass(Document document)
        {
            document.Editor.WriteMessage("\nUNCAD_U1PDF_SELFTEST:PASS\n");
            WriteResult("PASS");
        }
    }
}
