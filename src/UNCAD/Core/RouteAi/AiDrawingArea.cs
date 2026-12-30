using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Geometry;

namespace UNCAD.Core.RouteAi
{
    /// <summary>Use the actual four inner borders of the drafting cell, never the extents of the whole insert.</summary>
    internal static class AiDrawingArea
    {
        internal static FrameRectangle Find(FrameRectangle frame, IEnumerable<FrameRectangle> edges)
        {
            if (frame == null || frame.Width <= 0 || frame.Height <= 0) return null;
            double w = frame.Width, h = frame.Height;
            double epsilon = Math.Max(w, h) * .0001;
            var lines = edges.ToArray();
            var vertical = lines.Where(e => e.Width <= epsilon && e.Height >= .7 * h).ToArray();
            var horizontal = lines.Where(e => e.Height <= epsilon && e.Width >= .52 * w).ToArray();
            bool In(double value, double lo, double hi) => value > lo && value < hi;
            var left = vertical.Where(e => In((e.MinX - frame.MinX) / w, .002, .065)).ToArray();
            var right = vertical.Where(e => In((e.MinX - frame.MinX) / w, .52, .775)).ToArray();
            var bottom = horizontal.Where(e => In((e.MinY - frame.MinY) / h, .04, .23)).ToArray();
            var top = horizontal.Where(e => In((e.MinY - frame.MinY) / h, .935, .998)).ToArray();
            // A custom or ambiguous frame must not degrade to "send the full frame".
            if (left.Length != 1 || right.Length != 1 || bottom.Length != 1 || top.Length != 1) return null;
            var result = new FrameRectangle(frame.Key, left[0].MinX, bottom[0].MinY, right[0].MinX, top[0].MinY);
            if (result.Width < result.Height * .9 || result.Width > result.Height * 1.1 ||
                !frame.Contains(result.MinX, result.MinY) || !frame.Contains(result.MaxX, result.MaxY))
                return null;
            bool CoversX(FrameRectangle e) => e.MinX <= result.MinX + epsilon && e.MaxX >= result.MaxX - epsilon;
            bool CoversY(FrameRectangle e) => e.MinY <= result.MinY + epsilon && e.MaxY >= result.MaxY - epsilon;
            return CoversY(left[0]) && CoversY(right[0]) && CoversX(bottom[0]) && CoversX(top[0]) ? result : null;
        }
    }
}
