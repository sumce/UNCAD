using System;
using System.Collections.Generic;
using System.Threading;

namespace UNCAD.Core.Search
{
    /// <summary>从表格复制的编号清单，按输入顺序逐项整条匹配。一次遍历图内快照。</summary>
    internal sealed class SearchList
    {
        private static readonly char[] Separators = { '\r', '\n', '\t' };
        private SearchList() { }
        internal int Count { get; private set; }
        internal int Repeated { get; private set; }
        internal int Found => Count - Missing.Count;
        internal List<string> Missing { get; } = new List<string>();
        internal List<SearchHit> Hits { get; private set; } = new List<SearchHit>();

        internal static bool IsList(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            int separator = text.Trim().IndexOfAny(Separators);
            return separator > 0;
        }

        internal static SearchList Find(IReadOnlyList<SearchItem> items, string input, SearchField field,
            bool matchCase, CancellationToken cancellation = default)
        {
            cancellation.ThrowIfCancellationRequested();
            var result = new SearchList();
            var positions = new Dictionary<string, int>(matchCase
                ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
            var originals = new List<string>();
            foreach (string cell in (input ?? "").Split(Separators, StringSplitOptions.RemoveEmptyEntries))
            {
                cancellation.ThrowIfCancellationRequested();
                string key = SearchItem.FoldWidth(SearchItem.SingleLine(cell));
                if (key.Length == 0) continue;
                if (positions.ContainsKey(key)) { result.Repeated++; continue; }
                positions.Add(key, originals.Count);
                originals.Add(cell.Trim());
            }
            result.Count = positions.Count;
            if (result.Count == 0) return result;

            var groups = new List<SearchHit>[result.Count];
            for (int i = 0; i < items.Count; i++)
            {
                if ((i & 255) == 0) cancellation.ThrowIfCancellationRequested();
                var item = items[i];
                if (field != SearchField.Any && field != item.Field) continue;
                if (positions.TryGetValue(item.Key, out int pos))
                    (groups[pos] ??= new List<SearchHit>()).Add(new SearchHit(i, item, 0, item.Key.Length));
            }
            for (int i = 0; i < groups.Length; ++i)
            {
                if ((i & 255) == 0) cancellation.ThrowIfCancellationRequested();
                if (groups[i] == null) result.Missing.Add(originals[i]);
                else result.Hits = DrawingSearch.AppendGroup(result.Hits, groups[i]);
            }
            return result;
        }
    }
}
