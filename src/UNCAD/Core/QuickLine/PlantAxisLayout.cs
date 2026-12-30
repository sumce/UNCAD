using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace UNCAD.Core.QuickLine
{
    /// <summary>一次预览共用一份不可变厂房轴网。轴号/字母先转成序号，再按各段实际柱距量中心线距离。</summary>
    public sealed class PlantAxisLayout
    {
        public static PlantAxisLayout Default { get; } = AxisLayoutDraft.Defaults.BuildDefault();

        internal PlantAxisLayout(string alphabet, AxisScale numbers, AxisScale letters)
        {
            Alphabet = alphabet;
            Numbers = numbers;
            Letters = letters;
        }

        internal string Alphabet { get; }
        internal AxisScale Numbers { get; }
        internal AxisScale Letters { get; }

        // 保留原来显式传入其它等距柱距的调用。命令端始终传入整个配置快照。
        internal static PlantAxisLayout ForPitch(double pitch)
        {
            if (pitch == QuickLineAxisGridPlanner.DefaultSpacingMillimetres) return Default;
            var scale = new AxisScale(pitch);
            return new PlantAxisLayout(Default.Alphabet, scale, scale);
        }

        internal static bool TryIndex(string value, string alphabet, out long index)
        {
            index = 0;
            if (string.IsNullOrEmpty(value)) return false;
            foreach (char c in value)
            {
                int digit = alphabet.IndexOf(c) + 1;
                if (digit == 0 || index > (long.MaxValue - digit) / alphabet.Length) return false;
                index = index * alphabet.Length + digit;
            }
            return true;
        }

        // 跳过的字母在每一位都移除，例如 H→J、Y→AA、AH→AJ。绝不把台账里的 I 推成 J。
        internal string LetterAt(long index)
        {
            if (index < 1) return null;
            var text = new StringBuilder();
            while (index > 0)
            {
                index--;
                text.Insert(0, Alphabet[(int)(index % Alphabet.Length)]);
                index /= Alphabet.Length;
            }
            return text.ToString();
        }

        internal string Description
            => "数字轴 " + Numbers.PitchText + " · 字母轴 " + Letters.PitchText;

        internal static string Metres(double mm)
            => (mm / 1000d).ToString("0.###", CultureInfo.InvariantCulture);
    }

    /// <summary>区间 1–5 覆盖 1→2 至 4→5 四跨。共端点的下一区间可以从 5 开始。</summary>
    internal readonly struct AxisZone
    {
        internal AxisZone(long start, long end, double pitch)
        {
            Start = start;
            End = end;
            Pitch = pitch;
        }

        internal long Start { get; }
        internal long End { get; }
        internal double Pitch { get; }
    }

    /// <summary>一维分段坐标尺。正反变换均按同一组区间计算，不必扫描从 1 到目标的每一个轴号。</summary>
    internal sealed class AxisScale
    {
        private readonly AxisZone[] _zones;

        internal AxisScale(double pitch, IEnumerable<AxisZone> zones = null)
        {
            if (double.IsNaN(pitch) || double.IsInfinity(pitch) || pitch <= 0)
                throw new ArgumentOutOfRangeException(nameof(pitch));
            Pitch = pitch;
            _zones = zones?.OrderBy(z => z.Start).ToArray() ?? Array.Empty<AxisZone>();
        }

        internal double Pitch { get; }
        internal string PitchText
        {
            get
            {
                var pitches = new[] { Pitch }.Concat(_zones.Select(zone => zone.Pitch))
                    .Distinct().Take(4).ToArray();
                return string.Join(" / ", pitches.Take(3).Select(PlantAxisLayout.Metres))
                    + (pitches.Length > 3 ? " …" : "") + " m";
            }
        }

        internal double Position(long index)
        {
            double mm = index * Pitch;
            foreach (var zone in _zones)
            {
                if (index <= zone.Start) break;
                mm += (Math.Min(index, zone.End) - zone.Start) * (zone.Pitch - Pitch);
            }
            return mm;
        }

        internal double Distance(long from, long to) => Position(to) - Position(from);

        internal double IndexAt(double mm)
        {
            double adjustment = 0;
            foreach (var zone in _zones)
            {
                double start = zone.Start * Pitch + adjustment;
                if (mm <= start) break;
                double length = (zone.End - zone.Start) * zone.Pitch;
                if (mm <= start + length) return zone.Start + (mm - start) / zone.Pitch;
                adjustment += length - (zone.End - zone.Start) * Pitch;
            }
            return (mm - adjustment) / Pitch;
        }

        // 跨越分界时只展示实际累计米数，避免标成“跨数 × 平均间距”。
        internal double? UniformPitch(long from, long to)
        {
            long start = Math.Min(from, to), end = Math.Max(from, to);
            if (start == end) return null;
            double first = Distance(start, start + 1);
            long next = start;
            foreach (var zone in _zones)
            {
                if (zone.Start >= end) break;
                if (zone.End <= start) continue;
                if ((zone.Start > next && Pitch != first) || zone.Pitch != first) return null;
                next = zone.End;
            }
            return next < end && first != Pitch ? (double?)null : first;
        }

        /// <summary>定位表偏移量按所在侧的实际半跨校验，允许表格的舍入误差。</summary>
        internal bool ContainsOffset(long index, double offset, double rounding = 0)
            => Math.Abs(offset) <= Math.Abs(Distance(index, index + (offset < 0 ? -1 : 1))) / 2 + rounding;

        /// <summary>
        /// 残差以轴号递增方向为正。线路比预期长时，两端分别借上游前侧、下游后侧的半跨。
        /// 短时借另外两侧。优先均分，窄侧容不下时按可用空间分摊，禁止拉伸网格。
        /// </summary>
        internal bool TryShift(long up, long down, double error, out double shift,
            bool includeBoundary = false)
        {
            int side = error < 0 ? -1 : 1;
            double left = Math.Abs(Distance(up, up - side)) / 2;
            double right = Math.Abs(Distance(down, down + side)) / 2;
            double total = left + right;
            double amount = Math.Abs(error);
            if (includeBoundary ? amount > total : amount >= total)
            {
                shift = 0;
                return false;
            }
            shift = amount / 2 < Math.Min(left, right) ? error / 2 : error * left / total;
            return true;
        }
    }
}
