using System;
using System.IO;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Stat;
using UNCAD.Core.Trace;
using UNCAD.Features.Fill;
using UNCAD.Infra;

namespace UNCAD.CadIntegration
{
    /// <summary>在隔离图中复用真实统计管线，检查逐框归属、回查、无写入、取消和过期对象。</summary>
    public sealed class TraceSelfTestCommand
    {
        [CommandMethod("UNCAD_TRACE_SELFTEST")]
        public void Run()
        {
            string output = Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT");
            if (string.IsNullOrWhiteSpace(output)) return;
            try
            {
                Verify(new CadContext(Application.DocumentManager.MdiActiveDocument), output + ".db");
                File.WriteAllText(output, "PASS");
            }
            catch (System.Exception ex) { File.WriteAllText(output, ex.ToString()); }
        }

        [CommandMethod("UNCAD_TRACE_BATCH_SELFTEST")]
        public void Batch()
        {
            string output = Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT");
            if (string.IsNullOrWhiteSpace(output)) return;
            try
            {
                var ctx = new CadContext(Application.DocumentManager.MdiActiveDocument);
                const int count = 150, perFrame = 20, machines = 10;
                ObjectId[] frames;
                using (var tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    frames = XLayoutFixtureBuilder.BuildGrid(ctx, tr, count, machines).ToArray();
                    QuickLineMetadataStore.EnsureApplication(ctx.Db, tr);
                    for (int i = 0; i < frames.Length; ++i)
                    {
                        var area = FrameRegionCollector.ReadBoundary(tr,
                            (BlockReference)tr.GetObject(frames[i], OpenMode.ForRead));
                        for (int n = 0; n < perFrame; ++n)
                        {
                            var from = new Point3d(area.MinX + .1 * area.Width,
                                area.MinY + (.08 + n * .04) * area.Height, 0);
                            var to = from + Vector3d.XAxis * (.6 * area.Width);
                            var line = ctx.AddToCurrentSpace(tr, new Line(from, to));
                            var label = new DBText { Height = 80, Position = from + (to - from) * .5 +
                                Vector3d.YAxis * 100, TextString = (1000 + i * 10) + "mm" };
                            ctx.AddToCurrentSpace(tr, label);
                            using (var data = QuickLineMetadataStore.Build(label, line.Handle.ToString(), false))
                                label.XData = data;
                        }
                    }
                    tr.Commit();
                }
                var store = new MachineWorkbookSnapshotStore(output + ".db");
                const string source = "https://example.invalid/large.xlsx";
                var rows = Enumerable.Range(0, count).Select(i => new MachineRow
                {
                    MachineId = "XL-M" + (i % machines).ToString("D3"),
                    CircuitName = "C" + i.ToString("D4"), SourceRow = i + 2, Next = "插座盘"
                }).ToArray();
                store.RefreshRows(source, rows);
                var sw = Stopwatch.StartNew();
                var result = new TraceRead(ctx, frames, new ReviewSettings(new TraceOptions(), 22, 200),
                    FillRuntimeOptions.Create(source, 1, 11, 100, 250, null),
                    new StatisticsSettingsSnapshot { IncludeText = true, IncludeMText = true,
                        IncludeDimension = true, Calculation = new StatCalculationOptions() }, store: store);
                sw.Stop();
                Require(result.Frames.Count == count && result.Scope.Machines.Count == machines,
                    "Selection scope changed " + result.Scope.Notice);
                var byHandle = result.Frames.ToDictionary(x => x.Handle);
                for (int i = 0; i < frames.Length; ++i)
                {
                    TraceFrame frame = byHandle[frames[i].Handle.ToString()];
                    var sources = frame.Parts.Where(p => p.Kind == TraceKind.Cable).ToList();
                    Require(sources.Count == perFrame && sources.All(p => p.Line.Length != 0)
                        && frame.Measured == perFrame * (1000 + 10 * i) / 1000d,
                        $"Unexpected result for {frame.Title} · {frame.CurrentText} m, {sources.Count} labels, {frame.Summary}");
                }
                string report = Environment.GetEnvironmentVariable("UNCAD_TRACE_PERF_REPORT");
                if (!string.IsNullOrWhiteSpace(report))
                    File.WriteAllText(report, $"frames={count} machines={machines} segments={perFrame * count} "
                        + $"labels={perFrame * count} read_ms={sw.ElapsedMilliseconds}");
                File.WriteAllText(output, "PASS");
            }
            catch (System.Exception ex) { File.WriteAllText(output, ex.ToString()); }
        }

        private static void Verify(CadContext ctx, string dbFile)
        {
            var store = new MachineWorkbookSnapshotStore(dbFile);
            const string source = "https://example.invalid/trace.xlsx";
            MachineRow Row(string panel, int i) => new MachineRow
            {
                MachineId = "M-1", CircuitName = "SP8", Next = "插座盘", Fr = panel, SourceRow = i
            };
            store.RefreshRows(source, new[] { Row("PP-08", 8), Row("PP-09", 9) });
            var ids = new ObjectId[2];
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                var definition = XLayoutFixtureBuilder.EnsureCurrentDefinition(ctx, tr);
                for (int i = 0; i < ids.Length; i++)
                {
                    ids[i] = XLayoutFixtureBuilder.InsertFrame(ctx, tr, definition, new Point3d(
                        XLayoutFixtureBuilder.BaseX + 120000 * i, XLayoutFixtureBuilder.BaseY, 0),
                        "M-1", "SP8", "PP-0" + (8 + i));
                    var block = (BlockReference)tr.GetObject(ids[i], OpenMode.ForRead);
                    var info = FrameInfoJsonBlockReader.Attributes(tr, block)
                        .Single(a => string.Equals(a.Tag, "FRAMEINFO", StringComparison.OrdinalIgnoreCase));
                    if (!info.IsWriteEnabled) info.UpgradeOpen();
                    info.TextString = FrameInfoJsonCodec.Serialize(new FrameInfoJsonRecord
                    {
                        FrameHandle = ids[i].Handle.ToString(), MachineId = "M-1", DeviceName = "SP8",
                        Fr = "PP-0" + (8 + i), MeasuredCableM = "2", TotalCableM = "8", DeviceReserveMm = "2000"
                    });
                }
                tr.Commit();
            }

            var a = ids[0].Handle.ToString();
            var b = ids[1].Handle.ToString();
            var groups = FrameRegionCollector.Collect(ctx, ids).Groups.ToDictionary(g => g.Handle);
            ObjectId firstLabel = ObjectId.Null, firstLine = ObjectId.Null, marker = ObjectId.Null;
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                QuickLineMetadataStore.EnsureApplication(ctx.Db, tr);
                foreach (string handle in new[] { a, b })
                {
                    var area = groups[handle].Boundary;
                    Point3d At(double x, double y) => new Point3d(area.MinX + x * area.Width,
                        area.MinY + y * area.Height, 0);
                    var line = ctx.AddToCurrentSpace(tr, new Line(At(.15, .21), At(.62, .21)));
                    var label = new DBText { Height = 95, Position = At(.35, .21) + Vector3d.YAxis * 100,
                        TextString = "2000mm" };
                    var labelId = ctx.AddToCurrentSpace(tr, label);
                    using (var data = QuickLineMetadataStore.Build(label, line.Handle.ToString(), false))
                        label.XData = data;
                    if (handle == a)
                    {
                        firstLabel = labelId;
                        firstLine = line;
                        ctx.AddToCurrentSpace(tr, new DBText { Height = 90, Position = At(.3, .72),
                            Rotation = Math.PI / 2, TextString = "3000mm" });
                        ctx.AddToCurrentSpace(tr, new Line(At(.5, .51), At(.7, .51)));
                    }
                    else marker = ctx.AddToCurrentSpace(tr, new DBText
                        { Height = 90, Position = At(.6, .72), TextString = "1200mm" });
                }
                tr.Commit();
            }

            int writes = 0;
            void Changed(object sender, ObjectEventArgs args) => writes++;
            void Erased(object sender, ObjectErasedEventArgs args) => writes++;
            ctx.Db.ObjectModified += Changed;
            ctx.Db.ObjectAppended += Changed;
            ctx.Db.ObjectErased += Erased;
            TraceRead Read(ObjectId[] selected, bool routes = true, Action<int, int> progress = null)
                => new TraceRead(ctx, selected, new ReviewSettings(new TraceOptions(checkRoutes: routes), 22, 200),
                    FillRuntimeOptions.Create(source, 1, 11, 100, 250, null),
                    new StatisticsSettingsSnapshot { IncludeText = true, IncludeMText = true,
                        IncludeDimension = true, Calculation = new StatCalculationOptions() }, progress, store);
            TraceRead scan;
            TraceFrame frame;
            TraceEvidence cable;
            try
            {
                scan = Read(ids);
                Require(scan.Frames.Count == 2, "two frames expected, " + scan.Scope.Notice);
                frame = scan.Frames.Single(f => f.Handle == a);
                var second = scan.Frames.Single(f => f.Handle == b);
                string Describe(TraceFrame f) => f.Title + " " + f.Breakdown + " " +
                    string.Join(" / ", f.Parts.Select(p => p.Source + " " + p.Title + " " + p.Note));
                Require(frame.Measured == 5 && frame.MeasuredDelta == 3 && frame.Total == 11, Describe(frame));
                Require(second.Measured == 2 && second.MeasuredDelta == 0 && second.Total == 7.2, Describe(second));
                Require(second.Parts.Any(p => p.Kind == TraceKind.Reserve && p.Handle == marker.Handle.ToString()),
                    "sole reserve marker not identified");
                Require(frame.Parts.Count(p => p.Title == "毫米标未关联") == 1
                    && !second.Parts.Any(p => p.Title == "毫米标未关联"), "unbound label crossed frames " + Describe(frame) + Describe(second));
                Require(frame.Parts.Any(p => p.Title == "线段缺少毫米标"), "missing unlabelled segment");
                cable = frame.Parts.Single(p => p.Handle == firstLabel.Handle.ToString() && p.Kind == TraceKind.Cable);
                Require(cable.RefersTo(firstLine.Handle.ToString()), "line not linked to its own quantity " + Describe(frame));
                var box = scan.Targets.Bounds(ctx, scan.Scope.Drawing, frame, cable);
                Require(box.MaxPoint.X > box.MinPoint.X, "empty source locator");
                foreach (var target in new[] { firstLabel, firstLine })
                {
                    var reverse = Read(new[] { target });
                    Require(reverse.Frames.Single().Handle == a && reverse.Scope.Drawing.PickedSource == target.Handle.ToString(),
                        "reverse lookup selected another frame");
                }
                var markerScan = Read(new[] { marker });
                var markerFrame = markerScan.Frames.Single();
                Require(markerFrame.Handle == b && markerFrame.Parts.Any(p =>
                    p.Kind == TraceKind.Reserve && p.RefersTo(markerScan.Scope.Drawing.PickedSource))
                    && !markerFrame.Parts.Any(p => p.Title == "所选对象"), "reverse reserve marker " + Describe(markerFrame));
                var fast = Read(ids, false);
                Require(fast.Frames.Single(f => f.Handle == a).Measured == frame.Measured
                    && !fast.Frames.SelectMany(f => f.Parts).Any(p => p.Title == "线段缺少毫米标"), "fast scan changed quantities");
                bool cancelled = false;
                try
                {
                    Read(ids, false, (index, _) =>
                    {
                        Require(ctx.Db.TransactionManager.NumberOfActiveTransactions == 0,
                            "UI cancellation must not run inside a CAD transaction");
                        if (index == 1) throw new OperationCanceledException();
                    });
                }
                catch (OperationCanceledException) { cancelled = true; }
                Require(cancelled && ctx.Db.TransactionManager.NumberOfActiveTransactions == 0, "cancel left an open transaction");
                bool stale = false;
                try
                {
                    Read(ids, false, (index, _) =>
                    {
                        if (index == 1) store.RefreshRows(source, new[] { Row("PP-07", 7) });
                    });
                }
                catch (InvalidOperationException ex) { stale = ex.Message.Contains("台账已更新"); }
                Require(stale, "accepted mixed generations of the workbook");
            }
            finally
            {
                ctx.Db.ObjectModified -= Changed;
                ctx.Db.ObjectAppended -= Changed;
                ctx.Db.ObjectErased -= Erased;
            }
            Require(writes == 0 && !marker.IsErased, "read changed drawing, events " + writes);
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                tr.GetObject(firstLabel, OpenMode.ForWrite).Erase();
                tr.Commit();
            }
            bool rejected = false;
            try { scan.Targets.Bounds(ctx, scan.Scope.Drawing, frame, cable); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected, "stale source was still accessible");
        }

        private static void Require(bool ok, string reason)
        {
            if (!ok) throw new InvalidOperationException(reason);
        }
    }
}
