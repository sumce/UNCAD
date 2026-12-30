using System;
using System.Linq;
using UNCAD.Core.QuickLine;
using Xunit;
using Mark = UNCAD.Core.QuickLine.ProportionalLabelPlanner.Mark;

namespace UNCAD.Tests
{
    public sealed class ProportionalLabelPlannerTests
    {
        [Fact]
        public void OrdersByProjection_ButComputesCutsByCumulativeValue()
        {
            var marks = new[] { new Mark(818, 19, 700), new Mark(86, 19, 1800), new Mark(440, 19, 4000) };
            var parts = ProportionalLabelPlanner.Plan(1000, marks, 1);
            Assert.Equal(new[] { 1, 2, 0 }, parts.Select(part => part.Index));
            Assert.Equal(1800.0 / 6500, parts[0].EndFraction, 12);
            Assert.Equal(5800.0 / 6500, parts[1].EndFraction, 12);
            Assert.Equal(1, parts[2].EndFraction);
            var reverse = marks.Select(m => new Mark(1000 - m.Position, m.Height, m.Millimetres)).ToArray();
            var reversed = ProportionalLabelPlanner.Plan(1000, reverse, 1);
            Assert.Equal(new[] { 0, 2, 1 }, reversed.Select(part => part.Index));
            Assert.Equal(1 - parts[1].EndFraction, reversed[0].EndFraction, 12);
            Assert.Equal(1 - parts[0].EndFraction, reversed[1].EndFraction, 12);
        }

        [Fact]
        public void RepeatedAndDecimalValuesAreNotDeduplicated()
        {
            var marks = new[] { new Mark(10, 5, 1.25), new Mark(40, 5, 1.25),
                new Mark(65, 5, 2.5), new Mark(90, 5, 5) };
            var parts = ProportionalLabelPlanner.Plan(100, marks, 1);
            Assert.Equal(new[] { 0.125, 0.25, 0.5, 1.0 }, parts.Select(part => part.EndFraction));
        }

        [Theory]
        [InlineData(500, 0)]
        [InlineData(500, -20)]
        [InlineData(500, double.NaN)]
        [InlineData(500, double.PositiveInfinity)]
        [InlineData(500, 0.01)]
        [InlineData(215, 300)]
        [InlineData(200, 300)]
        [InlineData(1010, 300)]
        public void RejectsWholeGroupWhenOneMarkIsInvalidOverlappingOrTooShort(double position, double mm)
        {
            var first = new Mark(200, 20, 1500);
            Assert.Empty(ProportionalLabelPlanner.Plan(1000, new[] { first }, 1));
            var marks = new[] { first, new Mark(position, 20, mm), new Mark(800, 20, 400) };
            Assert.Empty(ProportionalLabelPlanner.Plan(1000, marks, 1));
        }

        [Theory]
        [InlineData(-1, 1, 0, false)]
        [InlineData(0, 1, 0, false)]
        [InlineData(1000, 1, 0, false)]
        [InlineData(50, -40, 180, true)]
        [InlineData(900, 35, -5, true)]
        [InlineData(500, -41, 0, false)]
        [InlineData(500, 1, 15, false)]
        [InlineData(500, 1, double.NaN, false)]
        public void OnlyNearbyInteriorParallelTextCanSplit(double along, double offset, double degrees, bool expected)
        {
            Assert.Equal(expected, ProportionalLabelPlanner.TryProject(along, offset, 1000,
                0.3, 0.3 + degrees * Math.PI / 180, 20, 100, out _));
        }
    }
}
