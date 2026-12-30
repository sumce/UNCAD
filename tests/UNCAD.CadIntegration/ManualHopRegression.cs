using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;

namespace UNCAD.CadIntegration
{
    /// <summary>外层事务不提交，所有夹具与关联一起回滚。</summary>
    internal static class ManualHopRegression
    {
        internal static void Run(CadContext ctx)
        {
            const double x = 87200000, y = 89100000, spacing = 8000;
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                Point3d Point(int row, double dx, double dy = 0)
                    => new Point3d(x + dx, y + row * spacing + dy, 0);
                ObjectId Add(Entity entity) => ctx.AddToCurrentSpace(tr, entity);
                ObjectId Straight(int row, double a, double b)
                    => Add(new Line(Point(row, a), Point(row, b)));
                ObjectId Opening(int row, double center = 1000, double radius = 150)
                    => Add(new Arc(Point(row, center), radius, 0, Math.PI));
                ObjectId Poly(int row, double[] vertices, int bulged = -1)
                {
                    var polyline = new Polyline();
                    for (int i = 0; i < vertices.Length; i++)
                        polyline.AddVertexAt(i, new Point2d(x + vertices[i], y + row * spacing),
                            i == bulged ? -1 : 0, 0, 0);
                    return Add(polyline);
                }
                ObjectId Mark(int row, double dx, string value, ObjectId host, double dy = 65)
                {
                    var label = Add(new DBText
                        { Position = Point(row, dx, dy), Height = 65, TextString = value });
                    if (!host.IsNull) Require(QuickLineCadService.TryLinkLineAndLabel(ctx,
                        tr, host, label), "link source label");
                    return label;
                }
                var bounds = new List<FrameRectangle>();
                for (int row = 0; row < 11; row++)
                {
                    double bottom = y + row * spacing - 2000;
                    if (row == 6)
                    {
                        bounds.Add(new FrameRectangle("6A", x - 1000, bottom, x + 950, bottom + 4000));
                        bounds.Add(new FrameRectangle("6B", x + 950, bottom, x + 3000, bottom + 4000));
                    }
                    else bounds.Add(new FrameRectangle("hop-" + row,
                        x - 1000, bottom, x + 3000, bottom + 4000));
                }

                var first = Straight(0, 0, 850);
                var arc = Opening(0);
                var second = Straight(0, 2000, 1150);
                var labelId = Mark(0, 1575, "4865mm", second);

                var joined = Poly(1, new[] { 0d, 850, 1150, 2000 }, 1);
                Mark(1, 1000, "3215mm", ObjectId.Null);

                var polyLeft = Poly(2, new[] { 0d, 425, 850 });
                var detached = Opening(2);
                var polyRight = Poly(2, new[] { 2000d, 1575, 1575, 1150 });
                Mark(2, 1000, "2105mm", ObjectId.Null);

                // 双侧都有明确标注，另接两条都有标注的线。Xauto 不得只保护某一半。
                var left = Straight(3, 0, 850);
                Opening(3);
                var right = Straight(3, 1150, 2000);
                Mark(3, 425, "875mm", left);
                Mark(3, 1575, "1575mm", right);
                foreach (double dx in new[] { 0d, 2000d })
                {
                    var lead = Add(new Line(Point(3, dx), Point(3, dx, 900)));
                    Mark(3, dx, "985mm", lead, 450);
                }
                // 分支、无弧断口、跨框与没有任何标注的真弧。
                foreach (int row in new[] { 4, 5, 6, 7 })
                {
                    var line = Straight(row, 0, 850);
                    if (row != 5) Opening(row);
                    Straight(row, 1150, 2000);
                    if (row == 4) Add(new Line(Point(row, 850), Point(row, 850, 900)));
                    if (row != 7) Mark(row, 425, "2485mm", line);
                }
                Straight(8, 0, 500);
                Opening(8, 600, 100);
                Straight(8, 1300, 700);
                Opening(8, 1400, 100);
                Straight(8, 1500, 2000);
                Mark(8, 1000, "7025mm", ObjectId.Null);

                // 在洞正上方的横标仍属于横线，不能给穿过弧下方的竖线。
                Straight(9, 0, 850);
                Opening(9);
                Straight(9, 1150, 2000);
                var crossing = Add(new Line(Point(9, 1000, -800), Point(9, 1000, 800)));
                Mark(9, 1000, "8195mm", ObjectId.Null);

                // 两条折线在各自无标的末腿之间接独立弧，不能把其他腿的标借来用。
                // Xauto 即使只看到弧外的两组多段线和相邻有标直线，也必须整组保护。
                void Bend(params Point3d[] vertices)
                {
                    var polyline = new Polyline();
                    for (int i = 0; i < vertices.Length; i++)
                        polyline.AddVertexAt(i, new Point2d(vertices[i].X, vertices[i].Y), 0, 0, 0);
                    Add(polyline);
                }
                Bend(Point(10, 0, 800), Point(10, 0), Point(10, 850));
                Opening(10);
                Bend(Point(10, 1150), Point(10, 2000), Point(10, 2000, -800));
                var leadIn = Add(new Line(Point(10, -600, 800), Point(10, 0, 800)));
                var leadOut = Add(new Line(Point(10, 2000, -800), Point(10, 2600, -800)));
                Mark(10, -300, "1115mm", leadIn, 865);
                Mark(10, 2300, "1355mm", leadOut, -735);

                QuickLineCadSegment[] Scan(bool recognize, bool protect)
                    => QuickLineCadService.Scan(ctx, new QuickLineScanOptions
                    {
                        FrameBoundaries = bounds, IncludeUnlabelled = true,
                        SplitBentPolylines = recognize, IncludeDimensionSegments = recognize,
                        RecognizeManualHops = recognize, ProtectManualHops = protect
                    }).ToArray();
                QuickLineCadSegment[] Row(IEnumerable<QuickLineCadSegment> source, int row)
                    => source.Where(segment =>
                        Math.Abs(segment.MidPoint.Y - (y + row * spacing)) < 2000).ToArray();

                var scanned = Scan(true, false);
                var single = Row(scanned, 0).Single();
                Require(single.IsManualHop && single.IsCompleteManualHop
                    && single.LineId == second && single.LabelId == labelId
                    && single.LabelMillimetres == 4865 && Math.Abs(single.Length - 2000) < 1e-5
                    && single.PhysicalIds.SequenceEqual(new[] { first, arc, second })
                    && single.ManualHopSpans.Count == 1, "one logical cable, physical handles and measured value");
                var entry = new ParallelAnnotationOwnershipEntry { EntityId = labelId, Kind = "U1Q" };
                entry.HostHandles.Add(first.Handle.ToString());
                entry.HostHandles.Add(arc.Handle.ToString());
                entry.HostHandles.Add(second.Handle.ToString());
                var hosts = ParallelAnnotationOwnership.MapHostSegments(new[] { entry }, scanned);
                Require(hosts[labelId.Handle.ToString()].Single() == single, "all physical hosts resolve only once");

                var poly = Row(scanned, 1).Single();
                Require(poly.LineId == joined && poly.IsBridgePolyline && poly.IsCompleteManualHop
                    && poly.ManualHopSpans.Count == 1
                    && poly.LabelMillimetres == 3215 && poly.PhysicalIds.Count == 1, "joined polyline");
                var mixed = Row(scanned, 2).Single();
                Require(mixed.PhysicalIds.SequenceEqual(new[] { polyLeft, detached, polyRight })
                    && mixed.LabelMillimetres == 2105, "separate ARC and two polylines");
                var untouched = (Polyline)tr.GetObject(polyRight, OpenMode.ForRead);
                Require(untouched.NumberOfVertices == 4
                    && untouched.GetPoint3dAt(1) == untouched.GetPoint3dAt(2)
                    && untouched.GetBulgeAt(1) == 0, "duplicate straight vertices are preserved in CAD");
                var multi = Row(scanned, 3);
                Require(multi.Length == 4 && multi.All(item => item.HasMillimetreLabel)
                    && multi.Count(item => item.IsManualHop) == 2
                    && multi.All(item => !item.IsCompleteManualHop && item.PhysicalIds.Count == 1),
                    "do not combine independent values");
                foreach (int row in new[] { 4, 5, 6 })
                {
                    var rejected = Row(scanned, row);
                    Require(rejected.Length == (row == 4 ? 3 : 2)
                        && rejected.All(item => !item.IsManualHop), "no false join on row " + row);
                }
                Require(Row(scanned, 7).Length == 2 && Row(scanned, 7).All(item => !item.HasMillimetreLabel),
                    "an arc does not prove a cable");
                var chain = Row(scanned, 8).Single();
                Require(chain.PhysicalIds.Count == 5 && chain.ManualHopSpans.Count == 2
                    && chain.LabelMillimetres == 7025, "multiple openings keep one value");
                var crossed = Row(scanned, 9);
                Require(crossed.Single(item => item.IsManualHop).LabelMillimetres == 8195
                    && !crossed.Single(item => item.LineId == crossing).HasMillimetreLabel, "crossing competition");

                var bent = Row(scanned, 10);
                Require(bent.Count(item => item.IsPolyline) == 4
                    && bent.Where(item => item.IsPolyline).All(item => item.PartIndex > 0
                        && !item.IsCompleteManualHop && !item.HasMillimetreLabel),
                    "unlabelled bent legs do not create a cable across a detached arc");
                var protection = Scan(false, true);
                var guarded = Row(protection, 3);
                Require(guarded.Length == 4 && guarded.Count(item => item.IsBridgePolyline
                    && item.IsManualHop) == 2 && guarded.All(item => item.HasMillimetreLabel),
                    "Xauto retains both marked arms");
                var physicalBends = Row(protection, 10);
                Require(physicalBends.Length == 4 && physicalBends.Count(item => item.IsPolyline
                        && item.PartIndex == 0 && !item.HasMillimetreLabel) == 2
                    && physicalBends.Count(item => item.HasMillimetreLabel) == 2,
                    "Xauto keeps bent polylines whole and retains both attached marked lines");
                foreach (var scope in new[] { guarded, physicalBends })
                {
                    var inputs = scope.Select(item => new SketchProportionInput(item.Key,
                        new QuickLinePoint(item.Start.X, item.Start.Y), new QuickLinePoint(item.End.X, item.End.Y),
                        item.LabelMillimetres, true, false, 0, item.IsPolyline, item.IsBridgePolyline)).ToArray();
                    var plan = SketchProportionPlanner.Plan(inputs, 450);
                    Require(plan.Moves.Count == 0 && plan.Depths.Count == 0,
                        "Xauto protects both complete connected components and prevents further hops");
                }
                Require(Row(Scan(false, false), 0).All(item => !item.IsManualHop)
                    && !arc.IsErased && ((Arc)tr.GetObject(arc, OpenMode.ForRead)).Radius == 150
                    && ((Line)tr.GetObject(second, OpenMode.ForRead)).EndPoint == Point(0, 1150),
                    "ordinary scans and physical geometry unchanged");
            }
        }

        private static void Require(bool passed, string description)
        {
            if (!passed) throw new InvalidOperationException("Manual hop regression: " + description);
        }
    }
}
