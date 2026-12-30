using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Features.Fill;

namespace UNCAD.CadIntegration
{
    /// <summary>在 Core Console 隔离图内检查复制残留、手绘线和写入保护。</summary>
    internal static class RouteCopyRegression
    {
        internal static void Run(CadContext ctx)
        {
            const double x = -820000000, y = -780000000;
            const int shift = 40000;
            var a = new FrameRectangle("original", x - 500, y - 500, x + 38000, y + 35000);
            var b = new FrameRectangle("copy", x + shift - 500, y - 500, x + shift + 38000, y + 35000);
            ObjectId original, copy, stale, first, second, tie, reserve, hand, nearby, remote, poly;
            var points = new[]
            {
                new QuickLinePoint(x + shift, y + 18000),
                new QuickLinePoint(x + shift + 2000 * Math.Sqrt(3), y + 20000),
                new QuickLinePoint(x + shift + 2000 * Math.Sqrt(3), y + 24000)
            };
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                ObjectId Draw(double dx, double dy)
                    => ctx.AddToCurrentSpace(tr, new Line(new Point3d(x + dx, y + dy, 0),
                        new Point3d(x + dx + 6000, y + dy, 0)));
                ObjectId Mark(double dx, double dy, string s, double angle = 0)
                    => ctx.AddToCurrentSpace(tr, new DBText
                    {
                        Position = new Point3d(x + dx, y + dy, 0), Height = 180,
                        Rotation = angle, TextString = s
                    });

                // 先复制标，后画线，SOURCE 仍指向另一个有效图框。
                original = Draw(0, 0);
                stale = Mark(shift + 3000, 200, "7900mm");
                Require(QuickLineCadService.TryLinkLineAndLabel(ctx, tr, original, stale), "link original");
                copy = Draw(shift, 0);

                // 未选中的平行线也参与竞争，两边同距时不能按创建顺序绑定。
                first = Draw(shift, 4500);
                tie = Mark(shift + 3000, 4800, "3500mm");
                second = Draw(shift, 5100);

                // 预留更近，但已由本框确认，应在候选生成前过滤。手绘长短不按比例。
                nearby = Draw(shift, 9000);
                reserve = Mark(shift + 3000, 9050, "1000mm");
                hand = Mark(shift + 3000, 9300, "26400mm");
                remote = Draw(shift, 13000);
                Mark(shift + 3000, 15100, "6000mm");
                ctx.AddToCurrentSpace(tr, new MText
                {
                    Contents = @"共用桥架200Wx100H\P6000mm", TextHeight = 180,
                    Location = new Point3d(x + shift + 3000, y + 13100, 0)
                });

                var path = new Polyline(points.Length);
                for (int i = 0; i < points.Length; i++)
                    path.AddVertexAt(i, new Point2d(points[i].X, points[i].Y), 0, 0, 0);
                poly = ctx.AddToCurrentSpace(tr, path);
                Mark(shift + 1000 * Math.Sqrt(3) - 100, 19200, "3100mm", Math.PI / 6);
                Mark(shift + 2000 * Math.Sqrt(3) + 200, 22000, "5700mm", Math.PI / 2);
                tr.Commit();
            }

            var scan = FillRouteInspectionStage.Scan(ctx, null, new[] { a, b }, new[] { reserve });
            QuickLineCadSegment Find(ObjectId id) => scan.Segments.Single(s => s.LineId == id);
            Require(!Find(original).HasMillimetreLabel && Find(copy).LabelId == stale
                && Find(copy).IsGeometricLabel, "stale pointer cannot send a copy back to the original frame");
            var single = FillRouteInspectionStage.Scan(ctx, null, new[] { b }, new[] { reserve });
            Require(single.Segments.Single(s => s.LineId == copy).LabelId == stale,
                "a copy selected without the original can still recover its own label");
            Require(Find(nearby).LabelId == hand && Find(nearby).LabelMillimetres == 26400
                && scan.UnboundLabels.All(z => z.EntityId != reserve), "reserve cannot steal a hand-written label");
            Require(!Find(remote).HasMillimetreLabel, "creation order and shared tray cannot prove a cable label");
            Require(Find(first).HasAmbiguousLabel && Find(second).HasAmbiguousLabel
                && !Find(first).HasMillimetreLabel && !Find(second).HasMillimetreLabel
                && scan.UnboundLabels.Any(l => l.EntityId == tie && l.IsAmbiguous), "equal distances require review");
            var selected = QuickLineCadService.Scan(ctx, new QuickLineScanOptions
            {
                RootLineId = first, FrameBoundaries = new[] { b },
                IncludeUnlabelled = true, KeepUnframedSegments = true
            }).Single(s => s.LineId == first);
            Require(selected.HasAmbiguousLabel && !QuickLineCadService.TryWriteSegmentMillimetre(ctx, selected, 9999),
                "U1LX must not create or overwrite a contested label");
            Require(scan.Segments.Count(s => s.LineId == poly && s.HasMillimetreLabel) == 2,
                "a hand-drawn two-leg polyline must contribute both labels");
            var member = new ParallelRunMember
            {
                Handle = poly.Handle.ToString(), LengthMm = 8000, Vertices = points.ToList()
            };
            var totals = ParallelRunGeometry.CollectU1LMillimetresByLineHandle(ctx, new[] { member });
            Require(totals.TryGetValue(member.Handle, out double mm) && Math.Abs(mm - 8800) < 0.001,
                "U1Q must use 3100 + 5700 once, independent of physical scale");
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                Require(QuickLineMetadataStore.ReadAssociatedLineHandle(tr.GetObject(stale, OpenMode.ForRead))
                    == original.Handle.ToString(), "inspection must not repoint a stale record");
                Require(((DBText)tr.GetObject(tie, OpenMode.ForRead)).TextString == "3500mm",
                    "contested label text must be unchanged");
                tr.Commit();
            }
            CheckSummaryFields(ctx);
            CheckIsolatedSources(ctx);
            CheckCopiedTray(ctx);
            CheckLocalCopies(ctx);
        }

        private static void CheckLocalCopies(CadContext ctx)
        {
            const double origin = -450000000;
            var frame = new FrameRectangle("copied-label", origin - 500, origin - 500,
                origin + 8000, origin + 26000);
            ObjectId owner, primary, copy, target, tie, left, right, occupied, manual, extra;
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                ObjectId Cable(double y) => ctx.AddToCurrentSpace(tr, new Line(
                    new Point3d(origin, origin + y, 0), new Point3d(origin + 6000, origin + y, 0)));
                ObjectId Mark(double y, string text) => ctx.AddToCurrentSpace(tr, new DBText
                {
                    Position = new Point3d(origin + 3000, origin + y, 0), Height = 180, TextString = text
                });
                owner = Cable(0);
                target = Cable(6000);
                left = Cable(12000);
                right = Cable(12600);
                occupied = Cable(20000);
                // 副本先于原标出现。远处的副本只能领取空线，不能抢手写标或靠句柄破平局。
                copy = Mark(6220, "3400mm");
                tie = Mark(12300, "8100mm");
                extra = Mark(20100, "9200mm");
                manual = Mark(20200, "5600mm");
                primary = Mark(180, "2000mm");
                foreach (var id in new[] { copy, tie, extra, primary })
                    Require(QuickLineCadService.TryLinkLineAndLabel(ctx, tr, owner, id), "copy same-frame link");
                tr.Commit();
            }

            var scan = FillRouteInspectionStage.Scan(ctx, null, new[] { frame });
            QuickLineCadSegment Segment(ObjectId id) => scan.Segments.Single(s => s.LineId == id);
            Require(Segment(owner).LabelId == primary && !Segment(owner).HasAmbiguousLabel
                && Segment(target).LabelId == copy && Segment(target).IsGeometricLabel
                && Segment(occupied).LabelId == manual, "recover the unique vacant cable only");
            Require(!Segment(left).HasMillimetreLabel && !Segment(right).HasMillimetreLabel
                && scan.UnboundLabels.Any(t => t.EntityId == tie && t.IsAmbiguous)
                && scan.UnboundLabels.Any(t => t.EntityId == extra && t.IsAmbiguous),
                "tied and occupied candidates remain unresolved");
            using var read = ctx.Db.TransactionManager.StartTransaction();
            Require(QuickLineMetadataStore.ReadAssociatedLineHandle(read.GetObject(copy, OpenMode.ForRead))
                == owner.Handle.ToString(), "scanning must not rewrite a stored link");
        }

        private static void CheckIsolatedSources(CadContext ctx)
        {
            const double o = -490000000;
            var point = new Point3d(o, o, 0);
            ObjectId dim, loose;
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                dim = ctx.AddToCurrentSpace(tr, new AlignedDimension(point,
                    point + new Vector3d(1200, 0, 0), point + new Vector3d(600, 500, 0),
                    "2200mm", ctx.Db.Dimstyle));
                loose = ctx.AddToCurrentSpace(tr, new DBText
                {
                    TextString = "300mm", Height = 120, Rotation = Math.PI / 2,
                    Position = point + new Vector3d(200000, 0, 0)
                });
                tr.Commit();
            }
            var dims = new[] { new FrameRectangle("dim", o - 1000, o - 1000, o + 3000, o + 3000) };
            var labels = new[] { new FrameRectangle("orphan", o + 199000, o - 1000, o + 202000, o + 3000) };
            var dimension = FillRouteInspectionStage.Scan(ctx, null, dims);
            Require(dimension.Segments.Single(s => s.LineId == dim).LabelMillimetres == 2200,
                "native dimension counts even when the frame has no LINE");
            var orphan = FillRouteInspectionStage.Scan(ctx, null, labels);
            Require(orphan.Segments.Count == 0 && orphan.UnboundLabels.Single().EntityId == loose,
                "a lone manual millimetre label must still be reported");
        }

        private static void CheckCopiedTray(CadContext ctx)
        {
            const double o = -410000000;
            var a = new FrameRectangle("a", o - 1000, o - 1000, o + 10000, o + 3000);
            var b = new FrameRectangle("b", o + 19000, o - 1000, o + 30000, o + 3000);
            ObjectId original, copy, tray, text;
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                ObjectId Cable(double x)
                {
                    var id = ctx.AddToCurrentSpace(tr, new Line(new Point3d(x, o, 0), new Point3d(x + 6000, o, 0)));
                    ctx.AddToCurrentSpace(tr, new DBText
                    {
                        TextString = "4800mm", Height = 180, Position = new Point3d(x + 3000, o - 220, 0)
                    });
                    return id;
                }
                original = Cable(o);
                copy = Cable(o + 20000);
                var line = new Line(new Point3d(o + 20000, o + 350, 0), new Point3d(o + 26000, o + 350, 0));
                var note = new DBText
                {
                    TextString = "梯形桥架200Wx100H-5200mm", Height = 180,
                    Position = new Point3d(o + 21000, o + 600, 0)
                };
                tray = ctx.AddToCurrentSpace(tr, line);
                text = ctx.AddToCurrentSpace(tr, note);
                Require(ParallelAnnotationMetadata.EnsureApplication(ctx.Db, tr), "register copied tray");
                foreach (Entity entity in new Entity[] { line, note })
                    ParallelAnnotationMetadata.Set(entity, "U1Q", original.Handle.ToString());
                tr.Commit();
            }
            var scan = FillRouteInspectionStage.Scan(ctx, null, new[] { a, b });
            using var read = ctx.Db.TransactionManager.StartTransaction();
            var outputs = ParallelAnnotationOwnership.Collect(ctx, read, null, new[] { a, b });
            var texts = RouteAnnotationTextReader.Collect(ctx, read, new[] { a, b });
            FillRouteInspection Inspect(FrameRectangle bounds)
                => FillRouteInspectionStage.Inspect(ctx, read, Array.Empty<ObjectId>(), scan.Segments,
                    bounds, outputs, texts, scan.UnboundLabels);
            var source = Inspect(a);
            var local = Inspect(b);
            Require(source.AnnotationRuns.Count == 0 && source.Channels.Count == 0
                && local.AnnotationRuns.Single().HostHandles.Single() == copy.Handle.ToString()
                && local.AnnotationRuns.Single().LengthMillimetres == 5200,
                "a stale copied tray belongs in the local preview once, never in the original");
            Require(local.AnnotationRuns.Single().RecoveredBy == "红线就近"
                && !local.RouteIssues.Any(issue => issue.Contains("原关联失效") || issue.Contains("按偏移线就近恢复")),
                "a uniquely resolved tray retains its source without a review warning");
            Require(new[] { source, local }.All(r => r.ParallelOutputs.Count == 0
                && r.LayerPlan != null && !r.LayerPlan.Moves.Any(p => p.Key == tray || p.Key == text)),
                "a recovered tray does not confer ownership for layer or style changes");
            read.Commit();
        }

        private static void CheckSummaryFields(CadContext ctx)
        {
            const double o = -650000000;
            ObjectId label, ordinary, line;
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                var bt = (BlockTable)tr.GetObject(ctx.Db.BlockTableId, OpenMode.ForWrite);
                ObjectId Note(string name, double y)
                {
                    var definition = new BlockTableRecord { Name = name };
                    bt.Add(definition);
                    tr.AddNewlyCreatedDBObject(definition, true);
                    var tag = new AttributeDefinition
                    {
                        Tag = "INFO2", Position = Point3d.Origin, Height = 180, TextString = "2100mm"
                    };
                    definition.AppendEntity(tag);
                    tr.AddNewlyCreatedDBObject(tag, true);
                    var reference = new BlockReference(new Point3d(o + 3000, y, 0), definition.Id);
                    ctx.AddToCurrentSpace(tr, reference);
                    var text = new AttributeReference();
                    text.SetAttributeFromBlock(tag, reference.BlockTransform);
                    text.TextString = tag.TextString;
                    reference.AttributeCollection.AppendAttribute(text);
                    tr.AddNewlyCreatedDBObject(text, true);
                    return text.Id;
                }
                line = ctx.AddToCurrentSpace(tr, new Line(new Point3d(o, o, 0), new Point3d(o + 6000, o, 0)));
                label = Note(FrameRegionCollector.CurrentFrameName + "$7214$", o + 25);
                ordinary = Note("U_ROUTE_DIAGNOSTIC_NOTE", o + 200);
                tr.Commit();
            }
            var bounds = new[] { new FrameRectangle("summary", o - 500, o - 500, o + 6500, o + 900) };
            var scan = FillRouteInspectionStage.Scan(ctx, null, bounds);
            Require(scan.Segments.Single(s => s.LineId == line).LabelId == ordinary
                && scan.UnboundLabels.All(t => t.EntityId != label),
                "frame summary fields stay out of the cable scan, same-tag drafting blocks stay eligible");
        }

        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Copy regression: " + message);
        }
    }
}
