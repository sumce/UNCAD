using System;
using System.Globalization;
using UNCAD.Core.Fill;
using UNCAD.Core.Search;
using UNCAD.Core.Stat;

namespace UNCAD.Core.Trace
{
    internal enum TraceKind { Cable, Bridge, Conduit, Hose, Reserve, Notice, Issue, Field }

    /// <summary>当前图框本次扫描确认的来源。</summary>
    internal readonly struct TraceRouteLink
    {
        internal TraceRouteLink(string line, bool byPosition = false, bool manualHop = false)
        {
            Line = line ?? "";
            ByPosition = byPosition;
            ManualHop = manualHop;
        }

        internal string Line { get; }
        private bool ByPosition { get; }
        private bool ManualHop { get; }

        // 空关联也是冲突哨兵，后续同一标注再次出现时不可恢复为某一条线。
        internal TraceRouteLink Merge(TraceRouteLink other)
            => !string.IsNullOrEmpty(Line) && StringComparer.OrdinalIgnoreCase.Equals(Line, other.Line)
                ? new TraceRouteLink(Line, ByPosition || other.ByPosition,
                    ManualHop || other.ManualHop)
                : default;

        internal string CableTitle
        {
            get
            {
                const string title = "图面标注";
                if (string.IsNullOrEmpty(Line)) return title;
                string source = ByPosition ? " · 按位置" : "";
                return title + source + (ManualHop ? " · 手工开洞" : "");
            }
        }
    }

    /// <summary>定位键只在本次只读快照的图纸、空间内有效。明细保留原始毫米数。</summary>
    internal sealed class TraceEvidence
    {
        internal TraceEvidence(TraceKind kind, string title, string note, double? millimeters = null,
            string handle = "", string line = "")
        {
            if (millimeters.HasValue && (!TraceNumbers.Valid(millimeters.Value)))
                throw new ArgumentOutOfRangeException(nameof(millimeters), "数量超出范围，请核对标注。");
            Kind = kind;
            Title = title ?? "";
            Note = note ?? "";
            Millimeters = millimeters;
            Handle = handle ?? "";
            Line = line ?? "";
        }

        internal static TraceEvidence From(StatContribution hit, string handle, string text, string line,
            bool byPosition = false)
            => From(hit, handle, text, new TraceRouteLink(line, byPosition));

        internal static TraceEvidence From(StatContribution hit, string handle, string text, TraceRouteLink link)
        {
            var kind = hit.Kind switch
            {
                StatKind.Cable => TraceKind.Cable,
                StatKind.Bridge => TraceKind.Bridge,
                StatKind.Conduit => TraceKind.Conduit,
                _ => throw new ArgumentOutOfRangeException(nameof(hit))
            };
            string title = hit.Kind == StatKind.Cable ? link.CableTitle : hit.Spec;
            return new TraceEvidence(kind, title,
                text, hit.Millimeters, handle, link.Line);
        }

        public TraceKind Kind { get; }
        public string Title { get; }
        public string Note { get; }
        public double? Millimeters { get; }
        public string Handle { get; }
        public string Line { get; }
        public bool IsIssue => Kind == TraceKind.Issue || Kind == TraceKind.Field;
        public bool CanLocate => Handle.Length > 0 || Line.Length > 0;
        public string Quantity => Millimeters.HasValue
            ? Millimeters.Value.ToString("0.###", CultureInfo.InvariantCulture) : "—";
        public string Category => Kind switch
        {
            TraceKind.Cable => "电缆",
            TraceKind.Bridge => "桥架",
            TraceKind.Conduit => "线管",
            TraceKind.Hose => "软管",
            TraceKind.Reserve => "预留",
            TraceKind.Issue => "核对",
            TraceKind.Field => "台账",
            _ => "说明"
        };
        public string Source => Handle.Length == 0 ? Line : Line.Length == 0 || Handle == Line
            ? Handle : Handle + " / " + Line;
        private string _key;

        internal bool Matches(string word)
        {
            _key ??= SearchItem.FoldWidth(string.Join(" ", Category, Title, Note, Source,
                Millimeters.HasValue ? Quantity : ""));
            return _key.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        internal bool RefersTo(string handle) => !string.IsNullOrEmpty(handle) &&
            (StringComparer.OrdinalIgnoreCase.Equals(Handle, handle)
            || StringComparer.OrdinalIgnoreCase.Equals(Line.Split('/')[0], handle));
    }

    internal static class TraceNumbers
    {
        internal static bool Valid(double meters)
            => meters >= 0 && !double.IsInfinity(meters) && meters <= double.MaxValue / 1000d;

        // 与 FRAMEINFO 的三位小数一致，浮点累加的尾差不算改图。
        internal static double? Meters(string value) =>
            CableLengthReferencePolicy.TryParseMeters(value, out double n) && Valid(n)
                ? Math.Round(n, 3, MidpointRounding.AwayFromZero) : (double?)null;

        internal static string Format(double? value, bool sign = false) =>
            value.HasValue ? value.Value.ToString(sign ? "+0.###;-0.###;0" : "0.###",
                CultureInfo.InvariantCulture) : "—";

        internal static double? Difference(double? current, double? previous)
            => current.HasValue && previous.HasValue
                ? Math.Round(current.Value - previous.Value, 3, MidpointRounding.AwayFromZero) : (double?)null;
    }

    internal enum TraceMode { All, Changes, Issues, Unknown }

    /// <summary>本轮只读核对设置，不改变 U1U 的统计开关、阈值或写入决策。</summary>
    internal sealed class TraceOptions
    {
        internal const int MaxDeltaMm = 100000;
        internal const int DefaultDeltaMm = 1;
        internal const int DefaultPadding = 40;
        internal const int MaxPadding = 200;

        internal TraceOptions(double deltaMm = DefaultDeltaMm, bool checkRoutes = true,
            bool showMarkers = true, double paddingPercent = DefaultPadding)
        {
            DeltaMm = deltaMm >= 1 && deltaMm <= MaxDeltaMm ? deltaMm : DefaultDeltaMm;
            CheckRoutes = checkRoutes;
            ShowMarkers = showMarkers;
            PaddingPercent = paddingPercent >= 5 && paddingPercent <= MaxPadding
                ? paddingPercent : DefaultPadding;
        }

        internal double DeltaMm { get; }
        internal bool CheckRoutes { get; }
        internal bool ShowMarkers { get; }
        internal double PaddingPercent { get; }
        internal double Padding => 1d + PaddingPercent / 100d;
        internal bool Significant(double? delta) => delta.HasValue &&
            Math.Abs(delta.Value) * 1000d >= DeltaMm - 1e-7;
    }
}
