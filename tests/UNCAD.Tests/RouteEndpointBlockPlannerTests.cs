using System;
using System.Collections.Generic;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class RouteEndpointBlockPlannerTests
    {
        private static MovedRouteEndpoint End(double x, double y, string id = "L:S")
            => new MovedRouteEndpoint("0", id, new QuickLinePoint(x, y),
                new QuickLinePoint(x, y), true);

        [Theory]
        [InlineData("upstream_info", "UPSTREAM_INFO")]
        [InlineData("upstream_info_20260827$0$", "UPSTREAM_INFO")]
        [InlineData("US_20260827", "US")]
        [InlineData("DS_20260827", "DS")]
        public void AnnotationTarget_LockedStandaloneLabelsMoveWithTheirBlock(string name, string tag)
        {
            Assert.Equal(EndpointAnnotationTarget.Block,
                RouteEndpointBlockPlanner.AnnotationTarget(name, tag, 1, true));
        }

        [Fact]
        public void AnnotationTarget_NeverMovesHardwareOrUnlocksAnEmbeddedAttribute()
        {
            Assert.Equal(EndpointAnnotationTarget.None,
                RouteEndpointBlockPlanner.AnnotationTarget("upstream", "UPSTREAM_INFO", 1, true));
            Assert.Equal(EndpointAnnotationTarget.None,
                RouteEndpointBlockPlanner.AnnotationTarget("upstream_info", "UPSTREAM_INFO", 2, true));
            Assert.Equal(EndpointAnnotationTarget.None,
                RouteEndpointBlockPlanner.AnnotationTarget("Device_Build20260716", "DS", 1, true));
            Assert.Equal(EndpointAnnotationTarget.None,
                RouteEndpointBlockPlanner.AnnotationTarget("Downstream", "DS", 1, false));
            Assert.Equal(EndpointAnnotationTarget.None,
                RouteEndpointBlockPlanner.AnnotationTarget("US_20260827", "DS", 1, false));
            Assert.Equal(EndpointAnnotationTarget.Attribute,
                RouteEndpointBlockPlanner.AnnotationTarget("upstream", "UPSTREAM_INFO", 2, false));
        }

        [Fact]
        public void LockedInfoBlock_UsesItsAttributeBoxWhenTheBlockHasNoOtherGeometry()
        {
            var owner = End(0, 0);
            var label = new FrameRectangle("522", 50, -250, 2800, 250);
            var line = new QuickLineSegment("L", owner.NewPoint, new QuickLinePoint(8000, 0));
            var map = new XAutoCollisionMap(new[] { line }, new[] { label });
            var target = RouteEndpointBlockPlanner.AnnotationTarget("upstream_info",
                "UPSTREAM_INFO", 1, true);
            Assert.Equal(EndpointAnnotationTarget.Block, target);
            Assert.True(RouteEndpointBlockPlanner.TryAnnotationOffset(map, label, "521",
                target == EndpointAnnotationTarget.Block, owner, new[] { owner }, out var delta));
            Assert.True(map.TranslateBox(label.Key, delta.X, delta.Y));
            Assert.True(map.TryGetBox(label.Key, out var placed));
            Assert.False(map.Collides(placed, 0, label.Key));
            Assert.False(map.TryGetBox("521", out _));
        }

        [Fact]
        public void AnnotationOwner_UsesFinalOpenEndAndRejectsAmbiguityOrExcessiveDistance()
        {
            var shifted = new MovedRouteEndpoint("0", "L:S", new QuickLinePoint(0, 0),
                new QuickLinePoint(10000, 0), true);
            var bend = new MovedRouteEndpoint("0", "L:E", new QuickLinePoint(10, 0),
                new QuickLinePoint(10100, 0), false);
            var target = new FrameRectangle("label", 10090, -10, 10110, 10);
            Assert.Same(shifted, RouteEndpointBlockPlanner.AnnotationOwner(target, null,
                new[] { shifted, bend }));
            Assert.Null(RouteEndpointBlockPlanner.AnnotationOwner(target, null, new[] { bend }));
            Assert.Null(RouteEndpointBlockPlanner.AnnotationOwner(
                new FrameRectangle("other", 0, 0, 100, 100), null, new[] { shifted, bend }));
            Assert.Null(RouteEndpointBlockPlanner.AnnotationOwner(target, null,
                new[] { shifted, End(10200, 0, "L2:E") }));
        }

        [Fact]
        public void AnnotationOwner_LargeDrawingUsesNearestVisibleEdgeWithoutChangingRigidMigration()
        {
            var frame = new FrameRectangle("F", 0, 0, 118900, 84100);
            var up = End(54760, 70063);
            var down = End(15796, 34211, "L:E");
            var ends = new[] { up, down };
            var info = new FrameRectangle("I", 35580, 66534, 55126, 68054);
            var us = new FrameRectangle("US", 39965, 69789, 47943, 74395);
            var ds = new FrameRectangle("DS", 5923, 39948, 12520, 43757);
            Assert.Same(up, RouteEndpointBlockPlanner.AnnotationOwner(info, frame, ends));
            Assert.Same(up, RouteEndpointBlockPlanner.AnnotationOwner(us, frame, ends));
            Assert.Same(down, RouteEndpointBlockPlanner.AnnotationOwner(ds, frame, ends));
            Assert.Equal(5000d, RouteEndpointBlockPlanner.DefaultMaximumDistanceMillimetres);
        }

        [Fact]
        public void Info_LeavesConnectionBlockFixedAndClearsLineOtherTextAndFrameInOneMove()
        {
            var owner = End(0, 0);
            var label = new FrameRectangle("A", 100, -100, 900, 100);
            var body = new FrameRectangle("B", -70, -80, 80, 80);
            var text = new FrameRectangle("other", 10, 110, 1000, 450);
            var line = new QuickLineSegment("L", owner.NewPoint, new QuickLinePoint(4000, 0));
            var frame = new FrameRectangle("frame", -500, -460, 5000, 500);
            var map = new XAutoCollisionMap(new[] { line }, new[] { label, body, text }, frame);

            Assert.True(RouteEndpointBlockPlanner.TryAnnotationOffset(map, label, body.Key,
                false, owner, new[] { owner }, out var delta));
            Assert.True(delta.Y < 0);
            Assert.True(map.TranslateBox(label.Key, delta.X, delta.Y));
            Assert.True(map.TryGetBox(label.Key, out var placed));
            Assert.False(map.Collides(placed, 0, label.Key));
            Assert.True(map.TryGetBox(body.Key, out var fixedBody));
            Assert.Equal(body.MinX, fixedBody.MinX);
            Assert.Equal(body.MinY, fixedBody.MinY);
            Assert.False(RouteEndpointBlockPlanner.TryAnnotationOffset(map, placed, body.Key,
                false, owner, new[] { owner }, out _));
        }

        [Fact]
        public void Axis_SymbolBorderMustClearLineEvenIfItsTextIsAlreadyClear()
        {
            var owner = End(0, 0);
            var body = new FrameRectangle("B", 100, -50, 900, 450);
            var label = new FrameRectangle("A", 250, 150, 750, 250);
            var line = new QuickLineSegment("L", owner.NewPoint, new QuickLinePoint(3000, 0));
            var map = new XAutoCollisionMap(new[] { line }, new[] { label, body });
            Assert.True(RouteEndpointBlockPlanner.TryAnnotationOffset(map, label, body.Key,
                true, owner, new[] { owner }, out var delta));
            var moved = XAutoCollisionMap.Translate(body, delta.X, delta.Y);
            Assert.True(moved.MinY > 0);
            Assert.True(map.TranslateBox(body.Key, delta.X, delta.Y));
            Assert.True(map.TranslateBox(label.Key, delta.X, delta.Y));
            Assert.True(map.TryGetBox(label.Key, out var placed));
            Assert.False(RouteEndpointBlockPlanner.TryAnnotationOffset(map, placed, body.Key,
                true, owner, new[] { owner }, out _));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Annotation_DoesNotMoveForItsOwnBlockOrWithoutAFreePlace(bool axis)
        {
            var owner = End(0, 0);
            var label = new FrameRectangle("A", -350, -70, 350, 70);
            var body = new FrameRectangle("B", -400, -110, 400, 110);
            var map = new XAutoCollisionMap(null, new[] { label, body },
                new FrameRectangle("frame", -410, -120, 410, 120));
            Assert.False(RouteEndpointBlockPlanner.TryAnnotationOffset(map, label, body.Key,
                axis, owner, new[] { owner }, out _));
            map.SetBox(new FrameRectangle("table", -400, -105, 400, 105));
            Assert.False(RouteEndpointBlockPlanner.TryAnnotationOffset(map, label, body.Key,
                axis, owner, new[] { owner }, out var delta));
            Assert.Equal(default(QuickLinePoint), delta);
        }

        [Fact]
        public void Annotation_RejectsFreeSpaceAcrossBoundaryOrNearAnotherTerminal()
        {
            var owner = End(0, 0);
            var label = new FrameRectangle("A", -80, -50, 80, 50);
            var wall = new FrameRectangle("table", -1000, -1000, 1000, 145);
            var map = new XAutoCollisionMap(null, new[] { label, wall },
                new FrameRectangle("frame", -250, -60, 250, 800));
            Assert.False(RouteEndpointBlockPlanner.TryAnnotationOffset(map, label, "B", false,
                owner, new[] { owner, End(0, 200, "L2:S") }, out _));
            Assert.True(RouteEndpointBlockPlanner.TryAnnotationOffset(map, label, "B", false,
                owner, new[] { owner }, out _));
            var outside = new FrameRectangle("outer", -50, -200, 50, -75);
            Assert.False(RouteEndpointBlockPlanner.TryAnnotationOffset(map, outside, "B", false,
                owner, new[] { owner }, out _));
        }

        [Fact]
        public void Plan_MovesUpstreamAndDeviceClustersByExactEndpointDisplacement()
        {
            var endpoints = new[]
            {
                new MovedRouteEndpoint("0", "L1:S",
                    new QuickLinePoint(1000, 1000), new QuickLinePoint(700, 900), true),
                new MovedRouteEndpoint("0", "L1:E",
                    new QuickLinePoint(2000, 1000), new QuickLinePoint(2600, 1000), false),
                new MovedRouteEndpoint("0", "L2:S",
                    new QuickLinePoint(2000, 1000), new QuickLinePoint(2600, 1000), false),
                new MovedRouteEndpoint("0", "L2:E",
                    new QuickLinePoint(2000, 2000), new QuickLinePoint(2600, 2500), true)
            };

            var blocks = new[]
            {
                new EndpointBlockCandidate("UP_INFO", EndpointBlockRole.Upstream,
                    new QuickLinePoint(850, 920)),
                new EndpointBlockCandidate("UP_AXIS", EndpointBlockRole.Upstream,
                    new QuickLinePoint(700, 820)),
                new EndpointBlockCandidate("DEV_BOX", EndpointBlockRole.Device,
                    new QuickLinePoint(2100, 2120)),
                new EndpointBlockCandidate("RUANGUAN", EndpointBlockRole.Device,
                    new QuickLinePoint(2040, 2040)),
                // Block far outside 5000mm threshold must stay untouched.
                new EndpointBlockCandidate("FAR_DEV", EndpointBlockRole.Device,
                    new QuickLinePoint(15000, 15000))
            };

            List<EndpointBlockMove> moves = RouteEndpointBlockPlanner.Plan(
                endpoints, blocks);

            Assert.Equal(4, moves.Count);
            EndpointBlockMove upInfo = Assert.Single(moves, m => m.BlockId == "UP_INFO");
            EndpointBlockMove upAxis = Assert.Single(moves, m => m.BlockId == "UP_AXIS");
            Assert.Equal(-300.0, upInfo.DeltaX, 3);
            Assert.Equal(-100.0, upInfo.DeltaY, 3);
            Assert.Equal(-300.0, upAxis.DeltaX, 3);
            Assert.Equal(-100.0, upAxis.DeltaY, 3);

            EndpointBlockMove devBox = Assert.Single(moves, m => m.BlockId == "DEV_BOX");
            EndpointBlockMove ruanguan = Assert.Single(moves, m => m.BlockId == "RUANGUAN");
            Assert.Equal(600.0, devBox.DeltaX, 3);
            Assert.Equal(500.0, devBox.DeltaY, 3);
            Assert.Equal(600.0, ruanguan.DeltaX, 3);
            Assert.Equal(500.0, ruanguan.DeltaY, 3);
        }

        [Fact]
        public void Plan_ShortSegmentPairsOppositeEndsByRoleWithoutCollapsingBothOntoOneEnd()
        {
            var endpoints = new[]
            {
                new MovedRouteEndpoint("0", "S1:S",
                    new QuickLinePoint(0, 0), new QuickLinePoint(-200, 0), true),
                new MovedRouteEndpoint("0", "S1:E",
                    new QuickLinePoint(300, 0), new QuickLinePoint(800, 0), true)
            };

            // Device block is slightly closer to S than E on a short 300mm segment,
            // yet Upstream+Device pair minimization places Upstream on S and Device on E.
            var blocks = new[]
            {
                new EndpointBlockCandidate("UP", EndpointBlockRole.Upstream,
                    new QuickLinePoint(20, 100)),
                new EndpointBlockCandidate("DEV", EndpointBlockRole.Device,
                    new QuickLinePoint(120, -100))
            };

            List<EndpointBlockMove> moves = RouteEndpointBlockPlanner.Plan(
                endpoints, blocks);

            EndpointBlockMove upMove = Assert.Single(moves, m => m.BlockId == "UP");
            EndpointBlockMove devMove = Assert.Single(moves, m => m.BlockId == "DEV");
            Assert.Equal(-200.0, upMove.DeltaX, 3);
            Assert.Equal(500.0, devMove.DeltaX, 3);
        }
    }
}
