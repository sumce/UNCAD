using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Core.QuickLine
{
    /// <summary>一个实际图元及其圆弧弦。弧必须来自 ARC 或多段线的 bulge。</summary>
    internal sealed class ManualHopPiece
    {
        internal QuickLineSegment Axis { get; private set; }
        internal IReadOnlyList<QuickLineSegment> Openings { get; private set; }
        internal bool StartsWithArc { get; private set; }
        internal bool EndsWithArc { get; private set; }
        internal double Elevation { get; private set; }
        internal QuickLineSegment FirstStraight { get; private set; }

        internal bool HasArcAt(QuickLineEndpoint end)
            => end == QuickLineEndpoint.Start ? StartsWithArc : EndsWithArc;

        internal static ManualHopPiece Create(string id, IReadOnlyList<QuickLinePoint> vertices,
            IReadOnlyList<double> sweeps = null, double elevation = 0)
        {
            if (vertices == null || vertices.Count < 2
                || (sweeps != null && sweeps.Count != vertices.Count - 1)) return null;
            var axis = new QuickLineSegment(id, vertices[0], vertices[vertices.Count - 1]);
            if (axis.Length <= ManualHopPlanner.Tolerance) return null;
            var openings = new List<QuickLineSegment>();
            QuickLineSegment straight = null;
            double previous = 0;
            bool previousArc = false;
            for (int i = 1; i < vertices.Count; i++)
            {
                double angle = Math.Abs(sweeps?[i - 1] ?? 0);
                if (double.IsNaN(angle) || double.IsInfinity(angle)) return null;
                // 旧多段线可含重复的直线顶点。只跳过零长直边，不改变原顶点、
                // 角度下标或上一有效边的弧状态。零长边若仍有 bulge 则几何不可靠。
                if (vertices[i - 1].DistanceSquaredTo(vertices[i]) <= 1e-12)
                {
                    if (angle != 0) return null;
                    continue;
                }
                double along = ManualHopPlanner.Project(axis, vertices[i], out double offset);
                if (offset > ManualHopPlanner.OffsetLimit(axis.Length, along)
                    || along - previous <= 1e-6) return null;
                if (angle > 1e-8)
                {
                    // 现场有 174.82° 和 208.38°。普通圆角和连续转弯均不算开洞。
                    if (previousArc || Math.Abs(angle - Math.PI) > 35 * Math.PI / 180 + 1e-10
                        || along - previous <= 2 * ManualHopPlanner.Tolerance) return null;
                    openings.Add(new QuickLineSegment(id, vertices[i - 1], vertices[i]));
                }
                else
                {
                    var leg = new QuickLineSegment(id, vertices[i - 1], vertices[i]);
                    if (straight == null) straight = leg;
                    else if (!ManualHopPlanner.IsParallel(straight, leg)) return null;
                }
                previousArc = angle > 1e-8;
                previous = along;
            }
            return new ManualHopPiece
            {
                Axis = axis, Openings = openings, Elevation = elevation, FirstStraight = straight,
                StartsWithArc = openings.Count > 0 && openings[0].Start.DistanceSquaredTo(axis.Start) <= 1e-12,
                EndsWithArc = previousArc
            };
        }
    }

    /// <summary>一组端点唯一连续、共线、被真实弧跨过的直段。顺序只表示路径。</summary>
    internal sealed class ManualHopPath
    {
        internal QuickLinePoint Start { get; set; }
        internal QuickLinePoint End { get; set; }
        internal List<string> Pieces { get; } = new List<string>();
        internal List<QuickLineSegment> Openings { get; } = new List<QuickLineSegment>();
    }

    internal static class ManualHopPlanner
    {
        internal const double Tolerance = 1.0;
        private static readonly double SlopeLimit = Math.Sin(0.3 * Math.PI / 180);

        internal static double OffsetLimit(double length, double along)
            => Tolerance + Math.Max(0, Math.Min(along, length - along)) * SlopeLimit;

        internal static bool IsParallel(QuickLineSegment first, QuickLineSegment next)
        {
            double cross = (first.End.X - first.Start.X) * (next.End.Y - next.Start.Y)
                - (first.End.Y - first.Start.Y) * (next.End.X - next.Start.X);
            return Math.Abs(cross) <= SlopeLimit * first.Length * next.Length;
        }

        internal static double Project(QuickLineSegment axis, QuickLinePoint point, out double offset)
        {
            double dx = (axis.End.X - axis.Start.X) / axis.Length;
            double dy = (axis.End.Y - axis.Start.Y) / axis.Length;
            double x = point.X - axis.Start.X, y = point.Y - axis.Start.Y;
            offset = Math.Abs(dx * y - dy * x);
            return x * dx + y * dy;
        }

        /// <summary>调用方按图框分桶。只检查暴露的弧端，普通直段之间绝不补线。</summary>
        internal static IReadOnlyList<ManualHopPath> Find(IReadOnlyList<ManualHopPiece> parts)
        {
            var result = new List<ManualHopPath>();
            if (parts == null || !parts.Any(item => item.Openings.Count > 0)) return result;
            var byId = parts.ToDictionary(item => item.Axis.Id, StringComparer.OrdinalIgnoreCase);
            var graph = QuickLineGraph.Build(parts.Select(item => item.Axis), Tolerance);
            var joins = new Dictionary<(string, QuickLineEndpoint), (string Id, QuickLineEndpoint End)>();
            var invalid = new HashSet<string>();
            foreach (ManualHopPiece part in parts)
            {
                if (part.StartsWithArc) Connect(part, QuickLineEndpoint.Start);
                if (part.EndsWithArc) Connect(part, QuickLineEndpoint.End);
            }

            void Connect(ManualHopPiece arc, QuickLineEndpoint side)
            {
                var edges = graph.GetConnections(arc.Axis.Id, side);
                if (edges.Count == 1)
                {
                    QuickLineConnection edge = edges[0];
                    ManualHopPiece next = byId[edge.ConnectedSegmentId];
                    QuickLineEndpoint end = edge.ConnectedEndpoint;
                    if (!next.HasArcAt(end) && graph.GetConnections(next.Axis.Id, end).Count == 1
                        && IsParallel(arc.Axis, next.Axis)
                        && Math.Abs(arc.Elevation - next.Elevation) <= 1e-4)
                    {
                        var other = next.Axis.PointAt(next.Axis.OtherEndpoint(end));
                        double along = Project(arc.Axis, other, out double offset);
                        if (offset <= Tolerance + next.Axis.Length * SlopeLimit
                            && (side == QuickLineEndpoint.Start
                            ? along < -Tolerance : along > arc.Axis.Length + Tolerance))
                        {
                            joins[(arc.Axis.Id, side)] = (next.Axis.Id, end);
                            joins[(next.Axis.Id, end)] = (arc.Axis.Id, side);
                            return;
                        }
                    }
                }
                invalid.Add(arc.Axis.Id);
            }

            var seen = new HashSet<string>();
            foreach (ManualHopPiece head in parts)
            {
                string key = head.Axis.Id;
                if (seen.Contains(key)) continue;
                bool left = joins.ContainsKey((key, QuickLineEndpoint.Start));
                bool right = joins.ContainsKey((key, QuickLineEndpoint.End));
                if (left && right || !left && !right && head.Openings.Count == 0) continue;
                QuickLineEndpoint entry = left ? QuickLineEndpoint.End : QuickLineEndpoint.Start;
                var path = new ManualHopPath { Start = head.Axis.PointAt(entry) };
                ManualHopPiece piece = head;
                while (seen.Add(piece.Axis.Id))
                {
                    if (invalid.Contains(piece.Axis.Id)) break;
                    // 不能因为各自与弦的夹角小，就允许两个方向相反的偏差叠成转弯。
                    if (head.FirstStraight != null && piece.FirstStraight != null
                        && !IsParallel(head.FirstStraight, piece.FirstStraight)) break;
                    path.Pieces.Add(piece.Axis.Id);
                    if (entry == QuickLineEndpoint.Start) path.Openings.AddRange(piece.Openings);
                    else for (int i = piece.Openings.Count - 1; i >= 0; i--)
                    {
                        QuickLineSegment span = piece.Openings[i];
                        path.Openings.Add(new QuickLineSegment(span.Id, span.End, span.Start));
                    }
                    QuickLineEndpoint exit = piece.Axis.OtherEndpoint(entry);
                    if (!joins.TryGetValue((piece.Axis.Id, exit), out var link))
                    {
                        path.End = piece.Axis.PointAt(exit);
                        if (Consistent(path)) result.Add(path);
                        break;
                    }
                    piece = byId[link.Id];
                    entry = link.End;
                }
            }
            return result;
        }

        private static bool Consistent(ManualHopPath path)
        {
            if (path.Openings.Count == 0 || path.Start.DistanceTo(path.End) <= Tolerance) return false;
            var axis = new QuickLineSegment(path.Pieces[0], path.Start, path.End);
            double previous = 0;
            foreach (var opening in path.Openings)
            {
                double first = Project(axis, opening.Start, out double a);
                double last = Project(axis, opening.End, out double b);
                if (a > OffsetLimit(axis.Length, first) || b > OffsetLimit(axis.Length, last)
                    || first <= previous + Tolerance
                    || last <= first || last >= axis.Length - Tolerance) return false;
                previous = last;
            }
            return true;
        }
    }
}
