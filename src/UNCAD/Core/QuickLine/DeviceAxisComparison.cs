using System;
using System.Globalization;

namespace UNCAD.Core.QuickLine
{
    /// <summary>已定位轴网上的设备目标交点与重建终点。只核对平面，标高由楼层规则另行核对。</summary>
    public sealed class DeviceAxisComparison
    {
        public const double WarningLimit = 1.25;
        public string ExpectedAxis { get; }
        public string NearestAxis { get; }
        public QuickLineSpatialPoint Target { get; }
        public double NumberOffset { get; }
        public double LetterOffset { get; }
        public double NumberPitch { get; }
        public double LetterPitch { get; }
        public double DistanceMillimetres { get; }
        public double DeviationBays { get; }
        public double LimitBays => WarningLimit;
        public bool ExceedsLimit => DeviationBays > WarningLimit + 1e-9;
        /// <summary>与图框问题清单同一条，网页已单列时可精确去重。</summary>
        public string Issue { get; internal set; }

        internal DeviceAxisComparison(PlantAxisLayout layout, QuickLineAxisReference device,
            QuickLineSpatialPoint target, double numberOffset, double letterOffset)
        {
            Target = target;
            ExpectedAxis = device.ToString();
            NumberOffset = numberOffset;
            LetterOffset = letterOffset;
            int number = device.Number.Value;
            long letter = device.LetterIndex;
            // 位于 5、61 等变距交界时，以从目标交点沿偏差方向走出的第一跨为准。
            NumberPitch = PitchTowards(layout.Numbers, number, numberOffset);
            LetterPitch = PitchTowards(layout.Letters, letter, letterOffset);
            DistanceMillimetres = Hypot(numberOffset, letterOffset);
            DeviationBays = Hypot(numberOffset / NumberPitch, letterOffset / LetterPitch);
            long? n = Nearest(layout.Numbers, number, numberOffset);
            long? l = Nearest(layout.Letters, letter, letterOffset);
            string name = l.HasValue ? layout.LetterAt(l.Value) : null;
            if (n >= 0 && n <= int.MaxValue && !string.IsNullOrEmpty(name))
                NearestAxis = n.Value.ToString(CultureInfo.InvariantCulture) + "/" + name;
        }

        internal static double PitchTowards(AxisScale scale, long index, double offset)
            => Math.Abs(scale.Distance(index, index + (offset < 0 ? -1 : 1)));

        private static double Hypot(double a, double b) => Math.Sqrt(a * a + b * b);

        // 近似落点只供核对，跨中两侧等距或超出可编号范围时不猜一个轴号。
        private static long? Nearest(AxisScale scale, long index, double offset)
        {
            double at = scale.IndexAt(scale.Position(index) + offset);
            double rounded = Math.Round(at);
            return Math.Abs(at - rounded) < .5 - 1e-9 && Math.Abs(rounded) < 9e15
                ? (long?)rounded : null;
        }
    }
}
