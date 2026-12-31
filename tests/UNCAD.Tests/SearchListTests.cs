using System;
using System.Linq;
using System.Threading;
using UNCAD.Core.Search;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class SearchListTests
    {
        private static SearchItem Item(string value, SearchField field = SearchField.Attribute)
            => new SearchItem(field, value, "U_BLOCK", "机台号", "AB");

        [Fact]
        public void ExcelRangeIgnoresBlanksAndCollapsesRepeatedInputButKeepsAllMatchingObjects()
        {
            var items = new[] { Item("M603"), Item("M6030"), Item("M604"), Item("m603"), Item("两  列") };
            var result = SearchList.Find(items,
                " M604 \tＭ６０３\r\n\r\n m603  \r\n  控 制\t两 列\nM90\nＭ９０", SearchField.Any, false);
            Assert.Equal(5, result.Count);
            Assert.Equal(2, result.Repeated);
            Assert.Equal(3, result.Found);
            Assert.Equal(new[] { 2, 0, 3, 4 }, result.Hits.Select(h => h.Index));
            Assert.Equal(new[] { "控 制", "M90" }, result.Missing);
            Assert.All(result.Hits, h =>
            {
                Assert.Equal(0, h.Start);
                Assert.Equal(h.Item.Display.Length, h.Length);
            });
        }

        [Fact]
        public void CaseTypeAndEmptyScopeUseTheSameRulesForHitsAndMissingItems()
        {
            var items = new[] { Item("M603"), Item("m603", SearchField.Block) };
            var result = SearchList.Find(items, "m603\nM603", SearchField.Attribute, true);
            Assert.Equal("m603", Assert.Single(result.Missing));
            Assert.Equal(0, Assert.Single(result.Hits).Index);
            Assert.Empty(SearchList.Find(items, "m603\nM603", SearchField.Attribute, false).Missing);
            Assert.Equal(2, SearchList.Find(Array.Empty<SearchItem>(), "m603\nM603", SearchField.Any, true).Missing.Count);
            Assert.Equal(0, SearchList.Find(items, "\r \n\t", SearchField.Any, false).Count);
            Assert.False(SearchList.IsList("M603\r\n"));
            Assert.False(SearchList.IsList("M603  动力"));
            Assert.True(SearchList.IsList("项目 A\t项目 B"));
            Assert.True(SearchList.IsList("项目 A\r项目 B"));
        }

        [Fact]
        public void CompleteListRetainsPasteFormatButPartialCopyCarriesItsEvidence()
        {
            var list = SearchList.Find(new[] { Item("M1") }, "M2\nM1\nM2\nM3", SearchField.Any, false);
            string expected = "M2" + Environment.NewLine + "M3";
            Assert.Equal(expected, list.MissingText(false, 1, 0, "", false, "全部类型", out bool qualified));
            Assert.False(qualified);
            string partial = list.MissingText(false, 1, 1, "表格单元格读取失败 1 次", false, "全部类型", out qualified);
            Assert.True(qualified);
            Assert.Contains("当前空间", partial);
            Assert.Contains("跳过 1 项", partial);
            Assert.Contains("表格单元格读取失败", partial);
            Assert.Contains("不能证明", partial);
            Assert.EndsWith(Environment.NewLine + expected, partial);
        }

        [Fact]
        public void PickCancelAndNarrowQueriesCarryScopeEvenWithNoReadErrors()
        {
            var list = SearchList.Find(new[] { Item("M1") }, "m1", SearchField.Text, true);
            string text = list.MissingText(true, 1, 0, "", true, "文字", out var qualified);
            Assert.True(qualified);
            foreach (string item in new[] { "取消", "选区", "文字", "区分大小写", "可见", "未找到" })
                Assert.Contains(item, text);
            Assert.EndsWith(Environment.NewLine + "m1", text);
            var empty = SearchList.Find(Array.Empty<SearchItem>(), "A", SearchField.Any, false);
            Assert.Contains("0 个对象", empty.MissingText(false, 0, 0, "", false, "全部类型", out _));
        }

        [Fact]
        public void LargeListAndCancellationDoNotRequireOneDrawingScanPerTerm()
        {
            var items = Enumerable.Range(0, 100000).Select(i => Item("M" + i)).ToArray();
            var text = string.Join("\n", Enumerable.Range(95000, 10000).Select(i => "M" + i));
            var found = SearchList.Find(items, text, SearchField.Any, false);
            Assert.Equal(5000, found.Hits.Count);
            Assert.Equal(5000, found.Missing.Count);
            Assert.Equal(95000, found.Hits[0].Index);
            Assert.Equal("M100000", found.Missing[0]);
            Assert.Throws<OperationCanceledException>(() =>
                SearchList.Find(items, text, SearchField.Any, false, new CancellationToken(true)));
        }
    }
}
