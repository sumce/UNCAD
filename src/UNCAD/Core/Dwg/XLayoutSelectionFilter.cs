using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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

        /// <summary>保留中英文成对引号里的空格、标点及前缀，未闭合的引号不吞掉后续筛选词。</summary>
        public static IReadOnlyList<string> SplitTerms(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Array.Empty<string>();
            var terms = new List<string>();
            int start = 0;
            for (int i = 0; i <= text.Length; i++)
            {
                if (i < text.Length && (text[i] == '"' || text[i] == '“')
                    && (i == start || (i == start + 1 && "!！+".IndexOf(text[start]) >= 0)))
                {
                    int end = text.IndexOf(text[i] == '“' ? '”' : '"', i + 1);
                    if (end >= 0 && (end == text.Length - 1
                        || Array.IndexOf(Separators, text[end + 1]) >= 0))
                    {
                        i = end;
                        continue;
                    }
                }
                if (i < text.Length && Array.IndexOf(Separators, text[i]) < 0) continue;
                string term = text.Substring(start, i - start).Trim();
                if (term.Length > 0) terms.Add(term);
                start = i + 1;
            }
            return terms;
        }

        /// <summary>机台ID 是否命中关键词。</summary>
        public static bool MatchesMachine(string machineId, IReadOnlyList<string> terms)
            => MatchesMachine(machineId, terms, null);

        public static bool MatchesMachine(string machineId, IReadOnlyList<string> terms,
            IReadOnlyList<string> knownMachineIds)
            => MatchesMachine(machineId, terms, knownMachineIds, XLayoutFilterMode.AnyTerm);

        public static bool MatchesMachine(string machineId, IReadOnlyList<string> terms,
            IReadOnlyList<string> knownMachineIds, XLayoutFilterMode mode)
        {
            return new ParsedTerms(terms, knownMachineIds, mode).Matches(machineId);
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
            return new ParsedTerms(terms, knownMachineIds, mode)
                .Matches(machineId, deviceName, upstreamId);
        }

        /// <summary>批量筛选入口。只为本次查询解析和分类一次，不跨查询缓存用户输入。</summary>
        internal static Func<string, string, string, bool> PrepareCircuitFilter(
            IReadOnlyList<string> terms, IReadOnlyList<string> knownMachineIds,
            XLayoutFilterMode mode)
        {
            if (terms == null || terms.Count == 0) return (_, __, ___) => true;
            var parsed = new ParsedTerms(terms, knownMachineIds, mode);
            return (machine, device, upstream) => parsed.Matches(machine, device, upstream);
        }

        public static bool MatchesCircuit(string machineId, string deviceName, string filterText)
            => MatchesCircuit(machineId, deviceName, SplitTerms(filterText));

        /// <summary>单值匹配（主要供历史单字段/测试调用）。</summary>
        public static bool MatchesAny(string value, IReadOnlyList<string> terms)
            => new ParsedTerms(terms, null, XLayoutFilterMode.AnyTerm).Matches(value);

        private sealed class ParsedTerms
        {
            private readonly List<Term> _excluded = new List<Term>();
            private readonly List<Term> _required = new List<Term>();
            private readonly List<Term> _alternatives = new List<Term>();
            private readonly XLayoutFilterMode _mode;

            internal ParsedTerms(IReadOnlyList<string> terms,
                IReadOnlyList<string> knownMachineIds, XLayoutFilterMode mode)
            {
                _mode = mode;
                if (terms == null || terms.Count == 0) return;
                var keys = new HashSet<string>((knownMachineIds ?? Array.Empty<string>())
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .Select(IdentityTextNormalizer.Key), StringComparer.OrdinalIgnoreCase);
                foreach (string value in terms)
                {
                    string raw = (value ?? "").Trim();
                    if (raw.Length == 0) continue;
                    bool exclude = raw[0] == '!' || raw[0] == '！';
                    bool required = raw[0] == '+';
                    if (exclude || required) raw = raw.Substring(1).Trim();
                    if (raw.Length == 0) continue;
                    var term = new Term(raw, keys);
                    // 智能组合只对已知机台、区间、能匹配机台的通配词取并集。
                    // 其余普通词与 +必含均逐一满足，排除词始终优先。
                    if (exclude) _excluded.Add(term);
                    else if (required || mode == XLayoutFilterMode.AllTerms
                        || (mode == XLayoutFilterMode.Smart && !term.IsMachineTerm(knownMachineIds)))
                        _required.Add(term);
                    else _alternatives.Add(term);
                }
            }

            internal bool Matches(params string[] fields)
            {
                foreach (Term term in _excluded)
                    if (term.Matches(fields, false)) return false;
                foreach (Term term in _required)
                    if (!term.Matches(fields, false)) return false;
                foreach (Term term in _alternatives)
                    if (term.Matches(fields, _mode == XLayoutFilterMode.Smart)) return true;
                return _alternatives.Count == 0;
            }
        }

        /// <summary>查询内复用已归一化的词、机台身份、区间边界和通配模式。</summary>
        private sealed class Term
        {
            private readonly string _text;
            private readonly string _key;
            private readonly bool _exact;
            private readonly bool _wildcard;
            private readonly bool _matchNothing;
            private readonly bool _knownMachine;
            private readonly string _prefix;
            private readonly int _start;
            private readonly int _count;

            internal Term(string raw, HashSet<string> knownKeys)
            {
                _exact = TryUnquote(raw, out string inner);
                _text = _exact ? inner : raw;
                _key = IdentityTextNormalizer.Key(_text);
                if (_exact) return;
                _wildcard = _text.IndexOf('*') >= 0 || _text.IndexOf('?') >= 0;
                if (_wildcard)
                {
                    // 纯通配符仍不命中，防止误选全部。
                    _matchNothing = _text.All(ch => ch == '*' || ch == '?');
                    return;
                }
                _knownMachine = knownKeys.Contains(_key);
                if (!_knownMachine) TryParseRange(raw, out _prefix, out _start, out _count);
            }

            internal bool IsMachineTerm(IReadOnlyList<string> knownMachineIds)
                => _knownMachine || _count > 0 || (_wildcard && knownMachineIds != null
                    && knownMachineIds.Any(MatchesField));

            internal bool Matches(string[] fields, bool machineOnlyRange)
            {
                if (_knownMachine)
                    return string.Equals(_key, IdentityTextNormalizer.Key(fields[0]),
                        StringComparison.OrdinalIgnoreCase);
                int limit = _count > 0 && machineOnlyRange ? 1 : fields.Length;
                for (int i = 0; i < limit; i++)
                    if (MatchesField(fields[i])) return true;
                return false;
            }

            private bool MatchesField(string field)
            {
                if (_matchNothing || string.IsNullOrWhiteSpace(field)) return false;
                if (_count > 0) return FieldMatchesRange(field, _prefix, _start, _count);
                string raw = field.Trim();
                if (_exact)
                    return string.Equals(IdentityTextNormalizer.Key(raw), _key,
                        StringComparison.OrdinalIgnoreCase);
                if (_wildcard)
                    return WildcardMatches(raw, _text)
                        || WildcardMatches(IdentityTextNormalizer.Key(raw), _key);
                return raw.IndexOf(_text, StringComparison.OrdinalIgnoreCase) >= 0
                    || (_key.Length > 0 && IdentityTextNormalizer.Key(raw)
                        .IndexOf(_key, StringComparison.OrdinalIgnoreCase) >= 0);
            }
        }

        // 只有 * 与 ? 两种通配符，逐字符匹配即可。记住最后一个 * 吸收的位置，
        // 失配时只需让它多吸收一个字符，不逐行编译正则，也无需常驻任意输入缓存。
        private static bool WildcardMatches(string field, string pattern)
        {
            int position = 0, token = 0, star = -1, retry = 0;
            while (position < field.Length)
            {
                if (token < pattern.Length && pattern[token] == '*')
                {
                    star = token++;
                    retry = position;
                }
                else if (token < pattern.Length && (pattern[token] == '?'
                    || char.ToUpperInvariant(pattern[token]) == char.ToUpperInvariant(field[position])))
                {
                    token++;
                    position++;
                }
                else if (star >= 0)
                {
                    token = star + 1;
                    position = ++retry;
                }
                else return false;
            }
            while (token < pattern.Length && pattern[token] == '*') token++;
            return token == pattern.Length;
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
                // 完整数字串只能试一次。无前缀范围若从下一位重试，1603 会被
                // 当成 603；溢出长串也会被截短。保留分隔符后的下一段匹配。
                searchFrom = digitEnd > digitStart ? digitEnd : digitStart + 1;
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
