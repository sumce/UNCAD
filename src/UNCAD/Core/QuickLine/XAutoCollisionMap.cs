using System;
using System.Collections.Generic;
using UNCAD.Core.Geometry;

namespace UNCAD.Core.QuickLine
{
    /// <summary>
    /// 单框最终图面上的障碍物。线段按真实有限长度检测，文字可传旋转前的宽高。
    /// 本轮已移动的文字和块立即更新占位，不允许后一个对象挤进前一个对象。
    /// </summary>
    public sealed class XAutoCollisionMap
    {
        public const string FrameKey = "$FRAME";
        private readonly List<Footprint> _fixed = new List<Footprint>();
        private readonly Dictionary<string, Footprint> _boxes =
            new Dictionary<string, Footprint>(StringComparer.OrdinalIgnoreCase);

        public XAutoCollisionMap(IEnumerable<QuickLineSegment> lines,
            IEnumerable<FrameRectangle> boxes, FrameRectangle frame = null)
        {
            Frame = frame;
            if (lines != null)
                foreach (var line in lines)
                    if (line != null) AddLine(line);
            if (boxes != null)
                foreach (var box in boxes)
                    if (box != null) SetBox(box);
        }

        public FrameRectangle Frame { get; }

        internal void AddLine(QuickLineSegment line)
            => _fixed.Add(Footprint.Line(line));

        public void SetBox(FrameRectangle box)
            => Store(Footprint.Box(box));

        public void SetBox(FrameRectangle box, QuickLinePoint center,
            double width, double height, double rotation)
            => Store(Footprint.Text(box, center, width, height, rotation));

        private void Store(Footprint shape)
        {
            if (string.IsNullOrEmpty(shape.Key)) _fixed.Add(shape);
            else _boxes[shape.Key] = shape;
        }

        public bool RemoveBox(string key)
            => key != null && _boxes.Remove(key);

        public bool TryGetBox(string key, out FrameRectangle box)
        {
            if (key != null && _boxes.TryGetValue(key, out var shape))
            {
                box = shape.Bounds;
                return true;
            }
            box = null;
            return false;
        }

        public bool TranslateBox(string key, double dx, double dy)
        {
            if (key == null || !_boxes.TryGetValue(key, out var shape)) return false;
            _boxes[key] = shape.Moved(dx, dy);
            return true;
        }

        public static FrameRectangle Translate(FrameRectangle box, double dx, double dy)
            => new FrameRectangle(box.Key, box.MinX + dx, box.MinY + dy, box.MaxX + dx, box.MaxY + dy);

        public bool Collides(FrameRectangle box, double clearance = 0, string ignoreKey = null)
            => Collides(Footprint.Box(box), clearance, ignoreKey);

        internal bool Collides(Footprint shape, double clearance, string ignoreKey)
        {
            if (!Fits(shape, clearance)) return true;
            foreach (var item in Nearby(shape, clearance, ignoreKey))
                if (shape.Touches(item, clearance)) return true;
            return false;
        }

        public IReadOnlyList<string> Collisions(FrameRectangle box,
            double clearance = 0, string ignoreKey = null)
        {
            var shape = Footprint.Box(box);
            var keys = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!Fits(shape, clearance)) keys.Add(FrameKey);
            foreach (var other in Nearby(shape, clearance, ignoreKey))
                if (shape.Touches(other, clearance)) keys.Add(other.Key);
            return new List<string>(keys);
        }

        private bool Fits(Footprint shape, double clearance)
        {
            if (!Finite(clearance) || clearance < 0)
                throw new ArgumentOutOfRangeException(nameof(clearance));
            return Frame == null || (shape.X - shape.HalfX >= Frame.MinX + clearance
                && shape.Y - shape.HalfY >= Frame.MinY + clearance
                && shape.X + shape.HalfX <= Frame.MaxX - clearance
                && shape.Y + shape.HalfY <= Frame.MaxY - clearance);
        }

        internal IEnumerable<Footprint> Nearby(Footprint shape, double reach, string ignoreKey)
        {
            // 忽略的是待移对象自己的矩形。线段即使同名，也不能从碰撞检测中消失。
            foreach (var other in _fixed)
                if (shape.Near(other, reach)) yield return other;
            foreach (var entry in _boxes)
                if (!StringComparer.OrdinalIgnoreCase.Equals(entry.Key, ignoreKey)
                    && shape.Near(entry.Value, reach)) yield return entry.Value;
        }

        internal static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        // 旋转矩形的两条局部单位轴是 (U,V)、(-V,U)。线段是高为 0 的矩形，
        // 因而同一组分离轴可同时处理折点、有限线段和有方向的标注外框。
        internal readonly struct Footprint
        {
            internal readonly string Key;
            internal readonly double X, Y, U, V, HalfX, HalfY;
            private readonly double _halfWidth, _halfHeight;

            private Footprint(string key, double x, double y, double halfWidth, double halfHeight,
                double u, double v)
            {
                Key = key;
                X = x;
                Y = y;
                U = u;
                V = v;
                _halfWidth = halfWidth;
                _halfHeight = halfHeight;
                HalfX = Math.Abs(u) * halfWidth + Math.Abs(v) * halfHeight;
                HalfY = Math.Abs(v) * halfWidth + Math.Abs(u) * halfHeight;
            }

            internal static Footprint Box(FrameRectangle box)
            {
                if (box == null) throw new ArgumentNullException(nameof(box));
                return new Footprint(box.Key, box.MinX + 0.5 * box.Width,
                    box.MinY + 0.5 * box.Height, 0.5 * box.Width, 0.5 * box.Height, 1, 0);
            }

            internal static Footprint Text(FrameRectangle box, QuickLinePoint center,
                double width, double height, double rotation)
                => width > 0 && height > 0 && Finite(width) && Finite(height) && Finite(rotation)
                    ? new Footprint(box.Key, center.X, center.Y, width / 2, height / 2,
                        Math.Cos(rotation), Math.Sin(rotation))
                    : Box(box);

            internal static Footprint Line(QuickLineSegment segment)
            {
                double length = segment.Length;
                double x = segment.End.X - segment.Start.X, y = segment.End.Y - segment.Start.Y;
                return new Footprint(segment.Id, segment.Start.X + x / 2, segment.Start.Y + y / 2,
                    length / 2, 0, length == 0 ? 1 : x / length, length == 0 ? 0 : y / length);
            }

            internal FrameRectangle Bounds => new FrameRectangle(Key, X - HalfX, Y - HalfY,
                X + HalfX, Y + HalfY);

            internal Footprint Moved(double dx, double dy)
                => new Footprint(Key, X + dx, Y + dy, _halfWidth, _halfHeight, U, V);

            internal double Radius(double nx, double ny)
                => Math.Abs(U * nx + V * ny) * _halfWidth + Math.Abs(U * ny - V * nx) * _halfHeight;

            internal bool Near(Footprint other, double reach)
                => Math.Abs(other.X - X) <= HalfX + other.HalfX + reach
                    && Math.Abs(other.Y - Y) <= HalfY + other.HalfY + reach;

            internal bool Touches(Footprint other, double gap)
                => Near(other, gap)
                    && Overlaps(other, gap, U, V) && Overlaps(other, gap, -V, U)
                    && Overlaps(other, gap, other.U, other.V) && Overlaps(other, gap, -other.V, other.U);

            private bool Overlaps(Footprint other, double gap, double nx, double ny)
                => Math.Abs((other.X - X) * nx + (other.Y - Y) * ny)
                    <= Radius(nx, ny) + other.Radius(nx, ny) + gap;
        }
    }
}
