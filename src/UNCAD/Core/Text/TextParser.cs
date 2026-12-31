using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace UNCAD.Core.Text
{
    /// <summary>
    /// 文本解析（纯 C#，无 AutoCAD 依赖，可单元测试）。
    /// 统计文字的严格整行解析规则；后续规则调整集中在这里。
    /// </summary>
    public static class TextParser
    {
        private static readonly Regex MTextLineBreakRegex = new Regex(
            @"\\[PpXx]|\r\n|\r|\n", RegexOptions.Compiled);
        private static readonly Regex MTextParagraphControlRegex = new Regex(
            @"\\px[^;]*;", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex MTextStackRegex = new Regex(
            @"\\[Ss]([^;]*);", RegexOptions.Compiled);
        private static readonly Regex MTextSemicolonCodeRegex = new Regex(
            @"\\[A-Za-z][^;\\]*;", RegexOptions.Compiled);
        private static readonly Regex MTextToggleCodeRegex = new Regex(
            @"\\[A-Za-z~]", RegexOptions.Compiled);
        private static readonly Regex BridgeLabelRegex = new Regex(
            @"^桥架\s*([0-9]+(?:\.[0-9]+)?)\s*[\*xX×]\s*([0-9]+(?:\.[0-9]+)?)\s+([0-9]+(?:\.[0-9]+)?)\s*格$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        // 长度段要求结尾为 0（10 的倍数），与电缆、线管的长度格式约定一致；
        // 宽/高是规格尺寸，不受该约束。
        private static readonly Regex BridgeMillimetreLabelRegex = new Regex(
            @"^桥架\s*([0-9]+(?:\.[0-9]+)?)\s*[\*xX×]\s*([0-9]+(?:\.[0-9]+)?)\s+([0-9]+0)\s*mm$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

        internal static bool IsBridgeOrConduitText(string value)
        {
            string text = value ?? "";
            return text.IndexOf("桥架", StringComparison.Ordinal) >= 0
                || text.IndexOf("线管", StringComparison.Ordinal) >= 0;
        }

        public static string CleanMText(string s)
        {
            if (string.IsNullOrEmpty(s)) return s ?? "";
            string value = MTextParagraphControlRegex.Replace(s, "")
                .Replace("\\P", "\n")
                .Replace("\\p", "\n")
                .Replace("\\X", "\n")
                .Replace("\\x", "\n")
                .Replace("\\~", " ");
            value = MTextStackRegex.Replace(value, "$1");
            value = MTextSemicolonCodeRegex.Replace(value, "");
            value = MTextToggleCodeRegex.Replace(value, "");
            return value.Replace("{", "").Replace("}", "");
        }

        /// <summary>按 MTEXT/尺寸文字换行符及实际换行拆分。</summary>
        public static List<string> SplitMTextLines(string s)
        {
            if (string.IsNullOrEmpty(s)) return new List<string>();
            return MTextLineBreakRegex.Split(s)
                .Select(line => line.Trim())
                .Where(line => line.Length > 0)
                .ToList();
        }

        /// <summary>
        /// 电缆长度：单行文本整行匹配——整数 + 结尾 0 + mm（10 的倍数，如 1200mm / 1250mm）。
        /// 除 mm 外必须全是数字："电缆 2000mm 长度"这类带前后缀的文字不算。
        /// 末尾必须为 0 是三类长度（电缆/桥架/线管）统一的格式约定。
        /// </summary>
        public static double? ExtractCableLength(string s)
        {
            string t = (s ?? "").Trim();
            var m = Regex.Match(t, @"^([0-9]+0)mm$", RegexOptions.IgnoreCase);
            if (m.Success && m.Groups[1].Success)
                return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return null;
        }

        /// <summary>
        /// 纯长度写法（整数、结尾 0、mm）。三类长度共用同一格式约定，因此
        /// “这一行是不是长度”也只有这一个判据：两行标注配对、电缆整行匹配都用它。
        /// </summary>
        public static bool IsBareLengthToken(string s)
            => ExtractCableLength(s).HasValue;

        /// <summary>
        /// 兼容旧桥架标注“桥架宽*高 格数格”；不允许前缀、后缀或中间备注。
        /// </summary>
        public static bool TryExtractBridgeLabel(string s, out string spec, out double grids)
        {
            Match match = BridgeLabelRegex.Match((s ?? "").Trim());
            if (!match.Success)
            {
                spec = null;
                grids = 0;
                return false;
            }
            if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double width)
                || !double.TryParse(match.Groups[2].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double height)
                || !double.TryParse(match.Groups[3].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out grids)
                || width <= 0 || height <= 0 || grids <= 0)
            {
                spec = null;
                grids = 0;
                return false;
            }
            spec = "桥架" + width.ToString("0.##", CultureInfo.InvariantCulture)
                + "*" + height.ToString("0.##", CultureInfo.InvariantCulture);
            return true;
        }

        /// <summary>
        /// Reads both the legacy grid label and the current millimetre label. The returned
        /// grid count is an internal compatibility value so existing statistics can keep
        /// aggregating by the configured millimetres-per-grid scale.
        /// </summary>
        public static bool TryExtractBridgeLabel(string s, double mmPerGrid,
            out string spec, out double grids)
        {
            if (TryExtractBridgeLabel(s, out spec, out grids)) return true;
            Match match = BridgeMillimetreLabelRegex.Match((s ?? "").Trim());
            if (!match.Success || double.IsNaN(mmPerGrid) || double.IsInfinity(mmPerGrid)
                || mmPerGrid <= 0
                || !double.TryParse(match.Groups[3].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double millimetres)
                || millimetres <= 0)
            {
                spec = null;
                grids = 0;
                return false;
            }
            // 与格数写法一样规范尺寸：图上写 "桥架200.0*100" 与 "桥架200*100" 是同一
            // 规格，不做规范化就会拿 "200.0*100" 去查固定清单，导致整条 U1F/U1U 中止。
            if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double width)
                || !double.TryParse(match.Groups[2].Value, NumberStyles.Float,
                    CultureInfo.InvariantCulture, out double height)
                || width <= 0 || height <= 0)
            {
                spec = null;
                grids = 0;
                return false;
            }
            spec = "桥架" + width.ToString("0.##", CultureInfo.InvariantCulture)
                + "*" + height.ToString("0.##", CultureInfo.InvariantCulture);
            grids = millimetres / mmPerGrid;
            return grids > 0 && !double.IsNaN(grids) && !double.IsInfinity(grids);
        }

        public static string ExtractBridgeSpec(string s)
        {
            return TryExtractBridgeLabel(s, 250.0, out string spec, out _) ? spec : null;
        }

        /// <summary>
        /// 线管规格：完整文字以 ⌀/Ø/Φ + 直径 + 线管 开头，统一返回“⌀直径线管”。
        /// </summary>
        public static string ExtractConduitSpec(string s)
        {
            var m = Regex.Match((s ?? "").Trim(),
                @"^(?:[⌀ØΦ]\s*([0-9]+(?:\.[0-9]+)?)\s*线管|线管\s*([0-9]+(?:\.[0-9]+)?))",
                RegexOptions.IgnoreCase);
            if (!m.Success) return null;
            string diameter = m.Groups[1].Success
                ? m.Groups[1].Value : m.Groups[2].Value;
            return "⌀" + diameter + "线管";
        }

        /// <summary>
        /// 线管长度：完整格式“⌀20线管 2000mm”，返回毫米数。
        /// 长度段要求结尾为 0（10 的倍数），与电缆、桥架的长度格式约定一致；
        /// 管径不受该约束。
        /// </summary>
        public static double? ExtractConduitLength(string s)
        {
            var m = Regex.Match((s ?? "").Trim(),
                @"^(?:[⌀ØΦ]\s*[0-9]+(?:\.[0-9]+)?\s*线管|线管\s*[0-9]+(?:\.[0-9]+)?)\s*([0-9]+0)\s*mm$",
                RegexOptions.IgnoreCase);
            if (m.Success)
                return double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            return null;
        }
    }
}
