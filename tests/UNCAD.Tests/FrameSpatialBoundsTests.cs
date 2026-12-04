using UNCAD.Core.Geometry;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class FrameSpatialBoundsTests
    {
        [Fact]
        public void Create_NullOrEmptyOrContainsNullBoundary_ReturnsNullToAllowFullScan()
        {
            Assert.Null(FrameSpatialBounds.Create(null));
            Assert.Null(FrameSpatialBounds.Create(new FrameRectangle[0]));
            Assert.Null(FrameSpatialBounds.Create(new[]
            {
                new FrameRectangle("f1", 0, 0, 1000, 1000),
                null
            }));
            Assert.Null(FrameSpatialBounds.Create(new[]
            {
                new FrameRectangle("bad", double.NaN, 0, 1000, 1000)
            }));
        }

        [Fact]
        public void ContainsPoint_IncludesMarginAndExcludesFarEntities()
        {
            var bounds = FrameSpatialBounds.Create(
                new[] { new FrameRectangle("f1", 10000, 20000, 30000, 40000) },
                margin: 5000);

            Assert.NotNull(bounds);
            Assert.True(bounds.ContainsPoint(15000, 25000));
            Assert.True(bounds.ContainsPoint(5000, 15000));
            Assert.True(bounds.ContainsPoint(35000, 45000));
            Assert.False(bounds.ContainsPoint(4999, 25000));
            Assert.False(bounds.ContainsPoint(20000, 45001));
            Assert.False(bounds.ContainsPoint(double.NaN, 25000));
        }

        [Fact]
        public void Intersects_CatchesLongLinesCrossingFrameAndSkipsGapBetweenSelectedFrames()
        {
            var bounds = FrameSpatialBounds.Create(
                new[]
                {
                    new FrameRectangle("f1", 0, 0, 10000, 10000),
                    new FrameRectangle("f2", 50000, 50000, 60000, 60000)
                },
                margin: 5000);

            Assert.NotNull(bounds);
            // Both endpoints outside padded box, segment passes across f1.
            Assert.True(bounds.Intersects(-20000, 5000, 30000, 5000));
            // Point or entity inside the overall box gap between f1 and f2 is rejected.
            Assert.False(bounds.ContainsPoint(25000, 25000));
            Assert.False(bounds.Intersects(20000, 20000, 30000, 30000));
            // Entity near f2 passes.
            Assert.True(bounds.Intersects(64000, 64000, 70000, 70000));
        }
    }
}
