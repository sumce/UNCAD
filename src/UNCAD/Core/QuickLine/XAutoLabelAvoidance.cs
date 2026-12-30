using System;
using System.Collections.Generic;
using UNCAD.Core.Geometry;
using Footprint = UNCAD.Core.QuickLine.XAutoCollisionMap.Footprint;

namespace UNCAD.Core.QuickLine
{
    /// <summary>
    /// 最终图面上独立毫米标的平移量。安全原位返回零，无安全解返回 null。
    /// 调用方只对确定归属的文字执行，写入成功后再更新 map。U1UL 归位不走这里。
    /// </summary>
    public static class XAutoLabelAvoidance
    {
        public static QuickLinePoint? Plan(QuickLineSegment host, FrameRectangle bounds,
            double textHeight, XAutoCollisionMap map, QuickLinePoint? anchor = null)
            => bounds == null ? null : Plan(host, Footprint.Box(bounds), textHeight, map, anchor);

        public static QuickLinePoint? Plan(QuickLineSegment host, FrameRectangle bounds,
            double textHeight, XAutoCollisionMap map, QuickLinePoint center,
            double width, double height, double rotation, QuickLinePoint? anchor = null)
            => bounds == null ? null : Plan(host, Footprint.Text(bounds, center,
                width, height, rotation), textHeight, map, anchor);

        private static QuickLinePoint? Plan(QuickLineSegment host, Footprint text,
            double textHeight, XAutoCollisionMap map, QuickLinePoint? anchor)
        {
            var result = Fit(host, text, textHeight, map, anchor, true);
            // 短线可能比“500mm”还短。先尽量让字形在线端以内，放不下时才允许
            // 两边略伸出；中心、插入点仍在本段内，且不放宽任何碰撞或判标边界。
            return result ?? Fit(host, text, textHeight, map, anchor, false);
        }

        private static QuickLinePoint? Fit(QuickLineSegment host, Footprint text,
            double textHeight, XAutoCollisionMap map, QuickLinePoint? anchor, bool fitEntireLabel)
        {
            if (host == null || map == null || !(host.Length > 1e-8)
                || !(textHeight > 0) || !XAutoCollisionMap.Finite(textHeight)
                || !(text.HalfX > 0) || !(text.HalfY > 0)
                || !XAutoCollisionMap.Finite(text.HalfX + text.HalfY + host.Length)) return null;

            double gap = textHeight * 0.10;
            var line = Footprint.Line(host);
            if (!line.Touches(text, gap) && !map.Collides(text, gap, text.Key))
                return new QuickLinePoint(0, 0);

            // 将方向规范到阅读方向，同一根线反向绘制时不改变平分结果。
            double ux = line.U, uy = line.V;
            if (Math.Abs(ux) < 1e-12 ? uy < 0 : ux < 0) { ux = -ux; uy = -uy; }
            double x = text.X - line.X, y = text.Y - line.Y;
            double ax = (anchor?.X ?? text.X) - line.X, ay = (anchor?.Y ?? text.Y) - line.Y;
            double along = ux * x + uy * y, normal = ux * y - uy * x;
            double anchorAlong = ux * ax + uy * ay, anchorNormal = ux * ay - uy * ax;
            double halfAlong = text.Radius(ux, uy), halfNormal = text.Radius(-uy, ux);

            // 用绝对的宿主坐标限定可移动区，不能每次从上次位置再往外加一个偏移。
            // 锚点同时满足扫描器的中点/离线窗口和旧标位置归位的距离上限。
            double eps = Math.Max(1e-5, textHeight * 1e-6);
            double margin = gap + eps;
            double anchorRoom = host.Length * 0.45;
            if (!fitEntireLabel && halfAlong > host.Length) return null;
            double alongRoom = fitEntireLabel ? host.Length / 2 - halfAlong - margin
                : Math.Min(anchorRoom, host.Length / 2 - halfAlong + Math.Min(halfAlong * 0.75, 2 * textHeight));
            double scannerRange = Math.Max(6 * textHeight, 50);
            double maxNormal = Math.Min(scannerRange, Math.Max(
                QuickLineLabelPlacementPlanner.PositionMatchHeightFactor * textHeight,
                QuickLineLabelPlacementPlanner.PositionMatchMinimumDistance)) - eps;
            double maxTravel = scannerRange + halfAlong;
            double minAlong = Math.Max(-alongRoom - along, -anchorRoom - anchorAlong);
            double maxAlong = Math.Min(alongRoom - along, anchorRoom - anchorAlong);
            if (minAlong > maxAlong || halfNormal + margin > maxNormal) return null;

            var limits = new List<Band> { new Band(ux, uy, minAlong, maxAlong) };
            var frame = map.Frame;
            if (frame != null)
            {
                limits.Add(new Band(1, 0, frame.MinX - text.X + text.HalfX + margin,
                    frame.MaxX - text.X - text.HalfX - margin));
                limits.Add(new Band(0, 1, frame.MinY - text.Y + text.HalfY + margin,
                    frame.MaxY - text.Y - text.HalfY - margin));
            }
            foreach (var limit in limits)
                if (limit.Min > limit.Max) return null;

            var forbidden = new List<Band[]>();
            foreach (var item in map.Nearby(text, maxTravel + margin, text.Key))
                forbidden.Add(Forbidden(text, item, margin));

            var search = new Search(limits, forbidden, maxTravel, ux, uy);
            int side = normal < -eps ? -1 : 1;
            for (int pass = 0; pass < 2; pass++, side = -side)
            {
                // 同侧优先；若换侧能少移一个字高以上，也允许换侧。
                double penalty = pass == 0 || Math.Abs(normal) < eps ? 0 : textHeight;
                double min = Math.Max((side > 0 ? halfNormal + margin : -maxNormal) - normal,
                    -maxNormal - anchorNormal);
                double max = Math.Min((side > 0 ? maxNormal : -halfNormal - margin) - normal,
                    maxNormal - anchorNormal);
                if (min > max) continue;
                limits.Add(new Band(-uy, ux, min, max));
                search.Solve(penalty);
                limits.RemoveAt(limits.Count - 1);
            }

            if (!search.Move.HasValue) return null;
            var moved = text.Moved(search.Move.Value.X, search.Move.Value.Y);
            // 以 CAD 坐标复核数值精度，尤其是远离世界原点的图框。
            return line.Touches(moved, gap) || map.Collides(moved, gap, text.Key)
                ? null : search.Move;
        }

        // 移动量 d 在所有分离轴上的投影同时落入对应区间，两个外框才会相交。
        private static Band[] Forbidden(Footprint text, Footprint other, double margin)
        {
            Band Axis(double nx, double ny)
            {
                double c = (other.X - text.X) * nx + (other.Y - text.Y) * ny;
                double r = text.Radius(nx, ny) + other.Radius(nx, ny) + margin;
                return new Band(nx, ny, c - r, c + r);
            }

            var a = Axis(text.U, text.V);
            var b = Axis(-text.V, text.U);
            if (Math.Abs(text.U * other.V - text.V * other.U) < 1e-12
                || Math.Abs(text.U * other.U + text.V * other.V) < 1e-12)
                return new[] { a, b };
            return new[] { a, b, Axis(other.U, other.V), Axis(-other.V, other.U) };
        }

        // 在位移平面内，每条约束为 Min <= dot(d, N) <= Max，N 是单位法向。
        private readonly struct Band
        {
            public readonly double X, Y, Min, Max;
            public Band(double x, double y, double min, double max)
            {
                X = x; Y = y; Min = min; Max = max;
            }

            // 将 p + t*v 限制在本区间内。禁区边界已多留 eps，可沿边界贴行。
            public bool Clip(double px, double py, double vx, double vy,
                ref double lo, ref double hi, bool open)
            {
                double start = px * X + py * Y, rate = vx * X + vy * Y;
                if (Math.Abs(rate) < 1e-12)
                    return open ? start > Min + 1e-8 && start < Max - 1e-8
                        : start >= Min - 1e-8 && start <= Max + 1e-8;
                double t1 = (Min - start) / rate, t2 = (Max - start) / rate;
                lo = Math.Max(lo, Math.Min(t1, t2));
                hi = Math.Min(hi, Math.Max(t1, t2));
                return open ? lo < hi : lo <= hi;
            }
        }

        /// <summary>
        /// 原位有碰撞时，最近可行点必在可移动区或某个禁区的边界上。
        /// 沿各边裁去被其它障碍挡住的区间，再取离原点最近的点。
        /// 不按固定步长试位，窄缝和斜线也有机会得到最小平移。
        /// </summary>
        private sealed class Search
        {
            private readonly List<Band> _limits;
            private readonly List<Band[]> _forbidden;
            private readonly List<(double Start, double End)> _blocked = new List<(double, double)>();
            private readonly double _maxTravel, _ux, _uy;
            private double _best = double.PositiveInfinity, _penalty;
            public QuickLinePoint? Move { get; private set; }

            public Search(List<Band> limits, List<Band[]> forbidden, double maxTravel,
                double ux, double uy)
            {
                _limits = limits; _forbidden = forbidden;
                _maxTravel = maxTravel; _ux = ux; _uy = uy;
            }

            public void Solve(double penalty)
            {
                _penalty = penalty;
                foreach (var limit in _limits) Visit(limit);
                foreach (var obstacle in _forbidden)
                    foreach (var band in obstacle) Visit(band);
            }

            private void Visit(Band band)
            {
                Edge(band.X, band.Y, band.Min);
                Edge(band.X, band.Y, band.Max);
            }

            private void Edge(double nx, double ny, double distance)
            {
                double radius = Math.Min(_maxTravel, _best - _penalty + 1e-8);
                if (Math.Abs(distance) > radius) return;
                double px = nx * distance, py = ny * distance;
                double vx = -ny, vy = nx;
                double hi = Math.Sqrt(Math.Max(0, radius * radius - distance * distance)), lo = -hi;
                foreach (var limit in _limits)
                    if (!limit.Clip(px, py, vx, vy, ref lo, ref hi, false)) return;
                _blocked.Clear();
                foreach (var obstacle in _forbidden)
                {
                    double a = double.NegativeInfinity, b = double.PositiveInfinity;
                    bool intersects = true;
                    foreach (var band in obstacle)
                    {
                        if (band.Clip(px, py, vx, vy, ref a, ref b, true)) continue;
                        intersects = false;
                        break;
                    }
                    if (!intersects || b <= lo || a >= hi) continue;
                    if (a < lo && b > hi) return;
                    _blocked.Add((a, b));
                }
                _blocked.Sort();
                foreach (var span in _blocked)
                {
                    if (span.Start >= lo)
                        Consider(px, py, vx, vy, lo, Math.Min(hi, span.Start));
                    lo = Math.Max(lo, span.End);
                    if (lo > hi) return;
                }
                Consider(px, py, vx, vy, lo, hi);
            }

            private void Consider(double px, double py, double vx, double vy, double lo, double hi)
            {
                double t = Math.Max(lo, Math.Min(0, hi));
                double x = px + vx * t, y = py + vy * t;
                double score = Math.Sqrt(x * x + y * y) + _penalty;
                if (score > _best + 1e-8) return;
                // 同分优先保持离线距离，仍相同则按阅读方向稳定打破平分。
                if (Move.HasValue && Math.Abs(score - _best) <= 1e-8)
                {
                    var old = Move.Value;
                    double change = Math.Abs(_ux * y - _uy * x)
                        - Math.Abs(_ux * old.Y - _uy * old.X);
                    if (change > 1e-8 || Math.Abs(change) <= 1e-8
                        && _ux * x + _uy * y <= _ux * old.X + _uy * old.Y + 1e-8) return;
                }
                Move = new QuickLinePoint(x, y);
                _best = score;
            }
        }
    }
}
