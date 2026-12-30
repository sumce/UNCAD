using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace UNCAD.Core.QuickLine
{
    /// <summary>3.3.1（D-054 Amendment，特性C）：地面柱网的一根网格线（常量 X 或常量 Y）。</summary>
    public sealed class QuickLineColumnGridLine
    {
        internal QuickLineColumnGridLine(bool constantX, double fixedValue,
            double minimum, double maximum)
        {
            ConstantX = constantX;
            FixedValue = fixedValue;
            Minimum = minimum;
            Maximum = maximum;
        }

        /// <summary>true=常量 X 线（沿 Y 方向延伸）；false=常量 Y 线（沿 X 方向）。</summary>
        public bool ConstantX { get; }
        public double FixedValue { get; }
        public double Minimum { get; }
        public double Maximum { get; }
    }

    /// <summary>
    /// 3.3.1/3.3.2（D-054 Amendment）：数字轴刻度（已取整）。Position 是该刻度在
    /// 数字轴（X 或 Y，见 <see cref="QuickLineColumnGrid.NumericAxisIsX"/>）上的
    /// 毫米坐标。
    /// </summary>
    public sealed class QuickLineColumnGridTick
    {
        internal QuickLineColumnGridTick(double position, int number)
        {
            Position = position;
            Number = number;
        }

        public double Position { get; }
        public int Number { get; }
    }

    /// <summary>
    /// 3.3.2（D-054 Amendment）：字母轴标签（U/V/W…）。Position 是该标签在字母轴
    /// （垂直于数字轴的那一向上）的毫米坐标。多字母值（ABC）原样回显。
    /// </summary>
    public sealed class QuickLineColumnGridLetterLabel
    {
        internal QuickLineColumnGridLetterLabel(double position, string letter)
        {
            Position = position;
            Letter = letter ?? string.Empty;
        }

        public double Position { get; }
        public string Letter { get; }
    }

    /// <summary>一次柱网规划的结果（纯数据，控件只画）。</summary>
    public sealed class QuickLineColumnGrid
    {
        internal QuickLineColumnGrid(
            IReadOnlyList<QuickLineColumnGridLine> lines,
            IReadOnlyList<QuickLineColumnGridTick> numericTicks,
            IReadOnlyList<QuickLineColumnGridLetterLabel> letterLabels,
            bool numericAxisIsX,
            bool numbersIncreaseWithAxis,
            bool lettersIncreaseWithAxis,
            QuickLineSpatialPoint? upstreamEndpoint,
            QuickLineSpatialPoint? downstreamEndpoint,
            QuickLineSpatialPoint gridAnchor,
            double minX, double minY, double maxX, double maxY,
            double spacingMillimetres, bool directionResolved,
            AxisProjection alongX, AxisProjection alongY, DeviceAxisComparison deviceAxis,
            IList<string> diagnostics = null)
        {
            Lines = lines;
            NumericTicks = numericTicks;
            LetterLabels = letterLabels;
            NumericAxisIsX = numericAxisIsX;
            NumbersIncreaseWithAxis = numbersIncreaseWithAxis;
            LettersIncreaseWithAxis = lettersIncreaseWithAxis;
            UpstreamEndpoint = upstreamEndpoint;
            DownstreamEndpoint = downstreamEndpoint;
            GridAnchor = gridAnchor;
            MinX = minX;
            MinY = minY;
            MaxX = maxX;
            MaxY = maxY;
            SpacingMillimetres = spacingMillimetres;
            AlongX = alongX;
            AlongY = alongY;
            DeviceAxis = deviceAxis;
            DirectionResolved = directionResolved;
            Diagnostics = diagnostics == null
                ? Array.Empty<string>() : diagnostics.ToArray();
        }

        /// <summary>地面网格线（覆盖场景包络范围；空=没有线段）。</summary>
        public IReadOnlyList<QuickLineColumnGridLine> Lines { get; }
        /// <summary>
        /// 数字轴刻度按实际轴网间距铺开。两端缺少可解析的数字轴时不猜轴号。
        /// </summary>
        public IReadOnlyList<QuickLineColumnGridTick> NumericTicks { get; }
        /// <summary>
        /// 3.3.2：字母轴标签；两端字母轴解析不出来时为空（不猜）。沿垂直于数字
        /// 轴的那一向分布。
        /// </summary>
        public IReadOnlyList<QuickLineColumnGridLetterLabel> LetterLabels { get; }
        /// <summary>
        /// 数字轴沿场景 X（true）还是 Y（false）。
        /// </summary>
        public bool NumericAxisIsX { get; }
        /// <summary>
        /// 3.8.0.4：沿 +坐标方向轴号递增（true）还是递减。数字轴由两端轴号与
        /// 图面位移定；字母轴在两端字母相同时按约定定。
        /// </summary>
        public bool NumbersIncreaseWithAxis { get; }
        /// <summary>3.8.0.4：字母沿 +坐标方向递增（true）还是递减。</summary>
        public bool LettersIncreaseWithAxis { get; }
        /// <summary>由路线端点与轴位确认的上游端点；无法确认时为空。</summary>
        public QuickLineSpatialPoint? UpstreamEndpoint { get; }
        /// <summary>由路线端点与轴位确认的下游端点；无法确认时为空。</summary>
        public QuickLineSpatialPoint? DownstreamEndpoint { get; }
        /// <summary>柱网的稳定坐标锚点；方向未知时仅用于铺网，不代表上游。</summary>
        public QuickLineSpatialPoint GridAnchor { get; }
        /// <summary>3.3.2：场景包络（刻度/标签摆位用，控件不再自行推导）。</summary>
        public double MinX { get; }
        public double MinY { get; }
        public double MaxX { get; }
        public double MaxY { get; }
        public double SpacingMillimetres { get; }
        internal AxisProjection AlongX { get; }
        internal AxisProjection AlongY { get; }
        public DeviceAxisComparison DeviceAxis { get; }
        public bool DirectionResolved { get; }
        public IReadOnlyList<string> Diagnostics { get; }
    }

    /// <summary>
    /// U1U 柱网按厂房轴距铺开。优先使用字母 +X、数字 −Y 的约定，
    /// 放不下再试旋转方向。端点偏移不能通过拉伸网格消除。
    /// </summary>
    public static class QuickLineColumnGridPlanner
    {
        public const double DefaultSpacingMillimetres =
            QuickLineAxisGridPlanner.DefaultSpacingMillimetres;
        private const double MinimumSpanMillimetres = 0.5;

        /// <summary>
        /// 规划一个预览场景的柱网。segments 为空返回 null；两端轴位标签解析
        /// 与否只影响 NumericTicks/LetterLabels（Lines 恒可画）。
        /// </summary>
        public static QuickLineColumnGrid Plan(
            IReadOnlyList<QuickLineOrbitPreviewSegment> segments,
            string upstreamAxisLabel, string downstreamAxisLabel,
            double spacingMillimetres = DefaultSpacingMillimetres, PlantAxisLayout layout = null)
            => Plan(segments, upstreamAxisLabel, downstreamAxisLabel,
                null, null, false, spacingMillimetres, layout: layout);

        /// <summary>
        /// Plans the visible grid and places axis marks only when the supplied
        /// route endpoints have already been direction-verified.
        /// </summary>
        public static QuickLineColumnGrid Plan(
            IReadOnlyList<QuickLineOrbitPreviewSegment> segments,
            string upstreamAxisLabel, string downstreamAxisLabel,
            QuickLineSpatialPoint? upstreamEndpoint,
            QuickLineSpatialPoint? downstreamEndpoint,
            bool directionResolved,
            double spacingMillimetres = DefaultSpacingMillimetres,
            IEnumerable<string> diagnostics = null, PlantAxisLayout layout = null,
            UpstreamLocation location = null)
        {
            layout = layout ?? PlantAxisLayout.ForPitch(spacingMillimetres);
            if (segments == null || segments.Count == 0) return null;

            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            var endpoints = new List<QuickLineSpatialPoint>(segments.Count * 2);
            foreach (QuickLineOrbitPreviewSegment segment in segments)
            {
                if (segment == null) continue;
                foreach (QuickLineSpatialPoint point in new[]
                    { segment.Start, segment.End })
                {
                    minX = Math.Min(minX, point.X);
                    maxX = Math.Max(maxX, point.X);
                    minY = Math.Min(minY, point.Y);
                    maxY = Math.Max(maxY, point.Y);
                    endpoints.Add(point);
                }
            }
            if (endpoints.Count == 0) return null;
            QuickLineSpatialPoint fallbackAnchor = segments
                .Where(segment => segment != null)
                .Select(segment => segment.Start).FirstOrDefault();
            bool resolved = directionResolved
                && upstreamEndpoint.HasValue && downstreamEndpoint.HasValue
                && endpoints.Contains(upstreamEndpoint.Value)
                && endpoints.Contains(downstreamEndpoint.Value)
                && !upstreamEndpoint.Value.Equals(downstreamEndpoint.Value);
            var planDiagnostics = (diagnostics ?? Enumerable.Empty<string>())
                .Where(item => !string.IsNullOrWhiteSpace(item)).ToList();
            if (directionResolved && !resolved)
                planDiagnostics.Add("上下游端点无效或重合；方向相关轴位标记已隐藏。");

            QuickLineSpatialPoint gridAnchor;
            bool numericAxisIsX;
            bool numbersIncrease;
            bool lettersIncrease;
            var numericTicks = new List<QuickLineColumnGridTick>();
            var letterLabels = new List<QuickLineColumnGridLetterLabel>();
            upstreamAxisLabel = location?.Axis ?? upstreamAxisLabel;
            foreach (string label in new[] { upstreamAxisLabel, downstreamAxisLabel })
            {
                string warning = QuickLineAxisSpan.SkippedWarning(label, layout);
                if (warning != null && !planDiagnostics.Contains(warning)) planDiagnostics.Add(warning);
            }
            AxisFit fit = null;
            if (resolved)
            {
                QuickLineAxisSpan.TryParse(upstreamAxisLabel,
                    out QuickLineAxisReference upstreamAxis, layout);
                QuickLineAxisSpan.TryParse(downstreamAxisLabel,
                    out QuickLineAxisReference downstreamAxis, layout);
                fit = ChooseAxisFit(upstreamEndpoint.Value,
                    downstreamEndpoint.Value, upstreamAxis, downstreamAxis, layout, location);
            }
            var deviceAxis = fit?.Compare(downstreamEndpoint.Value);
            if (fit != null)
            {
                numericAxisIsX = fit.NumbersAlongX;
                numbersIncrease = fit.NumberIncreasesWithAxis;
                lettersIncrease = fit.LetterIncreasesWithAxis;
                gridAnchor = new QuickLineSpatialPoint(
                    fit.NumbersAlongX ? fit.NumberAnchor : fit.LetterAnchor,
                    fit.NumbersAlongX ? fit.LetterAnchor : fit.NumberAnchor, 0.0);
                string mismatch = fit.DescribeMismatch(deviceAxis);
                if (deviceAxis != null) deviceAxis.Issue = mismatch;
                if (mismatch != null && !planDiagnostics.Contains(mismatch)) planDiagnostics.Add(mismatch);
            }
            else
            {
                // 没有可用的轴位标签：只铺网格，不标轴号（不猜）。
                numericAxisIsX = !resolved
                    || Math.Abs(downstreamEndpoint.Value.X
                        - upstreamEndpoint.Value.X)
                        >= Math.Abs(downstreamEndpoint.Value.Y
                        - upstreamEndpoint.Value.Y);
                numbersIncrease = numericAxisIsX;
                lettersIncrease = !numericAxisIsX;
                gridAnchor = resolved ? upstreamEndpoint.Value : fallbackAnchor;
            }

            var numbers = new AxisProjection(layout.Numbers,
                fit?.NumberConstrained == true ? (long?)fit.UpstreamAxis.Number.Value : null,
                numericAxisIsX ? gridAnchor.X : gridAnchor.Y, numbersIncrease,
                id => id < 0 || id > int.MaxValue ? null : id.ToString(CultureInfo.InvariantCulture));
            var letters = new AxisProjection(layout.Letters,
                fit?.LetterConstrained == true ? (long?)fit.UpstreamAxis.LetterIndex : null,
                numericAxisIsX ? gridAnchor.Y : gridAnchor.X, lettersIncrease, layout.LetterAt);
            AxisProjection xAxis = numericAxisIsX ? numbers : letters;
            AxisProjection yAxis = numericAxisIsX ? letters : numbers;
            var lines = new List<QuickLineColumnGridLine>();
            void AddLines(AxisProjection projection, bool alongX, double min, double max)
            {
                foreach (var mark in projection.Cover(min, max))
                {
                    lines.Add(new QuickLineColumnGridLine(alongX, mark.Position,
                        alongX ? minY : minX, alongX ? maxY : maxX));
                    if (mark.Label == null) continue;
                    if (numericAxisIsX == alongX)
                        numericTicks.Add(new QuickLineColumnGridTick(mark.Position, (int)mark.Index));
                    else
                        letterLabels.Add(new QuickLineColumnGridLetterLabel(mark.Position, mark.Label));
                }
            }
            AddLines(xAxis, true, minX, maxX);
            AddLines(yAxis, false, minY, maxY);
            return new QuickLineColumnGrid(lines, numericTicks, letterLabels,
                numericAxisIsX, numbersIncrease, lettersIncrease,
                resolved ? upstreamEndpoint : null,
                resolved ? downstreamEndpoint : null, gridAnchor,
                minX, minY, maxX, maxY, layout.Numbers.Pitch, resolved,
                xAxis, yAxis, deviceAxis, planDiagnostics);
        }

        /// <summary>
        /// 3.8.0.4：轴位与图面距离对不上时的一句话（给问题清单/命令行/批量
        /// 备注用）；放得下、轴位读不出来或方向未确认时返回 null。
        /// （它与网格自己的诊断同源，措辞不会两处不一致。）
        /// </summary>
        internal static string DescribeAxisMismatch(
            QuickLineSpatialPoint upstream, QuickLineSpatialPoint downstream,
            string upstreamAxisLabel, string downstreamAxisLabel,
            double spacingMillimetres = DefaultSpacingMillimetres,
            PlantAxisLayout layout = null, UpstreamLocation location = null)
        {
            layout = layout ?? PlantAxisLayout.ForPitch(spacingMillimetres);
            QuickLineAxisSpan.TryParse(location?.Axis ?? upstreamAxisLabel,
                out QuickLineAxisReference upstreamAxis, layout);
            QuickLineAxisSpan.TryParse(downstreamAxisLabel,
                out QuickLineAxisReference downstreamAxis, layout);
            AxisFit fit = ChooseAxisFit(upstream, downstream, upstreamAxis,
                downstreamAxis, layout, location);
            return fit?.DescribeMismatch(fit.Compare(downstream));
        }

        /// <summary>
        /// 柱网线位置：anchor + k×spacing，覆盖 [minimum, maximum]（首线在
        /// minimum 或其下、末线在 maximum 或其上）。双向各最多 200 根，超出的
        /// 病态跨度按包络中心截断（确定性）。
        /// </summary>
        public static IReadOnlyList<double> GridPositions(double anchor,
            double minimum, double maximum, double spacingMillimetres)
        {
            return new AxisProjection(new AxisScale(spacingMillimetres), null, anchor, true, null)
                .Cover(minimum, maximum).Select(mark => mark.Position).ToArray();
        }

        public static string LettersFromIndex(long index)
            => PlantAxisLayout.Default.LetterAt(index);

        private sealed class AxisFit
        {
            internal bool NumbersAlongX;
            internal bool NumberConstrained;
            internal bool LetterConstrained;
            internal bool NumberIncreasesWithAxis;
            internal bool LetterIncreasesWithAxis;
            /// <summary>上游轴号（数字）线所在的坐标。</summary>
            internal double NumberAnchor;
            /// <summary>上游字母线所在的坐标。</summary>
            internal double LetterAnchor;
            /// <summary>数字轴：图面跨度 − 应有跨度（mm，正=图面更长）。</summary>
            internal double NumberError;
            /// <summary>字母轴：同上。</summary>
            internal double LetterError;
            internal double NumberActualSpan;
            internal double NumberExpectedSpan;
            internal double LetterActualSpan;
            internal double LetterExpectedSpan;
            internal bool NumberFits = true;
            internal bool LetterFits = true;
            internal PlantAxisLayout Layout;
            internal QuickLineAxisReference UpstreamAxis;
            internal QuickLineAxisReference DownstreamAxis;
            internal bool FixedUpstream;

            internal bool Fits => NumberFits && LetterFits;
            internal double Score => Math.Max(Math.Abs(NumberError), Math.Abs(LetterError));

            // Fits 继续决定柱网方向和是否允许平移。报警阈值不参与定位或正反向选择。
            internal DeviceAxisComparison Compare(QuickLineSpatialPoint end)
            {
                if (!NumberConstrained || !LetterConstrained || DownstreamAxis?.HasNumber != true
                    || !DownstreamAxis.HasLetter || !UpstreamAxis.HasNumber || !UpstreamAxis.HasLetter)
                    return null;
                int ns = NumberIncreasesWithAxis ? 1 : -1;
                int ls = LetterIncreasesWithAxis ? 1 : -1;
                double number = NumberAnchor + ns * Layout.Numbers.Distance(
                    UpstreamAxis.Number.Value, DownstreamAxis.Number.Value);
                double letter = LetterAnchor + ls * Layout.Letters.Distance(
                    UpstreamAxis.LetterIndex, DownstreamAxis.LetterIndex);
                return new DeviceAxisComparison(Layout, DownstreamAxis,
                    new QuickLineSpatialPoint(NumbersAlongX ? number : letter,
                        NumbersAlongX ? letter : number, end.Z),
                    ns * ((NumbersAlongX ? end.X : end.Y) - number),
                    ls * ((NumbersAlongX ? end.Y : end.X) - letter));
            }

            internal string DescribeMismatch(DeviceAxisComparison comparison)
            {
                if (Fits) return null;
                if (comparison != null && !comparison.ExceedsLimit) return null;
                if (comparison == null)
                {
                    // 只有一个方向的轴号时仍可按该方向报告，不补造第二个坐标。
                    bool exceeds = !NumberFits && Exceeds(Layout.Numbers,
                        UpstreamAxis.Number.Value, DownstreamAxis.Number.Value, NumberError)
                        || !LetterFits && Exceeds(Layout.Letters, UpstreamAxis.LetterIndex,
                            DownstreamAxis.LetterIndex, LetterError);
                    if (!exceeds) return null;
                }
                var parts = new List<string>();
                if (FixedUpstream)
                {
                    if (!NumberFits) parts.Add("数字轴 " + DownstreamAxis.Number
                        + " 偏 " + Metrics(Math.Abs(NumberError)) + " m");
                    if (!LetterFits) parts.Add("字母轴 " + DownstreamAxis.Letter
                        + " 偏 " + Metrics(Math.Abs(LetterError)) + " m");
                    return "轴位与图面距离对不上。已固定上游，设备端偏离 " + DownstreamAxis
                        + " 超过 1.25 跨（"
                        + string.Join("，", parts) + "）。请核对设备轴位和线路标注";
                }
                if (!NumberFits)
                    parts.Add(DescribeAxis("数字轴", NumbersAlongX ? "X" : "Y",
                        UpstreamAxis.Number.Value.ToString(CultureInfo.InvariantCulture),
                        DownstreamAxis.Number.Value.ToString(CultureInfo.InvariantCulture),
                        Layout.Numbers, UpstreamAxis.Number.Value, DownstreamAxis.Number.Value,
                        NumberActualSpan, NumberExpectedSpan));
                if (!LetterFits)
                    parts.Add(DescribeAxis("字母轴", NumbersAlongX ? "Y" : "X",
                        UpstreamAxis.Letter, DownstreamAxis.Letter, Layout.Letters,
                        UpstreamAxis.LetterIndex, DownstreamAxis.LetterIndex,
                        LetterActualSpan, LetterExpectedSpan));
                return "轴位与图面距离对不上：上游 " + UpstreamAxis
                    + " ↔ 下游 " + DownstreamAxis + "——" + string.Join("；", parts)
                    + "。不匹配的方向已按上游轴位铺网，请核对台账轴位或路线长度";
            }

            private bool Exceeds(AxisScale scale, long from, long to, double error)
            {
                double offset = !FixedUpstream && to < from ? -error : error;
                return Math.Abs(error) / DeviceAxisComparison.PitchTowards(scale, to, offset)
                    > DeviceAxisComparison.WarningLimit + 1e-9;
            }

            private static string DescribeAxis(string name, string axis, string upstream,
                string downstream, AxisScale scale, long from, long to,
                double actual, double expected)
            {
                double? pitch = scale.UniformPitch(from, to);
                string label = from == to ? "两端同为 " + upstream + "（应落在同一根轴上）"
                    : upstream + "→" + downstream + " 应相差 " + Math.Abs(to - from) + " 跨"
                        + (pitch.HasValue ? "（每跨 " + Metrics(pitch.Value) + " m）" : "（分段轴距）")
                        + "，合计 " + Metrics(expected) + " m";
                return name + " " + label + "，图面沿 " + axis + " 实际 "
                    + Metrics(actual) + " m（" + (actual >= expected ? "多 " : "差 ")
                    + Metrics(Math.Abs(actual - expected)) + " m）";
            }
        }

        // 放得下时坚持默认方向。两种均放不下时保留较小的绝对偏差用于诊断。
        private static AxisFit ChooseAxisFit(QuickLineSpatialPoint upstream,
            QuickLineSpatialPoint downstream,
            QuickLineAxisReference upstreamAxis,
            QuickLineAxisReference downstreamAxis, PlantAxisLayout layout,
            UpstreamLocation location)
        {
            if (location?.CanAnchor == true && upstreamAxis != null)
            {
                // 厂房图的右/上是数字/字母递增方向。坐标已知时不能再翻转
                // 正负号或向上游分摊误差。缺设备轴也可仅以上游铺设两轴。
                AxisFit fixedY = Anchor(false);
                if (fixedY.Fits) return fixedY;
                AxisFit fixedX = Anchor(true);
                // 两种方向都超出设备半跨时，设备轴位不足以证明应旋转已定位的轴网。
                return fixedX.Fits ? fixedX : fixedY;

                AxisFit Anchor(bool numericX)
                {
                    double number = numericX ? upstream.X : upstream.Y;
                    double letter = numericX ? upstream.Y : upstream.X;
                    var result = new AxisFit
                    {
                        FixedUpstream = true, Layout = layout, UpstreamAxis = upstreamAxis,
                        DownstreamAxis = downstreamAxis, NumberConstrained = true, LetterConstrained = true,
                        NumbersAlongX = numericX, NumberIncreasesWithAxis = numericX,
                        LetterIncreasesWithAxis = !numericX,
                        NumberAnchor = number - (numericX ? 1 : -1) * location.NumberOffset,
                        LetterAnchor = letter - (numericX ? -1 : 1) * location.LetterOffset
                    };
                    if (downstreamAxis?.HasNumber == true)
                    {
                        int to = downstreamAxis.Number.Value;
                        result.NumberError = (numericX ? downstream.X - result.NumberAnchor
                            : result.NumberAnchor - downstream.Y)
                            - layout.Numbers.Distance(upstreamAxis.Number.Value, to);
                        result.NumberFits = layout.Numbers.ContainsOffset(to, result.NumberError);
                    }
                    if (downstreamAxis?.HasLetter == true)
                    {
                        long to = downstreamAxis.LetterIndex;
                        result.LetterError = (numericX ? result.LetterAnchor - downstream.Y
                            : downstream.X - result.LetterAnchor)
                            - layout.Letters.Distance(upstreamAxis.LetterIndex, to);
                        result.LetterFits = layout.Letters.ContainsOffset(to, result.LetterError);
                    }
                    return result;
                }
            }
            if (upstreamAxis == null || downstreamAxis == null) return null;
            bool numberConstrained = upstreamAxis.HasNumber
                && downstreamAxis.HasNumber;
            bool letterConstrained = upstreamAxis.HasLetter
                && downstreamAxis.HasLetter;
            if (!numberConstrained && !letterConstrained) return null;
            AxisFit alongY = Evaluate(upstream, downstream, upstreamAxis,
                downstreamAxis, layout, false, numberConstrained,
                letterConstrained);
            AxisFit alongX = Evaluate(upstream, downstream, upstreamAxis,
                downstreamAxis, layout, true, numberConstrained,
                letterConstrained);
            if (alongY.Fits) return alongY;
            if (alongX.Fits) return alongX;
            if (alongX.Score < alongY.Score - 1e-6) return alongX;
            if (alongY.Score < alongX.Score - 1e-6) return alongY;
            // 平手：数字轴取位移较大的一向，再平手取 X（确定性）。
            return Math.Abs(downstream.X - upstream.X)
                >= Math.Abs(downstream.Y - upstream.Y) ? alongX : alongY;
        }

        private static AxisFit Evaluate(QuickLineSpatialPoint upstream,
            QuickLineSpatialPoint downstream,
            QuickLineAxisReference upstreamAxis,
            QuickLineAxisReference downstreamAxis, PlantAxisLayout layout,
            bool numbersAlongX, bool numberConstrained, bool letterConstrained)
        {
            var fit = new AxisFit
            {
                NumbersAlongX = numbersAlongX,
                NumberConstrained = numberConstrained,
                LetterConstrained = letterConstrained,
                Layout = layout,
                UpstreamAxis = upstreamAxis,
                DownstreamAxis = downstreamAxis
            };
            double numberUp = numbersAlongX ? upstream.X : upstream.Y;
            double numberDown = numbersAlongX ? downstream.X : downstream.Y;
            double letterUp = numbersAlongX ? upstream.Y : upstream.X;
            double letterDown = numbersAlongX ? downstream.Y : downstream.X;
            if (numberConstrained)
            {
                int deltaNumber = downstreamAxis.Number.Value
                    - upstreamAxis.Number.Value;
                double delta = numberDown - numberUp;
                int sign = IncreaseSign(delta, deltaNumber,
                    numbersAlongX ? 1 : -1);
                fit.NumberIncreasesWithAxis = sign > 0;
                fit.NumberActualSpan = Math.Abs(delta);
                double expected = layout.Numbers.Distance(upstreamAxis.Number.Value,
                    downstreamAxis.Number.Value);
                fit.NumberExpectedSpan = Math.Abs(expected);
                fit.NumberError = fit.NumberActualSpan - fit.NumberExpectedSpan;
                fit.NumberFits = layout.Numbers.TryShift(upstreamAxis.Number.Value,
                    downstreamAxis.Number.Value, delta * sign - expected, out double shift);
                fit.NumberAnchor = numberUp + sign * shift;
            }
            else
            {
                fit.NumberIncreasesWithAxis = numbersAlongX;
                fit.NumberAnchor = numberUp;
            }
            if (letterConstrained)
            {
                long deltaLetter = downstreamAxis.LetterIndex
                    - upstreamAxis.LetterIndex;
                double delta = letterDown - letterUp;
                int sign = IncreaseSign(delta, deltaLetter,
                    numbersAlongX ? -1 : 1);
                fit.LetterIncreasesWithAxis = sign > 0;
                fit.LetterActualSpan = Math.Abs(delta);
                double expected = layout.Letters.Distance(upstreamAxis.LetterIndex,
                    downstreamAxis.LetterIndex);
                fit.LetterExpectedSpan = Math.Abs(expected);
                fit.LetterError = fit.LetterActualSpan - fit.LetterExpectedSpan;
                fit.LetterFits = layout.Letters.TryShift(upstreamAxis.LetterIndex,
                    downstreamAxis.LetterIndex, delta * sign - expected, out double shift);
                fit.LetterAnchor = letterUp + sign * shift;
            }
            else
            {
                fit.LetterIncreasesWithAxis = !numbersAlongX;
                fit.LetterAnchor = letterUp;
            }
            return fit;
        }

        /// <summary>
        /// 轴号沿 +坐标的递增符号：由两端轴号差与图面位移定（同号 → +1，
        /// 异号 → −1）；位移或轴号差为 0 时用约定值（默认字母沿 +X、数字沿 −Y）。
        /// </summary>
        private static int IncreaseSign(double delta, long indexDelta,
            int fallback)
        {
            if (Math.Abs(delta) < MinimumSpanMillimetres || indexDelta == 0)
                return fallback;
            return Math.Sign(delta) == Math.Sign(indexDelta) ? 1 : -1;
        }

        private static string Metrics(double millimetres) => PlantAxisLayout.Metres(millimetres);
    }
}
