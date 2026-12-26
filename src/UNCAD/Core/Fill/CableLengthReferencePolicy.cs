using System;
using System.Collections.Generic;
using System.Globalization;
using UNCAD.Core.Excel;
using UNCAD.Core.Text;

namespace UNCAD.Core.Fill
{
    /// <summary>
    /// 机台表格 <c>U_电缆长度</c>（领线长度）的解析、参考展示与超阈值偏差判断。
    /// 仅用于 GUI 与导出参照，永不改写实测/预留/BOQ 总长算量。
    /// </summary>
    public sealed class CableLengthReferenceEvaluation
    {
        public bool HasReference { get; set; }
        public string ReferenceText { get; set; } = "";
        public double? ReferenceMeters { get; set; }
        public double? CalculatedMeters { get; set; }
        public double? DeltaMeters { get; set; }
        public double ThresholdMeters { get; set; }
        public bool ExceedsThreshold { get; set; }
        public string DeltaText { get; set; } = "";
        public string WarningMessage { get; set; } = "";
    }

    /// <summary>纯 Core 解析与偏差判定（供 U1U 确认窗、对比窗与批量确认共口径复用）。</summary>
    public static class CableLengthReferencePolicy
    {
        public const double DefaultDiffThresholdMeters = 2.0;

        /// <summary>解析 U_电缆长度（默认按米；带 mm/毫米后缀按 1000 折算为米）。</summary>
        public static bool TryParseMeters(string raw, out double meters)
        {
            meters = 0d;
            string text = (raw ?? "").Trim();
            if (text.Length == 0) return false;

            double scale = 1.0;
            if (text.EndsWith("mm", StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring(0, text.Length - 2).Trim();
                scale = 0.001;
            }
            else if (text.EndsWith("毫米", StringComparison.Ordinal))
            {
                text = text.Substring(0, text.Length - 2).Trim();
                scale = 0.001;
            }
            else if (text.EndsWith("m", StringComparison.OrdinalIgnoreCase))
            {
                text = text.Substring(0, text.Length - 1).Trim();
            }
            else if (text.EndsWith("米", StringComparison.Ordinal))
            {
                text = text.Substring(0, text.Length - 1).Trim();
            }

            if (text.Length == 0) return false;
            bool parsed = double.TryParse(text, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double value)
                || double.TryParse(text, NumberStyles.Float,
                    CultureInfo.CurrentCulture, out value);
            if (!parsed || double.IsNaN(value) || double.IsInfinity(value) || value < 0d)
                return false;

            meters = value * scale;
            return !double.IsNaN(meters) && !double.IsInfinity(meters);
        }

        /// <summary>归一化领线长度展示文本（数值统一去后缀返回米数，无法解析保留原文）。</summary>
        public static string FormatDisplayMeters(string raw)
        {
            string trimmed = (raw ?? "").Trim();
            if (trimmed.Length == 0) return "";
            return TryParseMeters(trimmed, out double meters)
                ? TextFormatter.FormatNum(meters)
                : trimmed;
        }

        public static CableLengthReferenceEvaluation Evaluate(string rawReference,
            string rawCalculatedMeters, double thresholdMeters = DefaultDiffThresholdMeters)
        {
            string trimmed = (rawReference ?? "").Trim();
            double safeThreshold = double.IsNaN(thresholdMeters)
                || double.IsInfinity(thresholdMeters) || thresholdMeters < 0d
                ? DefaultDiffThresholdMeters
                : thresholdMeters;

            var result = new CableLengthReferenceEvaluation
            {
                HasReference = trimmed.Length > 0,
                ReferenceText = FormatDisplayMeters(trimmed),
                ThresholdMeters = safeThreshold
            };
            if (!result.HasReference) return result;

            if (TryParseMeters(trimmed, out double refMeters))
                result.ReferenceMeters = refMeters;
            if (TryParseMeters(rawCalculatedMeters, out double calcMeters))
                result.CalculatedMeters = calcMeters;

            if (!result.ReferenceMeters.HasValue || !result.CalculatedMeters.HasValue)
                return result;

            double delta = result.CalculatedMeters.Value - result.ReferenceMeters.Value;
            result.DeltaMeters = delta;
            double absDelta = Math.Abs(delta);
            // 仅当偏差严格超过阈值（阈值=0 时容忍 0.05m 舍入尾差）才激活告警显示。
            bool exceeds = safeThreshold <= 0d
                ? absDelta > 0.05d
                : absDelta > safeThreshold + 1e-6d;
            result.ExceedsThreshold = exceeds;
            if (exceeds)
            {
                string sign = delta > 0 ? "+" : "−";
                result.DeltaText = sign + TextFormatter.FormatNum(absDelta) + " m";
                result.WarningMessage = "领线长度偏差提醒：图算总长 "
                    + TextFormatter.FormatNum(result.CalculatedMeters.Value) + " m 与表格领线 "
                    + TextFormatter.FormatNum(result.ReferenceMeters.Value) + " m 相差 "
                    + result.DeltaText + "（超过阈值 "
                    + TextFormatter.FormatNum(safeThreshold) + " m）";
            }
            return result;
        }

        /// <summary>按回路身份键（或唯一同名）为图框记录填充来自 Excel 台账的领线长度。</summary>
        public static Lookup BuildLookup(IEnumerable<MachineRow> workbookRows)
            => new Lookup(workbookRows);

        public sealed class Lookup
        {
            private readonly Dictionary<string, string> _byKey =
                new Dictionary<string, string>(StringComparer.Ordinal);
            private readonly HashSet<string> _duplicateKeys =
                new HashSet<string>(StringComparer.Ordinal);
            private readonly Dictionary<string, int> _byNameCount =
                new Dictionary<string, int>(IdentityTextNormalizer.Comparer);
            private readonly Dictionary<string, string> _byUniqueName =
                new Dictionary<string, string>(IdentityTextNormalizer.Comparer);

            internal Lookup(IEnumerable<MachineRow> rows)
            {
                if (rows == null) return;
                foreach (MachineRow row in rows)
                {
                    if (row == null) continue;
                    string formatted = FormatDisplayMeters(row.CableLength);
                    string key = CircuitIdentityKey.Of(row);
                    if (_byKey.ContainsKey(key))
                        _duplicateKeys.Add(key);
                    else
                        _byKey.Add(key, formatted);
                    string nameKey = NameKey(row.MachineId, row.CircuitName);
                    _byNameCount[nameKey] = _byNameCount.TryGetValue(nameKey, out int cnt)
                        ? cnt + 1 : 1;
                    _byUniqueName[nameKey] = formatted;
                }
            }

            public string Resolve(string machineId, string circuitName,
                string upstreamId, string circuitKey = null)
            {
                // 旧三参调用可从上游推导键。XSTS/BOQ 明传空串表示仲裁后无可用键，
                // 不能再用图面上游重建它，否则待确认图框会显示另一条同名回路的领线长度。
                string key = circuitKey ?? (!string.IsNullOrWhiteSpace(upstreamId)
                        ? CircuitIdentityKey.Of(machineId, circuitName, upstreamId)
                        : "");
                if (key.Length > 0 && _duplicateKeys.Contains(key)) return "";
                if (key.Length > 0 && _byKey.TryGetValue(key, out string matched))
                    return matched;
                string nameKey = NameKey(machineId, circuitName);
                return _byNameCount.TryGetValue(nameKey, out int count) && count == 1
                    && _byUniqueName.TryGetValue(nameKey, out string fallback)
                    ? fallback : "";
            }

            private static string NameKey(string machineId, string circuitName)
                => (machineId ?? "").Trim() + "\u001f" + (circuitName ?? "").Trim();
        }
    }
}
