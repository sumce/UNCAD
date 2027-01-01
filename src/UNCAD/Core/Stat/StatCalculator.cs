using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.QuickLine;
using UNCAD.Core.Text;

namespace UNCAD.Core.Stat
{
    internal enum StatKind { Cable, Bridge, Conduit }

    // D-028：只解释图面裸毫米标未命中的原因，不把 U1LX 输入或几何长度补入合计。
    internal sealed class CableLabelExclusion
    {
        internal CableLabelExclusion(int index, string text, string reason)
        {
            Index = index;
            Text = text;
            Reason = reason;
        }

        internal int Index { get; }
        internal string Text { get; }
        internal string Reason { get; }
        internal string Message => $"「{Text}」未计入电缆长度。{Reason}";

        internal static string WriteWarning(string text)
        {
            string reason = ReasonFor(text);
            return reason.Length == 0 ? "" : $"「{text}」不计入 U1F/U1U 电缆长度。{reason}";
        }

        internal static string ReasonFor(string text)
        {
            if (!QuickLineMillimeterText.TryParse(text, out double value) || value <= 0
                || TextParser.IsBareLengthToken(text)) return "";
            string number = text.Trim();
            number = number.Substring(0, number.Length - 2);
            if (number.Contains(".")) return "标注含小数，统计要求末位为 0 的整数毫米。";
            if (!number.TrimEnd().EndsWith("0", StringComparison.Ordinal))
                return "整数毫米的末位不是 0，统计要求 10 mm 的整数倍。";
            return "整数与 mm 之间有空白，统计要求紧接 mm。";
        }
    }

    // 一次命中来自哪一行。行号对应实体内已折叠的统计输入，保留重复行和原始精度。
    internal readonly struct StatContribution
    {
        internal StatContribution(int index, StatKind kind, double millimeters, string spec = "")
        {
            Index = index;
            Kind = kind;
            Millimeters = millimeters;
            Spec = spec;
        }

        internal int Index { get; }
        internal StatKind Kind { get; }
        internal double Millimeters { get; }
        internal string Spec { get; }
    }

    public enum MeasurementState
    {
        Unknown = 0,
        Measured = 1,
        ConfirmedEmpty = 2
    }

    /// <summary>桥架统计项。</summary>
    public sealed class BridgeStat
    {
        public string Spec { get; set; }

        /// <summary>
        /// 固定清单中的 BOQ 型号（如 梯形桥架200Wx100H）。图框属性显示该型号而不是
        /// 图纸上的规格写法（桥架200*100）。由规划阶段查清单后填入；为空时回退到 Spec。
        /// </summary>
        public string CatalogModel { get; set; }

        public List<double> Grids { get; } = new List<double>();
        public double MmPerGrid { get; set; } = 250.0;

        public double TotalGrids => Grids.Sum();
        public double TotalMm => TotalGrids * MmPerGrid;
        public double TotalM => TotalMm / 1000.0;
    }

    /// <summary>按管径聚合的线管长度统计项。</summary>
    public sealed class ConduitStat
    {
        public string Spec { get; set; }
        public string CatalogModel { get; set; }
        public List<double> LengthsMm { get; } = new List<double>();
        public double TotalMm => LengthsMm.Sum();
        public double TotalM => TotalMm / 1000.0;
    }

    /// <summary>统计结果。</summary>
    public sealed class CableStatResult
    {
        internal List<CableLabelExclusion> ExcludedCableLabels { get; } = new List<CableLabelExclusion>();
        public List<string> CableFormatted { get; } = new List<string>();
        public double CableSum { get; set; }
        /// <summary>U1U：图上实测电缆总长（米，不含盘内/设备内预留）。</summary>
        public double MeasuredCableSum { get; set; }
        /// <summary>U1U：盘内预留（毫米，按 U_上游类型）。</summary>
        public double PanelReserveMillimeters { get; set; }
        /// <summary>盘内/箱内（I-Line、插座盘=盘内；母线插接箱=箱内）。</summary>
        public string PanelReserveLabel { get; set; } = "";
        /// <summary>U1U：设备内预留（毫米，首次询问后写入 frameinfo_json）。</summary>
        public double DeviceReserveMillimeters { get; set; }
        /// <summary>业主统一预留（毫米，全局配置，默认 3000）。</summary>
        public double OwnerReserveMillimeters { get; set; }
        /// <summary>是否已经应用 U1U 预留（CABLE_INFO 需要单独标注预留）。</summary>
        public bool CableReserveApplied { get; set; }
        public List<BridgeStat> Bridges { get; } = new List<BridgeStat>();
        public List<ConduitStat> Conduits { get; } = new List<ConduitStat>();
        public bool IncludeCable { get; internal set; } = true;
        public bool IncludeBridge { get; internal set; } = true;
        public bool IncludeConduit { get; internal set; } = true;
        public MeasurementState CableState { get; internal set; }
        public MeasurementState BridgeState { get; internal set; }
        public MeasurementState ConduitState { get; internal set; }

        // D-018：未配成规范标注的多行文字仍可能带桥架/线管标题。
        // 只过滤同一实体的电缆诊断，不改统计输入、命中或数量。
        internal IEnumerable<CableLabelExclusion> StandaloneExclusions<T>(
            IReadOnlyList<string> lines, IReadOnlyList<T> sources)
        {
            if (ExcludedCableLabels.Count == 0) yield break;
            var headings = new HashSet<T>();
            for (int i = 0; i < lines.Count; ++i)
                if (TextParser.IsBridgeOrConduitText(lines[i])) headings.Add(sources[i]);
            foreach (var label in ExcludedCableLabels)
                if (!headings.Contains(sources[label.Index])) yield return label;
        }

        internal void ApplySourceCoverage(bool completeScope)
        {
            CableState = ResolveState(IncludeCable, CableFormatted.Count > 0,
                completeScope);
            BridgeState = ResolveState(IncludeBridge, Bridges.Count > 0,
                completeScope);
            ConduitState = ResolveState(IncludeConduit, Conduits.Count > 0,
                completeScope);
        }

        private static MeasurementState ResolveState(bool enabled, bool measured,
            bool completeScope)
        {
            if (!enabled) return MeasurementState.Unknown;
            if (measured) return MeasurementState.Measured;
            return completeScope ? MeasurementState.ConfirmedEmpty : MeasurementState.Unknown;
        }
    }

    public sealed class StatCalculationOptions
    {
        public double MmPerGrid { get; set; } = 250.0;
        public bool IncludeCable { get; set; } = true;
        public bool IncludeBridge { get; set; } = true;
        public bool IncludeConduit { get; set; } = true;
    }

    /// <summary>
    /// UNADD 统计引擎（纯 C#，可单测）：
    /// 输入清理后的文本行 → 输出汇总报表行。
    /// </summary>
    public static class StatCalculator
    {
        public static CableStatResult Calculate(IEnumerable<string> lines, double mmPerGrid)
            => Calculate(lines, new StatCalculationOptions { MmPerGrid = mmPerGrid });

        public static CableStatResult Calculate(IEnumerable<string> lines,
            StatCalculationOptions options)
            => Calculate(lines, options, null);

        internal static CableStatResult Calculate(IEnumerable<string> lines,
            StatCalculationOptions options, Action<StatContribution> record)
        {
            options = options ?? new StatCalculationOptions();
            double mmPerGrid = options.MmPerGrid > 0 ? options.MmPerGrid : 250.0;
            var result = new CableStatResult
            {
                IncludeCable = options.IncludeCable,
                IncludeBridge = options.IncludeBridge,
                IncludeConduit = options.IncludeConduit
            };
            var bridgeMap = new Dictionary<string, BridgeStat>(StringComparer.Ordinal);
            var conduitMap = new Dictionary<string, ConduitStat>(StringComparer.Ordinal);

            int index = -1;
            foreach (var source in lines ?? Enumerable.Empty<string>())
            {
                ++index;
                string s = (source ?? "").Trim();
                // 条件 A：电缆长度
                double? mm = options.IncludeCable
                    ? TextParser.ExtractCableLength(s) : null;
                if (mm.HasValue && mm.Value > 0)
                {
                    double m = mm.Value / 1000.0;
                    result.CableFormatted.Add(TextFormatter.FormatNum(m));
                    result.CableSum += m;
                    record?.Invoke(new StatContribution(index, StatKind.Cable, mm.Value));
                    continue;
                }
                if (options.IncludeCable)
                {
                    string reason = CableLabelExclusion.ReasonFor(source);
                    if (reason.Length > 0)
                        result.ExcludedCableLabels.Add(new CableLabelExclusion(index, source, reason));
                }

                // 条件 B：桥架标注必须整行命中，不允许“共用”等前后缀或中间备注。
                if (options.IncludeBridge
                    && TextParser.TryExtractBridgeLabel(s, mmPerGrid,
                        out string spec, out double grids))
                {
                    if (!bridgeMap.TryGetValue(spec, out var entry))
                    {
                        entry = new BridgeStat { Spec = spec, MmPerGrid = mmPerGrid };
                        bridgeMap[spec] = entry;
                        result.Bridges.Add(entry);
                    }
                    entry.Grids.Add(grids);
                    record?.Invoke(new StatContribution(index, StatKind.Bridge, grids * mmPerGrid, spec));
                }

                // 条件 C：线管标注，如“⌀20线管 2000mm”，按管径聚合实际长度
                string conduitSpec = options.IncludeConduit
                    ? TextParser.ExtractConduitSpec(s) : null;
                double? conduitLength = options.IncludeConduit
                    ? TextParser.ExtractConduitLength(s) : null;
                if (conduitSpec != null && conduitLength.HasValue && conduitLength.Value > 0)
                {
                    if (!conduitMap.TryGetValue(conduitSpec, out var conduit))
                    {
                        conduit = new ConduitStat { Spec = conduitSpec };
                        conduitMap[conduitSpec] = conduit;
                        result.Conduits.Add(conduit);
                    }
                    conduit.LengthsMm.Add(conduitLength.Value);
                    record?.Invoke(new StatContribution(index, StatKind.Conduit, conduitLength.Value, conduitSpec));
                }
            }
            result.ApplySourceCoverage(false);
            return result;
        }

        /// <summary>由统计结果生成图纸 MTEXT 报表行。</summary>
        public static List<string> BuildReport(CableStatResult r)
        {
            if (r == null) return new List<string>();
            var outLines = new List<string>();
            if (r.IncludeCable)
            {
                outLines.Add(r.CableFormatted.Count > 0
                    ? "电缆长度: " + TextFormatter.Join(r.CableFormatted, "+") + "=" + TextFormatter.FormatNum(r.CableSum) + "M"
                    : "电缆长度: 0M");
            }

            if (r.IncludeBridge) foreach (var b in r.Bridges)
            {
                var millimetreParts = b.Grids.Select(grid =>
                    TextFormatter.FormatNum(grid * b.MmPerGrid)).ToList();
                outLines.Add(b.Spec + " " + TextFormatter.FormatNum(b.TotalMm) + "mm:("
                    + TextFormatter.Join(millimetreParts, "+") + ")="
                    + TextFormatter.FormatNum(b.TotalMm)
                    + "mm = " + TextFormatter.FormatNum(b.TotalM) + "M");
            }
            if (r.IncludeConduit) foreach (var c in r.Conduits)
            {
                var lengths = c.LengthsMm.Select(v => TextFormatter.FormatNum(v / 1000.0)).ToList();
                outLines.Add(c.Spec + ": " + TextFormatter.Join(lengths, "+")
                    + "=" + TextFormatter.FormatNum(c.TotalM) + "M");
            }
            return outLines;
        }

        public static List<string> BuildReport(IEnumerable<string> lines, double mmPerGrid)
            => BuildReport(Calculate(lines, mmPerGrid));

        public static List<string> BuildReport(IEnumerable<string> lines,
            StatCalculationOptions options)
            => BuildReport(Calculate(lines, options));
    }
}
