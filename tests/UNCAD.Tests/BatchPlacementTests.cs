using UNCAD.Core.QuickLine;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class BatchPlacementTests
    {
        [Fact]
        public void SharedGridRespectsSpecialPitchSurveyOffsetAndBusFloor()
        {
            var location = UpstreamLocationTests.Match();
            var model = UpstreamLocationTests.Model(location, 0, 2700);
            var g = QuickLineOrbitPreviewEnvelope.Build(model);
            var p = g.BatchPlacement;
            Assert.NotNull(p);
            Assert.True(p.Precise);
            Assert.Equal(4 * 9600 + 3 * 4800, p.NumberMm - model.AxisLayout.Numbers.Position(1), 5);
            Assert.Equal(model.AxisLayout.Letters.Position(6), p.LetterMm, 5);
            double dx = g.UpstreamEndpoint.X - g.GridAnchor.X, dy = g.UpstreamEndpoint.Y - g.GridAnchor.Y;
            Assert.Equal(1800, (g.NumericAxisIsX ? dx : dy) * (p.IncreasingNumbers ? 1 : -1), 5);
            Assert.Equal(-1000, (g.NumericAxisIsX ? dy : dx) * (p.IncreasingLetters ? 1 : -1), 5);
            Assert.Equal(model.Floors.UpstreamGround.Value + 4900, p.ElevationShift + g.UpstreamEndpoint.Z, 5);
        }

        [Fact]
        public void AxesWithoutSurveyAreMarkedAsEstimatesAndMissingLevelsStaySeparate()
        {
            var model = UpstreamLocationTests.Model(null,0,2700);
            Assert.False(QuickLineOrbitPreviewEnvelope.Build(model).BatchPlacement.Precise);
            var noLevels = new QuickLineOrbitPreviewModel(model.Segments, "", new string[0], "8/F", "8/F",
                model.UpstreamEndpoint, model.DownstreamEndpoint, directionResolved:true);
            Assert.Null(QuickLineOrbitPreviewEnvelope.Build(noLevels).BatchPlacement);
        }
    }
}
