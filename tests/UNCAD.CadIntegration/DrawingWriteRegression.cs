using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;

namespace UNCAD.CadIntegration
{
    /// <summary>用实际预选、归属、扫描与事务路径验证重做后的图面，不能只检查返回数量。</summary>
    public sealed partial class U1QSelfTestCommand
    {
        private static void VerifyRunReplacement(CadContext ctx)
        {
            VerifyOverlappingSource(ctx, false);
            VerifyOverlappingSource(ctx, true);
            var sources = new List<ObjectId>();
            try
            {
                const double x = 81000000, y = 84000000;
                using (var tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    sources.Add(ctx.AddToCurrentSpace(tr, new Line(
                        new Point3d(x, y, 0), new Point3d(x + 3000, y, 0))));
                    sources.Add(ctx.AddToCurrentSpace(tr, new Line(
                        new Point3d(x + 3000, y, 0), new Point3d(x + 3000, y + 2000, 0))));
                    sources.Add(ctx.AddToCurrentSpace(tr, new Line(
                        new Point3d(x, y + 5000, 0), new Point3d(x + 3500, y + 5000, 0))));
                    tr.Commit();
                }
                var pair = sources.Take(2).ToList();
                ObjectId a = pair[0], b = pair[1], c = sources[2];
                foreach (string kind in new[] { "U1Q", "U1C" })
                {
                    bool tray = kind == "U1Q";
                    int Generate(ObjectId[] ids, bool failOtherRun = false)
                    {
                        ctx.Ed.SetImpliedSelection(ids);
                        double offset = 15;
                        var selection = SelectionService.PickCurvesWithOffset(ctx, "", "",
                            ref offset, null);
                        SelectionService.ClearPickFirst(ctx);
                        Require(selection?.Length == ids.Length, kind + " preselection");
                        return ParallelCurveAnnotator.AddRuns(ctx, selection,
                            RunOptions(kind, (short)(tray ? 1 : 6), true, offset), run =>
                                failOtherRun && run.Members.Any(m => m.Handle == c.Handle.ToString())
                                    ? null : tray
                                        ? AnnotationLabelPair.Build("梯形桥架200Wx100H",
                                            BridgeLabelFormatter.FormatLengthText(run.EstimatedLengthMm))
                                        : AnnotationLabelPair.Build("镀锌穿线管25mm", "2000mm"));
                    }

                    Require(Generate(sources.ToArray()) == 2, kind + " initial two runs");
                    var other = ReadRunGenerated(ctx.Db, new List<ObjectId> { c }, kind);
                    foreach (string mode in new[] { "generated", "A", "B", "both", "mixed" })
                    {
                        var previous = ReadRunGenerated(ctx.Db, pair, kind);
                        ObjectId curve = previous.Single(id => IsCurve(ctx.Db, id));
                        ObjectId[] pick = mode == "generated" ? new[] { curve }
                            : mode == "A" ? new[] { a } : mode == "B" ? new[] { b }
                            : mode == "both" ? pair.ToArray() : new[] { curve, b, c };
                        string step = kind + " " + mode;
                        Require(Generate(pick, true) == 1, step + " complete run");
                        var updated = ReadRunGenerated(ctx.Db, pair, kind);
                        Require(updated.Count == 2 && previous.All(id => id.IsErased)
                            && !a.IsErased && !b.IsErased, step + " replaced outputs only");
                        Require(other.Count == 2 && other.All(id => !id.IsErased),
                            step + " untouched or failed run preserved");
                        using (var tr = ctx.Db.TransactionManager.StartTransaction())
                        {
                            foreach (ObjectId id in updated)
                            {
                                Entity entity = (Entity)tr.GetObject(id, OpenMode.ForRead);
                                var members = ParallelAnnotationMetadata.TryReadRunHandles(entity);
                                Require(members.Count == 2 && pair.All(source =>
                                    members.Contains(source.Handle.ToString())), step + " A+B hosts");
                                if (entity is MText label)
                                    Require(label.Contents.Contains(tray ? "5000mm" : "2000mm"),
                                        step + " run length");
                                else Require(entity is Polyline line && line.NumberOfVertices == 3,
                                    step + " both legs");
                            }
                            tr.Commit();
                        }
                    }

                    // 命令持有最外层事务，内部替换成功也必须随外层整体回滚。
                    var before = ReadRunGenerated(ctx.Db, pair, kind);
                    using (var tr = ctx.Db.TransactionManager.StartTransaction())
                    {
                        Require(ParallelCurveAnnotator.AddRuns(ctx, tr, new[] { b },
                            RunOptions(kind, 1, true, 15), _ => "test\\P7000mm") == 1,
                            kind + " staged replacement");
                        tr.Abort();
                    }
                    Require(before.All(id => !id.IsErased)
                        && ReadRunGenerated(ctx.Db, pair, kind).Count == 2,
                        kind + " outer rollback");
                }

                var old = ReadRunGenerated(ctx.Db, pair);
                CleanupIds(ctx.Db, new[] { b });
                Require(ParallelCurveAnnotator.AddRuns(ctx, new[] { a, c },
                    RunOptions("U1Q", 1, true, 15), _ => "test\\P2600mm") == 1,
                    "missing B must not block unrelated C");
                Require(old.All(id => !id.IsErased) && ReadRunGenerated(ctx.Db, pair).Count == 2,
                    "missing B preserves complete old A+B");
            }
            finally
            {
                SelectionService.ClearPickFirst(ctx);
                CleanupIds(ctx.Db, ReadRunGenerated(ctx.Db, sources)
                    .Concat(ReadRunGenerated(ctx.Db, sources, "U1C")).Concat(sources));
            }
        }

        // D-054：无归属的同色重合线可能是另一条电缆。旧单段 Add 生成 Line，
        // 整趟 AddRuns 生成 Polyline；两条路径都只允许清理等价的旧标文字。
        private static void VerifyOverlappingSource(CadContext ctx, bool runs)
        {
            const double x = 81000000, y = 84500000;
            string kind = runs ? "U1C" : "U1Q";
            var options = RunOptions(kind, (short)(runs ? 6 : 1), true, 15);
            string label = runs ? AnnotationLabelPair.Build("镀锌穿线管25mm", "2000mm")
                : AnnotationLabelPair.Build("梯形桥架200Wx100H", "3000mm");
            options.LabelFactory = _ => label;
            var sources = new List<ObjectId>();
            ObjectId oldLabel = ObjectId.Null;
            var start = new Point3d(x, y + 15, 0);
            var end = new Point3d(x + 3000, y + 15, 0);
            try
            {
                using (var tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    sources.Add(ctx.AddToCurrentSpace(tr, new Line(
                        new Point3d(x, y, 0), new Point3d(x + 3000, y, 0))));
                    Curve original;
                    if (runs)
                    {
                        var cable = new Polyline();
                        cable.AddVertexAt(0, new Point2d(start.X, start.Y), 0, 0, 0);
                        cable.AddVertexAt(1, new Point2d(end.X, end.Y), 0, 0, 0);
                        original = cable;
                    }
                    else original = new Line(start, end);
                    original.ColorIndex = options.ColorIndex;
                    sources.Add(ctx.AddToCurrentSpace(tr, original));
                    oldLabel = ctx.AddToCurrentSpace(tr, new DBText
                    {
                        Height = 5, ColorIndex = options.ColorIndex,
                        Position = new Point3d(x + 1500, y + 15, 0),
                        TextString = AnnotationLabelPair.CollapseText(label)
                    });
                    tr.Commit();
                }

                // 单段路径只选 A；整趟路径同时选 A+B，B 自己也会产生独立标注。
                int written = runs
                    ? ParallelCurveAnnotator.AddRuns(ctx, sources.ToArray(), options, _ => label)
                    : ParallelCurveAnnotator.Add(ctx, new[] { sources[0] }, options);
                Require(written == (runs ? 2 : 1), kind + " overlapping source generation");
                Require(sources.All(id => !id.IsErased), kind + " preserved original curves");
                Require(oldLabel.IsErased, kind + " replaced matching legacy text");
                var output = ReadRunGenerated(ctx.Db, new List<ObjectId> { sources[0] }, kind);
                ObjectId offset = output.Single(id => IsCurve(ctx.Db, id));
                using (var tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    var original = (Curve)tr.GetObject(sources[1], OpenMode.ForRead);
                    var generated = (Curve)tr.GetObject(offset, OpenMode.ForRead);
                    Require(!ParallelAnnotationMetadata.TryRead(original, out _, out _)
                        && original.StartPoint.DistanceTo(start) < 1e-6
                        && original.EndPoint.DistanceTo(end) < 1e-6
                        && original.ColorIndex == options.ColorIndex, kind + " untouched cable");
                    Require(generated.GetType() == original.GetType()
                        && generated.GetClosestPointTo(start, false).DistanceTo(start) < 1e-6
                        && generated.GetClosestPointTo(end, false).DistanceTo(end) < 1e-6,
                        kind + " generated offset really overlaps the cable");
                    tr.Commit();
                }
            }
            finally
            {
                CleanupIds(ctx.Db, ReadRunGenerated(ctx.Db, sources, kind)
                    .Concat(sources).Concat(new[] { oldLabel }));
            }
        }

        private static void VerifyQuickLineWrites(CadContext ctx)
        {
            VerifyQuickLineDimensions(ctx);
            ObjectId layer = ObjectId.Null;
            var fixture = new List<ObjectId>();
            var lines = new List<ObjectId>();
            var labels = new List<ObjectId>();
            string layerName = "U1LX_TEST_" + Guid.NewGuid().ToString("N");
            try
            {
                using (var tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    var table = (LayerTable)tr.GetObject(ctx.Db.LayerTableId, OpenMode.ForWrite);
                    var record = new LayerTableRecord { Name = layerName };
                    layer = table.Add(record);
                    tr.AddNewlyCreatedDBObject(record, true);
                    // 无标、正常关联、锁层关联、锁层位置匹配。
                    for (int i = 0; i < 4; i++)
                    {
                        double x = 81000000, y = 82000000 + i * 20000;
                        ObjectId line = ctx.AddToCurrentSpace(tr, new Line(
                            new Point3d(x, y, 0), new Point3d(x + 3000, y, 0)));
                        fixture.Add(line);
                        lines.Add(line);
                        ObjectId id = ObjectId.Null;
                        if (i != 0)
                        {
                            var label = new DBText();
                            label.SetDatabaseDefaults(ctx.Db);
                            label.TextString = "3000mm";
                            label.Position = new Point3d(x + 1200, y + 50, 0);
                            label.Height = 130;
                            if (i >= 2) label.LayerId = layer;
                            id = ctx.AddToCurrentSpace(tr, label);
                            fixture.Add(id);
                            if (i != 3) Require(QuickLineCadService.TryLinkLineAndLabel(
                                ctx, tr, line, id), "U1LX initial link");
                        }
                        labels.Add(id);
                    }
                    tr.Commit();
                }
                using (var tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    ((LayerTableRecord)tr.GetObject(layer, OpenMode.ForWrite)).IsLocked = true;
                    tr.Commit();
                }
                for (int i = 0; i < lines.Count; i++)
                {
                    QuickLineCadSegment Scan() => QuickLineCadService.Scan(ctx,
                        new QuickLineScanOptions { IncludeUnlabelled = true,
                            RootLineId = lines[i], EndpointTolerance = 1.0 })
                        .Single(segment => segment.LineId == lines[i]);
                    var segment = Scan();
                    Require(segment.LabelId == labels[i], "U1LX initial scan " + i);
                    var before = SpaceIds(ctx);
                    bool success = QuickLineCadService.TryWriteSegmentMillimetre(ctx,
                        segment, 2400);
                    var appended = SpaceIds(ctx).Except(before).ToList();
                    fixture.AddRange(appended);
                    Require(success == (i < 2) && appended.Count == (i == 0 ? 1 : 0),
                        "U1LX write and entity count " + i);
                    var after = Scan();
                    Require(after.LabelId == (i == 0 ? appended.Single() : labels[i])
                        && after.LabelMillimetres == (i < 2 ? 2400 : 3000),
                        "U1LX same label after rescan " + i);
                    if (i >= 2)
                    {
                        string issue = QuickLineCadService.DescribeWriteFailure(ctx, segment);
                        Require(issue.Contains(layerName) && issue.Contains(labels[i].Handle.ToString())
                            && issue.Contains("解锁"), "U1LX actionable lock message " + i);
                    }
                }
            }
            finally
            {
                if (!layer.IsNull)
                    using (var tr = ctx.Db.TransactionManager.StartTransaction())
                    {
                        ((LayerTableRecord)tr.GetObject(layer, OpenMode.ForWrite)).IsLocked = false;
                        tr.Commit();
                    }
                CleanupIds(ctx.Db, fixture);
                if (!layer.IsNull)
                    using (var tr = ctx.Db.TransactionManager.StartTransaction())
                    {
                        tr.GetObject(layer, OpenMode.ForWrite).Erase();
                        tr.Commit();
                    }
            }
        }

        private static HashSet<ObjectId> SpaceIds(CadContext ctx)
        {
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(ctx.Db.CurrentSpaceId, OpenMode.ForRead);
                var ids = new HashSet<ObjectId>();
                foreach (ObjectId id in space)
                    if (!id.IsErased) ids.Add(id);
                tr.Commit();
                return ids;
            }
        }
    }
}
