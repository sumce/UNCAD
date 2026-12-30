using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;

namespace UNCAD.CadIntegration
{
    /// <summary>锁定标注只能整体平移。用大图中常见的偏置基点和外框，验证实际 CAD 变换。</summary>
    internal static class EndpointAvoidanceRegression
    {
        internal static void Run(CadContext ctx)
        {
            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                var frame = new FrameRectangle("test", 0, 0, 118900, 84100);
                var up = new Point3d(54760, 70063, 0);
                var down = new Point3d(15796, 34211, 0);
                var wire = new Line(up, down);
                ObjectId id = ctx.AddToCurrentSpace(tr, wire);
                var mm = ctx.AddToCurrentSpace(tr, new DBText
                {
                    TextString = "54000mm", Height = 500, Position = new Point3d(34000, 53000, 0)
                });
                var map = new XAutoCollisionMap(new[]
                {
                    new QuickLineSegment(id.Handle.ToString(),
                        new QuickLinePoint(up.X, up.Y), new QuickLinePoint(down.X, down.Y)),
                    new QuickLineSegment("US obstacle", new QuickLinePoint(39000, 73600),
                        new QuickLinePoint(48000, 73600)),
                    new QuickLineSegment("DS obstacle", new QuickLinePoint(5000, 43600),
                        new QuickLinePoint(14000, 43600))
                }, null, frame);
                var scope = new XAutoScopeDescriptor { CollisionMap = map, TargetBoundary = frame };
                scope.Segments.Add(new QuickLineCadSegment(id, up, down, mm, "54000mm", 54000));
                var blocks = (BlockTable)tr.GetObject(ctx.Db.BlockTableId, OpenMode.ForWrite);
                var checks = new List<Action>();
                void Add(string tag, Point3d origin, FrameRectangle box, bool axis)
                {
                    var definition = new BlockTableRecord
                        { Name = tag + "_20260827_" + Guid.NewGuid().ToString("N") };
                    blocks.Add(definition);
                    tr.AddNewlyCreatedDBObject(definition, true);
                    var field = new AttributeDefinition
                    {
                        Tag = tag, TextString = axis ? "8/F" : "TEST-PANEL-01", Height = 700,
                        Position = new Point3d(0, -400, 0), LockPositionInBlock = true
                    };
                    definition.AppendEntity(field);
                    tr.AddNewlyCreatedDBObject(field, true);
                    var insert = new BlockReference(origin, definition.ObjectId);
                    scope.ScopedBlockCandidateIds.Add(ctx.AddToCurrentSpace(tr, insert));
                    var attr = new AttributeReference();
                    attr.SetAttributeFromBlock(field, insert.BlockTransform);
                    attr.TextString = field.TextString;
                    attr.LockPositionInBlock = true;
                    insert.AttributeCollection.AppendAttribute(attr);
                    tr.AddNewlyCreatedDBObject(attr, true);
                    var original = attr.Position;
                    string key = attr.Handle.ToString(), blockKey = insert.Handle.ToString();
                    var label = axis
                        ? new FrameRectangle(key, original.X, original.Y, original.X + 1500, original.Y + 700)
                        : new FrameRectangle(key, box.MinX, box.MinY, box.MaxX, box.MaxY);
                    map.SetBox(label);
                    if (axis)
                        map.SetBox(new FrameRectangle(blockKey, box.MinX, box.MinY, box.MaxX, box.MaxY));
                    checks.Add(() =>
                    {
                        var delta = insert.Position - origin;
                        Require(delta.Length > 0 && attr.Position.DistanceTo(original + delta) < 1e-5,
                            tag + " locked attribute did not follow its insert");
                        Require(attr.LockPositionInBlock && attr.TextString == field.TextString,
                            tag + " lock or text changed");
                        Require(map.TryGetBox(key, out var placed)
                            && Math.Abs(placed.MinX - label.MinX - delta.X) < 1e-5
                            && Math.Abs(placed.MinY - label.MinY - delta.Y) < 1e-5,
                            tag + " attribute obstacle is stale");
                        if (axis)
                            Require(map.TryGetBox(blockKey, out var moved)
                                && Math.Abs(moved.MinX - box.MinX - delta.X) < 1e-5
                                && Math.Abs(moved.MinY - box.MinY - delta.Y) < 1e-5,
                                tag + " symbol obstacle is stale");
                    });
                }
                Add("UPSTREAM_INFO", new Point3d(35648, 68054, 0),
                    new FrameRectangle("I", 35580, 66534, 55126, 68054), false);
                Add("US", new Point3d(43954, 72092, 0),
                    new FrameRectangle("U", 39965, 69789, 47943, 74395), true);
                Add("DS", new Point3d(9221, 41852, 0),
                    new FrameRectangle("D", 5923, 39948, 12520, 43757), true);

                int adjusted = XAutoEndpointBlockMigrator.AvoidAnnotations(ctx, tr, scope);
                Require(adjusted == 3 && scope.AdjustedInfoLabels == 1 && scope.AdjustedAxisBlocks == 2,
                    "expected one info block and two symbols, got " + adjusted);
                foreach (var verify in checks) verify();
                Require(wire.StartPoint == up && wire.EndPoint == down, "wire endpoints moved");
                Require(XAutoEndpointBlockMigrator.AvoidAnnotations(ctx, tr, scope) == 0,
                    "second pass drifted");
                tr.Abort();
            }
        }

        private static void Require(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException("Endpoint avoidance " + message);
        }
    }
}
