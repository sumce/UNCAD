using System;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Geometry;
using UNCAD.Features.Fill;

namespace UNCAD.CadIntegration
{
    internal static class RouteClearanceRegression
    {
        internal static void Run(CadContext ctx)
        {
            const double x = 68500000, y = 97500000;
            using var tr = ctx.Db.TransactionManager.StartTransaction();
            Point3d P(double dx, double dy) => new Point3d(x + dx, y + dy, 0);
            ObjectId Add(Entity e) => ctx.AddToCurrentSpace(tr, e);
            ObjectId LineAt(double a, double b, double dy) => Add(new Line(P(a, dy), P(b, dy)));
            DBText Mark(double dx, double dy, string name)
            {
                var text = new DBText { Position = P(dx, dy), Height = 85, TextString = name };
                Add(text);
                return text;
            }
            var frame = new FrameRectangle("probe", x - 1000, y - 2000, x + 9000, y + 28000);
            var host = LineAt(0, 6000, 0);
            var label = Mark(2650, -40, "1285mm");
            var cross = Add(new Line(P(2800, -900), P(2800, 900)));
            LineAt(0, 2800, 5000);
            LineAt(3200, 6000, 5000);
            Add(new Arc(P(3000, 5000), 200, 0, Math.PI));
            var hop = Mark(800, 5120, "2895mm");
            LineAt(0, 6000, 10000);
            var reserve = Mark(1300, 10020, "1000mm");
            var old = LineAt(0, 6000, 15000);
            var linked = Mark(700, 15150, "4000mm");
            Require(QuickLineCadService.TryLinkOpenLabel(ctx, tr, old, linked, confirm: true),
                "U1LX fixture");
            QuickLineCadSegment[] Scan(bool legs = false) => QuickLineCadService.Scan(ctx,
                new QuickLineScanOptions { FrameBoundaries = new[] { frame },
                    RecognizeManualHops = true, SplitBentPolylines = legs }).ToArray();
            string Apply(bool avoid)
            {
                var selection = new FillSelection { Region = new FrameRegionGroup { Boundary = frame } };
                var inspection = new FillRouteInspection { Segments = Scan(true).ToList() };
                return FillAnnotationStage.Apply(ctx, tr, new[] { (selection, inspection) }, avoid);
            }

            Require(Scan().Any(s => s.LabelId == hop.ObjectId && s.PhysicalIds.Count == 3),
                "grouped ARC fixture");
            Require(Apply(false) == "" && label.Position == P(2650, -40), "no confirmation");
            string first = Apply(true);
            var moved = label.Position;
            Require(moved != P(2650, -40) && label.TextString == "1285mm"
                && label.Height == 85 && label.Rotation == 0, "collision " + first);
            var ext = label.GeometricExtents;
            Require((ext.MaxPoint.X < x + 2800 || ext.MinPoint.X > x + 2800)
                && (ext.MaxPoint.Y < y || ext.MinPoint.Y > y), "clear both real lines");
            Require(((Line)tr.GetObject(host, OpenMode.ForRead)).StartPoint == P(0, 0)
                && ((Line)tr.GetObject(cross, OpenMode.ForRead)).EndPoint == P(2800, 900),
                "cable endpoints unchanged");
            Require(reserve.Position == P(1300, 10020), "D-043 reserve guard");
            Require(label.XData == null && hop.XData == null, "hand-drawn label data unchanged");
            Require(QuickLineMetadataStore.HasCompletionMarker(linked)
                && QuickLineMetadataStore.ReadAssociatedLineHandle(linked) == old.Handle.ToString(),
                "keep existing association and completion marker");
            Require(Scan().Any(s => s.LabelId == label.ObjectId && s.LineId == host && s.IsGeometricLabel),
                "moved mark stays on the original cable");
            Require(Apply(true).Contains("避让毫米标 0") && label.Position == moved, "idempotence");

            var bend = new Polyline();
            bend.AddVertexAt(0, new Point2d(x, y + 23500), 0, 0, 0);
            bend.AddVertexAt(1, new Point2d(x + 4000, y + 23500), 0, 0, 0);
            bend.AddVertexAt(2, new Point2d(x + 4000, y + 27000), 0, 0, 0);
            var bendId = Add(bend);
            var leg = Mark(4040, 25100, "3785mm");
            leg.Rotation = Math.PI / 2;
            var scope = new XAutoScopeDescriptor { TargetBoundary = frame, SearchBoundary = frame,
                Segments = Scan().Where(s => s.LineId == bendId).ToList() };
            var scopes = new[] { scope };
            RouteAnnotationCorrection.UseAnnotationSegments(scopes, Scan(true));
            Require(scope.Segments.Count == 2 && scope.Segments.Single(s => s.PartIndex == 2)
                .LabelId == leg.ObjectId, "bend leg membership");
            RouteAnnotationCorrection.Apply(ctx, tr, scopes);
            var box = leg.GeometricExtents;
            Require(box.MaxPoint.X < x + 4000 || box.MinPoint.X > x + 4000, "bend leg clearance");
            Require(leg.TextString == "3785mm" && leg.XData == null, "preserve original leg mark");
            tr.Abort();
        }

        private static void Require(bool ok, string context)
        {
            if (!ok) throw new InvalidOperationException("Route clearance: " + context);
        }
    }
}
