using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Cad.Search;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Work;

namespace UNCAD.CadIntegration
{
    /// <summary>在隔离模板上测试当前/旧图框、跨机台过滤、只读扫描和失效选择。</summary>
    public sealed class XWorkSelfTestCommand
    {
        private static ObjectId[] _received;

        [CommandMethod("UNCAD_XWORK_PROBE", CommandFlags.UsePickSet)]
        public void Probe()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT"))) return;
            var result = Application.DocumentManager.MdiActiveDocument.Editor.SelectImplied();
            _received = result.Status == PromptStatus.OK ? result.Value.GetObjectIds() : Array.Empty<ObjectId>();
        }

        [CommandMethod("UNCAD_XWORK_SELFTEST")]
        public void Run()
        {
            string output = Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT");
            if (string.IsNullOrWhiteSpace(output)) return;
            try
            {
                var ctx = new CadContext(Application.DocumentManager.MdiActiveDocument);
                Verify(ctx);
                File.WriteAllText(output, "PASS");
            }
            catch (System.Exception ex) { File.WriteAllText(output, ex.ToString()); }
        }

        private static void Verify(CadContext ctx)
        {
            ObjectId first, second, other;
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                var current = XLayoutFixtureBuilder.EnsureCurrentDefinition(ctx, tr);
                var legacy = XLayoutFixtureBuilder.EnsureLegacyDefinition(ctx, tr);
                ObjectId Add(int column, ObjectId def, string machine, string panel) =>
                    XLayoutFixtureBuilder.InsertFrame(ctx, tr, def,
                        new Point3d(XLayoutFixtureBuilder.BaseX + column * 110000, XLayoutFixtureBuilder.BaseY, 0),
                        machine, "SP8", panel);
                first = Add(0, current, "M-1", "PP-08");
                second = Add(1, legacy, "M-1", "PP-09");
                other = Add(2, current, "M-2", "PP-08");
                ctx.AddToCurrentSpace(tr, new Line(new Point3d(100, 20, 0), new Point3d(30, 40, 0)));
                tr.Commit();
            }
            int writes = 0;
            void Changed(object sender, ObjectEventArgs args) => ++writes;
            void Erased(object sender, ObjectErasedEventArgs args) => ++writes;
            ctx.Db.ObjectModified += Changed;
            ctx.Db.ObjectAppended += Changed;
            ctx.Db.ObjectErased += Erased;
            WorkDrawing drawing;
            ObjectId[] targets;
            try
            {
                drawing = WorkDrawing.Read(ctx.Db, ctx.CurrentSpaceId, new[] { first });
                Require(drawing.Frames.Count == 2 && drawing.MachineIds.Single() == "M-1",
                    "Unexpected frames: " + drawing.Frames.Count + " " + string.Join(" / ", drawing.Issues));
                MachineRow Row(string panel, int row) => new MachineRow
                    { MachineId = "M-1", CircuitName = "SP8", Fr = panel, SourceRow = row };
                var machine = WorkMachine.Create(drawing.Frames, drawing.InitialHandles,
                    new[] { Row("PP-08", 4), Row("PP-09", 5) }, drawing.Issues.Count == 0).Single();
                Require(machine.CoveredCount == 1 && machine.CandidateCount == 1,
                    string.Join(" / ", drawing.Issues.Concat(machine.Rows.Select(r => r.Status + " " + r.Detail))));
                machine.AddCandidates();
                targets = drawing.Resolve(ctx.Db, machine.SelectedHandles);
                Require(targets.SequenceEqual(new[] { first, second }) && !targets.Contains(other), "Incorrect targets");
                var bounds = drawing.Bounds(ctx.Db, second.Handle.ToString());
                Require(bounds.MaxPoint.X > bounds.MinPoint.X && bounds.MinPoint.X > XLayoutFixtureBuilder.BaseX,
                    "Wrong frame extents");
                using (var original = ctx.Ed.GetCurrentView())
                {
                    var view = DrawingSearchView.Zoom(ctx, bounds, 0.32, padding: 1.22);
                    view.Restore(ctx);
                    using (var back = ctx.Ed.GetCurrentView())
                        Require(Math.Abs(original.Height - back.Height) < Math.Max(original.Height * 1e-6, 1e-6),
                            "Frame view did not restore");
                }
                machine.Restore();
                Require(drawing.Resolve(ctx.Db, machine.SelectedHandles).Single() == first, "Reset failed");
                Require(writes == 0, "Read-only workbench modified the drawing");
            }
            finally
            {
                ctx.Db.ObjectModified -= Changed;
                ctx.Db.ObjectAppended -= Changed;
                ctx.Db.ObjectErased -= Erased;
            }

            VerifyBatch(ctx, first, second, other);
            var pickFirst = Application.GetSystemVariable("PICKFIRST");
            try
            {
                Application.SetSystemVariable("PICKFIRST", 0);
                bool blocked = false;
                try { SelectionService.SetVerifiedPickFirst(ctx, targets); }
                catch (InvalidOperationException ex) { blocked = ex.Message.Contains("PICKFIRST"); }
                Require(blocked, "Disabled preselection must not dispatch");
            }
            finally { Application.SetSystemVariable("PICKFIRST", pickFirst); }
            _received = null;
            ctx.Ed.SetImpliedSelection(new[] { other });
            SelectionService.SetVerifiedPickFirst(ctx, targets);
            ctx.Ed.Command("UNCAD_XWORK_PROBE");
            Require(_received != null && _received.Length == 2 && targets.All(_received.Contains),
                "Command pickfirst count=" + (_received == null ? "not called" : _received.Length.ToString()));
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                tr.GetObject(second, OpenMode.ForWrite).Erase();
                tr.Commit();
            }
            bool rejected = false;
            try { drawing.Resolve(ctx.Db, targets.Select(id => id.Handle.ToString())); }
            catch (InvalidOperationException) { rejected = true; }
            Require(rejected, "Deleted selection was not rejected");
            Require(WorkDrawing.Read(ctx.Db, ctx.CurrentSpaceId, new[] { first, other }).MachineIds.Count == 2,
                "Multiple machine selection not isolated");
            Require(drawing.Issues.Count == 0, "Blank template should not disable suggestions");
            VerifyHistory(ctx, first, other);
            VerifyGrid(ctx, first, other);
        }

        private static void VerifyHistory(CadContext ctx, ObjectId first, ObjectId other)
        {
            void Set(string tag, string value)
            {
                using (var tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    var frame = (BlockReference)tr.GetObject(first, OpenMode.ForRead);
                    var attribute = FrameInfoJsonBlockReader.Attributes(tr, frame)
                        .Single(a => string.Equals(a.Tag, tag, StringComparison.OrdinalIgnoreCase));
                    attribute.UpgradeOpen();
                    attribute.TextString = value;
                    tr.Commit();
                }
            }
            Set("FRAMEINFO", FrameInfoJsonCodec.Serialize(new FrameInfoJsonRecord
            {
                FrameHandle = first.Handle.ToString(), MachineId = "M-1", DeviceName = "SP8",
                Fr = "PP-08", MeasuredCableM = "27.8", TotalCableM = "31.8", DeviceReserveMm = "2000"
            }));
            WorkDrawing Read() => WorkDrawing.Read(ctx.Db, ctx.CurrentSpaceId, new[] { first });
            Require(Read().Frames.Single().RecordText.Contains("27.8 m"), "Missing stored quantity");
            Set(FrameBlockFiller.TagDevice, "M-1-SP9");
            var changed = Read().Frames.Single();
            Require(changed.Item.DeviceName == "SP9" && changed.Warning.Length > 0 && changed.RecordText == "",
                "Stale identity or historical quantity transferred to another circuit");
            Set("FRAMEINFO", "{invalid");
            var broken = WorkDrawing.Read(ctx.Db, ctx.CurrentSpaceId, new[] { first, other });
            Require(broken.Issues.Count > 0 && broken.Frames.Single().Item.MachineId == "M-2",
                "Corrupt metadata was silently treated as a blank");
        }

        private static void VerifyBatch(CadContext ctx, ObjectId first, ObjectId second, ObjectId other)
        {
            var drawing = WorkDrawing.Read(ctx.Db, ctx.CurrentSpaceId, new[] { first, other });
            var machines = WorkMachine.Create(drawing.Frames, drawing.InitialHandles, new[] {
                new MachineRow { MachineId = "M-1", CircuitName = "SP8", Fr = "PP-08", SourceRow = 4 },
                new MachineRow { MachineId = "M-1", CircuitName = "SP8", Fr = "PP-09", SourceRow = 5 },
                new MachineRow { MachineId = "M-2", CircuitName = "SP8", Fr = "PP-08", SourceRow = 6 }
            }, drawing.Issues.Count == 0);
            var current = machines.Single(m => m.MachineId == "M-1");
            WorkBatch Current(WorkRange range) => new WorkBatch(machines, current, range);
            void Check(WorkRange range, params ObjectId[] expected)
            {
                var batch = Current(range);
                var ids = drawing.Resolve(ctx.Db, batch.Handles);
                Require(batch.IsCurrent(machines, current), "Batch changed before handoff");
                _received = null;
                SelectionService.SetVerifiedPickFirst(ctx, ids);
                ctx.Ed.Command("UNCAD_XWORK_PROBE");
                Require(_received != null && _received.Length == expected.Length &&
                    expected.All(_received.Contains), "Wrong cross-machine PICKFIRST for " + range);
                SelectionService.ClearPickFirst(ctx);
            }

            Check(WorkRange.Current, first);
            Check(WorkRange.AllChecked, first, other);
            Check(WorkRange.VerifiedOnly, other);
            Current(WorkRange.AllChecked).AddCandidates();
            Check(WorkRange.VerifiedOnly, first, second, other);
            Current(WorkRange.AllChecked).Restore();
            Check(WorkRange.AllChecked, first, other);
        }

        private static void VerifyGrid(CadContext ctx, ObjectId first, ObjectId other)
        {
            ObjectId seed;
            const int frames = 500, machines = 10, lines = 10000;
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                tr.GetObject(first, OpenMode.ForWrite).Erase();
                tr.GetObject(other, OpenMode.ForWrite).Erase();
                seed = XLayoutFixtureBuilder.BuildGrid(ctx, tr, frames, machines)[0];
                for (int i = 0; i < lines; ++i)
                    ctx.AddToCurrentSpace(tr, new Line(new Point3d(20, i, 0), new Point3d(40, i, 0)));
                tr.Commit();
            }
            var watch = Stopwatch.StartNew();
            var result = WorkDrawing.Read(ctx.Db, ctx.CurrentSpaceId, new[] { seed });
            watch.Stop();
            Require(result.Frames.Count == frames / machines && result.Issues.Count == 0,
                "Unexpected grid selection: " + result.Frames.Count + " errors: " + result.Issues.Count);
            string report = Environment.GetEnvironmentVariable("UNCAD_XWORK_PERF_REPORT");
            if (!string.IsNullOrWhiteSpace(report))
                File.WriteAllText(report, $"frames={frames} lines={lines} matched={result.Frames.Count} "
                    + $"read_ms={watch.ElapsedMilliseconds}");
        }

        private static void Require(bool valid, string message)
        {
            if (!valid) throw new InvalidOperationException(message);
        }
    }
}
