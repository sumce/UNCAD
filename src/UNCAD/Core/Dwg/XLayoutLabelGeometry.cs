using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Geometry;

namespace UNCAD.Core.Dwg
{
    /// <summary>
    /// XL-012：行首标签与黄色提示框的净距纯几何。
    /// - 标签默认仍锚在 frameMinX - LabelLeftDistance（保持既有位置预期）；
    ///   仅当“实际文字宽度 + 净距”放不下时才左移，保证右边缘不压入图框；
    /// - 黄框外扩量按图框间距钳制，相邻图框/行的黄框不会互相侵占；
    /// - 行内首框有黄框时，标签净距至少等于黄框外扩量，避免黄线穿过标签。
    /// </summary>
    public static class XLayoutLabelGeometry
    {
        /// <summary>默认标签右边缘与图框左边界的最小水平净距（图纸单位）。</summary>
        public const double DefaultClearanceGap = 5000d;
        public const double MaximumClearanceGap = 10000000d;
        /// <summary>黄框外扩最多占用图框间距的比例（两侧合计 90%，留 10% 空隙）。</summary>
        public const double MarkerSpacingShare = 0.45d;
        public const double MarkerInsetMinimum = 1000d;
        public const double MarkerInsetRatio = 0.01d;

        /// <summary>
        /// 仅对所有者全部参与的行调用。返回需保留的原行位置，原位更新或返回旧行时
        /// 返回 null。所有行共用排版原点 X，按首框左上角比较 XY，可忽略行内换序、
        /// 字宽、标高和标签配置的变化。拆行时任一原成员留在该行即算原位。
        /// </summary>
        internal static (double X, double Y)? FormerRowOrigin(
            IReadOnlyList<XLayoutMoveOperation> owners, double targetX,
            (double X, double Y)? recordedOrigin)
        {
            if (!recordedOrigin.HasValue)
            {
                FrameRectangle first = owners.Select(owner => owner.Placement.Item.Boundary)
                    .OrderBy(boundary => boundary.MinX).First();
                recordedOrigin = (first.MinX, first.MaxY);
            }
            var origin = recordedOrigin.Value;
            const double tolerance = 1e-6;
            if (Math.Abs(targetX - origin.X) <= tolerance
                && owners.Any(owner => Math.Abs(owner.Target.MaxY - origin.Y) <= tolerance))
                return null;
            return origin;
        }

        /// <summary>
        /// 标签左端锚点 X。旧锚点 = frameMinX - leftDistance；若文字右边缘会
        /// 越过 frameMinX - gap，则左移到 frameMinX - gap - width。
        /// </summary>
        public static double ResolveAnchorX(double frameMinX, double labelWidth,
            double labelLeftDistance, double clearanceGap)
        {
            double width = NonNegativeFinite(labelWidth);
            double distance = NonNegativeFinite(labelLeftDistance);
            double gap = NonNegativeFinite(clearanceGap);
            return frameMinX - Math.Max(distance, width + gap);
        }

        /// <summary>旧标签占用新标签位置时优先排在靠框一侧，净距不足则排在左侧。
        /// 只调整本次活动标签，给同一基线上的旧字留一个字高的间隔。</summary>
        internal static double AvoidOverlap(double anchor, double width, double height,
            double rightLimit, IEnumerable<(double Left, double Right)> occupied)
        {
            var spans = occupied.OrderBy(span => span.Left).ToList();
            double right = anchor;
            foreach (var span in spans)
            {
                if (right + width + height <= span.Left) break;
                if (right < span.Right + height) right = span.Right + height;
            }
            if (right + width <= rightLimit + 1e-6) return right;

            double left = anchor;
            for (int i = spans.Count - 1; i >= 0; i--)
            {
                if (left >= spans[i].Right + height) continue;
                left = Math.Min(left, spans[i].Left - height - width);
            }
            return left;
        }

        /// <summary>黄框外扩量：沿用旧规则 max(1000, min(w,h)*0.01)，并按间距钳制。</summary>
        public static double ResolveMarkerInset(double frameWidth, double frameHeight,
            double spacing)
        {
            double width = NonNegativeFinite(frameWidth);
            double height = NonNegativeFinite(frameHeight);
            double raw = Math.Max(MarkerInsetMinimum,
                Math.Min(width, height) * MarkerInsetRatio);
            double gap = NonNegativeFinite(spacing);
            if (gap <= 0d) return 0d;
            return Math.Min(raw, gap * MarkerSpacingShare);
        }

        /// <summary>标签实际使用的净距：画黄框时至少让开黄框外扩量。</summary>
        public static double ResolveRowGap(double configuredGap, double markerInset,
            bool warningMarker)
        {
            double gap = NonNegativeFinite(configuredGap);
            if (!warningMarker) return gap;
            return Math.Max(gap, NonNegativeFinite(markerInset));
        }

        /// <summary>
        /// 标签字高自适应：不超过首框高度，避免超大字号压到上下行标签/邻框。
        /// 首框高度未知（0/非法）或配置字高本身更小时保持配置值。
        /// </summary>
        public static double ResolveLabelTextHeight(double configuredHeight,
            double frameHeight)
        {
            double height = NonNegativeFinite(configuredHeight);
            double frame = NonNegativeFinite(frameHeight);
            if (height <= 0d || frame <= 0d) return height;
            return Math.Min(height, frame);
        }

        /// <summary>
        /// 读不到真实文字外包框时的估算宽度（CJK/全角按 1.0×字高，西文按
        /// 0.62×字高，空格按 0.35×字高）。真实外包框可用时以实测为准。
        /// </summary>
        public static double EstimateTextWidth(string text, double textHeight)
        {
            double height = NonNegativeFinite(textHeight);
            if (string.IsNullOrEmpty(text) || height <= 0d) return 0d;
            double width = 0d;
            foreach (char character in text)
            {
                if (char.IsWhiteSpace(character)) width += height * 0.35d;
                else if (character >= 0x2E80) width += height * 1.0d;
                else width += height * 0.62d;
            }
            return width;
        }

        private static double NonNegativeFinite(double value)
            => double.IsNaN(value) || double.IsInfinity(value) ? 0d : Math.Max(0d, value);
    }
}
