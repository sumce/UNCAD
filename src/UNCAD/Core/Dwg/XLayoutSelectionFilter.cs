using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using UNCAD.Core.Text;

namespace UNCAD.Core.Dwg
{
    /// <summary>XLAYOUT 筛选词组合语义。</summary>
    public enum XLayoutFilterMode
    {
        /// <summary>任一正向词命中即保留（默认 OR，兼容历史调用与粘贴列表）。</summary>
        AnyTerm = 0,
        /// <summary>所有正向词必须同时命中（跨字段 AND 缩小范围）。</summary>
        AllTerms = 1,
        /// <summary>智能组合：同类机台词/区间词取 OR，其余条件交叉取 AND，排除词始终生效。</summary>
        Smart = 2
    }

    /// <summary>
    /// XLAYOUT 排版前的机台/回路筛选表达式。
    ///
    /// 支持分隔符：空格、换行、半角/全角逗号、分号、顿号或竖线。
    /// 支持语法：
    /// - **区间词** <c>M603-M612</c> / <c>M603~M612</c>：同字母前缀+数字区间精确边界命中；
    /// - **通配符** <c>MS*</c> / <c>*651</c> / <c>M6?1</c> / <c>*插座*</c>：支持前后及中间通配，逐字段匹配；
    /// - **引号精确词** <c>"M651"</c>：强制整段精确匹配；
    /// - **必含词** <c>+电脑</c>：在任何模式下都必须满足；
    /// - **排除词** <c>!MS*</c> / <c>！M651</c>：命中则隐藏（完整机台号仅精确排除本机台）；
    /// - **完整机台号自动精确化**：传入 knownMachineIds 时，完整机台号不再按子串误捞双胞胎。
    /// </summary>
    public static class XLayoutSelectionFilter
    {
        private static readonly char[] Separators =
        {
            ' ', '\t', '\r', '\n', ',', '，', ';', '；', '、', '|'
        };

        /// <summary>区间词允许展开的最大编号数（防 "M1-M999999" 之类病态输入）。</summary>
        private const int MaxRangeExpansion = 500;

        private static readonly ConcurrentDictionary<string, Regex> WildcardCache =
            new ConcurrentDictionary<string, Regex>(StringComparer.OrdinalIgnoreCase);

        /// <summary>把筛选框文本拆成关键词（去空、去首尾空白；保留双引号整段词）。</summary>
        public static IReadOnlyList<string> SplitTerms(string text)
            => (text ?? "")
                .Split(Separators, StringSplitOptions.RemoveEmptyEntries)
                .Select(term => term.Trim())
                .Where(term => term.Length > 0)
                .ToArray();

        /// <summary>机台ID 是否命中关键词。</summary>
        public static bool MatchesMachine(string machineId, IReadOnlyList<string> terms)
            => MatchesMachine(machineId, terms, null);

        public static bool MatchesMachine(string machineId, IReadOnlyList<string> terms,
            IReadOnlyList<string> knownMachineIds)
            => MatchesMachine(machineId, terms, knownMachineIds, XLayoutFilterMode.AnyTerm);

        public static bool MatchesMachine(string machineId, IReadOnlyList<string> terms,
            IReadOnlyList<string> knownMachineIds, XLayoutFilterMode mode)
        {
            ParsedTerms parsed = ParseTerms(terms, knownMachineIds);
            string[] fields = { machineId ?? "" };
            if (AnyTermMatches(fields, parsed.Exclusions, parsed.KnownKeys, machineOnlyOnExact: true))
                return false;
            if (!AllTermsMatch(fields, parsed.Required, parsed.KnownKeys))
                return false;
            return EvaluatePositive(fields, parsed, mode, singleMachineTarget: true);
        }

        /// <summary>回路是否命中关键词（机台ID、回路名称与上游编号逐字段独立匹配）。</summary>
        public static bool MatchesCircuit(string machineId, string deviceName,
            IReadOnlyList<string> terms)
            => MatchesCircuit(machineId, deviceName, terms, null);

        public static bool MatchesCircuit(string machineId, string deviceName,
            IReadOnlyList<string> terms, IReadOnlyList<string> knownMachineIds)
            => MatchesCircuit(machineId, deviceName, "", terms, knownMachineIds);

        /// <summary>D-057：上游编号参与匹配（逐字段匹配 + 兼容默认 OR 语义）。</summary>
        public static bool MatchesCircuit(string machineId, string deviceName,
            string upstreamId, IReadOnlyList<string> terms,
            IReadOnlyList<string> knownMachineIds)
            => MatchesCircuit(machineId, deviceName, upstreamId, terms,
                knownMachineIds, XLayoutFilterMode.AnyTerm);

        /// <summary>支持指定组合模式（AnyTerm / AllTerms / Smart）的回路筛选入口。</summary>
        public static bool MatchesCircuit(string machineId, string deviceName,
            string upstreamId, IReadOnlyList<string> terms,
            IReadOnlyList<string> knownMachineIds, XLayoutFilterMode mode)
        {
            ParsedTerms parsed = ParseTerms(terms, knownMachineIds);
            string[] fields = { machineId ?? "", deviceName ?? "", upstreamId ?? "" };

            // 1. 排除词一票否决（对已知完整机台号仅精确排除该机台，不误伤 PSPM651 等双胞胎）。
            if (AnyTermMatches(fields, parsed.Exclusions, parsed.KnownKeys, machineOnlyOnExact: true))
                return false;

            // 2. "+必含词" 在任意模式下均须同时满足。
            if (!AllTermsMatch(fields, parsed.Required, parsed.KnownKeys))
                return false;

            // 3. 普通正向词按 mode 判定。
            return EvaluatePositive(fields, parsed, mode, singleMachineTarget: false);
        }

        public static bool MatchesCircuit(string machineId, string deviceName, string filterText)
            => MatchesCircuit(machineId, deviceName, SplitTerms(filterText));

        /// <summary>单值匹配（主要供历史单字段/测试调用）。</summary>
        public static bool MatchesAny(string value, IReadOnlyList<string> terms)
        {
            if (terms == null || terms.Count == 0) return true;
            ParsedTerms parsed = ParseTerms(terms, null);
            string[] fields = { value ?? "" };
            if (AnyTermMatches(fields, parsed.Exclusions, parsed.KnownKeys, machineOnlyOnExact: false))
                return false;
            if (!AllTermsMatch(fields, parsed.Required, parsed.KnownKeys))
                return false;
            return EvaluatePositive(fields, parsed, XLayoutFilterMode.AnyTerm, singleMachineTarget: false);
        }

        private static bool EvaluatePositive(string[] fields, ParsedTerms parsed,
            XLayoutFilterMode mode, bool singleMachineTarget)
        {
            if (parsed.Positive.Count == 0) return true;
            if (mode == XLayoutFilterMode.AnyTerm)
                return AnyTermMatches(fields, parsed.Positive, parsed.KnownKeys, machineOnlyOnExact: true);
            if (mode == XLayoutFilterMode.AllTerms)
                return AllTermsMatch(fields, parsed.Positive, parsed.KnownKeys);

            // Smart 模式：已知机台词 / 区间词 / 仅机台命中的通配词归入机台组（内部 OR）；
            // 其余词归入限定条件组（内部 AND）；两组之间取 AND。
            if (parsed.MachineScoped.Count > 0)
            {
                bool machineGroupHit = AnyTermMatches(fields, parsed.MachineScoped,
                    parsed.KnownKeys, machineOnlyOnExact: true,
                    preferMachineFieldForRanges: true);
                if (!machineGroupHit) return false;
            }
            if (parsed.Qualifiers.Count > 0)
                return AllTermsMatch(fields, parsed.Qualifiers, parsed.KnownKeys);
            return true;
        }

        private static bool AnyTermMatches(string[] fields, List<string> terms,
            HashSet<string> knownKeys, bool machineOnlyOnExact,
            bool preferMachineFieldForRanges = false)
        {
            for (int i = 0; i < terms.Count; i++)
            {
                if (TermMatchesAnyField(fields, terms[i], knownKeys,
                    machineOnlyOnExact, preferMachineFieldForRanges))
                    return true;
            }
            return false;
        }

        private static bool AllTermsMatch(string[] fields, List<string> terms,
            HashSet<string> knownKeys)
        {
            for (int i = 0; i < terms.Count; i++)
            {
                if (!TermMatchesAnyField(fields, terms[i], knownKeys,
                    machineOnlyOnExact: true, preferMachineFieldForRanges: false))
                    return false;
            }
            return true;
        }

        private static bool TermMatchesAnyField(string[] fields, string term,
            HashSet<string> knownKeys, bool machineOnlyOnExact,
            bool preferMachineFieldForRanges)
        {
            if (string.IsNullOrWhiteSpace(term)) return false;
            string trimmed = term.Trim();

            // 引号精确匹配："M651" / “M651”
            if (TryUnquote(trimmed, out string exactInner))
            {
                for (int i = 0; i < fields.Length; i++)
                {
                    string raw = (fields[i] ?? "").Trim();
                    if (raw.Length > 0 && (string.Equals(raw, exactInner, StringComparison.OrdinalIgnoreCase)
                        || IdentityTextNormalizer.Equals(raw, exactInner)))
                        return true;
                }
                return false;
            }

            // 完整机台号精确语义（无通配符）
            bool isWildcard = HasWildcard(trimmed);
            bool isExactKnownMachine = !isWildcard && knownKeys != null
                && knownKeys.Contains(IdentityTextNormalizer.Key(trimmed));
            if (isExactKnownMachine && machineOnlyOnExact)
            {
                string machineField = fields.Length > 0 ? fields[0] : "";
                return IdentityTextNormalizer.Equals(trimmed, machineField);
            }

            // 区间词 M603-M612
            if (TryParseRange(trimmed, out string prefix, out int start, out int count))
            {
                int limit = preferMachineFieldForRanges && fields.Length > 0 ? 1 : fields.Length;
                for (int i = 0; i < limit; i++)
                {
                    if (FieldMatchesRange(fields[i], prefix, start, count))
                        return true;
                }
                return false;
            }

            // 逐字段独立匹配（不再把多字段去空格拼接造成 PUMP* 失效或跨界误命中）
            for (int i = 0; i < fields.Length; i++)
            {
                if (TermMatchesSingleField(fields[i], trimmed, isWildcard))
                    return true;
            }
            return false;
        }

        private static bool TermMatchesSingleField(string rawField, string term, bool isWildcard)
        {
            if (string.IsNullOrWhiteSpace(rawField)) return false;
            string raw = rawField.Trim();
            string normField = IdentityTextNormalizer.Key(raw);

            if (isWildcard)
                return WildcardMatches(raw, normField, term);

            string normTerm = IdentityTextNormalizer.Key(term);
            if (raw.IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return normTerm.Length > 0
                && normField.IndexOf(normTerm, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool WildcardMatches(string rawField, string normField, string pattern)
        {
            // 纯 * 视作无效通配（防止 "*" 空前缀误放行一切，保持历史行为）。
            if (pattern.All(ch => ch == '*' || ch == '?')) return false;

            Regex rawRegex = WildcardCache.GetOrAdd("raw:" + pattern, BuildWildcardRegex(pattern));
            if (rawRegex.IsMatch(rawField)) return true;

            // 若含中文标点/连字符差异，再在归一化键上尝试匹配（保留通配符 * 与 ?）。
            string normPattern = NormalizeWildcardPattern(pattern);
            if (normPattern.Length == 0 || normPattern.All(ch => ch == '*' || ch == '?')) return false;
            Regex normRegex = WildcardCache.GetOrAdd("norm:" + normPattern, BuildWildcardRegex(normPattern));
            return normRegex.IsMatch(normField);
        }

        private static Regex BuildWildcardRegex(string glob)
        {
            string escaped = Regex.Escape(glob)
                .Replace(@"\*", ".*")
                .Replace(@"\?", ".");
            return new Regex("^" + escaped + "$",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        }

        private static string NormalizeWildcardPattern(string pattern)
        {
            var sb = new System.Text.StringBuilder(pattern.Length);
            foreach (char ch in pattern)
            {
                if (ch == '*' || ch == '?') sb.Append(ch);
                else sb.Append(IdentityTextNormalizer.Key(ch.ToString()));
            }
            return sb.ToString();
        }

        private static bool FieldMatchesRange(string rawField, string prefix, int start, int count)
        {
            if (string.IsNullOrWhiteSpace(rawField)) return false;
            string raw = rawField.Trim().ToLowerInvariant();
            if (RangeTokenMatches(raw, prefix, start, count)) return true;
            // 若机台号/设备名中有下划线或连字符（如 M-605），只在无连字符后缀的数字被误拆前再用归一化兜底
            if (raw.IndexOf('-') < 0)
            {
                string norm = IdentityTextNormalizer.Key(raw);
                if (norm.Length > 0 && RangeTokenMatches(norm, prefix, start, count))
                    return true;
            }
            return false;
        }

        private static ParsedTerms ParseTerms(IReadOnlyList<string> terms,
            IReadOnlyList<string> knownMachineIds)
        {
            HashSet<string> knownKeys = null;
            if (knownMachineIds != null)
            {
                knownKeys = new HashSet<string>(
                    knownMachineIds.Where(id => !string.IsNullOrWhiteSpace(id))
                        .Select(IdentityTextNormalizer.Key),
                    StringComparer.OrdinalIgnoreCase);
            }

            var exclusions = new List<string>();
            var required = new List<string>();
            var positive = new List<string>();
            var machineScoped = new List<string>();
            var qualifiers = new List<string>();

            if (terms != null)
            {
                for (int i = 0; i < terms.Count; i++)
                {
                    string raw = (terms[i] ?? "").Trim();
                    if (raw.Length == 0) continue;
                    if (raw[0] == '!' || raw[0] == '！')
                    {
                        string inner = raw.Substring(1).Trim();
                        if (inner.Length > 0) exclusions.Add(inner);
                        continue;
                    }
                    if (raw[0] == '+')
                    {
                        string inner = raw.Substring(1).Trim();
                        if (inner.Length > 0) required.Add(inner);
                        continue;
                    }
                    positive.Add(raw);
                    if (IsMachineScopedTerm(raw, knownMachineIds, knownKeys))
                        machineScoped.Add(raw);
                    else
                        qualifiers.Add(raw);
                }
            }

            return new ParsedTerms(knownKeys, exclusions, required, positive,
                machineScoped, qualifiers);
        }

        private static bool IsMachineScopedTerm(string term, IReadOnlyList<string> knownMachineIds,
            HashSet<string> knownKeys)
        {
            if (knownKeys != null && !HasWildcard(term)
                && knownKeys.Contains(IdentityTextNormalizer.Key(term)))
                return true;
            if (TryParseRange(term, out _, out _, out _))
                return true;
            if (HasWildcard(term) && knownMachineIds != null
                && knownMachineIds.Any(id => TermMatchesSingleField(id, term, true)))
                return true;
            return false;
        }

        private static bool HasWildcard(string term)
            => term.IndexOf('*') >= 0 || term.IndexOf('?') >= 0;

        private static bool TryUnquote(string term, out string inner)
        {
            inner = "";
            if (term.Length < 3) return false;
            char first = term[0];
            char last = term[term.Length - 1];
            bool quoted = (first == '"' && last == '"')
                || (first == '“' && (last == '”' || last == '"'));
            if (!quoted) return false;
            inner = term.Substring(1, term.Length - 2).Trim();
            return inner.Length > 0;
        }

        private sealed class ParsedTerms
        {
            public ParsedTerms(HashSet<string> knownKeys, List<string> exclusions,
                List<string> required, List<string> positive,
                List<string> machineScoped, List<string> qualifiers)
            {
                KnownKeys = knownKeys;
                Exclusions = exclusions;
                Required = required;
                Positive = positive;
                MachineScoped = machineScoped;
                Qualifiers = qualifiers;
            }

            public HashSet<string> KnownKeys { get; }
            public List<string> Exclusions { get; }
            public List<string> Required { get; }
            public List<string> Positive { get; }
            public List<string> MachineScoped { get; }
            public List<string> Qualifiers { get; }
        }

        /// <summary>区间词命中：在文本里找"前缀+完整数字串"的词元，数字落在区间内即命中。</summary>
        private static bool RangeTokenMatches(string text, string prefix,
            int start, int count)
        {
            int end = start + count;
            int searchFrom = 0;
            while (searchFrom <= text.Length)
            {
                int digitStart;
                if (prefix.Length == 0)
                {
                    digitStart = IndexOfDigit(text, searchFrom);
                    if (digitStart < 0) return false;
                }
                else
                {
                    int occurrence = text.IndexOf(prefix, searchFrom,
                        StringComparison.OrdinalIgnoreCase);
                    if (occurrence < 0) return false;
                    digitStart = occurrence + prefix.Length;
                }
                int digitEnd = digitStart;
                while (digitEnd < text.Length && char.IsDigit(text[digitEnd])) digitEnd++;
                if (digitEnd > digitStart
                    && int.TryParse(text.Substring(digitStart, digitEnd - digitStart),
                        NumberStyles.None, CultureInfo.InvariantCulture, out int value)
                    && value >= start && value < end)
                    return true;
                searchFrom = digitStart + 1;
            }
            return false;
        }

        private static int IndexOfDigit(string text, int from)
        {
            for (int index = from; index < text.Length; index++)
                if (char.IsDigit(text[index])) return index;
            return -1;
        }

        /// <summary>解析区间词：形如 M603-M612 / M603~M612 / 603-612。</summary>
        private static bool TryParseRange(string term, out string prefix,
            out int start, out int count)
        {
            prefix = "";
            start = 0;
            count = 0;
            if (string.IsNullOrEmpty(term)) return false;
            int separator = term.LastIndexOf('-');
            if (separator < 0) separator = term.LastIndexOf('~');
            if (separator < 0) separator = term.LastIndexOf('－');
            if (separator <= 0 || separator >= term.Length - 1) return false;
            string left = term.Substring(0, separator);
            string right = term.Substring(separator + 1);
            if (!TryParseAlphaNumeric(left, out string leftPrefix, out int leftNumber)
                || !TryParseAlphaNumeric(right, out string rightPrefix, out int rightNumber))
                return false;
            if (!string.Equals(leftPrefix, rightPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            if (rightNumber < leftNumber
                || rightNumber - leftNumber + 1 > MaxRangeExpansion)
                return false;
            prefix = leftPrefix;
            start = leftNumber;
            count = rightNumber - leftNumber + 1;
            return true;
        }

        /// <summary>解析"字母前缀+结尾数字"（字母可空，数字非溢出）。</summary>
        private static bool TryParseAlphaNumeric(string token, out string prefix,
            out int number)
        {
            prefix = "";
            number = 0;
            if (string.IsNullOrEmpty(token)) return false;
            int index = 0;
            while (index < token.Length && char.IsLetter(token[index])) index++;
            prefix = token.Substring(0, index);
            string digits = token.Substring(index);
            if (digits.Length == 0 || digits.Length > 9
                || !int.TryParse(digits, NumberStyles.None,
                    CultureInfo.InvariantCulture, out number))
                return false;
            return true;
        }
    }
}