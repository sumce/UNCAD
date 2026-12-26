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
        public void LeadingMissAndRepeatedHits_KeepListOrderWithoutRankingByField()
        {
            var items = new[] { Item("M2"), Item("M1", SearchField.Layer), Item("Ｍ１", SearchField.Block), Item("m2") };
            var result = SearchList.Find(items, "M0\tm1\nM3\nM2\tＭ１", SearchField.Any, false);
            Assert.Equal(new[] { "M0", "M3" }, result.Missing);
            Assert.Equal(1, result.Repeated);
            Assert.Equal(new[] { 1, 2, 0, 3 }, result.Hits.Select(hit => hit.Index));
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
