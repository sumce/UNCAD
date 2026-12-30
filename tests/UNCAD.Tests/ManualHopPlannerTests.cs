using System;
using System.Linq;
using UNCAD.Core.QuickLine;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class ManualHopPlannerTests
    {
        private static ManualHopPiece Stroke(string id, double start, double end,
            bool arc = false, double y = 0, double level = 0)
            => ManualHopPiece.Create(id, new[] { new QuickLinePoint(start, y), new QuickLinePoint(end, y) },
                new[] { arc ? Math.PI : 0 }, level);

        [Fact]
        public void IndependentArc_UsesRealEndpointsRegardlessOfEntityOrderOrOrientation()
        {
            var parts = new[]
            {
                Stroke("ARC", 1100, 900, true),
                Stroke("L", 900, 0),
                Stroke("R", 2000, 1100)
            };
            foreach (var input in new[] { parts, parts.Reverse().ToArray() })
            {
                ManualHopPath path = Assert.Single(ManualHopPlanner.Find(input));
                Assert.Equal(2000, path.Start.DistanceTo(path.End), 6);
                Assert.Equal("ARC", Assert.Single(path.Openings).Id);
                Assert.Equal(3, path.Pieces.Count);
                Assert.Equal("ARC", path.Pieces[1]);
                Assert.Equal(200, path.Openings[0].Length, 6);
            }
        }

        [Fact]
        public void MultipleOpenings_AreKeptInPathOrderAndDoNotAddArcLength()
        {
            var pieces = new[]
            {
                Stroke("a", 0, 800), Stroke("arc1", 1050, 800, true),
                Stroke("b", 1600, 1050), Stroke("arc2", 1600, 1750, true),
                Stroke("c", 1750, 3000)
            };
            var path = Assert.Single(ManualHopPlanner.Find(pieces));
            Assert.Equal(new[] { "a", "arc1", "b", "arc2", "c" }, path.Pieces);
            Assert.Equal(new[] { "arc1", "arc2" }, path.Openings.Select(item => item.Id));
            Assert.Equal(3000, path.Start.DistanceTo(path.End), 6);
        }

        [Fact]
        public void JoinedAndPartiallyJoinedPolylines_PreserveArcChords()
        {
            var joined = ManualHopPiece.Create("P", new[] { new QuickLinePoint(0, 0),
                new QuickLinePoint(0, 700), new QuickLinePoint(0, 900), new QuickLinePoint(0, 1500) },
                new[] { 0d, -Math.PI, 0d });
            var path = Assert.Single(ManualHopPlanner.Find(new[] { joined }));
            Assert.Single(path.Pieces);
            Assert.Equal(200, Assert.Single(path.Openings).Length, 6);

            var partial = ManualHopPiece.Create("P", new[] { new QuickLinePoint(0, 0),
                new QuickLinePoint(700, 0), new QuickLinePoint(900, 0) },
                new[] { 0d, Math.PI });
            path = Assert.Single(ManualHopPlanner.Find(new[] { partial, Stroke("R", 900, 1500) }));
            Assert.Equal(1500, path.Start.DistanceTo(path.End), 6);
            Assert.Equal(new[] { "P", "R" }, path.Pieces);
        }

        [Fact]
        public void SeparateArc_ConnectsTwoPolylinesEvenWhenOneAlreadyHasAnOpening()
        {
            var left = ManualHopPiece.Create("left", new[] { new QuickLinePoint(0, 0),
                new QuickLinePoint(300, 0), new QuickLinePoint(500, 0), new QuickLinePoint(800, 0) },
                new[] { 0d, -Math.PI, 0d });
            var right = ManualHopPiece.Create("right", new[] { new QuickLinePoint(1700, 0),
                new QuickLinePoint(1400, 0), new QuickLinePoint(1000, 0) });
            var path = Assert.Single(ManualHopPlanner.Find(new[] {
                left, Stroke("arc", 1000, 800, true), right }));
            Assert.Equal(new[] { "left", "arc", "right" }, path.Pieces);
            Assert.Equal(new[] { "left", "arc" }, path.Openings.Select(span => span.Id));
            Assert.Equal(1700, path.Start.DistanceTo(path.End), 6);
        }

        [Fact]
        public void DuplicateStraightVertex_DoesNotHideASeparateArcOrChangeTheSource()
        {
            QuickLinePoint At(double distance) => new QuickLinePoint(
                200000 - distance * Math.Cos(Math.PI / 6), -13000000 - distance / 2);
            var vertices = new[] { At(4100), At(9600), At(9600), At(39000) };
            var original = vertices.ToArray();
            var first = ManualHopPiece.Create("first", new[] { At(0), At(3600) });
            var arc = ManualHopPiece.Create("arc", new[] { At(3600), At(4100) }, new[] { Math.PI });
            var other = ManualHopPiece.Create("other", vertices, new[] { 0d, 0d, 0d });
            Assert.NotNull(other);
            var route = Assert.Single(ManualHopPlanner.Find(new[] { first, arc, other }));
            Assert.Equal(new[] { "first", "arc", "other" }, route.Pieces);
            Assert.Equal(39000, route.Start.DistanceTo(route.End), 5);
            Assert.Equal(original, vertices);
        }

        [Theory]
        [InlineData(1.0)]
        [InlineData(-1.0)]
        [InlineData(1e-12)]
        public void ZeroLengthBulgedEdge_IsNeverTreatedAsStraight(double bulge)
        {
            var points = new[] { new QuickLinePoint(0, 0), new QuickLinePoint(400, 0),
                new QuickLinePoint(400, 0), new QuickLinePoint(800, 0) };
            Assert.Null(ManualHopPiece.Create("invalid", points,
                new[] { 0d, 4 * Math.Atan(bulge), 0d }));
        }

        [Fact]
        public void DuplicateVertex_BeforeOrAfterArcRetainsTheCorrectBulgeIndex()
        {
            var a = new QuickLinePoint(0, 0);
            var b = new QuickLinePoint(400, 0);
            var c = new QuickLinePoint(600, 0);
            var d = new QuickLinePoint(1000, 0);
            var poly = ManualHopPiece.Create("joined", new[] { a, b, b, c, c, d },
                new[] { 0d, 0d, -Math.PI, 0d, 0d });
            var span = Assert.Single(Assert.Single(ManualHopPlanner.Find(new[] { poly })).Openings);
            Assert.Equal(b, span.Start);
            Assert.Equal(c, span.End);
            Assert.Null(ManualHopPiece.Create("adjacent arcs", new[] { a, b, b, c },
                new[] { Math.PI, 0d, Math.PI }));
        }

        [Fact]
        public void GapTurnBranchOtherPlaneAndUnrelatedArc_AreNeverJoined()
        {
            var left = Stroke("L", 0, 900);
            var arc = Stroke("arc", 900, 1100, true);
            var right = Stroke("R", 1100, 2000);
            Assert.Empty(ManualHopPlanner.Find(new[] { left, right }));
            Assert.Empty(ManualHopPlanner.Find(new[] { left, arc }));
            Assert.Empty(ManualHopPlanner.Find(new[] { left, right, Stroke("other", 900, 1100, true, y: 25) }));
            Assert.Empty(ManualHopPlanner.Find(new[] { left, arc, Stroke("R", 1100, 2000, level: 20) }));
            Assert.Empty(ManualHopPlanner.Find(new[] { left, arc, Stroke("R", 1102, 2000) }));
            Assert.Empty(ManualHopPlanner.Find(new[] { left, arc, Stroke("R", 1100, 900) }));
            var turn = ManualHopPiece.Create("T", new[] { new QuickLinePoint(1100, 0),
                new QuickLinePoint(1100, 1200) });
            Assert.Empty(ManualHopPlanner.Find(new[] { left, arc, turn }));
            Assert.Empty(ManualHopPlanner.Find(new[] { left, arc, right, turn }));
            Assert.Empty(ManualHopPlanner.Find(new[] { left, arc, right, Stroke("dup", 900, 1100, true) }));
        }

        [Fact]
        public void OnlySemicircularArcsOnStraightAxesQualify()
        {
            var endpoints = new[] { new QuickLinePoint(0, 0), new QuickLinePoint(300, 0) };
            Assert.Null(ManualHopPiece.Create("corner", endpoints, new[] { Math.PI / 2 }));
            Assert.Null(ManualHopPiece.Create("reflex", endpoints, new[] { 1.6 * Math.PI }));
            Assert.Null(ManualHopPiece.Create("bend", new[] { new QuickLinePoint(0, 0),
                new QuickLinePoint(500, 0), new QuickLinePoint(500, 200), new QuickLinePoint(1000, 200) },
                new[] { 0d, Math.PI, 0d }));
            Assert.Null(ManualHopPiece.Create("retrace", new[] { new QuickLinePoint(0, 0),
                new QuickLinePoint(500, 0), new QuickLinePoint(300, 0), new QuickLinePoint(1000, 0) },
                new[] { 0d, Math.PI, 0d }));
        }

        [Theory]
        [InlineData(154.44, 0, true)]
        [InlineData(174.82, 0.239, true)]
        [InlineData(208.38, 0.0, true)]
        [InlineData(215, 0.0, true)]
        [InlineData(215.01, 0.0, false)]
        [InlineData(144.99, 0.0, false)]
        [InlineData(180, 1.0, false)]
        public void HandDrawnSweep_RequiresAnAlmostStraightContinuation(double sweep,
            double skew, bool accepted)
        {
            var arc = ManualHopPiece.Create("arc", new[] { new QuickLinePoint(1200, 0),
                new QuickLinePoint(1500, 0) }, new[] { sweep * Math.PI / 180 });
            var right = ManualHopPiece.Create("R", new[] { new QuickLinePoint(1500, 0),
                new QuickLinePoint(3500, 2000 * Math.Tan(skew * Math.PI / 180)) });
            var parts = new[] { Stroke("L", 0, 1200), arc, right }.Where(part => part != null).ToArray();
            Assert.Equal(accepted, ManualHopPlanner.Find(parts).Count == 1);
        }

        [Fact]
        public void OppositeSmallSkews_MustNotCombineIntoATurn()
        {
            var left = ManualHopPiece.Create("L", new[] { new QuickLinePoint(0, 4),
                new QuickLinePoint(1000, 0) });
            var right = ManualHopPiece.Create("R", new[] { new QuickLinePoint(1300, 0),
                new QuickLinePoint(2300, 4) });
            Assert.Empty(ManualHopPlanner.Find(new[] { left, Stroke("A", 1000, 1300, true), right }));
        }
    }
}
