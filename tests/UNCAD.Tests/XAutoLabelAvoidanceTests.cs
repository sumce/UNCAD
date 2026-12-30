using System;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class XAutoLabelAvoidanceTests
    {
        private static QuickLineSegment Line(string id, double x1, double y1, double x2, double y2)
            => new QuickLineSegment(id, new QuickLinePoint(x1, y1), new QuickLinePoint(x2, y2));

        private static FrameRectangle Label(double x = 1000, double y = 120, string key = "label")
            => new FrameRectangle(key, x - 200, y - 50, x + 200, y + 50);

        private static QuickLineSegment Host() => Line("host", 0, 0, 2000, 0);

        private static QuickLinePoint Move(QuickLineSegment line, FrameRectangle label,
            XAutoCollisionMap map, QuickLinePoint? anchor = null)
        {
            var plan = XAutoLabelAvoidance.Plan(line, label, 100, map, anchor);
            Assert.True(plan.HasValue);
            return plan.Value;
        }

        [Fact]
        public void CollisionMap_UsesFiniteSegmentsAndReportsEachKeyOnce()
        {
            var map = new XAutoCollisionMap(new[]
            {
                Line("wire", 0, 0, 100, 100), Line("wire", 100, 100, 200, 100),
                Line("point", 99, 99, 99, 99)
            }, null, new FrameRectangle("frame", 0, 0, 250, 250));
            Assert.False(map.Collides(new FrameRectangle("test", 0, 85, 15, 100)));
            Assert.False(map.Collides(new FrameRectangle("test", 160, 160, 165, 165)));
            Assert.Equal(new[] { "point", "wire" },
                map.Collisions(new FrameRectangle("test", 95, 95, 109, 110)));
            Assert.Equal(XAutoCollisionMap.FrameKey,
                Assert.Single(map.Collisions(new FrameRectangle("test", 2, 140, 10, 147), 3)));
        }

        [Fact]
        public void CollisionMap_ReplacesTranslatesAndRemovesRotatedOccupancyWithoutLosingAngle()
        {
            var raw = new FrameRectangle("block", 0, 0, 200, 200);
            var map = new XAutoCollisionMap(null, new[] { raw });
            var corner = new FrameRectangle("probe", 40, 150, 50, 160);
            var center = new FrameRectangle("probe", 100, 100, 108, 108);
            Assert.True(map.Collides(corner));
            map.SetBox(raw, new QuickLinePoint(100, 100), 160, 20, Math.PI / 4);
            Assert.False(map.Collides(corner));
            Assert.True(map.Collides(center));
            Assert.False(map.Collides(center, ignoreKey: "BLOCK"));
            Assert.True(map.TranslateBox("block", 200, 40));
            Assert.False(map.Collides(center));
            Assert.False(map.Collides(XAutoCollisionMap.Translate(corner, 200, 40)));
            Assert.True(map.Collides(XAutoCollisionMap.Translate(center, 200, 40)));
            Assert.True(map.TryGetBox("BLOCK", out var moved));
            Assert.Equal(300, (moved.MinX + moved.MaxX) / 2, 6);
            Assert.True(map.RemoveBox("block"));
            Assert.False(map.TryGetBox("block", out _));
            Assert.False(map.TranslateBox("block", 1, 0));
            Assert.False(map.Collides(XAutoCollisionMap.Translate(center, 200, 40)));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Crossing_MovesOnlyAlongHostAndStopsAtNearestSafeGap(bool reverse)
        {
            var host = reverse ? Line("host", 2000, 0, 0, 0) : Host();
            var label = Label();
            var map = new XAutoCollisionMap(new[] { host, Line("cross", 1000, -900, 1000, 900) },
                new[] { label });
            var delta = Move(host, label, map);
            Assert.Equal(210, delta.X, 3);
            Assert.Equal(0, delta.Y, 6);
            Assert.True(map.TryGetBox(label.Key, out var original));
            Assert.Equal(label.MinX, original.MinX);
            Assert.True(map.TranslateBox(label.Key, delta.X, delta.Y));
            Assert.True(map.TryGetBox(label.Key, out var moved));
            Assert.False(map.Collides(moved, 10, label.Key));
            Assert.Equal(new QuickLinePoint(0, 0), Move(host, moved, map));
        }

        [Fact]
        public void Crossing_DoesNotPushInsertionPointOutsideTheScannerWindow()
        {
            var host = Host();
            var map = new XAutoCollisionMap(new[] { Line("cross", 1500, -1000, 1500, 1000) }, null);
            var anchor = new QuickLinePoint(1800, 120);
            var delta = Move(host, Label(1500), map, anchor);
            Assert.Equal(-210, delta.X, 3);
            Assert.InRange(anchor.X + delta.X, 100, 1900);
            Assert.Equal(0, delta.Y, 6);
        }

        [Fact]
        public void TouchingTheHost_ClearsTheWireEvenWithoutAnExplicitWireInTheMap()
        {
            var delta = Move(Host(), Label(y: 0), new XAutoCollisionMap(null, null));
            Assert.Equal(0, delta.X, 6);
            Assert.Equal(60, delta.Y, 3);
        }

        [Fact]
        public void ParallelTray_PrefersTheNearerGapOnTheOriginalSide()
        {
            var map = new XAutoCollisionMap(new[] { Line("tray", 0, 130, 2000, 130) }, null);
            var delta = Move(Host(), Label(), map);
            Assert.Equal(0, delta.X, 6);
            Assert.Equal(-50, delta.Y, 3);
            Assert.True(120 + delta.Y > 0);
        }

        [Fact]
        public void SideChange_OnlyWhenNeededAndWithinMatchingDistance()
        {
            var wall = new FrameRectangle("wall", 0, 20, 2000, 600);
            var map = new XAutoCollisionMap(null, new[] { wall });
            var anchor = new QuickLinePoint(1000, 70);
            var delta = Move(Host(), Label(), map, anchor);
            Assert.Equal(-180, delta.Y, 3);
            Assert.Equal(0, delta.X, 6);
            Assert.True(QuickLineLabelPlacementPlanner.SitsBesideLine(anchor.X + delta.X,
                anchor.Y + delta.Y, 100, 0, Host().Start, Host().End));
        }

        [Fact]
        public void NarrowSlot_IsFoundWithoutSamplingOrCrossingFrameEdges()
        {
            var frame = new FrameRectangle("frame", 0, 0, 2000, 190);
            var map = new XAutoCollisionMap(null, new[]
            {
                new FrameRectangle("a", 0, -500, 995, 500),
                new FrameRectangle("b", 1415.001, -500, 2000, 500)
            }, frame);
            var delta = Move(Host(), Label(), map);
            Assert.InRange(delta.X, 205.00001, 205.00099);
            Assert.Equal(0, delta.Y, 6);
            Assert.False(map.Collides(XAutoCollisionMap.Translate(Label(), delta.X, delta.Y), 10));
        }

        [Fact]
        public void MovingFirstText_ReleasesItsOldFootprintAndProtectsTheNewOne()
        {
            var a = Label(900, 120, "A");
            var b = Label(1100, 120, "B");
            var map = new XAutoCollisionMap(null, new[] { a, b });
            var first = Move(Host(), a, map);
            Assert.Equal(110, first.Y, 3);
            Assert.True(map.TranslateBox("A", first.X, first.Y));
            Assert.Equal(new QuickLinePoint(0, 0), Move(Host(), b, map));
        }

        [Theory]
        [InlineData(0.0)]
        [InlineData(600000000.0)]
        public void DiagonalText_UsesActualRotatedBoxAndIsStableFarFromTheOrigin(double origin)
        {
            double n = Math.Sqrt(0.5);
            var host = Line("host", origin, origin, origin + 2000, origin + 2000);
            var map = new XAutoCollisionMap(new[] { host }, null);
            var center = new QuickLinePoint(origin + 1000 - n * 40, origin + 1000 + n * 40);
            var label = new FrameRectangle("t", center.X - n * 250, center.Y - n * 250,
                center.X + n * 250, center.Y + n * 250);
            var delta = XAutoLabelAvoidance.Plan(host, label, 100, map, center, 400, 100, Math.PI / 4);
            Assert.True(delta.HasValue);
            Assert.Equal(-20 * n, delta.Value.X, 3);
            Assert.Equal(20 * n, delta.Value.Y, 3);
            var moved = XAutoCollisionMap.Translate(label, delta.Value.X, delta.Value.Y);
            var newCenter = new QuickLinePoint(center.X + delta.Value.X, center.Y + delta.Value.Y);
            Assert.True(map.Collides(moved)); // 世界坐标包围盒仍压线，实际字框已安全。
            Assert.Equal(new QuickLinePoint(0, 0),
                XAutoLabelAvoidance.Plan(host, moved, 100, map, newCenter, 400, 100, Math.PI / 4));
        }

        [Fact]
        public void FarManualPlacement_IsNeverWalkedBackOrPushedFurtherAway()
        {
            var far = Label(y: 2000);
            var map = new XAutoCollisionMap(null, new[] { far });
            Assert.Equal(new QuickLinePoint(0, 0), Move(Host(), far, map));
            map.SetBox(Label(1000, 2100, "obstacle"));
            Assert.Null(XAutoLabelAvoidance.Plan(Host(), far, 100, map));
        }

        [Fact]
        public void ShortLeg_AllowsSmallOverhangWhileKeepingAnchorOnItsOwnHost()
        {
            var line = Line("short", 850, 0, 1150, 0);
            var label = Label(y: 0);
            var map = new XAutoCollisionMap(new[] { line }, null);
            var anchor = new QuickLinePoint(850, 0);
            var delta = Move(line, label, map, anchor);
            var moved = XAutoCollisionMap.Translate(label, delta.X, delta.Y);
            Assert.False(map.Collides(moved, 10));
            Assert.InRange(anchor.X + delta.X, 865, 1135);
            Assert.InRange(1000 + delta.X, 865, 1135);
            Assert.True(QuickLineLabelPlacementPlanner.SitsBesideLine(anchor.X + delta.X,
                anchor.Y + delta.Y, 100, 0, line.Start, line.End));
            Assert.Null(XAutoLabelAvoidance.Plan(Line("tiny", 970, 0, 1030, 0), label, 100, map));
        }

        [Fact]
        public void NoRoomOrInvalidInput_DoesNotReturnAPartialImprovement()
        {
            var full = new XAutoCollisionMap(null,
                new[] { new FrameRectangle("block", 0, -1000, 2000, 1000) });
            Assert.Null(XAutoLabelAvoidance.Plan(Host(), Label(), 100, full));
            var thin = new XAutoCollisionMap(null, null, new FrameRectangle("frame", 0, 0, 2000, 115));
            Assert.Null(XAutoLabelAvoidance.Plan(Host(), Label(), 100, thin));
            Assert.Null(XAutoLabelAvoidance.Plan(Host(), Label(), double.NaN, thin));
            Assert.Null(XAutoLabelAvoidance.Plan(Line("point", 0, 0, 0, 0), Label(), 100, thin));
            Assert.Null(XAutoLabelAvoidance.Plan(Line("tiny", 900, 0, 1100, 0), Label(y: 0), 100, full));
        }
    }
}
