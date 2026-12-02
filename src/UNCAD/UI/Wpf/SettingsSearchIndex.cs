using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using UNCAD.UI.Controls;

namespace UNCAD.UI
{
    /// <summary>一条可被配置中心全局搜索定位的设置项。</summary>
    internal sealed class SettingSearchEntry
    {
        internal SettingSearchEntry(int pageIndex, string pageTitle, SettingRow row)
        {
            PageIndex = pageIndex;
            PageTitle = pageTitle ?? "";
            Row = row;
            Title = row.Title ?? "";
            Description = row.Description ?? "";
            Keywords = row.Keywords ?? "";
        }

        public int PageIndex { get; }
        public string PageTitle { get; }
        public SettingRow Row { get; }
        public string Title { get; }
        public string Description { get; }
        public string Keywords { get; }
        public string DisplayLabel => "[" + PageTitle + "] " + Title;
    }

    /// <summary>
    /// 配置中心设置项索引与定位服务：自动扫描各设置页里的 SettingRow，
    /// 支持多关键词模糊检索、高亮跳转及校验失败行精准定位。
    /// </summary>
    internal sealed class SettingsSearchIndex
    {
        private readonly List<SettingSearchEntry> _entries = new List<SettingSearchEntry>();

        internal SettingsSearchIndex(object[] pages, string[] pageTitles)
        {
            if (pages == null || pageTitles == null) return;
            int count = Math.Min(pages.Length, pageTitles.Length);
            for (int pageIndex = 0; pageIndex < count; pageIndex++)
            {
                if (pages[pageIndex] is DependencyObject root)
                {
                    foreach (SettingRow row in FindLogicalRows(root))
                    {
                        if (!string.IsNullOrWhiteSpace(row.Title))
                            _entries.Add(new SettingSearchEntry(pageIndex, pageTitles[pageIndex], row));
                    }
                }
            }
        }

        internal IReadOnlyList<SettingSearchEntry> Search(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return Array.Empty<SettingSearchEntry>();
            string[] tokens = query.Trim().Split(new[] { ' ', '\t', ',', '，' },
                StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length == 0) return Array.Empty<SettingSearchEntry>();

            return _entries
                .Where(entry => tokens.All(token => Matches(entry, token)))
                .Take(12)
                .ToList();
        }

        internal void ClearHighlights()
        {
            foreach (SettingSearchEntry entry in _entries)
                entry.Row.HighlightKind = "";
        }

        internal static SettingRow FindOwnerRow(DependencyObject control)
        {
            for (DependencyObject cur = control; cur != null;
                cur = LogicalTreeHelper.GetParent(cur))
            {
                if (cur is SettingRow row) return row;
            }
            return null;
        }

        private static bool Matches(SettingSearchEntry entry, string token)
        {
            return Contains(entry.Title, token)
                || Contains(entry.PageTitle, token)
                || Contains(entry.Description, token)
                || Contains(entry.Keywords, token);
        }

        private static bool Contains(string text, string token)
            => !string.IsNullOrEmpty(text)
                && text.IndexOf(token, StringComparison.OrdinalIgnoreCase) >= 0;

        private static IEnumerable<SettingRow> FindLogicalRows(DependencyObject current)
        {
            if (current == null) yield break;
            if (current is SettingRow row)
            {
                yield return row;
                yield break;
            }
            System.Collections.IEnumerator children;
            try { children = LogicalTreeHelper.GetChildren(current).GetEnumerator(); }
            catch (Exception) { yield break; }
            while (true)
            {
                object next;
                try
                {
                    if (!children.MoveNext()) break;
                    next = children.Current;
                }
                catch (Exception) { break; }
                if (next is DependencyObject child)
                {
                    foreach (SettingRow found in FindLogicalRows(child))
                        yield return found;
                }
            }
        }
    }
}
