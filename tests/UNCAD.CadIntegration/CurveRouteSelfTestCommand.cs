using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Excel;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Features.Fill;
using UNCAD.Infra;

namespace UNCAD.CadIntegration
{
    /// <summary>
    /// UNCAD_CURVE_ROUTE_SELFTEST（3.8.0.1）：旧图框里电缆段不是普通 LINE 的
    /// 几种画法——闭合但退化成一根线的多段线、三维多段线、样条曲线、以及用
    /// 线性标注代替的 300mm 短线（标注旁边另放一个「300mm」文字）。断言扫描器
    /// 都能认出线段、毫米标都归属到线段；线性标注只在填充/U1U 扫描里当线段，
    /// U1LX 默认口径不变。只读（只加临时实体）。
    /// </summary>
    public sealed class CurveRouteSelfTestCommand
    {
        [CommandMethod("UNCAD_CURVE_ROUTE_SELFTEST")]
        public void Run()
        {
            string result = "PASS";
            try { RunCore(); }
            catch (System.Exception ex) { result = ex.ToString(); }
            string path = Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT");
            if (!string.IsNullOrEmpty(path)) File.WriteAllText(path, result);
            Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n" + result + "\n");
        }

        private static void RunCore()
        {
            var ctx = new CadContext(Application.DocumentManager.MdiActiveDocument);
            const double o = 700000000;
            ObjectId closedPolyline, polyline3d, spline, dimension;
            using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
            {
                Require(QuickLineMetadataStore.EnsureApplication(ctx.Db, tr), "U1LX metadata app");
                Require(ParallelAnnotationMetadata.EnsureApplication(ctx.Db, tr),
                    "parallel metadata app");

                // ① 闭合但三个顶点共线的多段线（视觉上就是一根线）。
                var closed = new Polyline(3);
                closed.AddVertexAt(0, new Point2d(o, o), 0, 0, 0);
                closed.AddVertexAt(1, new Point2d(o + 500, o), 0, 0, 0);
                closed.AddVertexAt(2, new Point2d(o + 1000, o), 0, 0, 0);
                closed.Closed = true;
                closedPolyline = ctx.AddToCurrentSpace(tr, closed);
                Label(ctx, tr, "700mm", o + 500, o + 250);

                // ② 三维多段线。
                var poly3d = new Polyline3d(Poly3dType.SimplePoly,
                    new Point3dCollection
                    {
                        new Point3d(o, o + 2000, 0),
                        new Point3d(o + 1500, o + 2000, 0)
                    }, false);
                polyline3d = ctx.AddToCurrentSpace(tr, poly3d);
                Label(ctx, tr, "1500mm", o + 750, o + 2250);

                // ③ 样条曲线（四个拟合点共线）。
                var fit = new Point3dCollection
                {
                    new Point3d(o, o + 4000, 0),
                    new Point3d(o + 500, o + 4000, 0),
                    new Point3d(o + 1100, o + 4000, 0),
                    new Point3d(o + 1600, o + 4000, 0)
                };
                var splineEntity = new Spline(fit, 3, 0.0);
                spline = ctx.AddToCurrentSpace(tr, splineEntity);
                Label(ctx, tr, "1600mm", o + 800, o + 4250);

                // ④ 线性标注代替 300mm 短线：标注本身没有替代文字（量出来
                // 300），旁边另放一个「300mm」文字——现场就是这种画法。
                var dim = new AlignedDimension(
                    new Point3d(o, o + 6000, 0), new Point3d(o + 300, o + 6000, 0),
                    new Point3d(o + 150, o + 6500, 0), "",
                    ctx.Db.Dimstyle);
                dimension = ctx.AddToCurrentSpace(tr, dim);
                Label(ctx, tr, "300mm", o + 150, o + 6250);
                tr.Commit();
            }

            var boundary = new FrameRectangle("curve-routes", o - 1000, o - 1000,
                o + 4000, o + 8000);
            QuickLineScanResult scan = QuickLineCadService.ScanDetailed(ctx,
                new QuickLineScanOptions
                {
                    IncludeUnlabelled = true,
                    IncludeDimensionSegments = true,
                    FrameBoundaries = new[] { boundary }
                });

            QuickLineCadSegment closedSegment = Find(scan, closedPolyline);
            Require(closedSegment != null && closedSegment.LabelText == "700mm",
                "closed collinear polyline is a 700mm segment");
            QuickLineCadSegment p3dSegment = Find(scan, polyline3d);
            Require(p3dSegment != null && p3dSegment.LabelText == "1500mm",
                "3D polyline is a 1500mm segment");
            QuickLineCadSegment splineSegment = Find(scan, spline);
            Require(splineSegment != null && splineSegment.LabelText == "1600mm",
                "spline is a 1600mm segment");
            QuickLineCadSegment dimensionSegment = Find(scan, dimension);
            Require(dimensionSegment != null && dimensionSegment.IsDimension,
                "the linear dimension becomes a synthetic segment");
            Require(dimensionSegment.LabelText == "300mm"
                && dimensionSegment.LabelMillimetres == 300.0,
                "the 300mm text binds to the dimension segment");
            Require(!scan.UnboundLabels.Any(item =>
                    item.Text.IndexOf("300mm", StringComparison.Ordinal) >= 0),
                "300mm is not reported as an unbound label");

            FillRouteInspection inspection;
            using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
            {
                inspection = FillRouteInspectionStage.Inspect(ctx, tr,
                    new ObjectId[0], scan.Segments, boundary, null, null,
                    scan.UnboundLabels, new FillSelection());
                tr.Commit();
            }
            Require(inspection.Segments.Count == 4,
                "four curve segments in scope, got " + inspection.Segments.Count);
            Require(!inspection.UnlabelledSegmentHandles.Any(handle =>
                    IsHandleOf(handle, closedPolyline) || IsHandleOf(handle, polyline3d)
                    || IsHandleOf(handle, spline) || IsHandleOf(handle, dimension)),
                "no curve segment is reported as unlabelled");

            // U1LX 默认口径：不把标注当线段（填充扫描才打开）。
            QuickLineScanResult legacy = QuickLineCadService.ScanDetailed(ctx,
                new QuickLineScanOptions
                {
                    IncludeUnlabelled = true,
                    FrameBoundaries = new[] { boundary }
                });
            Require(Find(legacy, dimension) == null,
                "dimension segments stay off for the default U1LX scan");

            // 同一个横排毫米标，写入 U1LX 的在役线关联后不能再被吸收为预留。
            foreach (QuickLineCadSegment segment in new[] { p3dSegment, splineSegment })
            {
                var ids = new[] { segment.LabelId };
                Require(DeviceReserveMarkerReader.CollectInSelection(ctx, ids).Hits.Count == 1,
                    "unlinked horizontal text has reserve marker form: " + segment.LabelText);
                using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    Require(QuickLineCadService.TryLinkLineAndLabel(ctx, tr,
                        segment.LineId, segment.LabelId), "link curve: " + segment.LabelText);
                    tr.Commit();
                }
                Require(DeviceReserveMarkerReader.CollectInSelection(ctx, ids).Hits.Count == 0,
                    "linked curve label must stay a cable length: " + segment.LabelText);
            }
            VerifyDuplicateAssociation(ctx, o + 100000);
            VerifySuppressedDimension(ctx, o + 200000);
            MultiLabelRegression.Run(ctx, o + 300000);
        }

        private static void VerifySuppressedDimension(CadContext ctx, double origin)
        {
            var a = new Point3d(origin, origin, 0);
            var b = a + new Vector3d(3000, 0, 0);
            ObjectId dimension, label;
            using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
            {
                dimension = ctx.AddToCurrentSpace(tr, new AlignedDimension(a, b,
                    a + new Vector3d(1500, 500, 0), " ", ctx.Db.Dimstyle));
                label = Label(ctx, tr, "2600mm", origin + 1500, origin + 200);
                tr.Commit();
            }
            var scan = QuickLineCadService.ScanDetailed(ctx, new QuickLineScanOptions
            {
                IncludeDimensionSegments = true,
                FrameBoundaries = new[] { new FrameRectangle("converted", origin - 1000,
                    origin - 1000, origin + 4000, origin + 1000) }
            });
            var segment = Find(scan, dimension);
            Require(segment != null && segment.IsDimension && segment.LabelId == label
                && segment.LabelMillimetres == 2600,
                "suppressed U1DT geometry must not replace the editable label with its 3000 measurement");
        }

        private static void VerifyDuplicateAssociation(CadContext ctx, double origin)
        {
            var a = new Point3d(origin, origin, 0);
            var b = a + new Vector3d(3000, 0, 0);
            var c = b + new Vector3d(3000, 0, 0);
            ObjectId first, second, original, duplicate;
            using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
            {
                first = ctx.AddToCurrentSpace(tr, new Line(a, b));
                original = Label(ctx, tr, "2000mm", a.X + 1500, a.Y);
                second = ctx.AddToCurrentSpace(tr, new Line(b, c));
                duplicate = Label(ctx, tr, "3400mm", b.X + 1500, b.Y);
                foreach (ObjectId label in new[] { original, duplicate })
                    Require(QuickLineCadService.TryLinkLineAndLabel(ctx, tr, first, label),
                        "two labels explicitly reference the first line");
                ctx.AddToCurrentSpace(tr, new AlignedDimension(a, b,
                    a + new Vector3d(1500, 500, 0), "", ctx.Db.Dimstyle));
                tr.Commit();
            }

            QuickLineScanResult Scan() => QuickLineCadService.ScanDetailed(ctx,
                new QuickLineScanOptions { RootLineId = first, IncludeUnlabelled = true });
            QuickLineScanResult scan = Scan();
            Require(Find(scan, first).LabelId == original
                && Find(scan, second).LabelId.IsNull
                && scan.UnboundLabels.Any(label => label.EntityId == duplicate),
                "a duplicate live association must not migrate to the next line");
            Require(QuickLineCadService.TryWriteSegmentMillimetre(ctx, Find(scan, first), 4200),
                "explicit U1LX entry must succeed");
            QuickLineCadSegment updated = Find(Scan(), first);
            Require(updated.HasCompletionMarker && updated.LabelMillimetres == 4200,
                "an old dimension must not override the confirmed measurement");
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                // A copy left beside the same cable is a genuine edit conflict.
                var copy = (DBText)tr.GetObject(duplicate, OpenMode.ForWrite);
                copy.Position = a + new Vector3d(1500, 100, 0);
                tr.Commit();
            }
            var conflict = Find(Scan(), first);
            Require(conflict.HasAmbiguousLabel
                && !QuickLineCadService.TryWriteSegmentMillimetre(ctx, conflict, 8600)
                && Find(Scan(), first).LabelMillimetres == 4200,
                "two plausible live labels cannot be edited as though they were unique");
        }

        private static QuickLineCadSegment Find(QuickLineScanResult scan, ObjectId id)
            => scan.Segments.FirstOrDefault(segment => segment.LineId == id);

        private static bool IsHandleOf(string handle, ObjectId id)
            => string.Equals(handle, id.Handle.ToString(),
                StringComparison.OrdinalIgnoreCase);

        private static ObjectId Label(CadContext ctx, Transaction tr, string text,
            double x, double y)
        {
            return ctx.AddToCurrentSpace(tr, new DBText
            {
                TextString = text,
                Height = 180,
                Position = new Point3d(x, y, 0)
            });
        }

        private static void Require(bool condition, string what)
        {
            if (!condition) throw new InvalidOperationException("FAILED: " + what);
        }
    }
}
