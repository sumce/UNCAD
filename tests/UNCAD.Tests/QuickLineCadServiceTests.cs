using System.Collections.Generic;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using Xunit;

namespace UNCAD.Tests
{
    public class QuickLineCadServiceTests
    {
        [Theory]
        [InlineData("2000mm", 2000)]
        [InlineData("  1250.5 MM ", 1250.5)]
        [InlineData(".5mm", 0.5)]
        [InlineData("0mm", 0)]
        public void TryParseMillimetres_AcceptsCanonicalLabels(string value, double expected)
        {
            Assert.True(QuickLineCadService.TryParseMillimetres(value, out double actual));
            Assert.Equal(expected, actual, 8);
        }

        [Theory]
        [InlineData("2000")]
        [InlineData("length 2000mm")]
        [InlineData("2000.5.5mm")]
        public void TryParseMillimetres_RejectsNonLabels(string value)
        {
            Assert.False(QuickLineCadService.TryParseMillimetres(value, out _));
        }

        [Fact]
        public void FormatMillimetres_UsesInvariantCompactValue()
        {
            Assert.Equal("1250.5mm", QuickLineCadService.FormatMillimetres(1250.5));
            Assert.Equal("2000mm", QuickLineCadService.FormatMillimetres(2000));
        }

        [Fact]
        public void StaleLabelMatcher_RestoresOnlyUniqueNearbyPath()
        {
            var paths = new IReadOnlyList<QuickLinePoint>[]
            {
                new[] { new QuickLinePoint(0, 0), new QuickLinePoint(100, 0) },
                new[] { new QuickLinePoint(0, 40), new QuickLinePoint(100, 40) }
            };

            Assert.Equal(0, QuickLineStaleLabelMatcher.FindUniqueNearestPath(
                new QuickLinePoint(50, 3), paths, 10, 1));
        }

        [Fact]
        public void StaleLabelRecovery_IsDisabledOutsideFillScan()
        {
            Assert.Null(new QuickLineScanOptions()
                .StaleAssociationMaximumDistance);
        }

        [Fact]
        public void StaleLabelMatcher_CloserHandDrawnLineBeatsJoinedPath()
        {
            var paths = new IReadOnlyList<QuickLinePoint>[]
            {
                new[] { new QuickLinePoint(0, 15), new QuickLinePoint(50, 15),
                    new QuickLinePoint(100, 15) },
                new[] { new QuickLinePoint(0, 0), new QuickLinePoint(100, 0) }
            };
            Assert.Equal(1, QuickLineStaleLabelMatcher.FindUniqueNearestPath(
                new QuickLinePoint(50, 0), paths, 100, 1, out var tied));
            Assert.Empty(tied);
        }

        [Fact]
        public void AdjacentLabelAngleTolerance_OnlyAcceptsConfiguredDeviation()
        {
            double twelveDegrees = 12.0 * System.Math.PI / 180.0;
            Assert.False(QuickLineCadService.IsLabelAngleWithinTolerance(
                0.0, twelveDegrees, 0.18));
            Assert.True(QuickLineCadService.IsLabelAngleWithinTolerance(
                0.0, twelveDegrees, System.Math.PI / 12.0));
            Assert.True(QuickLineCadService.IsLabelAngleWithinTolerance(
                179.0 * System.Math.PI / 180.0,
                -1.0 * System.Math.PI / 180.0,
                3.0 * System.Math.PI / 180.0));
            Assert.False(QuickLineCadService.IsLabelAngleWithinTolerance(
                0.0, double.NaN, System.Math.PI / 12.0));
        }

        [Fact]
        public void StaleLabelMatcher_RejectsUnrelatedOrAmbiguousPaths()
        {
            var unrelated = new IReadOnlyList<QuickLinePoint>[]
            {
                new[] { new QuickLinePoint(0, 40), new QuickLinePoint(100, 40) }
            };
            var ambiguous = new IReadOnlyList<QuickLinePoint>[]
            {
                new[] { new QuickLinePoint(0, 0), new QuickLinePoint(100, 0) },
                new[] { new QuickLinePoint(0, 10), new QuickLinePoint(100, 10) }
            };

            Assert.Equal(-1, QuickLineStaleLabelMatcher.FindUniqueNearestPath(
                new QuickLinePoint(50, 3), unrelated, 10, 1, out var distant));
            Assert.Empty(distant);
            Assert.Equal(-1, QuickLineStaleLabelMatcher.FindUniqueNearestPath(
                new QuickLinePoint(50, 5), ambiguous, 10, 1, out var tied));
            Assert.Equal(new[] { 0, 1 }, tied);
        }

        [Fact]
        public void CopiedLabel_UsesLocalFrameButMovedExplicitTextStillHasAnOwner()
        {
            var frames = new[]
            {
                new FrameRectangle("original", 0, 0, 1000, 1000),
                new FrameRectangle("copy", 1000, 0, 2000, 1000)
            };
            int original = QuickLineLabelMatching.FrameAt(frames, 995, 100);
            int copy = QuickLineLabelMatching.FrameAt(frames, 1005, 100);
            int edge = QuickLineLabelMatching.FrameAt(frames, 1000, 100);
            int outside = QuickLineLabelMatching.FrameAt(frames, 500, -3000);
            Assert.True(QuickLineLabelMatching.CopiedToAnotherFrame(original, copy));
            Assert.False(QuickLineLabelMatching.SameFrame(original, copy));
            Assert.False(QuickLineLabelMatching.SameFrame(edge, edge));
            Assert.True(QuickLineLabelMatching.SameFrame(copy, copy));
            Assert.False(QuickLineLabelMatching.CopiedToAnotherFrame(copy, outside));
            // 只扫描复制后的框时，原线没有进入空间预筛，仍能认出原线在框外。
            Assert.True(QuickLineLabelMatching.CopiedToAnotherFrame(outside, copy));
            Assert.True(QuickLineLabelMatching.SameFrame(outside, outside));
        }

        [Fact]
        public void Ownership_RejectsTiesInEitherOrderAndAllowsCloserEvidence()
        {
            foreach (int first in new[] { 1, 2 })
            {
                var choice = new QuickLineLabelChoice<int>();
                Assert.False(choice.Unique);
                choice.Consider(first, 0.1);
                choice.Consider(3 - first, 0.1 + 1e-9);
                Assert.Equal(2, choice.Count);
                Assert.Equal(3 - first, choice.RunnerUp);
                Assert.True(choice.Ambiguous);
                Assert.False(choice.Unique);
                choice.Consider(3, 0.02);
                Assert.True(choice.Unique);
                Assert.Equal(3, choice.Value);
                Assert.Equal(first, choice.RunnerUp);
                choice.Consider(4, 0.02);
                Assert.True(choice.Ambiguous);
            }
        }

        [Theory]
        [InlineData(0.20, 0.25, 0.30, true)]
        [InlineData(0.20, 0.20, 0.30, false)]
        [InlineData(0.20, 0.25, 0.20, false)]
        [InlineData(0.00, 0.01, 0.02, false)]
        [InlineData(0.02, 0.10, 0.08, false)]
        [InlineData(0.20, 0.70, 0.22, false)]
        [InlineData(0.20, 0.22, 0.70, false)]
        public void SharedCandidate_YieldsOnlyToComparableUntiedAlternatives(double best,
            double alternative, double competitor, bool expected)
        {
            Assert.Equal(expected, QuickLineLabelMatching.CanUseExclusiveAlternative(
                best, alternative, competitor));
        }

        [Fact]
        public void HandDrawnCrossing_PrefersParallelInEitherDrawingDirection()
        {
            double angle = System.Math.PI / 6;
            double parallel = QuickLineLabelMatching.DirectionCost(angle, angle);
            double reversed = QuickLineLabelMatching.DirectionCost(angle + System.Math.PI, angle);
            double perpendicular = QuickLineLabelMatching.DirectionCost(angle + System.Math.PI / 2, angle);
            Assert.Equal(parallel, reversed, 8);
            Assert.True(perpendicular > parallel);
        }

        [Theory]
        [InlineData("2000mm", false, false, false)]
        [InlineData("2450mm", false, true, false)]
        [InlineData("2000mm", true, true, false)]
        [InlineData("2000mm", false, true, true)]
        public void DimensionObservation_OnlyFillsAnUnconfirmedLinkedPlaceholder(
            string text, bool confirmed, bool linked, bool expected)
        {
            Assert.Equal(expected, QuickLineLabelMatching.CanObserve(text, confirmed, linked));
        }
    }
}
