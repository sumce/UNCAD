using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Globalization;

namespace UNCAD.Core.QuickLine
{
    /// <summary>
    /// Read-only grid marks used by the U1L3D preview.  The downstream axis is
    /// the origin. Offsets use the configured centre distances on each axis.
    /// </summary>
    public sealed class QuickLineAxisGrid
    {
        internal QuickLineAxisGrid(string upstreamAxis, string downstreamAxis,
            IList<QuickLineAxisMark> numericMarks,
            IList<QuickLineAxisMark> alphabeticMarks,
            IList<string> diagnostics, PlantAxisLayout layout)
        {
            UpstreamAxis = upstreamAxis ?? string.Empty;
            DownstreamAxis = downstreamAxis ?? string.Empty;
            NumericMarks = new ReadOnlyCollection<QuickLineAxisMark>(numericMarks
                ?? new List<QuickLineAxisMark>());
            AlphabeticMarks = new ReadOnlyCollection<QuickLineAxisMark>(alphabeticMarks
                ?? new List<QuickLineAxisMark>());
            Diagnostics = new ReadOnlyCollection<string>(diagnostics
                ?? new List<string>());
            Layout = layout;
        }

        public string UpstreamAxis { get; }
        public string DownstreamAxis { get; }
        internal PlantAxisLayout Layout { get; }
        public double SpacingMillimetres => Layout.Numbers.Pitch;
        public IReadOnlyList<QuickLineAxisMark> NumericMarks { get; }
        public IReadOnlyList<QuickLineAxisMark> AlphabeticMarks { get; }
        public IReadOnlyList<string> Diagnostics { get; }
    }

    /// <summary>One numeric or alphabetic grid line relative to downstream.</summary>
    public sealed class QuickLineAxisMark
    {
        internal QuickLineAxisMark(string label, double offsetMillimetres)
        {
            Label = label ?? string.Empty;
            OffsetMillimetres = offsetMillimetres;
        }

        public string Label { get; }
        public double OffsetMillimetres { get; }
    }

    /// <summary>
    /// Parsed workbook axis coordinate. Numeric and alphabetic values are kept
    /// separately so multiple selected frames can share one deterministic
    /// plant coordinate system without relying on selection order.
    /// </summary>
    public sealed class QuickLineAxisCoordinate
    {
        internal QuickLineAxisCoordinate(int number, string letter, long letterIndex)
        {
            Number = number;
            Letter = letter ?? string.Empty;
            LetterIndex = letterIndex;
        }

        public int Number { get; }
        public string Letter { get; }
        internal long LetterIndex { get; }
    }

    /// <summary>Plans the two grid directions without inventing coordinates for bad data.</summary>
    public static class QuickLineAxisGridPlanner
    {
        public const double DefaultSpacingMillimetres = 4800.0;
        private const int MaximumMarksPerAxis = 200;
        public static QuickLineAxisGrid Plan(string upstreamAxis, string downstreamAxis,
            double spacingMillimetres = DefaultSpacingMillimetres, PlantAxisLayout layout = null)
        {
            layout = layout ?? PlantAxisLayout.ForPitch(spacingMillimetres);
            string upstream = (upstreamAxis ?? string.Empty).Trim();
            string downstream = (downstreamAxis ?? string.Empty).Trim();
            var diagnostics = new List<string>();
            var numeric = new List<QuickLineAxisMark>();
            var alphabetic = new List<QuickLineAxisMark>();
            bool hasUp = TryParseAxis(upstream, out var up, layout);
            bool hasDown = TryParseAxis(downstream, out var down, layout);
            if (!hasUp) diagnostics.Add(QuickLineAxisSpan.SkippedWarning(upstream, layout)
                ?? "上游轴位“" + upstream + "”无法解析为数字/字母，未推算完整轴网。");
            if (!hasDown) diagnostics.Add(QuickLineAxisSpan.SkippedWarning(downstream, layout)
                ?? "下游轴位“" + downstream + "”无法解析为数字/字母，未推算完整轴网。");

            // 缺一端时只保留可解析端，不补猜另一端的轴号。
            if (hasDown || hasUp)
            {
                var start = down ?? up;
                var end = up ?? down;
                AddRange(numeric, start.Number, end.Number, layout.Numbers,
                    NumberLabel, "数字", diagnostics);
                AddRange(alphabetic, start.LetterIndex, end.LetterIndex, layout.Letters,
                    layout.LetterAt, "字母", diagnostics);
            }
            return new QuickLineAxisGrid(upstream, downstream, numeric, alphabetic,
                diagnostics, layout);
        }

        /// <summary>合并轴网与多图定位共享全选集的最小轴号作为原点，包含上游。</summary>
        public static QuickLineAxisGrid PlanCombined(
            IEnumerable<QuickLineAxisPlacementInput> inputs,
            double spacingMillimetres = DefaultSpacingMillimetres, PlantAxisLayout layout = null)
        {
            layout = layout ?? PlantAxisLayout.ForPitch(spacingMillimetres);
            var diagnostics = new List<string>();
            var numeric = new List<QuickLineAxisMark>();
            var alphabetic = new List<QuickLineAxisMark>();
            var axes = new List<QuickLineAxisCoordinate>();
            foreach (var input in inputs ?? Enumerable.Empty<QuickLineAxisPlacementInput>())
            {
                if (input == null) continue;
                int count = axes.Count;
                if (TryParseAxis(input.DownstreamAxis, out var down, layout)) axes.Add(down);
                if (TryParseAxis(input.UpstreamAxis, out var up, layout)) axes.Add(up);
                if (count == axes.Count) diagnostics.Add("图框“" + input.Id
                    + "”没有可解析的轴位，未纳入批量轴网。");
            }
            if (axes.Count > 0)
            {
                AddRange(numeric, axes.Min(a => a.Number), axes.Max(a => a.Number),
                    layout.Numbers, NumberLabel, "数字", diagnostics);
                AddRange(alphabetic, axes.Min(a => a.LetterIndex), axes.Max(a => a.LetterIndex),
                    layout.Letters, layout.LetterAt, "字母", diagnostics);
            }
            else diagnostics.Add("批量预览没有完整的数字/字母轴位，轴网可能不完整。");
            return new QuickLineAxisGrid("", "", numeric, alphabetic, diagnostics, layout);
        }

        public static bool TryParseAxis(string value, out QuickLineAxisCoordinate axis,
            PlantAxisLayout layout = null)
        {
            axis = null;
            if (!QuickLineAxisSpan.TryParse(value, out var parsed, layout)
                || !parsed.HasNumber || !parsed.HasLetter) return false;
            axis = new QuickLineAxisCoordinate(parsed.Number.Value, parsed.Letter, parsed.LetterIndex);
            return true;
        }

        private static string NumberLabel(long index) => index.ToString(CultureInfo.InvariantCulture);

        private static void AddRange(ICollection<QuickLineAxisMark> target, long start,
            long end, AxisScale scale, Func<long, string> label, string name,
            ICollection<string> diagnostics)
        {
            long count = Math.Abs(end - start);
            if (count >= MaximumMarksPerAxis)
            {
                diagnostics.Add(name + "轴位范围超过 " + MaximumMarksPerAxis
                    + " 格，只显示上下游端点。");
                target.Add(new QuickLineAxisMark(label(start), 0));
                target.Add(new QuickLineAxisMark(label(end), scale.Distance(start, end)));
                return;
            }
            int step = start <= end ? 1 : -1;
            for (long i = 0; i <= count; i++)
            {
                long index = start + i * step;
                target.Add(new QuickLineAxisMark(label(index), scale.Distance(start, index)));
            }
        }
    }
}
