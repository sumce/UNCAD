using System;
using System.Linq;
using UNCAD.Core.QuickLine;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class PlantAxisLayoutTests
    {
        [Theory]
        [InlineData("1/A", "5/A", 38400, 0)]
        [InlineData("61/A", "65/A", 38400, 0)]
        [InlineData("5/A", "61/A", 268800, 0)]
        [InlineData("1/A", "65/A", 345600, 0)]
        [InlineData("6/A", "4/A", -14400, 0)]
        [InlineData("60/A", "62/A", 14400, 0)]
        [InlineData("42/G", "43/G", 4800, 0)]
        [InlineData("43/H", "43/J", 0, 4800)]
        [InlineData("43/P", "43/N", 0, -4800)]
        [InlineData("43/Y", "43/AA", 0, 4800)]
        [InlineData("43/A", "43/AC", 0, 120000)]
        [InlineData("43/AH", "43/AJ", 0, 4800)]
        public void GridMeasuresCentreToCentre(string from, string to, double numeric, double letter)
        {
            var grid = QuickLineAxisGridPlanner.Plan(to, from);
            Assert.Empty(grid.Diagnostics);
            Assert.Equal(numeric, grid.NumericMarks.Last().OffsetMillimetres);
            Assert.Equal(letter, grid.AlphabeticMarks.Last().OffsetMillimetres);
        }

        [Theory]
        [InlineData("43/i")]
        [InlineData("43/O")]
        [InlineData("43/Z")]
        [InlineData("43/AZ")]
        public void UnknownWorkbookMarkIsNeverRenumbered(string text)
        {
            Assert.False(QuickLineAxisGridPlanner.TryParseAxis(text, out _));
            Assert.False(QuickLineAxisSpan.TryParse(text, out _));
            var grid = QuickLineAxisGridPlanner.Plan("43/H", text);
            Assert.Contains(grid.Diagnostics, x => x.Contains(text));
            Assert.Single(grid.AlphabeticMarks);
            Assert.DoesNotContain("Δ", QuickLineAxisSpan.Describe(text, "43/H"));
        }

        [Fact]
        public void SummaryReportsActualSpansInEachDirection()
        {
            Assert.Equal(1L, QuickLineAxisSpan.ComputeBays("43/H", "43/J"));
            Assert.Contains("Δ1 跨 × 4.8m ≈ 4.8m", QuickLineAxisSpan.Describe("43/H", "43/J"));
            Assert.Contains("Δ4 跨 × 9.6m ≈ 38.4m", QuickLineAxisSpan.Describe("61/A", "65/A"));
            string both = QuickLineAxisSpan.Describe("4/Y", "6/AB");
            Assert.Contains("数字轴", both);
            Assert.Contains("14.4m", both);
            Assert.Contains("字母轴", both);
            Assert.Contains("9.6m", both);
            Assert.DoesNotContain("2 跨 × 4.8m ≈ 14.4m", both);
            Assert.Contains("345.6m", QuickLineAxisSpan.Describe("1", "65"));
        }
    }
}
