using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Geometry;

namespace UNCAD.CadIntegration
{
    public sealed partial class U1QSelfTestCommand
    {
        private enum MigrationCase
        {
            SingleHop, AllHop, FirstHop, MoveOnly, MissingBeforeScan,
            MissingAfterScan, DisconnectedAfterScan, Recovered
        }

        private static void VerifyXAutoParallelReplacement(CadContext ctx)
        {
            // 每个场景独立回滚，真实写入两种 KIND，再经扫描、分组、开洞和迁移读回。
            foreach (MigrationCase mode in Enum.GetValues(typeof(MigrationCase)))
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                string step = "Xauto " + mode;
                const double x = 84100000, y = 84200000;
                var bounds = new FrameRectangle(step, x - 1000, y - 1000, x + 6000, y + 6000);
                var origin = new Point3d(x, y, 0);
                var bend = new Point3d(x + 4000, y, 0);
                var end = new Point3d(x + 4000, y + 3000, 0);
                bool single = mode == MigrationCase.SingleHop || mode == MigrationCase.Recovered;
                var hosts = new List<ObjectId> { ctx.AddToCurrentSpace(tr, new Line(origin, bend)) };
                if (!single) hosts.Add(ctx.AddToCurrentSpace(tr, new Line(bend, end)));
                foreach (string kind in new[] { "U1Q", "U1C" })
                {
                    bool tray = kind == "U1Q";
                    Require(ParallelCurveAnnotator.AddRuns(ctx, tr, hosts.ToArray(),
                        RunOptions(kind, tray ? (short)1 : (short)6, tray, 15),
                        _ => tray ? "梯形桥架200Wx100H\\P6210mm" : "镀锌穿线管25mm\\P2240mm")
                        == 1, step + " initial " + kind);
                }
                List<ParallelAnnotationOwnershipEntry> Outputs() =>
                    ParallelAnnotationOwnership.Collect(ctx, tr, null, new[] { bounds });
                var old = Outputs().Select(entry => entry.EntityId).ToList();
                Require(old.Count == 4, step + " initial pair per kind");
                var expected = hosts.Select(id => id.Handle.ToString()).ToList();
                if (mode == MigrationCase.MissingBeforeScan)
                    tr.GetObject(hosts[1], OpenMode.ForWrite).Erase();
                if (mode == MigrationCase.Recovered)
                {
                    tr.GetObject(hosts[0], OpenMode.ForWrite).Erase();
                    hosts[0] = ctx.AddToCurrentSpace(tr, new Line(origin, bend));
                    expected[0] = hosts[0].Handle.ToString();
                    ObjectId label = ctx.AddToCurrentSpace(tr, new DBText
                    {
                        Position = origin + new Vector3d(1500, 35, 0),
                        Height = 50, TextString = "4000mm"
                    });
                    Require(QuickLineCadService.TryLinkLineAndLabel(ctx, tr, hosts[0], label),
                        step + " recovery label");
                }
                var segments = QuickLineCadService.Scan(ctx, new QuickLineScanOptions
                {
                    IncludeUnlabelled = true, FrameBoundaries = new[] { bounds }
                }).Where(seg => hosts.Contains(seg.LineId)).ToList();
                bool incomplete = mode == MigrationCase.MissingBeforeScan;
                Require(segments.Count == (incomplete ? 1 : hosts.Count), step + " host scan");
                var scope = new XAutoScopeDescriptor
                {
                    Name = step, Segments = segments, TargetBoundary = bounds, SearchBoundary = bounds
                };
                var migrator = XAutoParallelMigrator.Prepare(ctx, new[] { scope }, segments);
                Require(migrator.PlannedRunCount == (incomplete ? 0 : 2), step + " complete runs");
                if (incomplete)
                    Require(migrator.PrepareWarnings.Count(w => w.Contains(expected[1])
                        && w.Contains("跳过重建")) == 2, step + " missing member warning");
                var fallback = migrator.BuildFallbackOutputMap(
                    ParallelCurveAnnotator.CollectBySourceHandle(ctx, tr));
                Require(fallback.ContainsKey(expected[0]) == incomplete, step + " fallback scope");
                var hops = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var moved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (mode == MigrationCase.MissingAfterScan)
                    tr.GetObject(hosts[1], OpenMode.ForWrite).Erase();
                if (mode == MigrationCase.DisconnectedAfterScan)
                    ((Line)tr.GetObject(hosts[1], OpenMode.ForWrite)).StartPoint =
                        bend + new Vector3d(0, 200, 0);
                if (mode == MigrationCase.MoveOnly)
                {
                    foreach (ObjectId host in hosts)
                    {
                        ((Line)tr.GetObject(host, OpenMode.ForWrite))
                            .TransformBy(Matrix3d.Displacement(new Vector3d(100, 0, 0)));
                        moved.Add(host.Handle.ToString());
                    }
                }
                else
                {
                    int hopCount = mode == MigrationCase.AllHop ? 2 : 1;
                    for (int i = 0; i < hopCount; i++)
                    {
                        var line = (Line)tr.GetObject(hosts[i], OpenMode.ForWrite);
                        Require(ArchBridgePolyline.TryPlanVertices(line.StartPoint, line.EndPoint,
                            new[] { line.Length / 2 }, 400, out var vertices, out string warning),
                            step + " hop plan " + warning);
                        ObjectId replacement = ctx.AddToCurrentSpace(tr,
                            ArchBridgePolyline.BuildMerged(ctx.Db, line, vertices));
                        line.Erase();
                        string oldHandle = expected[i];
                        expected[i] = replacement.Handle.ToString();
                        hops.Add(oldHandle, expected[i]);
                        if (fallback.TryGetValue(oldHandle, out var ids))
                            ParallelCurveAnnotator.RetargetHandles(tr, ids, oldHandle, expected[i]);
                    }
                }

                var stats = migrator.MigrateAfterRelayoutAndHops(ctx, tr, moved, hops, null);
                bool failed = mode == MigrationCase.MissingAfterScan
                    || mode == MigrationCase.DisconnectedAfterScan;
                bool replaced = !failed && !incomplete;
                Require(stats.TaggedRunsMigrated == (replaced ? 2 : 0)
                    && stats.Warnings.Count == (failed ? 2 : 0), step + " migration counters");
                Require(old.All(id => id.IsErased == replaced), step + " old outputs");
                var outputs = Outputs();
                Require(outputs.Count == 4 && outputs.All(entry => !entry.InvalidRun
                    && entry.HostHandles.Count == expected.Count
                    && expected.All(entry.HostHandles.Contains)), step + " complete live ownership");
                foreach (string kind in new[] { "U1Q", "U1C" })
                {
                    var entities = outputs.Where(entry => entry.Kind == kind)
                        .Select(entry => tr.GetObject(entry.EntityId, OpenMode.ForRead)).ToList();
                    Require(entities.OfType<Curve>().Count() == 1
                        && entities.OfType<MText>().Single().Contents.Contains(
                            kind == "U1Q" ? "6210mm" : "2240mm"), step + " one " + kind + " pair");
                }
                tr.Abort();
            }
        }
    }
}
