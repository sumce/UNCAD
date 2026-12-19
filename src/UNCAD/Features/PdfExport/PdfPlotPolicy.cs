using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace UNCAD.Features.PdfExport
{
    /// <summary>出图时相对纸张的旋转：不旋转 / 旋转 90°（让图框长边对齐纸张长边）。</summary>
    internal enum PdfPlotRotation
    {
        None = 0,
        Quarter = 90
    }

    /// <summary>
    /// 轴对齐的出图窗口。模型图框按当前视图投影到 DCS，图纸空间沿用纸面坐标。
    /// </summary>
    internal sealed class PdfPlotWindow
    {
        public PdfPlotWindow(double minX, double minY, double maxX, double maxY)
        {
            MinX = Math.Min(minX, maxX);
            MinY = Math.Min(minY, maxY);
            MaxX = Math.Max(minX, maxX);
            MaxY = Math.Max(minY, maxY);
        }

        public double MinX { get; }
        public double MinY { get; }
        public double MaxX { get; }
        public double MaxY { get; }
        public double Width => MaxX - MinX;
        public double Height => MaxY - MinY;
        public bool IsLandscape => Width >= Height;

        /// <summary>诊断用一行文案：窗口=(min)-(max) 宽=… 高=…</summary>
        public string Describe()
            => "窗口=(" + Num(MinX) + "," + Num(MinY) + ")-(" + Num(MaxX) + "," + Num(MaxY)
                + ") 宽=" + Num(Width) + " 高=" + Num(Height);

        /// <summary>由图框边界生成窗口（边界为空时返回 null）。</summary>
        internal static PdfPlotWindow FromBoundary(UNCAD.Core.Geometry.FrameRectangle boundary)
            => boundary == null
                ? null
                : new PdfPlotWindow(boundary.MinX, boundary.MinY, boundary.MaxX, boundary.MaxY);

        internal static string Num(double value)
            => value.ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>选定的介质 + 是否需要旋转 90°（让图框长边对齐纸张长边）。</summary>
    internal sealed class PdfPlotMediaChoice
    {
        internal PdfPlotMediaChoice(string mediaName, double paperWidth, double paperHeight,
            PdfPlotRotation rotation)
        {
            MediaName = mediaName ?? "";
            PaperWidth = paperWidth;
            PaperHeight = paperHeight;
            Rotation = rotation;
        }

        internal string MediaName { get; }
        internal double PaperWidth { get; }
        internal double PaperHeight { get; }
        internal PdfPlotRotation Rotation { get; }
        internal bool HasPaperSize => PaperWidth > 0d && PaperHeight > 0d;

        internal string Describe()
            => MediaName + "  纸张=" + PdfPlotWindow.Num(PaperWidth) + "×"
                + PdfPlotWindow.Num(PaperHeight) + "  旋转="
                + PdfPlotPolicy.DescribeRotation(Rotation);
    }

    /// <summary>校验器实际采用的物理纸张和四边页边距（毫米）。方向尚未换算。</summary>
    internal sealed class PdfValidatedPage
    {
        internal double Width { get; set; }
        internal double Height { get; set; }
        internal double Left { get; set; }
        internal double Right { get; set; }
        internal double Bottom { get; set; }
        internal double Top { get; set; }
        internal PdfPlotRotation Rotation { get; set; }
        internal double ScaleNumerator { get; set; }
        internal double ScaleDenominator { get; set; }
    }

    /// <summary>
    /// U1PDF 出图的**纯策略**（不依赖 AutoCAD，可单测）：
    /// 规范介质选择、纸张方向、窗口数值校验。
    ///
    /// 这些判断刻意放在纯代码里，因为纯逻辑可以直接被单测覆盖；真正会抛
    /// <c>eInvalidInput</c> 的是 AutoCAD 的 validator / 打印引擎，它们在
    /// <see cref="AutoCadPlotSession"/> 中被逐步包装（见 <see cref="PdfPlotPipeline"/>）。
    /// </summary>
    internal static class PdfPlotPolicy
    {
        /// <summary>纸张优选顺序：A3（图框常用）→ A4 → A2 → A1 → A0，都没有则取列表首项。</summary>
        private static readonly string[] PreferredPaperTokens = { "A3", "A4", "A2", "A1", "A0" };

        private static readonly Dictionary<string, (int Long, int Short)> PaperSizes =
            new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase)
            {
                ["A0"] = (1189, 841), ["A1"] = (841, 594), ["A2"] = (594, 420),
                ["A3"] = (420, 297), ["A4"] = (297, 210)
            };

        private static readonly Regex PaperToken = new Regex(
            @"(?:^|[_ ])(A[0-4])(?=$|[_ ])",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        // 固定比例沿用原设备的普通纸优先级。自动适配另选同尺寸的满版纸。
        private const double FitMarginMm = 2d;
        private static readonly string[] DiscouragedMediaTokens =
            { "UserDefined", "Pixels", "full_bleed", "expand" };

        private static readonly Regex MediaSizePattern = new Regex(
            @"\(\s*([0-9]+(?:\.[0-9]+)?)\s*_?x_?\s*([0-9]+(?:\.[0-9]+)?)\s*_?[A-Za-z]+\s*\)",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        /// <summary>
        /// 从规范介质名里解析纸张尺寸（单位随名字，只用于判断横竖方向）。
        /// 例：<c>ISO_A3_(420.00_x_297.00_MM)</c> → (420, 297)。
        /// 解析不出来返回 false（调用方按"不旋转"处理，不影响出图成败）。
        /// </summary>
        internal static bool TryParseMediaSize(string mediaName, out double width, out double height)
        {
            width = 0d;
            height = 0d;
            if (string.IsNullOrWhiteSpace(mediaName)) return false;
            Match match = MediaSizePattern.Match(mediaName);
            if (!match.Success) return false;
            if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out width)) return false;
            if (!double.TryParse(match.Groups[2].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out height)) return false;
            return width > 0d && height > 0d;
        }

        /// <summary>先选纸号，再按比例模式挑选同号介质。缺少指定纸号时不能降级。</summary>
        internal static PdfPlotMediaChoice SelectMedia(IReadOnlyList<string> mediaNames,
            PdfPlotWindow window, string paper = "Auto", bool autoFit = true)
        {
            List<string> names = (mediaNames ?? Array.Empty<string>())
                .Select(name => (name ?? "").Trim())
                .Where(name => name.Length > 0)
                .ToList();
            if (names.Count == 0) return null;

            bool autoPaper = string.Equals(paper, "Auto", StringComparison.OrdinalIgnoreCase);
            if (!autoPaper && (paper == null || !PaperSizes.ContainsKey(paper))) return null;
            foreach (string token in autoPaper ? PreferredPaperTokens : new[] { paper })
            {
                List<string> matching = names.Where(name => MatchesPaper(name, token)).ToList();
                if (matching.Count == 0) continue;
                string chosen = autoFit
                    ? PickByOrientation(matching.Where(IsFullBleed).ToList(), window)
                    : null;
                chosen = chosen ?? PickByOrientation(matching.Where(name => !IsDiscouraged(name)).ToList(),
                    window) ?? PickByOrientation(matching, window);
                return Build(chosen, window);
            }
            if (!autoPaper) return null;
            return Build(names.FirstOrDefault(name => !IsDiscouraged(name)) ?? names[0], window);
        }

        private static bool IsFullBleed(string name)
            => name.StartsWith("ISO_full_bleed_", StringComparison.OrdinalIgnoreCase)
                && name.EndsWith("_MM)", StringComparison.OrdinalIgnoreCase)
                && TryParseMediaSize(name, out _, out _);

        /// <summary>满版纸按原始图框等比缩放，长宽任一方向均保留安全边距。
        /// 普通纸返回 0，仍由驱动适配其可打印区域。</summary>
        internal static double FitDenominator(PdfPlotMediaChoice media, PdfPlotWindow window)
        {
            if (!IsFullBleed(media.MediaName)) return 0d;
            double width = media.PaperWidth - 2d * FitMarginMm;
            double height = media.PaperHeight - 2d * FitMarginMm;
            if (width <= 0d || height <= 0d) return 0d;
            if (media.Rotation == PdfPlotRotation.Quarter) (width, height) = (height, width);
            return Math.Max(window.Width / width, window.Height / height);
        }

        // 打印窗口若压在线条中心，PDF 裁剪路径会切掉外半边，缩小时可能整条消失。
        // 比例仍取原框，仅给四边笔画各留纸面 0.25 mm，不把整段白边算进取图范围。
        internal static PdfPlotWindow IncludeBorderStroke(PdfPlotWindow window, double denominator)
        {
            double pad = 0.25d * denominator;
            return new PdfPlotWindow(window.MinX - pad, window.MinY - pad,
                window.MaxX + pad, window.MaxY + pad);
        }

        private static bool MatchesPaper(string name, string paper)
        {
            string token = PaperToken.Match(name).Groups[1].Value;
            if (!string.Equals(token, paper, StringComparison.OrdinalIgnoreCase)) return false;
            // 规范名不带尺寸时，以校验后的实际纸宽、纸高为准。
            return !TryParseMediaSize(name, out double width, out double height)
                || HasPaperSize(paper, width, height);
        }

        private static bool HasPaperSize(string paper, double width, double height)
            => PaperSizes.TryGetValue(paper, out var size)
                && Math.Abs(Math.Max(width, height) - size.Long) <= 0.1d
                && Math.Abs(Math.Min(width, height) - size.Short) <= 0.1d;

        /// <summary>在 BeginPlot 前按校验后的物理尺寸检查，纸张名中的标称大小不含页边距信息。</summary>
        internal static bool TryValidatePage(PdfValidatedPage page, PdfPlotWindow window,
            string paper, double denominator, out string error)
        {
            error = "";
            if (page == null || !Positive(page.Width) || !Positive(page.Height))
            {
                error = "无法确认实际纸张尺寸。";
                return false;
            }
            if (!string.Equals(paper, "Auto", StringComparison.OrdinalIgnoreCase)
                && !HasPaperSize(paper, page.Width, page.Height))
            {
                error = "实际纸张尺寸与指定的 " + paper + " 不符。";
                return false;
            }
            if (denominator == 0d) return true;
            string scale = "1:" + denominator.ToString("G", CultureInfo.InvariantCulture);
            if (!Positive(page.ScaleNumerator) || !Positive(page.ScaleDenominator)
                || Math.Abs(page.ScaleDenominator / page.ScaleNumerator / denominator - 1d) > 1e-9d)
            {
                error = "AutoCAD 未采用指定的打印比例 " + scale + "。";
                return false;
            }

            // PlotPaperMargins 的 MaxPoint 是右、上两侧的边距，不是可打印区域的右上角坐标。
            double width = page.Width - page.Left - page.Right;
            double height = page.Height - page.Bottom - page.Top;
            if (page.Left < 0d || page.Right < 0d || page.Bottom < 0d || page.Top < 0d
                || !Positive(width) || !Positive(height))
            {
                error = "无法确认纸张的可打印范围，不能按 " + scale + " 出图。";
                return false;
            }
            if (page.Rotation == PdfPlotRotation.Quarter) (width, height) = (height, width);
            double neededWidth = window.Width / denominator;
            double neededHeight = window.Height / denominator;
            if (neededWidth > width + 1e-6d || neededHeight > height + 1e-6d)
            {
                error = "图框按 " + scale + " 需要 " + PdfPlotWindow.Num(neededWidth) + "×"
                    + PdfPlotWindow.Num(neededHeight) + " mm，超出可打印范围 "
                    + PdfPlotWindow.Num(width) + "×" + PdfPlotWindow.Num(height)
                    + " mm。请选择更大的纸张、增大比例分母或改用自动适配。";
                return false;
            }
            return true;
        }

        private static bool Positive(double value) => value > 0d && !double.IsInfinity(value);

        /// <summary>在候选里挑与图框横竖一致的那份；没有一致的取第一份。</summary>
        private static string PickByOrientation(List<string> candidates, PdfPlotWindow window)
        {
            if (candidates == null || candidates.Count == 0) return null;
            if (window != null)
                foreach (string candidate in candidates)
                    if (TryParseMediaSize(candidate, out double width, out double height)
                        && (width >= height) == window.IsLandscape)
                        return candidate;
            return candidates[0];
        }

        private static PdfPlotMediaChoice Build(string mediaName, PdfPlotWindow window)
        {
            double width = 0d;
            double height = 0d;
            TryParseMediaSize(mediaName, out width, out height);
            return new PdfPlotMediaChoice(mediaName, width, height,
                SelectRotation(window, width, height));
        }

        private static bool IsDiscouraged(string name)
            => DiscouragedMediaTokens.Any(token =>
                name.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0);

        /// <summary>
        /// 纸张方向：图框与纸张长短边方向不一致时旋转 90°，让图框尽量铺满纸张。
        /// 尺寸未知时返回 <see cref="PdfPlotRotation.None"/>（Fit + 居中同样能出图，只是留白多）。
        /// </summary>
        internal static PdfPlotRotation SelectRotation(PdfPlotWindow window,
            double paperWidth, double paperHeight)
        {
            if (window == null || paperWidth <= 0d || paperHeight <= 0d)
                return PdfPlotRotation.None;
            bool paperLandscape = paperWidth >= paperHeight;
            return window.IsLandscape == paperLandscape
                ? PdfPlotRotation.None
                : PdfPlotRotation.Quarter;
        }

        /// <summary>把旋转还原成"相对窗口"的文案，便于日志判断。</summary>
        internal static string DescribeRotation(PdfPlotRotation rotation)
            => rotation == PdfPlotRotation.Quarter ? "90°" : "0°";

        /// <summary>
        /// 窗口数值校验：必须有限、宽高为正且不是退化矩形。
        /// 这些情况下 <c>PlotSettingsValidator.SetPlotWindowArea</c> / 打印引擎必然抛
        /// <c>eInvalidInput</c>，必须在调用 AutoCAD 之前就用中文说清楚。
        /// </summary>
        internal static bool TryValidateWindow(PdfPlotWindow window, out string error)
        {
            error = "";
            if (window == null)
            {
                error = "找不到图框边界，无法确定出图窗口。";
                return false;
            }
            foreach (double value in new[] { window.MinX, window.MinY, window.MaxX, window.MaxY })
            {
                if (double.IsNaN(value) || double.IsInfinity(value))
                {
                    error = "图框窗口坐标不是有效数值（NaN/Inf）：" + window.Describe();
                    return false;
                }
                if (Math.Abs(value) > 1e12d)
                {
                    error = "图框窗口坐标超出合理范围（|坐标| > 1e12）：" + window.Describe();
                    return false;
                }
            }
            if (window.Width <= 1e-6d || window.Height <= 1e-6d)
            {
                error = "图框窗口宽或高接近 0，无法出图：" + window.Describe();
                return false;
            }
            return true;
        }
    }
}
