using System;
using System.Collections.Generic;

namespace UNCAD.Core.Geometry
{
    /// <summary>
    /// 面向图框局部扫描的纯几何包围盒滤波器：先用整体外包盒一次排除绝大部分
    /// 图外坐标，再对紧邻整体外包盒的对象逐框比对（含安全边距）。
    /// </summary>
    public sealed class FrameSpatialBounds
    {
        /// <summary>默认图框外扩边距（mm）：足以覆盖标注偏距、文字宽高与跨界线端。</summary>
        public const double DefaultMargin = 5000.0;

        private readonly FrameRectangle[] _paddedFrames;
        private readonly FrameRectangle _overall;

        private FrameSpatialBounds(FrameRectangle[] paddedFrames, FrameRectangle overall)
        {
            _paddedFrames = paddedFrames;
            _overall = overall;
        }

        /// <summary>
        /// 从图框边界列表构建滤波器；列表为空、含 null 或含非法坐标时返回 null
        ///（调用方退回全图扫描，保证边界异常时不漏收实体）。
        /// </summary>
        public static FrameSpatialBounds Create(IReadOnlyList<FrameRectangle> boundaries,
            double margin = DefaultMargin)
        {
            if (boundaries == null || boundaries.Count == 0)
                return null;

            double safeMargin = double.IsNaN(margin) || double.IsInfinity(margin) || margin < 0
                ? DefaultMargin : margin;

            var padded = new List<FrameRectangle>(boundaries.Count);
            double minX = double.PositiveInfinity;
            double minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity;
            double maxY = double.NegativeInfinity;

            for (int i = 0; i < boundaries.Count; i++)
            {
                FrameRectangle boundary = boundaries[i];
                if (boundary == null || IsInvalid(boundary.MinX) || IsInvalid(boundary.MinY)
                    || IsInvalid(boundary.MaxX) || IsInvalid(boundary.MaxY))
                {
                    return null;
                }

                double px1 = boundary.MinX - safeMargin;
                double py1 = boundary.MinY - safeMargin;
                double px2 = boundary.MaxX + safeMargin;
                double py2 = boundary.MaxY + safeMargin;
                padded.Add(new FrameRectangle(boundary.Key, px1, py1, px2, py2));

                if (px1 < minX) minX = px1;
                if (py1 < minY) minY = py1;
                if (px2 > maxX) maxX = px2;
                if (py2 > maxY) maxY = py2;
            }

            if (padded.Count == 0)
                return null;

            return new FrameSpatialBounds(
                padded.ToArray(),
                new FrameRectangle("overall", minX, minY, maxX, maxY));
        }

        public bool ContainsPoint(double x, double y)
        {
            if (IsInvalid(x) || IsInvalid(y))
                return false;
            if (!_overall.Contains(x, y))
                return false;
            if (_paddedFrames.Length == 1)
                return true;
            for (int i = 0; i < _paddedFrames.Length; i++)
            {
                if (_paddedFrames[i].Contains(x, y))
                    return true;
            }
            return false;
        }

        public bool Intersects(double minX, double minY, double maxX, double maxY)
        {
            if (IsInvalid(minX) || IsInvalid(minY) || IsInvalid(maxX) || IsInvalid(maxY))
                return false;
            double loX = Math.Min(minX, maxX);
            double hiX = Math.Max(minX, maxX);
            double loY = Math.Min(minY, maxY);
            double hiY = Math.Max(minY, maxY);
            if (!_overall.Intersects(loX, loY, hiX, hiY))
                return false;
            if (_paddedFrames.Length == 1)
                return true;
            for (int i = 0; i < _paddedFrames.Length; i++)
            {
                if (_paddedFrames[i].Intersects(loX, loY, hiX, hiY))
                    return true;
            }
            return false;
        }

        private static bool IsInvalid(double value)
            => double.IsNaN(value) || double.IsInfinity(value);
    }
}
