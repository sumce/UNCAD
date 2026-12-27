using System;
using System.Collections.Generic;

namespace UNCAD.Core.QuickLine
{
    /// <summary>同一把坐标尺在预览空间中的位置和方向。柱网、楼层边缘和交点均取这里的实际轴线。</summary>
    internal sealed class AxisProjection
    {
        private const int MaximumMarks = 200;
        private readonly AxisScale _scale;
        private readonly double _origin;
        private readonly double _world;
        private readonly int _sign;
        private readonly Func<long, string> _label;

        internal AxisProjection(AxisScale scale, long? index, double position, bool increases,
            Func<long, string> label)
        {
            // 方向或台账未知时没有可依据的分段位置，此时只画默认间距的无编号参考线。
            _scale = index.HasValue ? scale : new AxisScale(scale.Pitch);
            _origin = _scale.Position(index ?? 0);
            _world = position;
            _sign = increases ? 1 : -1;
            _label = index.HasValue ? label : null;
        }

        internal readonly struct Mark
        {
            internal Mark(double position, long index, string label)
            {
                Position = position;
                Index = index;
                Label = label;
            }
            internal double Position { get; }
            internal long Index { get; }
            internal string Label { get; }
        }

        // 将递减轴的索引也按场景坐标递增排列，反向投影时仍然向外取整。
        private double Ordinal(double world) =>
            _sign * _scale.IndexAt(_origin + (world - _world) * _sign);

        private double At(long ordinal) =>
            _world + _sign * (_scale.Position(_sign * ordinal) - _origin);

        internal double Snap(double world, bool upper)
        {
            double ordinal = Ordinal(world);
            return At((long)(upper ? Math.Ceiling(ordinal - 1e-9) : Math.Floor(ordinal + 1e-9)));
        }

        internal IEnumerable<Mark> Cover(double minimum, double maximum)
        {
            if (maximum < minimum) yield break;
            double lo = Ordinal(minimum), hi = Ordinal(maximum);
            // 非有限坐标或超出精确整数范围的损坏图形不可用作循环边界。
            if (!(lo >= -9e15 && hi <= 9e15 && lo <= hi)) yield break;
            long first = (long)Math.Floor(lo + 1e-9);
            long last = Math.Max(first, (long)Math.Ceiling(hi - 1e-9));
            if (last - first + 1 > MaximumMarks)
            {
                long mid = (long)Math.Round(Ordinal((minimum + maximum) / 2.0));
                first = Math.Max(first, Math.Min(mid - MaximumMarks / 2, last - MaximumMarks + 1));
                last = first + MaximumMarks - 1;
            }
            for (long index = first; index <= last; index++)
            {
                long id = index * _sign;
                yield return new Mark(At(index), id, _label?.Invoke(id));
            }
        }
    }
}
