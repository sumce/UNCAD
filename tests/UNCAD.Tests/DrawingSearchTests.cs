using System;
using System.Linq;
using System.Threading;
using UNCAD.Core.Search;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>搜索内容、排序、定位游标及后台取消行为，不依赖 AutoCAD 或 WPF。</summary>
    public sealed class DrawingSearchTests
    {
        private static SearchItem Item(string value, SearchField kind = SearchField.Text)
            => new SearchItem(kind, value, "E-LIGHT", "标记", "1A");

        [Theory]
        [InlineData(null, "")]
        [InlineData(" \t　", "")]
        [InlineData("  A ", "A")]
        [InlineData(" A \r\n  B\t ", "A B")]
        [InlineData("A   B C", "A B C")]
        [InlineData("M６０１　主电源", "M６０１ 主电源")]
        public void Display_CollapsesWhitespaceAndKeepsCopyValue(string raw, string expected)
        {
            var item = Item(raw);
            Assert.Equal(expected, item.Display);
            Assert.Equal(raw ?? "", item.Value);
            Assert.Empty(DrawingSearch.Find(new[] { item }, " \r\n"));
        }

        [Fact]
        public void MultiKeyword_MatchesOneFieldInAnyOrder_AndPreservesOffsets()
        {
            var items = new[] { Item("电源"), Item("M603"), Item("电源\r\nＡ区 Ｍ６０３ 柜") };
            SearchHit hit = Assert.Single(DrawingSearch.Find(items, "m603  电源"));
            Assert.Equal(2, hit.Index);
            Assert.Equal("Ｍ６０３", hit.Item.Display.Substring(hit.Start, hit.Length));
            Assert.Empty(DrawingSearch.Find(items, "m603 E-LIGHT"));
            Assert.Empty(DrawingSearch.Find(items, "标记"));
            Assert.Empty(DrawingSearch.Find(items, "m603  电源", whole: true));
        }

        [Fact]
        public void MultiKeyword_PrefersLaterPhraseButKeepsOverlappingAndReorderedWords()
        {
            var items = new[] { Item("M1 备用 Ｍ１ 主电源"), Item("主电源 M1"), Item("M1 主电源"), Item("M1") };
            var hits = DrawingSearch.Find(items, "m1 主电源");
            Assert.Equal(new[] { 2, 0, 1 }, hits.Select(h => h.Index));
            Assert.Equal("Ｍ１ 主电源", hits[1].Item.Display.Substring(hits[1].Start, hits[1].Length));
            Assert.Equal("M1", hits[2].Item.Display.Substring(hits[2].Start, hits[2].Length));
            // 两个词可命中同一段文字，不能按整句总长排除较短的图面内容。
            Assert.Equal(2, Assert.Single(DrawingSearch.Find(new[] { Item("M1") }, "M1 M")).Length);
        }

        [Fact]
        public void WholeValueAndCase_AreIndependent()
        {
            var items = new[] { Item("M6010"), Item("Ｍ６０１"), Item("m601"), Item(" m601\t设备 ") };
            Assert.Equal(4, DrawingSearch.Find(items, "m601").Count);
            Assert.Equal(2, DrawingSearch.Find(items, "m601", whole: true).Count);
            Assert.Equal(2, DrawingSearch.Find(items, "m601", matchCase: true).Count);
            Assert.Equal(2, Assert.Single(DrawingSearch.Find(items, "m601", whole: true, matchCase: true)).Index);
            Assert.Equal(3, Assert.Single(DrawingSearch.Find(items, "m601  设备", whole: true)).Index);
        }

        [Fact]
        public void CadSymbols_AreLiteralAndUnitsAreDistinct()
        {
            var items = new[] { Item("100*200"), Item("100x200"), Item("?+[]"), Item("mm²"), Item("mm2") };
            Assert.Equal(0, Assert.Single(DrawingSearch.Find(items, "100*200")).Index);
            Assert.Equal(2, Assert.Single(DrawingSearch.Find(items, "?+[]")).Index);
            Assert.Equal(4, Assert.Single(DrawingSearch.Find(items, "mm2")).Index);
        }

        [Fact]
        public void Ordering_PrefersContentAndStableOccurrencesBeforeNamesAndLayers()
        {
            var items = new[] { Item("M1", SearchField.Layer), Item("PM1"), Item("M1", SearchField.Block),
                Item("M1-1", SearchField.Attribute), Item("M1", SearchField.Cell), Item("M1", SearchField.Annotation) };
            Assert.Equal(new[] { 4, 5, 3, 1, 2, 0 }, DrawingSearch.Find(items, "m1").Select(h => h.Index));
            foreach (SearchField kind in Enum.GetValues(typeof(SearchField)))
            {
                if (kind != SearchField.Any)
                    Assert.Equal(kind, Assert.Single(DrawingSearch.Find(items, "M1", kind)).Item.Field);
            }
        }

        [Theory]
        [InlineData(0, -1, -1, false, -1)]
        [InlineData(1, 0, 0, false, 0)]
        [InlineData(3, -1, -1, true, 2)]
        [InlineData(3, -1, -1, false, 0)]
        [InlineData(3, 1, 0, false, 1)]
        [InlineData(3, 2, 2, false, 0)]
        [InlineData(3, 0, 0, true, 2)]
        public void Navigation_RespectsSelectionAndWraps(int count, int selected, int located,
            bool previous, int expected)
            => Assert.Equal(expected, DrawingSearch.Navigate(count, selected, located, previous));

        [Fact]
        public void LargeDrawing_PreservesAllTargetsAndHonorsCancellation()
        {
            var item = Item("0", SearchField.Layer);
            var entries = Enumerable.Repeat(item, 100001).ToArray();
            var results = DrawingSearch.Find(entries, "0");
            Assert.Equal(entries.Length, results.Count);
            Assert.Equal(100000, results.Last().Index);
            Assert.Throws<OperationCanceledException>(() =>
                DrawingSearch.Find(entries, "X", cancellation: new CancellationToken(true)));
        }
    }
}
