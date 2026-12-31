using System;
using System.Collections.Generic;
using System.Threading;

namespace UNCAD.Core.Search
{
    /// <summary>从表格复制的编号清单，按输入顺序逐项整条匹配。一次遍历图内快照。</summary>
    internal sealed class SearchList
    {
        private static readonly char[] Separators = { '\r', '\n', '\t' };
        private SearchList(SearchField field, bool matchCase)
        {
            Field = field;
            MatchCase = matchCase;
        }

        internal SearchField Field { get; }
        internal bool MatchCase { get; }
        internal int Count { get; private set; }
        internal int Repeated { get; private set; }
        internal int Found => Count - Missing.Count;
        internal List<string> Missing { get; } = new List<string>();
        internal List<SearchHit> Hits { get; } = new List<SearchHit>();

        // 正常全类型查询仍可直接粘贴。范围受限时，说明跟随清单传递。
        internal string MissingText(bool selection, int objects, int skipped, string limits,
            bool pickCancelled, string fieldLabel, out bool qualified)
        {
            qualified = selection || objects == 0 || skipped > 0 || !string.IsNullOrEmpty(limits)
                || pickCancelled || Field != SearchField.Any || MatchCase;
            string values = string.Join(Environment.NewLine, Missing);
            if (!qualified || Missing.Count == 0) return values;

            string scope = selection ? "选区（未检索选区外）" : "当前空间";
            if (pickCancelled) scope = "已取消选择，沿用原范围 · " + scope;
            string header = $"[XSEARCH] {scope} · {objects:N0} 个对象 · 仅可见内容 · {fieldLabel} · 整条匹配"
                + (MatchCase ? " · 区分大小写" : "")
                + (skipped > 0 ? $" · 跳过 {skipped:N0} 项" : "")
                + (string.IsNullOrEmpty(limits) ? "" : " · 未检索：" + limits);
            return header + Environment.NewLine + "以下仅在上述范围内未找到，不能证明图纸中不存在。"
                + Environment.NewLine + values;
        }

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
            var result = new SearchList(field, matchCase);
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
                else result.Hits.AddRange(groups[i]);
            }
            return result;
        }
    }
}
