using System;
using System.Linq;
using Newtonsoft.Json.Linq;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Core.RouteAi;
using UNCAD.Infra;
using UNCAD.Infra.RouteAi;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class AiRouteTests
    {
        internal const string Example = @"{""version"":""uncad.route.v1"",""upstreamCertain"":true,""start"":{""x"":100,""y"":600},""cables"":[{""id"":""C1"",""end"":{""x"":100,""y"":200},""lengthMm"":3000},{""id"":""C2"",""end"":{""x"":500,""y"":431},""lengthMm"":2400},{""id"":""C3"",""end"":{""x"":700,""y"":315},""lengthMm"":2200}],""trays"":[{""widthMm"":100,""heightMm"":100,""lengthMm"":5400,""cableIds"":[""C1"",""C2""]}],""conduits"":[{""diameterMm"":25,""lengthMm"":2200,""cableIds"":[""C3""]}],""review"":[]}";

        [Fact]
        public void DrawingCellUsesAllFourEdgesAndNeverFallsBackToSheet()
        {
            var outer = new FrameRectangle("A", -100, 60, 1300, 1060);
            var edges = new[]
            {
                new FrameRectangle("", -85, 75, -85, 1045),
                new FrameRectangle("", 825, 140, 825, 1045),
                new FrameRectangle("", -85, 140, 1285, 140),
                new FrameRectangle("", -85, 1045, 1285, 1045)
            };
            var area = AiDrawingArea.Find(outer, edges);
            Assert.Equal(910, area.Width);
            Assert.Equal(905, area.Height);
            Assert.False(area.Contains(840, 600));
            Assert.False(area.Contains(150, 85));
            Assert.Null(AiDrawingArea.Find(outer, edges.Take(3)));
            Assert.Null(AiDrawingArea.Find(outer, edges.Concat(new[] { edges[1] })));
            Assert.Null(AiDrawingArea.Find(outer, new[] { new FrameRectangle("", -85,180,-85,1045) }
                .Concat(edges.Skip(1))));
        }

        [Fact]
        public void OrderedMetricModelPreservesUpstreamOneRunAndSharedHosts()
        {
            var plan = AiRoutePlan.Parse(Example);
            Assert.Empty(plan.Blockers);
            var preview = QuickLineOrbitPreviewEnvelope.Build(plan.Model);
            Assert.True(preview.DirectionResolved);
            Assert.Null(preview.BatchPlacement);
            Assert.Equal(0, preview.UpstreamEndpoint.Z);
            Assert.Equal(3000, preview.DownstreamEndpoint.Z);
            Assert.Equal(-2400, preview.DownstreamEndpoint.Y);
            Assert.Equal(2200, preview.DownstreamEndpoint.X);
            Assert.Equal(new[] { "tray", "tray", "conduit" }, preview.Segments.Select(s => s.Channel.Kind));
            Assert.Equal(5400, plan.Model.AnnotationRuns.First().LengthMillimetres);
            Assert.Equal(new[] { "C1","C2" }, plan.Model.AnnotationRuns[0].HostSegmentIds);
            var lines = AiRouteSketch.Build(plan, 10000);
            Assert.Single(lines, s => s.Run?.Tray == true && s.Text != null);
            Assert.Single(lines, s => s.Run?.Tray == false && s.Text != null);
            Assert.Equal(3, lines.Count(s => s.Run == null));
            Assert.Equal(lines[0].B, lines[1].A);
            Assert.Equal(lines[1].B, lines[2].A);
        }

        [Fact]
        public void IndependentSketchCanBeReadBackAsOneTrayAndOneConduit()
        {
            var plan = AiRoutePlan.Parse(Example);
            var lengths = AiRouteSketch.Build(plan, 81902.82)
                .Where(s => s.Run != null && s.Text != null).Select(s => s.Text).ToArray();
            Assert.Equal(new[] { "桥架100*100 5400mm", "⌀25线管 2200mm" }, lengths);
            Assert.Equal(RouteAnnotationTextKind.Tray, RouteAnnotationTextPlanner.Classify(lengths[0]));
            Assert.Equal(RouteAnnotationTextKind.Conduit, RouteAnnotationTextPlanner.Classify(lengths[1]));
            Assert.Equal(5400, RouteAnnotationTextPlanner.ParseLengthMillimetres(lengths[0]));
            Assert.Equal(2200, RouteAnnotationTextPlanner.ParseLengthMillimetres(lengths[1]));
            Assert.Equal("⌀25线管", Core.Text.TextParser.ExtractConduitSpec(lengths[1]));
            Assert.Equal(2200, Core.Text.TextParser.ExtractConduitLength(lengths[1]));
            Assert.All(lengths, text => Assert.False(QuickLineMillimeterText.TryExtractSingleCad(text, out _)));
        }

        [Fact]
        public void ReverseRenumbersHostIdsAndKeepsTheOriginalLengths()
        {
            string reversed = AiRoutePlan.Reverse(Example);
            var plan = AiRoutePlan.Parse(reversed);
            Assert.Equal(2200, plan.Cables[0].Length);
            Assert.Equal(700, plan.Cables[0].Start.X);
            Assert.Equal(new[] { "C2","C3" },plan.Model.AnnotationRuns[0].HostSegmentIds);
            Assert.Equal("C1", Assert.Single(plan.Model.AnnotationRuns[1].HostSegmentIds));
            Assert.True(JToken.DeepEquals(JObject.Parse(Example), JObject.Parse(AiRoutePlan.Reverse(reversed))));
        }

        [Theory]
        [InlineData("C3", "C1")]
        [InlineData("1000", "1001")]
        [InlineData("5400", "-1")]
        [InlineData("3000", "2.5")]
        [InlineData("C1\",\"C2", "C2\",\"C1")]
        [InlineData("C1\",\"C2", "C1\",\"C3")]
        [InlineData("C1\",\"C2", "C1\",\"C4")]
        [InlineData("C1\",\"C2", "C1\",\"C1")]
        [InlineData("C1\",\"C2", "C1\",\"C2\",\"C3")]
        [InlineData("uncad.route.v1", "unknown")]
        [InlineData("true", "\"true\"")]
        public void InvalidOrConflictingDataCannotBeDrawn(string original, string changed)
        {
            string json = original == "1000" ? Example.Replace("\"x\":700", "\"x\":" + changed)
                : Example.Replace(original,changed);
            Assert.Throws<FormatException>(() => AiRoutePlan.Parse(json));
        }

        [Fact]
        public void IncompleteMeasurementsAndUncertainUpstreamStayReviewableButNeverWritable()
        {
            var plan = AiRoutePlan.Parse(Example.Replace("true", "false").Replace("3000","null").Replace("5400","null"));
            Assert.Equal(3, plan.Blockers.Length);
            Assert.Null(plan.Model);
            Assert.Throws<InvalidOperationException>(() => AiRouteSketch.Build(plan, 100));
            Assert.Equal(0, plan.Cables[0].Length);
        }

        [Fact]
        public void RejectsAmbiguousOrOutOfContractJson()
        {
            Assert.Throws<FormatException>(() => AiRoutePlan.Parse(Example.Insert(1,"\"cmd\":\"quit\",")));
            Assert.Throws<FormatException>(() => AiRoutePlan.Parse(Example.Insert(1,"\"review\":[],")));
            Assert.Throws<FormatException>(() => AiRoutePlan.Parse(Example + "{}"));
            Assert.Throws<FormatException>(() => AiRoutePlan.Parse(new string('x',AiRouteContract.MaxJsonChars+1)));
        }

        [Theory]
        [InlineData("/")]
        [InlineData("http://bad.example")]
        [InlineData("file:///test")]
        [InlineData("https://service.example?key=x")]
        [InlineData("https://user@service.example")]
        [InlineData("https://service.example/#secret")]
        [InlineData("http://127.0.0.1.evil.example")]
        public void UnsafeAddressesAreRejected(string address)
            => Assert.Throws<FormatException>(() => AiSettings.Address(address));

        [Fact]
        public void EndpointChangesNeverReuseCredentialsOrExportThem()
        {
            Assert.Equal(AiSettings.DefaultAddress,AiSettings.Address("https://api.openai.com/v1/").AbsoluteUri);
            Assert.Equal(AiSettings.DefaultAddress,AiSettings.Address("https://api.openai.com").AbsoluteUri);
            var address = AiSettings.Address("http://127.0.0.1:18341/base");
            Assert.Equal("http://127.0.0.1:18341/base/v1/responses", address.AbsoluteUri);
            string token = AiSettings.Protect(address, "fake-local-unit-test");
            Assert.True(TokenCipher.LooksEncrypted(token));
            Assert.DoesNotContain("fake-local-unit-test",token);
            Assert.Equal("fake-local-unit-test",AiSettings.Read(address.AbsoluteUri,"custom",token).ApiKey);
            Assert.False(AiSettings.Read(address.AbsoluteUri + "/other","custom",token).Configured);
            Assert.False(AiSettings.Read(null,null,token).Configured);
            foreach (string key in new[] {ConfigKeys.AiEndpoint, ConfigKeys.AiModel, ConfigKeys.AiCredential})
                Assert.False(ConfigShareService.IsShareable(key));
        }
    }
}
