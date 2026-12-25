using UNCAD.Core.Trace;
using UNCAD.Infra;
using Xunit;

namespace UNCAD.Tests
{
    public class ReviewSettingsTests
    {
        [Theory]
        [InlineData("UNC_TRACE_DELTA_MM", ConfigKeys.TraceDeltaMm)]
        [InlineData("UNC_TRACE_CHECK_ROUTES", ConfigKeys.TraceCheckRoutes)]
        [InlineData("UNC_LOCATE_CORNERS", ConfigKeys.LocateCorners)]
        [InlineData("UNC_TRACE_PADDING", ConfigKeys.TracePadding)]
        [InlineData("UNC_WORK_PADDING", ConfigKeys.WorkPadding)]
        [InlineData("UNC_SEARCH_PADDING", ConfigKeys.SearchPadding)]
        public void PersistentSettingNames(string expected, string name) => Assert.Equal(expected, name);

        [Fact]
        public void DefaultsAndInvalidNumbersAreSafe()
        {
            var options = new TraceOptions(double.NaN, paddingPercent: double.PositiveInfinity);
            var settings = new ReviewSettings(options, 0, 601);
            Assert.Equal(1, options.DeltaMm);
            Assert.True(options.ShowMarkers);
            Assert.True(options.CheckRoutes);
            Assert.Equal(1.4, options.Padding, 5);
            Assert.Equal(1.22, settings.WorkZoom, 5);
            Assert.Equal(3, settings.SearchZoom);
            Assert.Equal(1, new TraceOptions(100001).DeltaMm);
        }

        [Fact]
        public void BoundsAndOptOutAreRespected()
        {
            var trace = new TraceOptions(100000, false, false, 200);
            var settings = new ReviewSettings(trace, 150, 600);
            Assert.False(trace.CheckRoutes);
            Assert.False(trace.ShowMarkers);
            Assert.Equal(100000, trace.DeltaMm);
            Assert.Equal(3, trace.Padding);
            Assert.Equal(2.5, settings.WorkZoom);
            Assert.Equal(7, settings.SearchZoom);
            var small = new ReviewSettings(new TraceOptions(paddingPercent: 5), 5, 5);
            Assert.Equal(1.05, small.WorkZoom);
            Assert.Equal(1.05, small.SearchZoom);
            Assert.Equal(1.05, small.Trace.Padding);
        }
    }
}
