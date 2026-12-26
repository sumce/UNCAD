using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;

namespace UNCAD.Core.Search
{
    /// <summary>同一对象可以提供多个独立的可定位字段，Any 仅用于查询。</summary>
    internal enum SearchField { Any, Text, Attribute, Cell, Annotation, Block, Layer }

    /// <summary>一次读图生成的纯文本快照。保留原值供复制，不把 CAD 对象带到后台线程。</summary>
    internal sealed class SearchItem
    {
        internal SearchItem(SearchField field, string value, string layer, string source, string handle)
        {
            Field = field;
            Value = value ?? "";
            Layer = layer ?? "";
            Source = source ?? "";
            Handle = handle ?? "";
            Display = SingleLine(Value);
            Key = FoldWidth(Display);
        }

        public SearchField Field { get; }
        public string Value { get; }
        public string Layer { get; }
        public string Source { get; }
        public string Handle { get; }
        public string Display { get; }
        internal string Key { get; }

        // 多行文字、表格换行和全角空格在结果列表占一个空格，连续空白不影响整条匹配。
        internal static string SingleLine(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            StringBuilder output = null;
            bool space = true;
            for (int i = 0; i < text.Length; i++)
            {
                char ch = text[i];
                bool white = char.IsWhiteSpace(ch);
                if (white && (space || ch != ' ' || i == text.Length - 1))
                    output ??= new StringBuilder(text.Length).Append(text, 0, i);
                if (!white || !space) output?.Append(white ? ' ' : ch);
                space = white;
            }
            if (output == null) return text;
            if (space && output.Length > 0) output.Length--;
            return output.ToString();
        }

        // 仅映射全角 ASCII，保留 mm² 等单位，也让高亮范围与原始显示字符一一对应。
        internal static string FoldWidth(string value)
        {
            char[] result = null;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] < '\uff01' || value[i] > '\uff5e') continue;
                result ??= value.ToCharArray();
                result[i] = (char)(value[i] - 0xfee0);
            }
            return result == null ? value : new string(result);
        }
    }

    /// <summary>命中位置只对产生它的快照有效。相同文字位于不同图元或单元格时逐条保留。</summary>
    internal readonly struct SearchHit
    {
        internal SearchHit(int index, SearchItem item, int start, int length)
        {
            Index = index;
            Item = item;
            Start = start;
            Length = length;
        }

        internal int Index { get; }
        public SearchItem Item { get; }
        public int Start { get; }
        public int Length { get; }
    }

    /// <summary>按字段匹配绘图内容，不拼接跨对象的关键词，不把规格中的 *、? 等识别成模式。</summary>
    internal static class DrawingSearch
    {
        internal static IReadOnlyList<SearchHit> Find(IReadOnlyList<SearchItem> items,
            string input, SearchField field = SearchField.Any, bool whole = false,
            bool matchCase = false, CancellationToken cancellation = default)
        {
            string query = SearchItem.FoldWidth(SearchItem.SingleLine(input));
            if (query.Length == 0) return Array.Empty<SearchHit>();

            string[] words = query.Split(' ');
            StringComparison comparison = matchCase
                ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            // 稳定分组，避免大图上按每一项排序。同名块和「0」图层不能淹没真正的文字。
            var content = new List<SearchHit>();
            var prefixes = new List<SearchHit>();
            var partial = new List<SearchHit>();
            var blocks = new List<SearchHit>();
            var layers = new List<SearchHit>();
            for (int i = 0; i < items.Count; i++)
            {
                if ((i & 255) == 0) cancellation.ThrowIfCancellationRequested();
                SearchItem item = items[i];
                if (field != SearchField.Any && field != item.Field) continue;
                string key = item.Key;
                bool exact = key.Length == query.Length && string.Equals(key, query, comparison);
                if (whole && !exact) continue;

                int start = 0, length = query.Length;
                if (!exact)
                {
                    // 首词是必要条件。先排除不含首词的字段，避免每次输入都在整张图上查两遍。
                    if (key.Length < words[0].Length) continue;
                    start = key.IndexOf(words[0], comparison);
                    if (start < 0) continue;
                    if (words.Length > 1)
                    {
                        // 后面出现的完整短语优先于更早的单独首词。分散命中时仍按首词高亮。
                        int phrase = key.Length - start >= query.Length ? key.IndexOf(query, start, comparison) : -1;
                        if (phrase >= 0) start = phrase;
                        else
                        {
                            if (!HasRemainingWords(key, words, comparison)) continue;
                            length = words[0].Length;
                        }
                    }
                }

                var hit = new SearchHit(i, item, start, length);
                if (field == SearchField.Any && item.Field == SearchField.Layer) layers.Add(hit);
                else if (field == SearchField.Any && item.Field == SearchField.Block) blocks.Add(hit);
                else if (exact) content.Add(hit);
                else if (start == 0) prefixes.Add(hit);
                else partial.Add(hit);
            }

            content = AppendGroup(content, prefixes);
            content = AppendGroup(content, partial);
            content = AppendGroup(content, blocks);
            return AppendGroup(content, layers);
        }

        // 普通搜索和清单都按组稳定拼接。直接接管首个非空组，避免复制数万条相同图层的命中。
        internal static List<SearchHit> AppendGroup(List<SearchHit> hits, List<SearchHit> group)
        {
            if (hits.Count == 0) return group;
            hits.AddRange(group);
            return hits;
        }

        private static bool HasRemainingWords(string key, string[] words, StringComparison comparison)
        {
            for (int i = 1; i < words.Length; i++)
                if (key.IndexOf(words[i], comparison) < 0) return false;
            return true;
        }

        // 先定位手动选定的结果，继续按回车才前进。尚未选择时允许从末条逆向开始。
        internal static int Navigate(int count, int selected, int located, bool previous)
        {
            if (count <= 0) return -1;
            if (selected < 0 || selected >= count) return previous ? count - 1 : 0;
            if (selected != located) return selected;
            return previous ? (selected == 0 ? count - 1 : selected - 1) : (selected + 1) % count;
        }
    }
}
