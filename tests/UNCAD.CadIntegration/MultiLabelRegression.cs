using System;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Geometry;
using UNCAD.Features.Fill;
using UNCAD.Infra;

namespace UNCAD.CadIntegration
{
    internal static class MultiLabelRegression
    {
        internal static void Run(CadContext ctx, double origin)
        {
            var boundary = new FrameRectangle("ratio", origin - 1000, origin - 1000,
                origin + 15000, origin + 40000);
            var selection = new FillSelection
            {
                Region = new FrameRegionGroup { Handle = "ratio", Boundary = boundary }
            };
            Point3d P(double x, double y) => new Point3d(origin + x, origin + y, 0);
            ObjectId Text(Transaction tr, double x, double y, string value) =>
                ctx.AddToCurrentSpace(tr, new DBText { Height = 150, TextString = value, Position = P(x, y) });
            ObjectId source, first, middle, last, parallel, disputed, overlap, two, reserve, excluded;
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                // 实体绘制方向反转，文字创建顺序与投影顺序不同。已有关联必须仍指向左边的 1000mm。
                source = ctx.AddToCurrentSpace(tr, new Line(P(12000, 0), P(0, 0))
                    { ColorIndex = 5, LinetypeScale = 3.0, Thickness = 12 });
                middle = ctx.AddToCurrentSpace(tr, new MText { Attachment = AttachmentPoint.MiddleCenter,
                    TextHeight = 150, Location = P(5200, -170), Contents = "2000mm" });
                last = Text(tr, 8800, 70, "3000mm");
                first = Text(tr, 2050, 70, "1000mm");
                Check(QuickLineCadService.TryLinkLineAndLabel(ctx, tr, source, first), "existing association");
                two = ctx.AddToCurrentSpace(tr, new Line(P(0, 6000), P(12000, 6000)));
                Text(tr, 2550, 6070, "1500mm");
                Text(tr, 8550, 6070, "1500mm");

                parallel = ctx.AddToCurrentSpace(tr, new Line(P(0, 12000), P(12000, 12000)));
                disputed = ctx.AddToCurrentSpace(tr, new Line(P(0, 12200), P(12000, 12200)));
                Text(tr, 2600, 12050, "700mm");
                Text(tr, 8600, 12050, "900mm");
                overlap = ctx.AddToCurrentSpace(tr, new Line(P(0, 18000), P(12000, 18000)));
                Text(tr, 4200, 18070, "1000mm");
                Text(tr, 4200, 18070, "1000mm");
                reserve = ctx.AddToCurrentSpace(tr, new Line(P(0, 24000), P(12000, 24000)));
                Text(tr, 2400, 24070, "2000mm");
                excluded = Text(tr, 8300, 24070, "1000mm");
                tr.Commit();
            }
            QuickLineScanResult Read() => FillRouteInspectionStage.Scan(ctx,
                FillDrawingStyleSettings.Capture(), new[] { boundary }, new[] { excluded });
            var plain = QuickLineCadService.ScanDetailed(ctx, new QuickLineScanOptions
                { FrameBoundaries = new[] { boundary } });
            Check(plain.Segments.Count(s => s.LineId == source) == 1
                && plain.Segments.All(s => s.ProportionalPartCount == 0), "disabled / U1LX physical scan");
            var scan = Read();
            var parts = scan.Segments.Where(s => s.LineId == source).ToArray();
            Check(parts.Length == 3 && parts.All(p => p.ProportionalPartCount == 3)
                && parts.Select(p => p.LabelId).SequenceEqual(new[] { last, middle, first })
                && parts.Select(p => p.Key).Distinct().Count() == 3, "order and part identities");
            Check(parts[0].Start == P(12000, 0) && parts[0].End == P(6000, 0)
                && parts[1].End == P(2000, 0) && parts[2].End == P(0, 0)
                && parts.Sum(p => p.LabelMillimetres) == 6000, "geometry follows values, not text spacing");
            Check(scan.Segments.Count(s => s.LineId == two && s.Length == 6000) == 2,
                "distinct identical labels both count");
            foreach (var id in new[] { parallel, disputed, overlap, reserve })
                Check(scan.Segments.Single(s => s.LineId == id).ProportionalPartCount == 0,
                    "disputed, duplicate or excluded mark left intact");
            var inspection = new FillRouteInspection { Segments = scan.Segments.ToList() };
            string Apply(Transaction tr) => FillAnnotationStage.Apply(ctx, tr,
                new[] { (selection, inspection) }, false);

            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                var line = (Line)tr.GetObject(source, OpenMode.ForRead);
                Check(line.Length == 12000, "inspection must be read-only");
                Check(Apply(tr).Contains("2 根直线") && line.Length == 2000, "write independent of avoidance");
                tr.Abort();
            }
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                Check(((Line)tr.GetObject(source, OpenMode.ForRead)).Length == 12000, "parent rollback");
                ((DBText)tr.GetObject(last, OpenMode.ForWrite)).TextString = "3050mm";
                Check(Apply(tr).Contains("保留原线")
                    && ((Line)tr.GetObject(source, OpenMode.ForRead)).Length == 12000,
                    "changed text cancels the whole group");
                tr.Abort();
            }
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                Check(Apply(tr).Contains("5 段"), "committed split count");
                tr.Commit();
            }

            var again = Read();
            Check(!again.Segments.Any(s => s.ProportionalPartCount > 0), "rescan must be idempotent");
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                foreach (var part in parts)
                {
                    var child = again.Segments.Single(s => s.LabelId == part.LabelId);
                    var line = (Line)tr.GetObject(child.LineId, OpenMode.ForRead);
                    Check(child.Start == part.Start && child.End == part.End && child.LabelText == part.LabelText
                        && line.ColorIndex == 5 && line.Thickness == 12 && line.LinetypeScale == 3,
                        "child shape, measurement and style");
                    var text = (Entity)tr.GetObject(child.LabelId, OpenMode.ForRead);
                    var bounds = text.GeometricExtents;
                    var center = bounds.MinPoint + (bounds.MaxPoint - bounds.MinPoint) * .5;
                    Check(Math.Abs(center.X - part.Midpoint.X) < 1e-4
                        && Math.Abs(center.Y - part.OriginalLabelCenter.Y) < 1e-4,
                        "moved along axis without changing side or offset");
                    string link = QuickLineMetadataStore.ReadAssociatedLineHandle(text);
                    Check(child.LabelId == first ? child.LineId == source && link == source.Handle.ToString()
                        : string.IsNullOrEmpty(link), "retain the live link only, do not tag unlinked legacy text");
                }
            }
        }

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Multi-label route: " + message);
        }
    }
}
