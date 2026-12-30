using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Core.QuickLine
{
    /// <summary>示意图仅用文字中心的投影决定先后，所有分点都按毫米数的累计占比计算。</summary>
    internal static class ProportionalLabelPlanner
    {
        internal readonly struct Mark
        {
            internal Mark(double position, double height, double millimetres)
            {
                Position = position;
                Height = height;
                Millimetres = millimetres;
            }

            // 从原线起点沿原线方向量出的图面距离（不是毫米标数值）。
            internal double Position { get; }
            internal double Height { get; }
            internal double Millimetres { get; }
        }

        internal readonly struct Part
        {
            internal Part(int index, double endFraction)
            {
                Index = index;
                EndFraction = endFraction;
            }

            internal int Index { get; }
            internal double EndFraction { get; }
        }

        internal static bool TryProject(double along, double perpendicular, double length,
            double lineAngle, double textAngle, double height, double millimetres, out Mark mark)
        {
            mark = default;
            // 断开真线比只读配对严格。端点外、离线太远或与线不平行的文字不能作断线依据。
            if (!(height > 0 && height < double.PositiveInfinity && along > 0 && along < length
                && Math.Abs(perpendicular) <= 2.0 * height
                && Math.Abs(Math.Sin(lineAngle - textAngle)) <= Math.Sin(Math.PI / 18)))
                return false;
            mark = new Mark(along, height, millimetres);
            return true;
        }

        internal static Part[] Plan(double length, IReadOnlyList<Mark> marks, double tolerance)
        {
            if (marks == null || marks.Count < 2 || !(length > 0 && length < double.PositiveInfinity))
                return Array.Empty<Part>();
            var order = Enumerable.Range(0, marks.Count).OrderBy(i => marks[i].Position).ToArray();
            double sum = 0;
            for (int i = 0; i < order.Length; ++i)
            {
                Mark current = marks[order[i]];
                if (!(current.Millimetres > 0 && current.Position > 0 && current.Position < length
                    && current.Height > 0)) return Array.Empty<Part>();
                if (i > 0)
                {
                    Mark previous = marks[order[i - 1]];
                    // 叠字、沿线位置相同的副本不能按图元顺序硬分，数值相同但位置明确则可以。
                    if (current.Position - previous.Position <= Math.Max(tolerance,
                        Math.Max(current.Height, previous.Height))) return Array.Empty<Part>();
                }
                sum += current.Millimetres;
            }
            if (double.IsInfinity(sum)) return Array.Empty<Part>();

            var parts = new Part[order.Length];
            double accumulated = 0, start = 0;
            for (int i = 0; i < order.Length; ++i)
            {
                accumulated += marks[order[i]].Millimetres;
                double end = i == order.Length - 1 ? 1.0 : accumulated / sum;
                // 新端点必须能被连通性扫描分开。整组通过才返回，绝不只取部分数值。
                if ((end - start) * length <= Math.Max(1.0, tolerance)) return Array.Empty<Part>();
                parts[i] = new Part(order[i], end);
                start = end;
            }
            return parts;
        }
    }
}
