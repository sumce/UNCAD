using System;
using System.Globalization;
using System.Text.RegularExpressions;

namespace UNCAD.Core.QuickLine
{
    /// <summary>
    /// 轴位原文可用「48/V」「48-V」「48 V」「48」「V」。不接受被厂房配置跳过的字母。
    /// 单向摘要允许半边值，定位和多框对齐要求同时有数字和字母。
    /// </summary>
    public sealed class QuickLineAxisReference
    {
        internal QuickLineAxisReference(int? number, string letter, long letterIndex)
        {
            Number = number;
            Letter = letter ?? string.Empty;
            LetterIndex = letterIndex;
        }

        /// <summary>数字轴（如 48）；纯字母输入时为 null。</summary>
        public int? Number { get; }
        /// <summary>字母轴大写形式（如 V）；纯数字输入时为空串。</summary>
        public string Letter { get; }
        internal long LetterIndex { get; }

        public bool HasNumber => Number.HasValue;
        public bool HasLetter => Letter.Length > 0;

        public override string ToString()
        {
            if (HasNumber && HasLetter) return Number.Value.ToString(
                CultureInfo.InvariantCulture) + "/" + Letter;
            if (HasNumber) return Number.Value.ToString(CultureInfo.InvariantCulture);
            return Letter;
        }
    }

    /// <summary>
    /// 上下游的轴距按数字、字母两个方向分别计算，不能用平面投影推算电缆长度。
    /// </summary>
    public static class QuickLineAxisSpan
    {
        // 容错口径：数字+可选分隔符(空格 / -)+字母（48/V、48-V、48 V、48）、
        // 纯数字（48）、纯字母（V、ABC）；其余（48V 无分隔、轴A、48/V/x）不猜。
        private static readonly Regex Pattern = new Regex(
            @"^\s*(?:(?<number>[0-9]{1,6})(?:[\s/\-]+(?<letter>[A-Za-z]{1,4})?)?|(?<letter>[A-Za-z]{1,4}))\s*$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        public static bool TryParse(string value, out QuickLineAxisReference axis,
            PlantAxisLayout layout = null)
        {
            axis = null;
            if (string.IsNullOrWhiteSpace(value)) return false;
            Match match = Pattern.Match(value.Trim());
            if (!match.Success) return false;
            string numberText = match.Groups["number"].Value;
            string letter = match.Groups["letter"].Value.ToUpperInvariant();
            int? number = numberText.Length == 0 ? (int?)null
                : int.Parse(numberText, CultureInfo.InvariantCulture);
            long letterIndex = 0;
            if (letter.Length > 0 && !PlantAxisLayout.TryIndex(letter,
                (layout ?? PlantAxisLayout.Default).Alphabet, out letterIndex)) return false;
            axis = new QuickLineAxisReference(number, letter, letterIndex);
            return true;
        }

        internal static string SkippedWarning(string value, PlantAxisLayout layout)
        {
            var match = Pattern.Match((value ?? "").Trim());
            string letter = match.Groups["letter"].Value.ToUpperInvariant();
            if (letter.Length == 0 || PlantAxisLayout.TryIndex(letter,
                layout.Alphabet, out _)) return null;
            return "轴位“" + value.Trim() + "”含厂房轴网跳过的字母。请核对台账或 U1SET 的轴网设置。";
        }

        public static string Describe(string upstreamAxis, string downstreamAxis,
            double spacingMillimetres = QuickLineAxisGridPlanner.DefaultSpacingMillimetres,
            PlantAxisLayout layout = null)
        {
            layout = layout ?? PlantAxisLayout.ForPitch(spacingMillimetres);
            string upstream = (upstreamAxis ?? string.Empty).Trim();
            string downstream = (downstreamAxis ?? string.Empty).Trim();
            string core = "上游 " + (upstream.Length == 0 ? "（空）" : upstream)
                + " ↔ 下游 " + (downstream.Length == 0 ? "（空）" : downstream);
            if (!TryParse(upstream, out var a, layout) || !TryParse(downstream, out var b, layout))
                return core;
            bool numbers = a.HasNumber && b.HasNumber;
            bool letters = a.HasLetter && b.HasLetter;
            if (numbers && letters && a.Number != b.Number && a.LetterIndex != b.LetterIndex)
                return core + " · 数字轴 " + AxisDistance(layout.Numbers, a.Number.Value, b.Number.Value)
                    + " · 字母轴 " + AxisDistance(layout.Letters, a.LetterIndex, b.LetterIndex);
            if (numbers && (a.Number != b.Number || !letters))
                return core + " · " + AxisDistance(layout.Numbers, a.Number.Value, b.Number.Value);
            return letters ? core + " · " + AxisDistance(layout.Letters, a.LetterIndex, b.LetterIndex)
                : core;
        }

        private static string AxisDistance(AxisScale scale, long from, long to)
        {
            long count = Math.Abs(to - from);
            if (count == 0) return "Δ0 跨 · 0m";
            double? pitch = scale.UniformPitch(from, to);
            return "Δ" + count.ToString(CultureInfo.InvariantCulture) + " 跨"
                + (pitch.HasValue ? " × " + PlantAxisLayout.Metres(pitch.Value) + "m" : "（分段轴距）")
                + " ≈ " + PlantAxisLayout.Metres(Math.Abs(scale.Distance(from, to))) + "m";
        }

        /// <summary>仅单向时存在唯一跨数，两个方向均有变化时由 Describe 分别呈现。</summary>
        public static long? ComputeBays(string upstreamAxis, string downstreamAxis,
            PlantAxisLayout layout = null)
        {
            if (!TryParse(upstreamAxis, out var a, layout) || !TryParse(downstreamAxis, out var b, layout))
                return null;
            long? n = a.HasNumber && b.HasNumber
                ? Math.Abs((long)a.Number.Value - b.Number.Value) : (long?)null;
            long? l = a.HasLetter && b.HasLetter
                ? Math.Abs(a.LetterIndex - b.LetterIndex) : (long?)null;
            if (n > 0 && l > 0) return null;
            return n > 0 ? n : l ?? n;
        }
    }
}
