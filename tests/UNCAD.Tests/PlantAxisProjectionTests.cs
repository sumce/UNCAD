using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.QuickLine;
using UNCAD.Features.Unl;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class PlantAxisProjectionTests
    {
        private static QuickLineSpatialPoint P(double x, double y) => new QuickLineSpatialPoint(x, y, 0);

        private static QuickLineOrbitPreviewEnvelope Preview(string from, string to, double dx,
            double dy, PlantAxisLayout layout = null)
        {
            var up = P(0, 0);
            var bend = P(dx, 0);
            var down = P(dx, dy);
            var segments = new List<QuickLineOrbitPreviewSegment>();
            if (dx != 0) segments.Add(new QuickLineOrbitPreviewSegment(
                "x", up, bend, QuickLineSpatialAxis.X, Math.Abs(dx), true));
            if (dy != 0) segments.Add(new QuickLineOrbitPreviewSegment(
                "y", bend, down, QuickLineSpatialAxis.Y, Math.Abs(dy), true));
            return QuickLineOrbitPreviewEnvelope.Build(new QuickLineOrbitPreviewModel(
                segments, QuickLineAxisSpan.Describe(from, to, layout: layout), null,
                from, to, up, down, directionResolved: true,
                floors: PreviewFloorPlan.Plan("2F", "3F", null,
                    PreviewReferenceLevels.Parse(PreviewReferenceLevels.DefaultList)), axisLayout: layout));
        }

        [Fact]
        public void WebDeviceTargetUsesRealGridAndSkipsExcludedLetters()
        {
            var scene = Preview("4/H", "6/J", 4800, -14400);
            Assert.Equal("6/J", scene.DeviceAxis.ExpectedAxis);
            Assert.Equal("6/J", scene.DeviceAxis.NearestAxis);
            Assert.Equal(4800, scene.DeviceAxis.Target.X);
            Assert.Equal(-14400, scene.DeviceAxis.Target.Y);
            Assert.Equal(0, scene.DeviceAxis.DistanceMillimetres);
            Assert.Equal(scene.Floors.Last().Z, scene.DeviceFloorZ);
            Assert.Null(Preview("4/H", "6/I", 4800, -14400).DeviceAxis);
        }

        [Fact]
        public void NoSurveyUsesTheSameThresholdInGridAndDirectionDiagnostics()
        {
            var scene = Preview("48/V", "44/V", 0, 13200);
            Assert.Equal(1.25, scene.DeviceAxis.DeviationBays, 9);
            Assert.Empty(scene.DirectionDiagnostics);
            Assert.Null(QuickLineColumnGridPlanner.DescribeAxisMismatch(
                P(0, 0), P(0, 13200), "48/V", "44/V"));
            Assert.True(Preview("48/V", "44/V", 0, 13199).DeviceAxis.ExceedsLimit);
        }

        [Fact]
        public void U1uFloorEdgesAndColumnTicksUseTheSamePhysicalCentres()
        {
            var scene = Preview("4/H", "6/J", 4800, -14400);
            Assert.Empty(scene.DirectionDiagnostics);
            Assert.False(scene.NumericAxisIsX);
            Assert.Equal(new[] { "H", "J" }, scene.LetterLabels.Select(l => l.Text));
            Assert.Equal(new[] { "6", "5", "4" }, scene.NumericTicks.Select(t => t.Text));
            Assert.Equal(new double[] { -14400, -9600, 0 }, scene.NumericTicks.Select(t => t.Y));
            Assert.Equal(2, scene.Floors.Count);
            foreach (var slab in scene.Floors)
            {
                var marks = slab.GridLines;
                foreach (var t in scene.NumericTicks)
                {
                    Assert.Contains(marks, p => p.X == slab.MinX && p.Y == t.Y);
                    Assert.Contains(scene.AxisEdgeLabels, e => e.Text == t.Text && e.Y == t.Y);
                }
                Assert.DoesNotContain(marks, p => p.Y == -4800);
                Assert.Contains(marks, p => p.Y == 9600);
                Assert.Contains(marks, p => p.Y == -19200);
            }
            Assert.DoesNotContain(scene.AxisEdgeLabels, e => e.Text == "I");
            Assert.Contains(scene.AxisEdgeLabels, e => e.Text == "3" && e.Y == 9600);
            Assert.Contains(scene.AxisEdgeLabels, e => e.Text == "7" && e.Y == -19200);
        }

        [Fact]
        public void ReversedAndRotatedAxesKeepEachSectionAtItsOwnPitch()
        {
            var scene = Preview("62/AA", "60/Y", -14400, 4800);
            Assert.True(scene.NumericAxisIsX);
            Assert.Empty(scene.DirectionDiagnostics);
            Assert.Equal(new[] { "60", "61", "62" }, scene.NumericTicks.Select(t => t.Text));
            Assert.Equal(new double[] { -14400, -9600, 0 }, scene.NumericTicks.Select(t => t.X));
            Assert.Equal(new[] { "AA", "Y" }, scene.LetterLabels.Select(t => t.Text));
            Assert.DoesNotContain(scene.AxisEdgeLabels, e => e.Text == "Z");
        }

        [Fact]
        public void CustomIntervalsAndAlphabetSurviveModelToFloorProjection()
        {
            var edit = new AxisLayoutDraft("5000", "3900", "B", "2-3=7200;Y-AA=6m");
            Assert.True(edit.TryBuild(out var layout, out _, out string error), error);
            var scene = Preview("1/Y", "3/AA", 12000, -12200, layout);
            Assert.Empty(scene.DirectionDiagnostics);
            Assert.Equal(new[] { "Y", "Z", "AA" }, scene.LetterLabels.Select(t => t.Text));
            Assert.Equal(new double[] { 0, 6000, 12000 }, scene.LetterLabels.Select(t => t.X));
            Assert.Equal(new double[] { -12200, -5000, 0 }, scene.NumericTicks.Select(t => t.Y));
            Assert.Contains(scene.AxisEdgeLabels, e => e.Text == "AC" && e.X == 15900);
            Assert.Contains(scene.AxisEdgeLabels, e => e.Text == "4" && e.Y == -17200);
        }

        [Fact]
        public void UnknownLetterKeepsPinTextButCreatesNoSyntheticAxis()
        {
            var scene = Preview("43/I", "43/J", 4800, 0);
            Assert.True(scene.DirectionResolved);
            Assert.Empty(scene.NumericTicks);
            Assert.Empty(scene.LetterLabels);
            Assert.Empty(scene.AxisEdgeLabels);
            Assert.Contains(scene.DirectionDiagnostics, d => d.Contains("43/I"));
            Assert.Contains(scene.EndpointPins, p => p.Text.Contains("43/I"));
        }

        [Fact]
        public void NearPitchTransitionTheNarrowSideStaysInsideItsHalfBay()
        {
            // 5→6 两端向外分别可借 4.8 m 和 2.4 m。多出的 6 m 不能简单对分。
            var scene = Preview("5/A", "6/A", 0, -10800);
            Assert.Empty(scene.DirectionDiagnostics);
            var five = scene.NumericTicks.Single(t => t.Text == "5");
            var six = scene.NumericTicks.Single(t => t.Text == "6");
            Assert.Equal(4800, five.Y - six.Y);
            Assert.InRange(Math.Abs(five.Y), 0, 4800);
            Assert.InRange(Math.Abs(six.Y + 10800), 0, 2400);
            Assert.Equal(-4000, five.Y);
            Assert.Equal(-8800, six.Y);
            // 反向读取和反向线路也不能借错一侧的跨距。
            var reverse = Preview("6/A", "5/A", 0, 10800);
            Assert.Empty(reverse.DirectionDiagnostics);
            Assert.Equal(2000, reverse.NumericTicks.Single(t => t.Text == "6").Y);
        }

        [Fact]
        public void MismatchNamesTheRealMixedDistanceWithoutFakingAnAveragePitch()
        {
            string warning = QuickLineColumnGridPlanner.DescribeAxisMismatch(
                P(0, 0), P(0, -36000), "4/H", "6/H");
            Assert.Contains("2 跨", warning);
            Assert.Contains("14.4 m", warning);
            Assert.Contains("36 m", warning);
            Assert.Contains("21.6 m", warning);
            Assert.DoesNotContain("每跨", warning);
            Assert.Null(QuickLineColumnGridPlanner.DescribeAxisMismatch(
                P(0, 0), P(0, -38400), "1/H", "5/H"));
        }

        [Fact]
        public void NoBlockFallbackUsesRealSpacingAndDoesNotInferFromLineOrder()
        {
            var endpoints = new[]
            {
                new QuickLineRouteDirectionEndpoint("device", P(4800, -38400)),
                new QuickLineRouteDirectionEndpoint("panel", P(0, 0))
            };
            QuickLineRouteDirection Resolve(string from, string to) =>
                QuickLineRouteDirectionPlanner.Resolve(endpoints, null, null, false, false, from, to);
            var result = Resolve("1/H", "5/J");
            Assert.True(result.IsResolved);
            Assert.Equal("panel", result.UpstreamNodeId);
            Assert.Equal("device", result.DownstreamNodeId);
            Assert.False(Resolve("1/I", "5/J").IsResolved);
            Assert.False(Resolve("5/H", "9/J").IsResolved);
            var anchored = QuickLineRouteDirectionPlanner.Resolve(endpoints, "panel", "device",
                true, true, "5/H", "9/J");
            Assert.True(anchored.IsResolved);
            Assert.Contains(anchored.Diagnostics, d => d.Contains("不匹配"));
        }

        [Fact]
        public void U13dMixedFramesMarkersAndOriginAgreeWithPlanInAnySelectionOrder()
        {
            var frames = new[]
            {
                new QuickLineAxisPlacementInput("last", "65/AC", "61/Y"),
                new QuickLineAxisPlacementInput("first", "5/H", "1/A"),
                new QuickLineAxisPlacementInput("bad", "7/I", "67/A")
            };
            var grid = QuickLineAxisGridPlanner.PlanCombined(frames);
            foreach (var ordered in new[] { frames.AsEnumerable(), frames.Reverse() })
            {
                var places = QuickLineAxisPlacementPlanner.Plan(ordered);
                var last = places.Single(p => p.Id == "last");
                Assert.Equal(345600, last.OffsetXMillimetres);
                Assert.Equal(120000, last.OffsetYMillimetres);
                Assert.Equal(grid.NumericMarks.Single(m => m.Label == "65").OffsetMillimetres,
                    last.OffsetXMillimetres);
                Assert.Equal(grid.AlphabeticMarks.Single(m => m.Label == "AC").OffsetMillimetres,
                    last.OffsetYMillimetres);
                var invalid = places.Single(p => p.Id == "bad");
                Assert.False(invalid.Resolved);
                Assert.True(invalid.OffsetXMillimetres > grid.NumericMarks.Last().OffsetMillimetres);
            }
        }

        [Fact]
        public void FallbackMarkersUseTheLayoutOwnedByTheFrame()
        {
            var draft = new AxisLayoutDraft("5000", "3900", "", "1-5=7m;Y-AA=6000");
            Assert.True(draft.TryBuild(out var layout, out _, out string error), error);
            var grid = QuickLineAxisGridPlanner.Plan("5/Z", "1/Y", layout: layout);
            var markers = QuickLine3dPreviewFeature.BuildDirectionMarkers("a", "a", "a",
                grid, 12, 55);
            Assert.Equal(2, markers.Count);
            var panel = (Dictionary<string, object>)markers.Last();
            var coordinates = (Dictionary<string, object>)panel["position"];
            Assert.Equal(28012d, coordinates["x"]);
            Assert.Equal(6055d, coordinates["y"]);
        }
    }
}
