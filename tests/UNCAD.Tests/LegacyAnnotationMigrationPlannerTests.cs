using System;
using System.Collections.Generic;
using UNCAD.Core.QuickLine;
using Xunit;

namespace UNCAD.Tests
{
    public sealed class LegacyAnnotationMigrationPlannerTests
    {
        [Fact]
        public void IdenticalUnmatchedLabels_KeepSeparateHandlesForPreflight()
        {
            var texts = new[]
            {
                new RouteAnnotationTextStamp("4B1", "桥架200*100 3500mm",
                    new QuickLinePoint(1200, -40), 0, false, RouteAnnotationTextKind.Tray, 180),
                new RouteAnnotationTextStamp("4B2", "桥架200*100 3500mm",
                    new QuickLinePoint(1800, -40), 0, false, RouteAnnotationTextKind.Tray, 180)
            };
            var offset = new LegacyAnnotationCurvePiece("A#0", "A",
                new QuickLinePoint(0, -25), new QuickLinePoint(3000, -25), 1, "U_TRAY");
            var unrelated = new QuickLineSegment("C",
                new QuickLinePoint(50000, 0), new QuickLinePoint(50000, 3000));
            var plan = LegacyAnnotationMigrationPlanner.Plan(texts, new[] { offset },
                new[] { unrelated });
            Assert.Empty(plan.Runs);
            Assert.Collection(plan.UnresolvedTextSummaries,
                first => Assert.Contains("4B1", first),
                second => Assert.Contains("4B2", second));
        }

        [Fact]
        public void Plan_MatchesStyledTrayAndConduitChains_IgnoresNeutralAndCounterKindLines()
        {
            var cables = new[]
            {
                new QuickLineSegment("C1", new QuickLinePoint(0, 0), new QuickLinePoint(3000, 0)),
                new QuickLineSegment("C2", new QuickLinePoint(0, 2000), new QuickLinePoint(3000, 2000))
            };

            var unlabelled = new[]
            {
                // White unrelated line near C1 should not beat red tray curve.
                new LegacyAnnotationCurvePiece("W1#0", "W1",
                    new QuickLinePoint(0, 8), new QuickLinePoint(3000, 8), 7, "0"),
                // Red tray curve placed below C1 (offset 25).
                new LegacyAnnotationCurvePiece("T1#0", "T1",
                    new QuickLinePoint(0, -25), new QuickLinePoint(3000, -25), 1, "U_TRAY"),
                // Magenta conduit curve placed above C2 (offset 20).
                new LegacyAnnotationCurvePiece("K1#0", "K1",
                    new QuickLinePoint(0, 2020), new QuickLinePoint(3000, 2020), 6, "0")
            };

            var texts = new[]
            {
                new RouteAnnotationTextStamp("TXT_TRAY", "桥架200*100 3500mm",
                    new QuickLinePoint(1500, -40), 0.0, false,
                    RouteAnnotationTextKind.Tray, 180.0),
                new RouteAnnotationTextStamp("TXT_CONDUIT", "⌀20线管 2000mm",
                    new QuickLinePoint(1500, 2040), 0.0, false,
                    RouteAnnotationTextKind.Conduit, 180.0),
                // Shared tray must stay untouched.
                new RouteAnnotationTextStamp("TXT_SHARED", "共用桥架200*100 5000mm",
                    new QuickLinePoint(1500, 4000), 0.0, false,
                    RouteAnnotationTextPlanner.Classify("共用桥架200*100 5000mm"), 180.0)
            };

            LegacyMigrationPlan plan = LegacyAnnotationMigrationPlanner.Plan(
                texts, unlabelled, cables);

            Assert.Equal(2, plan.Runs.Count);

            LegacyAnnotationRunPlan tray = Assert.Single(plan.Runs,
                r => r.Kind == RouteAnnotationTextKind.Tray);
            Assert.Equal(new[] { "T1" }, tray.CurveEntityIds);
            Assert.Equal(new[] { "C1" }, tray.HostSegmentIds);
            Assert.False(tray.MeasuredAbove ?? true);
            Assert.Equal(25.0, tray.MeasuredCurveOffset ?? 0.0, 2);

            LegacyAnnotationRunPlan conduit = Assert.Single(plan.Runs,
                r => r.Kind == RouteAnnotationTextKind.Conduit);
            Assert.Equal(new[] { "K1" }, conduit.CurveEntityIds);
            Assert.Equal(new[] { "C2" }, conduit.HostSegmentIds);
            Assert.True(conduit.MeasuredAbove ?? false);
            Assert.Equal(20.0, conduit.MeasuredCurveOffset ?? 0.0, 2);

            Assert.Contains("T1", plan.ClaimedCurveEntityIds);
            Assert.Contains("K1", plan.ClaimedCurveEntityIds);
            Assert.DoesNotContain("W1", plan.ClaimedCurveEntityIds);
        }

        [Fact]
        public void Plan_ExplodedBentLegacyPolyline_ResolvesEveryHostSegment()
        {
            var cables = new[]
            {
                new QuickLineSegment("C1", new QuickLinePoint(0, 0), new QuickLinePoint(2000, 0)),
                new QuickLineSegment("C2", new QuickLinePoint(2000, 0), new QuickLinePoint(2000, 2000))
            };

            // One bent legacy U_TRAY polyline split into 2 pieces sharing entity id P1.
            var unlabelled = new[]
            {
                new LegacyAnnotationCurvePiece("P1#0", "P1",
                    new QuickLinePoint(0, 20), new QuickLinePoint(1980, 20), 1, "U_TRAY"),
                new LegacyAnnotationCurvePiece("P1#1", "P1",
                    new QuickLinePoint(1980, 20), new QuickLinePoint(1980, 2000), 1, "U_TRAY")
            };

            var texts = new[]
            {
                new RouteAnnotationTextStamp("TXT1", "梯形桥架200Wx100H-4000mm",
                    new QuickLinePoint(1000, 50), 0.0, false,
                    RouteAnnotationTextKind.Tray, 180.0)
            };

            LegacyMigrationPlan plan = LegacyAnnotationMigrationPlanner.Plan(
                texts, unlabelled, cables);

            LegacyAnnotationRunPlan run = Assert.Single(plan.Runs);
            Assert.Equal(new[] { "P1" }, run.CurveEntityIds);
            Assert.Equal(new[] { "C1", "C2" }, run.HostSegmentIds);
            Assert.Contains("P1", plan.ClaimedCurveEntityIds);
        }

        [Fact]
        public void Plan_HandlesMonochromeFallback_TextOnlyMove_AndExplicitOrphanLayerCurve()
        {
            var cables = new[]
            {
                new QuickLineSegment("C1", new QuickLinePoint(0, 0), new QuickLinePoint(3000, 0)),
                new QuickLineSegment("C2", new QuickLinePoint(0, 4000), new QuickLinePoint(3000, 4000)),
                new QuickLineSegment("C3", new QuickLinePoint(0, 8000), new QuickLinePoint(3000, 8000))
            };

            var unlabelled = new[]
            {
                // Monochrome layer-0 parallel line near C1 -> Pass 2 fallback picks it up.
                new LegacyAnnotationCurvePiece("MONO#0", "MONO",
                    new QuickLinePoint(0, 15), new QuickLinePoint(3000, 15), 7, "0"),
                // Explicit governed U_TRAY curve near C3 with no text -> protected as orphan curve.
                new LegacyAnnotationCurvePiece("ORPHAN#0", "ORPHAN",
                    new QuickLinePoint(0, 8015), new QuickLinePoint(3000, 8015), 1, "U_TRAY")
            };

            var texts = new[]
            {
                new RouteAnnotationTextStamp("TXT_MONO", "桥架400*100\n3000mm",
                    new QuickLinePoint(1500, 40), 0.0, false,
                    RouteAnnotationTextKind.Tray, 180.0),
                // Standalone conduit text beside C2 with no curve beside it.
                new RouteAnnotationTextStamp("TXT_ONLY", "⌀25线管 2000mm",
                    new QuickLinePoint(1500, 4030), 0.0, false,
                    RouteAnnotationTextKind.Conduit, 180.0)
            };

            LegacyMigrationPlan plan = LegacyAnnotationMigrationPlanner.Plan(
                texts, unlabelled, cables);

            LegacyAnnotationRunPlan monoRun = Assert.Single(plan.Runs);
            Assert.Equal(new[] { "MONO" }, monoRun.CurveEntityIds);
            Assert.Equal(new[] { "C1" }, monoRun.HostSegmentIds);

            LegacyTextMovePlan textMove = Assert.Single(plan.TextMoves);
            Assert.Equal("TXT_ONLY", textMove.TextEntityId);
            Assert.Equal("C2", textMove.HostSegmentId);

            LegacyOrphanCurvePlan orphan = Assert.Single(plan.OrphanCurves);
            Assert.Equal("ORPHAN", orphan.EntityId);
            Assert.Equal(new[] { "C3" }, orphan.HostSegmentIds);
            Assert.Contains("ORPHAN", plan.ClaimedCurveEntityIds);
        }
    }
}
