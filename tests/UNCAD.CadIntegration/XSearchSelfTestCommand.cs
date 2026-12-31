using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Search;
using UNCAD.Core.Search;
using UNCAD.Features.Search;

namespace UNCAD.CadIntegration
{
    /// <summary>隔离模板上创建合成对象，核对只读扫描、实例路径、单元格、缩放和过期结果。</summary>
    public sealed class XSearchSelfTestCommand
    {
        [CommandMethod("UNCAD_XSEARCH_SELFTEST")]
        public void Run()
        {
            string output = Environment.GetEnvironmentVariable("UNCAD_CAD_INTEGRATION_RESULT");
            if (string.IsNullOrWhiteSpace(output)) return;
            try
            {
                var ctx = new CadContext(Application.DocumentManager.MdiActiveDocument);
                ObjectId[] ids = MakeDrawing(ctx);
                Verify(ctx, ids);
                VerifyRepeatedInserts(ctx, ids[5]);
                File.WriteAllText(output, "PASS");
            }
            catch (System.Exception ex) { File.WriteAllText(output, ex.ToString()); }
        }

        private static ObjectId[] MakeDrawing(CadContext ctx)
        {
            var ids = new List<ObjectId>();
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                void Insert(Entity entity) => ids.Add(ctx.AddToCurrentSpace(tr, entity));
                var layers = (LayerTable)tr.GetObject(ctx.Db.LayerTableId, OpenMode.ForWrite);
                var visible = new LayerTableRecord { Name = "XS_POWER" };
                layers.Add(visible);
                tr.AddNewlyCreatedDBObject(visible, true);
                var hidden = new LayerTableRecord { Name = "XS_OFF" };
                layers.Add(hidden);
                tr.AddNewlyCreatedDBObject(hidden, true);
                hidden.IsOff = true;
                Insert(new DBText { TextString = "XS-M603", Height = 100, Position = At(500, 500), LayerId = visible.Id });
                Insert(new MText { Contents = @"{\C1;XS-M603}\P100*200", TextHeight = 60, Location = At(1000, 900) });
                Insert(new DBText { TextString = "XS-HIDDEN", Height = 100, Visible = false });
                Insert(new DBText { TextString = "XS-HIDDEN", Height = 100, LayerId = hidden.Id });
                Insert(new Line(At(-500, -500), At(500, -500)) { LayerId = visible.Id });

                var blocks = (BlockTable)tr.GetObject(ctx.Db.BlockTableId, OpenMode.ForWrite);
                BlockTableRecord Define(string name)
                {
                    var result = new BlockTableRecord { Name = name };
                    blocks.Add(result);
                    tr.AddNewlyCreatedDBObject(result, true);
                    return result;
                }
                void Append(BlockTableRecord btr, Entity entity)
                {
                    btr.AppendEntity(entity);
                    tr.AddNewlyCreatedDBObject(entity, true);
                }
                var inner = Define("XS_INNER");
                Append(inner, new DBText { TextString = "XS-NEST", Position = At(25, 20), Height = 10 });
                var outer = Define("XS_OUTER");
                Append(outer, new BlockReference(At(400, 100), inner.Id));
                var tag = new AttributeDefinition { Tag = "UPSTREAM", TextString = "XS-DEFAULT",
                    Height = 16, Position = At(50, 50) };
                Append(outer, tag);
                Append(outer, new AttributeDefinition { Tag = "XS_CONST", TextString = "XS-HIDDEN-CONSTANT",
                    Constant = true, Invisible = true, Height = 16, Position = At(50, 80) });
                for (int i = 0; i < 2; i++)
                {
                    var instance = new BlockReference(At(10000 + 15000 * i, 5000), outer.Id)
                    {
                        Rotation = i * Math.PI / 2, ScaleFactors = new Scale3d(2)
                    };
                    Insert(instance);
                    void Attribute(string key, string text, bool invisible)
                    {
                        var attr = new AttributeReference();
                        attr.SetAttributeFromBlock(tag, instance.BlockTransform);
                        attr.Tag = key;
                        attr.Invisible = invisible;
                        attr.TextString = text;
                        instance.AttributeCollection.AppendAttribute(attr);
                        tr.AddNewlyCreatedDBObject(attr, true);
                    }
                    Attribute("UPSTREAM", "XS-UP-" + i, false);
                    Attribute("HIDDEN", "XS-HIDDEN", true);
                    Attribute("FRAMEINFO", "XS-METADATA", false);
                }

                var table = new Table();
                table.SetDatabaseDefaults(ctx.Db);
                table.SetSize(4, 3);
                table.SetColumnWidth(2000);
                table.SetRowHeight(1000);
                table.Position = At(35000, 2000);
                table.Cells[1, 1].TextString = @"{\C1;XS-CELL}";
                table.Cells[2, 2].TextString = "XS-CELL";
                table.MergeCells(CellRange.Create(table, 3, 0, 3, 1));
                table.Cells[3, 0].TextString = "XS-MERGE";
                table.GenerateLayout();
                Insert(table);
                Insert(new AlignedDimension(At(3000, 10000), At(6200, 10000), At(4000, 10500),
                    "XS-DIM-<>mm", ctx.Db.Dimstyle));
                var leader = new MLeader();
                leader.SetDatabaseDefaults(ctx.Db);
                leader.ContentType = ContentType.MTextContent;
                using (var text = new MText { Contents = "XS-LEADER", TextHeight = 32, Location = At(1100, 3300) })
                    leader.MText = text;
                int line = leader.AddLeaderLine(leader.AddLeader());
                leader.AddFirstVertex(line, At(1000, 3100));
                leader.AddLastVertex(line, At(1100, 3300));
                Insert(leader);
                var metadata = Define("frameinfo_json$0$");
                Append(metadata, new DBText { TextString = "XS-METADATA", Height = 10 });
                Insert(new BlockReference(At(8500, 1200), metadata.Id) { LayerId = visible.Id });
                Insert(new AlignedDimension(At(8000, 8000), At(30000, 8000), At(11000, 8500),
                    " ", ctx.Db.Dimstyle));
                Insert(new AlignedDimension(At(8000, 14000), At(31456, 14000), At(11000, 14500),
                    "", ctx.Db.Dimstyle));
                tr.Commit();
            }
            return ids.ToArray();
        }

        private static void Verify(CadContext ctx, ObjectId[] ids)
        {
            var modified = new List<string>();
            string step = "selected";
            void OnChanged(object sender, ObjectEventArgs args)
            {
                if (args.DBObject is Entity entity)
                    modified.Add(step + "/" + entity.GetType().Name + "#" + entity.Handle);
            }
            ctx.Db.ObjectModified += OnChanged;
            DrawingSearchSnapshot snapshot;
            try
            {
                snapshot = DrawingSearchReader.Read(ctx, ids);
                step = "locate";
                IReadOnlyList<SearchHit> Find(string query, SearchField field, int count)
                {
                    var hits = DrawingSearch.Find(snapshot.Items, query, field);
                    Check(hits.Count == count, $"{query} expected {count}, got {hits.Count}, skipped {snapshot.Skipped}. "
                        + string.Join(" | ", snapshot.Items.Select(i => i.Field + " " + i.Value)));
                    return hits;
                }
                Find("xs-m603", SearchField.Text, 2);
                Find("100*200 m603", SearchField.Text, 1);
                Find("XS-HIDDEN", SearchField.Any, 0);
                Check(snapshot.Limits.Contains("常量块属性不可见"), "Hidden constant omitted from scope");
                Find("XS-DEFAULT", SearchField.Any, 0);
                Find("XS-METADATA", SearchField.Any, 0);
                Find("XS_POWER", SearchField.Layer, 2);
                Find("XS_OUTER", SearchField.Block, 2);
                var nested = Find("XS-NEST", SearchField.Text, 2);
                foreach (var hit in nested)
                {
                    var box = snapshot.Locate(ctx, hit);
                    bool rotated = hit.Item.Handle == ids[6].Handle.ToString();
                    var expected = rotated ? At(24760, 5850) : At(10850, 5240);
                    Check(box.MinPoint.DistanceTo(expected) < 200, "Wrong nested instance " + box.MinPoint);
                }
                var attr = Find("XS-UP-1", SearchField.Attribute, 1)[0];
                Check(snapshot.Locate(ctx, attr).MinPoint.DistanceTo(At(24900, 5100)) < 250,
                    "Attribute double transform");
                var cells = Find("XS-CELL", SearchField.Cell, 2);
                Check(snapshot.MatchingObjects(ctx, cells).Length == 1, "Cells must select their table once");
                VerifyPickFirst(ctx, snapshot, cells, ids);
                Check(snapshot.Locate(ctx, cells[0]).MinPoint.DistanceTo(snapshot.Locate(ctx, cells[1]).MinPoint)
                    > 500, "Two cells located to the same place");
                Find("XS-MERGE", SearchField.Cell, 1);
                var dim = Find("XS-DIM", SearchField.Annotation, 1)[0];
                Check(dim.Item.Display.Contains("3200") && !dim.Item.Display.Contains("<>"), dim.Item.Display);
                Find("22000", SearchField.Annotation, 0);
                var measured = Find("23456", SearchField.Annotation, 1)[0];
                var label = snapshot.Locate(ctx, measured);
                Check(label.MaxPoint.X - label.MinPoint.X < 23456, "Dimension zoomed to the witness lines");
                var leader = Find("XS-LEADER", SearchField.Annotation, 1)[0];
                snapshot.Locate(ctx, leader);
                Check(snapshot.Skipped == 0, "Unexpected unreadable objects " + snapshot.Skipped);
                var single = DrawingSearchReader.Read(ctx, new[] { ids[0], ids[0] });
                Check(single.Objects == 1 && DrawingSearch.Find(single.Items, "xs-m603").Count == 1, "Selection");
                Check(DrawingSearchReader.Read(ctx, Array.Empty<ObjectId>()).Items.Count == 0, "Empty selection");
                step = "all";
                var all = DrawingSearchReader.Read(ctx);
                Check(DrawingSearch.Find(all.Items, "XS-UP").Count == 2, "Space");
                bool rejected = false;
                try { all.Locate(ctx, attr); }
                catch (InvalidOperationException) { rejected = true; }
                Check(rejected, "Stale result accepted");
                step = "view";
                VerifyView(ctx, snapshot.Locate(ctx, cells[1]));
                Check(modified.Count == 0, "Modified: " + string.Join(", ", modified.Take(20)));
            }
            finally { ctx.Db.ObjectModified -= OnChanged; }

            VerifySpaceChange(ctx, snapshot);
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                tr.GetObject(ids[0], OpenMode.ForWrite).Erase();
                tr.Commit();
            }
            Check(DrawingSearchReader.Read(ctx, new[] { ids[0] }).Items.Count == 0, "Deleted selection");
            bool erased = false;
            try { snapshot.Locate(ctx, DrawingSearch.Find(snapshot.Items, "XS-M603", whole: true).Single()); }
            catch (InvalidOperationException) { erased = true; }
            Check(erased, "Erased entity still locatable");
        }

        private static void VerifyPickFirst(CadContext ctx, DrawingSearchSnapshot snapshot,
            IReadOnlyList<SearchHit> cells, ObjectId[] ids)
        {
            try
            {
                ctx.Ed.SetImpliedSelection(new[] { ids[0], ids[4] });
                var picked = XSearchFeature.Preselection(ctx);
                Check(picked?.Length == 2 && picked.Contains(ids[0]) && picked.Contains(ids[4]), "Mixed PickFirst");
                var selected = DrawingSearchReader.Read(ctx, picked);
                Check(selected.Objects == 2 && DrawingSearch.Find(selected.Items, "XS-M603").Count == 1,
                    "PickFirst unexpectedly widened");
                ctx.Ed.SetImpliedSelection(snapshot.MatchingObjects(ctx, cells));
                Check(XSearchFeature.Preselection(ctx)?.Single() == ids[7], "Select all did not select the table");
            }
            finally { SelectionService.ClearPickFirst(ctx); }
        }

        private static void VerifySpaceChange(CadContext ctx, DrawingSearchSnapshot snapshot)
        {
            bool model = ctx.Db.TileMode;
            try
            {
                ctx.Db.TileMode = !model;
                Check(!snapshot.IsCurrent(ctx), "Space change ignored");
                Check(DrawingSearch.Find(DrawingSearchReader.Read(ctx).Items, "XS-UP").Count == 0,
                    "Results leaked between spaces");
                bool refused = false;
                try { snapshot.MatchingObjects(ctx, DrawingSearch.Find(snapshot.Items, "XS-UP")); }
                catch (InvalidOperationException) { refused = true; }
                Check(refused, "Selected contents from another space");
            }
            finally { ctx.Db.TileMode = model; }
        }

        private static void VerifyView(CadContext ctx, Extents3d target)
        {
            using (var original = ctx.Ed.GetCurrentView())
            {
                try
                {
                    using (var rotated = ctx.Ed.GetCurrentView())
                    {
                        rotated.Target = At(5400, 2800);
                        rotated.ViewTwist = Math.PI / 8;
                        ctx.Ed.SetCurrentView(rotated);
                    }
                    using (var before = ctx.Ed.GetCurrentView())
                    {
                        var view = DrawingSearchView.Zoom(ctx, target, 0.3);
                        using (var after = ctx.Ed.GetCurrentView())
                        {
                            var center = (target.MinPoint + (target.MaxPoint - target.MinPoint) * 0.5)
                                .TransformBy(CadDisplayCoordinates.WorldToDisplay(after));
                            Check(Math.Abs((center.X - after.CenterPoint.X) / after.Width + 0.2) < 1e-5
                                && Math.Abs(center.Y - after.CenterPoint.Y) < 1e-4, "Zoom missed target");
                        }
                        view.Restore(ctx);
                        using (var restored = ctx.Ed.GetCurrentView())
                            Check(restored.CenterPoint.GetDistanceTo(before.CenterPoint) < 1e-4
                                && Math.Abs(restored.ViewTwist - before.ViewTwist) < 1e-6
                                && restored.Target.DistanceTo(before.Target) < 1e-4
                                && Math.Abs(restored.Height - before.Height) < 1e-4, "Restore view");
                    }
                }
                finally { ctx.Ed.SetCurrentView(original); }
            }
        }

        // 每个搜索目标要保留插入路径，重复使用同一定义时不能耗尽只读打开计数或丢失实例。
        private static void VerifyRepeatedInserts(CadContext ctx, ObjectId sample)
        {
            string report = Environment.GetEnvironmentVariable("UNCAD_XSEARCH_PERF_LOG");
            bool measure = !string.IsNullOrWhiteSpace(report);
            int count = measure ? 50000 : 512;
            var ids = new ObjectId[count];
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                var block = (BlockReference)tr.GetObject(sample, OpenMode.ForRead);
                for (int i = 0; i < count; i++)
                {
                    var p = At(2000 * (i % 250), 2000 * (i / 250));
                    Entity entity = !measure || i % 5 == 0 ? new BlockReference(p, block.BlockTableRecord)
                        : i % 5 < 3 ? new DBText { Position = p, Height = 20, TextString = "回路 M" + i }
                        : new Line(p, p + Vector3d.XAxis * 100);
                    ids[i] = ctx.AddToCurrentSpace(tr, entity);
                }
                tr.Commit();
            }
            var timer = Stopwatch.StartNew();
            var snapshot = DrawingSearchReader.Read(ctx, ids);
            long read = timer.ElapsedMilliseconds;
            timer.Restart();
            var hits = DrawingSearch.Find(snapshot.Items, "xs-nest");
            long find = timer.ElapsedMilliseconds;
            Check(snapshot.Objects == count && snapshot.Skipped == 0
                && hits.Count == (measure ? count / 5 : count), "Repeated inserts");
            Check(snapshot.MatchingObjects(ctx, hits).Length == hits.Count, "Distinct inserts");
            if (measure)
                File.WriteAllText(report, $"objects={count} fields={snapshot.Items.Count} read_ms={read} "
                    + $"matches={hits.Count} filter_ms={find} skipped={snapshot.Skipped}");
        }

        private static Point3d At(double x, double y) => new Point3d(x, y, 0);

        private static void Check(bool value, string message)
        {
            if (!value) throw new InvalidOperationException(message);
        }
    }
}
