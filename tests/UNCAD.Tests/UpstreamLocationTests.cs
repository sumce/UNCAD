using System;
using System.Linq;
using UNCAD.Core.Excel;
using UNCAD.Core.QuickLine;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class UpstreamLocationTests
    {
        [Theory]
        [InlineData("  １n-1Ab1a-pp-02 34（化学实验室）", false, "1N-1AB1A-PP-02")]
        [InlineData("1N-1AB1A-PP-02 31-33(8/F)", false, "1N-1AB1A-PP-02")]
        [InlineData("2U-UPS-95D1-PP-03 34-36（42/AC）", false, "2U-UPS95D1-PP-03")]
        [InlineData("2U-UPS-95D1-2000A 0125（40/S）", true, "2U-UPS95D1-125")]
        [InlineData("2U-UPS-95D1", true, null)]
        [InlineData("2U-UPS-95D1-125(另有 2U-UPS-95D1-126)", true, null)]
        [InlineData("原派点3U-UPS98D1-PP-01(21/N)", false, null)]
        [InlineData("2N-11A1A-83(8/F)", true, "2N-11A1A-83")]
        [InlineData("2N-11A1A-PP-03((8/F)", false, "2N-11A1A-PP-03")]
        [InlineData("2N-11A1A-17(改至 2N-11A1A-18)", true, null)]
        [InlineData("2N-11A1A-PP-03(另有 2N-11A1A-PP-04)", false, null)]
        [InlineData("2N-11A1A-1600A-83", true, "2N-11A1A-83")]
        [InlineData("2N-11A1A-2000A 083 (8/F)", true, "2N-11A1A-83")]
        [InlineData("2N-11A1A -83 （8/F）", true, "2N-11A1A-83")]
        [InlineData("2N-11A1A(8/F)", true, null)]
        [InlineData("2N-11A1A-(8/F)", true, null)]
        [InlineData("2N-11A1A-2000A", true, null)]
        [InlineData("2N-11A1A-11/13", true, null)]
        [InlineData("2N-11A1A-11-13", true, null)]
        [InlineData("2N-11A1A-17(8/F) / 2N-11A1A-19", true, null)]
        [InlineData("2N-11A1A-PP-03", true, null)]
        [InlineData("2N-11A1A-PP-03 或 2N-11A1A-PP-04", false, null)]
        [InlineData("2N-11A1A-00", true, null)]
        [InlineData("", false, null)]
        [InlineData(null, true, null)]
        public void ExactIdsStripOnlyRecognisedSuffixes(string text, bool port, string expected)
            => Assert.Equal(expected, UpstreamLocation.LookupKey(text, port));

        internal static UpstreamLocation Match(bool port = true, string floor = "2F",
            double? bl = 4.9, string evidence = "本线轮廓", double x = 1800, double y = -1000,
            string axis = "8/F", string inputAxis = "8/F", string type = null)
        {
            string id = port ? "2N-11A1A-83" : "1N-11B1A-PP-02";
            var machine = new MachineRow
            {
                Next = type ?? (port ? "母线插接口" : "I-Line盘"), Fr = id + "(8/F)",
                PanelFloor = floor, DeviceFloor = "3F", UpstreamAxis = inputAxis
            };
            var hit = UpstreamLocation.Resolve(machine, PlantAxisLayout.Default, key =>
                key != id ? null : new UpstreamPositionRow
                {
                    Key = key, Reference = port ? "UP011" : "U111", IsPort = port, Floor = 2,
                    Axis = axis, X = x, Y = y, BlMetres = port ? bl : null, Row = 111,
                    Evidence = port ? evidence : "柜心", Note = port ? "编号共用 · 盘线未确认" : "柱位 1F/8"
                });
            Assert.Equal(inputAxis, machine.UpstreamAxis);
            Assert.Equal(floor, machine.PanelFloor);
            Assert.Equal(id + "(8/F)", machine.Fr);
            return hit;
        }

        [Fact]
        public void SurveyedCabinetIgnoresApproximateWorkbookAxisAndFloor()
        {
            var hit = Match(false, "１Ｆ", inputAxis: "18/F", type: "i line 盘");
            Assert.True(hit.CanAnchor);
            Assert.Empty(hit.Warning);
            Assert.Equal(2, hit.Floor);
            Assert.Equal("8/F", hit.Axis);
            Assert.Contains("2F 8/F", hit.Caption);
            Assert.Contains("柜心", hit.Caption);
            Assert.Contains("右 1800 mm", hit.Caption);
            Assert.Contains("下 1000 mm", hit.Caption);
            Assert.Contains("U111", hit.Details);
            Assert.Null(hit.BlMillimetres);
        }

        [Theory]
        [InlineData("1F", "1F 28/Z")]
        [InlineData("2F/3F", "２Ｆ 8f")]
        [InlineData("", "化学实验室")]
        [InlineData("-", "-")]
        [InlineData(null, null)]
        public void PlugGroundAndAxisComeFromTheSameSurveyRow(string floor, string inputAxis)
        {
            var hit = Match(floor: floor, inputAxis: inputAxis);
            Assert.True(hit.CanAnchor);
            Assert.Equal(2, hit.Floor);
            Assert.Equal("8/F", hit.Axis);
            Assert.Equal(4900d, hit.BlMillimetres);
            Assert.Equal(1800, hit.NumberOffset);
            Assert.Equal(-1000, hit.LetterOffset);
            Assert.Empty(hit.Warning);
        }

        [Fact]
        public void FloorIdentityAndGeometryHaveSeparateChecks()
        {
            Assert.Null(Match(type: "插座盘"));
            Assert.Null(Match(type: "其他盘"));
            Assert.Null(Match(type: "母线"));
            var invalidSurvey = UpstreamLocation.Resolve(new MachineRow { Next = "I-Line盘",
                Fr = "1N-11B1A-PP-02", PanelFloor = "2F" }, PlantAxisLayout.Default,
                key => new UpstreamPositionRow { Key = key, Floor = 0, Axis = "8/F" });
            Assert.False(invalidSurvey.CanAnchor);
            Assert.Null(invalidSurvey.Floor);
            Assert.Contains("定位表缺少有效楼层", invalidSurvey.Warning);
            var textOnly = Match(floor: "1F", evidence: "仅文字");
            Assert.False(textOnly.CanAnchor);
            Assert.Null(textOnly.Floor);
            Assert.Null(textOnly.Axis);
            Assert.Null(textOnly.BlMillimetres);
            Assert.False(Match(evidence: "多套轮廓待核").CanAnchor);
            Assert.False(Match(evidence: "").CanAnchor);
            Assert.True(Match(evidence: "本线短边").CanAnchor);
            Assert.Contains("口位参考", Match(evidence: "图面轮廓").Caption);
            Assert.False(Match(axis: "8/I").CanAnchor);
            Assert.False(Match(x: 3100, axis: "5/F").CanAnchor);
            Assert.True(Match(x: -3100, axis: "5/F").CanAnchor);
            Assert.False(Match(x: double.NaN).CanAnchor);
            var missing = Match(bl: null);
            Assert.True(missing.CanAnchor);
            Assert.Null(missing.BlMillimetres);
            Assert.Contains("仅定位平面", missing.Warning);
            Assert.Contains("盘线未确认", missing.Details);
            var unknown = UpstreamLocation.Resolve(new MachineRow { Next = "母线插接口",
                Fr = "1N-11A1A-1", PanelFloor = "2F" }, PlantAxisLayout.Default, _ => null);
            Assert.False(unknown.CanAnchor);
            Assert.Null(unknown.Floor);
            Assert.Contains("未收录", unknown.Warning);
        }

        private static QuickLineSpatialPoint Point(double x, double y, double z = 0)
            => new QuickLineSpatialPoint(x, y, z);

        private static QuickLineColumnGrid Grid(UpstreamLocation position, double dx, double dy,
            string down = "9/G", bool resolved = true)
        {
            var upPoint = Point(0, 0);
            var downPoint = Point(dx, dy);
            var segment = new QuickLineOrbitPreviewSegment("a", upPoint, downPoint,
                QuickLineSpatialAxis.X, 5000, true);
            return QuickLineColumnGridPlanner.Plan(new[] { segment }, "8/F", down,
                upPoint, downPoint, resolved, location: position);
        }

        [Fact]
        public void SurveyedPointIsFixed_NoResidualRedistribution_AndMissingDeviceStillHasGrid()
        {
            var grid = Grid(Match(), 6000, -4000);
            Assert.False(grid.NumericAxisIsX);
            Assert.Equal(1000, grid.GridAnchor.X);
            Assert.Equal(1800, grid.GridAnchor.Y);
            Assert.Equal(-3000, grid.NumericTicks.Single(t => t.Number == 9).Position);
            Assert.Equal(5800, grid.LetterLabels.Single(t => t.Letter == "G").Position);
            Assert.Empty(grid.Diagnostics);
            var single = Grid(Match(), 6000, -4000, null);
            Assert.Equal(grid.GridAnchor, single.GridAnchor);
            Assert.NotEmpty(single.NumericTicks);
            Assert.NotEmpty(single.LetterLabels);
            Assert.Empty(single.Diagnostics);
            var unresolved = Grid(Match(), 6000, -4000, resolved: false);
            Assert.Empty(unresolved.NumericTicks);
            Assert.False(unresolved.DirectionResolved);
            Assert.Equal(grid.GridAnchor,
                Grid(Match(floor: "1F"), 6000, -4000).GridAnchor);
            Assert.Equal(Grid(null, 6000, -4000).GridAnchor,
                Grid(Match(evidence: "仅文字"), 6000, -4000).GridAnchor);
        }

        [Fact]
        public void RotatedView_OnlyWhenDefaultCannotFit_BothOffsetsFollowTheirAxis()
        {
            var grid = Grid(Match(), 3000, -5800);
            Assert.True(grid.NumericAxisIsX);
            Assert.Equal(-1800, grid.GridAnchor.X);
            Assert.Equal(-1000, grid.GridAnchor.Y);
            Assert.Equal(3000, grid.DeviceAxis.Target.X);
            Assert.Equal(-5800, grid.DeviceAxis.Target.Y);
            Assert.Equal(0, grid.DeviceAxis.DeviationBays);
            Assert.Empty(grid.Diagnostics);
            Assert.True(grid.NumbersIncreaseWithAxis);
            Assert.False(grid.LettersIncreaseWithAxis);
        }

        [Fact]
        public void DeviceWarningUsesPitchOnSideOfOffset_WithoutMovingSurveyedOrigin()
        {
            var p = Match(x: 0, y: 0, axis: "4/F");
            Assert.Empty(Grid(p, 0, -12001, "5/F").Diagnostics);
            var exact = Grid(p, 0, -15600, "5/F");
            Assert.Equal(4800, exact.DeviceAxis.NumberPitch);
            Assert.Equal(1.25, exact.DeviceAxis.DeviationBays, 9);
            Assert.Empty(exact.Diagnostics);
            var mismatch = Grid(p, 0, -15601, "5/F");
            Assert.Contains("已固定上游", Assert.Single(mismatch.Diagnostics));
            Assert.Equal(0, mismatch.GridAnchor.Y);
            Assert.Equal(-9600, mismatch.DeviceAxis.Target.Y);
            Assert.Equal("6/F", mismatch.DeviceAxis.NearestAxis);
            Assert.True(mismatch.DeviceAxis.ExceedsLimit);
            Assert.Empty(Grid(p, 0, -4700, "5/F").Diagnostics);
            var reverse = Grid(p, 0, 2400, "5/F");
            Assert.Equal(9600, reverse.DeviceAxis.NumberPitch);
            Assert.Equal(12000, reverse.DeviceAxis.DistanceMillimetres);
            Assert.Empty(reverse.Diagnostics);
            Assert.NotEmpty(Grid(p, 0, 2401, "5/F").Diagnostics);
        }

        [Fact]
        public void DeviceAxisUsesSurveyAndCombinesSignedPlanOffsets_WithoutInventingADevice()
        {
            var hit = Match(inputAxis: "60/R");
            var result = Grid(hit, 5800 + 3600, -3000 - 4800);
            Assert.Equal("9/G", result.DeviceAxis.ExpectedAxis);
            Assert.Equal(5800, result.DeviceAxis.Target.X);
            Assert.Equal(-3000, result.DeviceAxis.Target.Y);
            Assert.Equal(4800, result.DeviceAxis.NumberOffset);
            Assert.Equal(3600, result.DeviceAxis.LetterOffset);
            Assert.Equal(6000, result.DeviceAxis.DistanceMillimetres);
            Assert.Equal(1.25, result.DeviceAxis.DeviationBays, 9);
            Assert.False(result.DeviceAxis.ExceedsLimit);
            Assert.Empty(result.Diagnostics);
            Assert.True(Grid(hit, 9401, -7800).DeviceAxis.ExceedsLimit);
            Assert.Null(Grid(hit, 5800, -3000, "9").DeviceAxis);
            Assert.Null(Grid(hit, 5800, -3000, "9/I").DeviceAxis);
            Assert.Null(Grid(hit, 5800, -3000, null).DeviceAxis);
            Assert.Null(Grid(hit, 5800, -3000, resolved: false).DeviceAxis);
            Assert.Null(Grid(hit, 5800, -5400).DeviceAxis.NearestAxis);
        }

        [Fact]
        public void DirectionKeepsBlockPriorityAndUsesMeasuredOffsetWithoutBlocks()
        {
            var terminals = new[] { new QuickLineRouteDirectionEndpoint("a", Point(0, 0)),
                new QuickLineRouteDirectionEndpoint("b", Point(0, -3000)) };
            var hit = Match(x: 1800, y: 0);
            var direct = QuickLineRouteDirectionPlanner.Resolve(terminals, null, null,
                false, false, "-", "9/F", location: hit);
            Assert.Equal("a", direct.UpstreamNodeId);
            var blocks = QuickLineRouteDirectionPlanner.Resolve(terminals, "b", "a",
                true, true, "-", "9/F", location: hit);
            Assert.Equal("b", blocks.UpstreamNodeId);
            var outside = QuickLineRouteDirectionPlanner.Resolve(terminals, null, null,
                false, false, "8/F", "9/F", location: Match(x: -1800, y: 0));
            Assert.False(outside.IsResolved);
        }

        internal static QuickLineOrbitPreviewModel Model(UpstreamLocation hit,
            double upZ, double downZ, PreviewFloorPlan floors = null, bool panel = false)
        {
            var up = Point(50, 75, upZ);
            var down = Point(50, 75, downZ);
            var length = Math.Abs(downZ - upZ);
            var scene = new QuickLineIsometricScene("a", QuickLineProjectionMode.Isometric,
                new[] { new QuickLineIsometricNode("a",up), new QuickLineIsometricNode("b",down) },
                new[] { new QuickLineIsometricSegment("s","a","b",QuickLineSpatialAxis.Z,
                    Math.Sign(downZ - upZ),90,length,length,false) }, Array.Empty<string>());
            return QuickLineOrbitPreviewModel.FromScene(scene, "台账摘要", "18/F", "8/F",
                upstreamEndpoint: up, downstreamEndpoint: down, directionResolved: true,
                floors: floors ?? PreviewFloorPlan.Plan("2F","3F",null,
                    PreviewReferenceLevels.Parse(PreviewReferenceLevels.DefaultList)),
                cabinetKind: panel ? PreviewCabinetKind.ILinePanel : PreviewCabinetKind.BusPlugBox,
                location: hit);
        }

        [Theory]
        [InlineData(0, 2900, 7800)]
        [InlineData(3000, 0, 1900)]
        [InlineData(-2900, 0, 7800)]
        public void PlugHeightIsFloorRelativeAndKeepsSignedRoute(double start, double end, double target)
        {
            var model = Model(Match(), start, end);
            var envelope = QuickLineOrbitPreviewEnvelope.Build(model);
            Assert.Equal(4900, envelope.UpstreamEndpoint.Z);
            Assert.Equal(target, envelope.DownstreamEndpoint.Z);
            Assert.Equal(Math.Abs(end - start), envelope.Segments.Single().DistanceMillimetres);
            Assert.Equal(4900, envelope.Cabinet.BaseZ + envelope.Cabinet.Height / 2);
            Assert.Equal(50, envelope.Cabinet.CenterX);
            Assert.Equal(75, envelope.Cabinet.CenterY);
            Assert.Equal("8/F", envelope.EndpointPins[0].Text);
            Assert.Equal("8/F", envelope.UpstreamAxisLabel);
        }

        [Fact]
        public void RaisedUpstreamFloorAndDownwardRouteUseTheCorrectGround()
        {
            var floors = PreviewFloorPlan.Plan("2F", "1F", null,
                PreviewReferenceLevels.Parse("2F地面=8100;2F高架地板面=8700;1F地面=0"));
            Assert.Equal(8100, floors.UpstreamGround);
            var model = Model(Match(bl: 3.66), 0, -11760, floors);
            Assert.Equal(11760, model.UpstreamEndpoint.Value.Z);
            Assert.Equal(0, model.DownstreamEndpoint.Value.Z);
            Assert.Null(floors.EvaluateRise(0, -11760, 3660, true));
            string warning = floors.EvaluateRise(0, -11200, 3660, true);
            Assert.Contains("2F地面", warning);
            Assert.Contains("3.66", warning);
            Assert.DoesNotContain("高架地板面", warning);
        }

        [Fact]
        public void PanelStandsOnUpstreamFloorAndDoesNotMoveOffCentreWhenScaled()
        {
            var model = Model(Match(false), 2100, 0, panel: true);
            var envelope = QuickLineOrbitPreviewEnvelope.Build(model);
            Assert.Equal(0, envelope.Cabinet.BaseZ);
            Assert.Equal(2100, envelope.UpstreamEndpoint.Z);
            Assert.Equal(envelope.UpstreamEndpoint.X, envelope.Cabinet.CenterX);
            Assert.Equal(envelope.UpstreamEndpoint.Y, envelope.Cabinet.CenterY);
        }
    }
}
