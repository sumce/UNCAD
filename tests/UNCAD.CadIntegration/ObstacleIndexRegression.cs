using System;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;

namespace UNCAD.CadIntegration
{
    internal static class ObstacleIndexRegression
    {
        internal static void Run(CadContext ctx)
        {
            const double x = 862000000, y = -627000000;
            Point3d At(double dx, double dy) => new Point3d(x + dx, y + dy, 0);
            FrameRectangle Probe(double dx, double dy)
                => new FrameRectangle("probe", x + dx - 5, y + dy - 5, x + dx + 5, y + dy + 5);
            var a = new XAutoScopeDescriptor
            {
                TargetBoundary = new FrameRectangle("A", x, y, x + 10000, y + 10000)
            };
            var b = new XAutoScopeDescriptor
            {
                TargetBoundary = new FrameRectangle("B", x + 12000, y, x + 22000, y + 10000)
            };
            var loose = new XAutoScopeDescriptor
            {
                IsFrameless = true,
                SearchBoundary = new FrameRectangle("loose", x + 24000, y, x + 28000, y + 10000)
            };

            using (var tr = ctx.Db.TransactionManager.StartTransaction())
            {
                string Add(Entity entity) => ctx.AddToCurrentSpace(tr, entity).Handle.ToString();
                var single = new DBText
                {
                    TextString = "12500mm", Height = 150, Position = At(1100, 1300), Rotation = Math.PI / 4
                };
                var multi = new MText
                {
                    Contents = "24100mm", TextHeight = 180, Location = At(14000, 2300), Rotation = -Math.PI / 6
                };
                string first = Add(single), second = Add(multi);
                string arc = Add(new Arc(At(6000, 2200), 650, 0, Math.PI));
                string crossing = Add(new Line(At(-500, 8700), At(23000, 8700)));
                var bent = new Polyline();
                bent.AddVertexAt(0, new Point2d(x + 2000, y + 6200), 0, 0, 0);
                bent.AddVertexAt(1, new Point2d(x + 4000, y + 6200), 0, 0, 0);
                bent.AddVertexAt(2, new Point2d(x + 4000, y + 7900), 0, 0, 0);
                string path = Add(bent);
                var layers = (LayerTable)tr.GetObject(ctx.Db.LayerTableId, OpenMode.ForWrite);
                var layer = new LayerTableRecord { Name = "UNCAD_OBST_" + Guid.NewGuid().ToString("N") };
                layers.Add(layer);
                tr.AddNewlyCreatedDBObject(layer, true);
                string locked = Add(new Line(At(25000, 2000), At(26000, 2000)) { LayerId = layer.Id });
                string hidden = Add(new Line(At(25000, 3000), At(26000, 3000)) { Visible = false });
                layer.IsLocked = true;

                var table = (BlockTable)tr.GetObject(ctx.Db.BlockTableId, OpenMode.ForWrite);
                (string Body, string Text) Insert(string name, double dy)
                {
                    var def = new BlockTableRecord { Name = name };
                    table.Add(def);
                    tr.AddNewlyCreatedDBObject(def, true);
                    var body = new Line(Point3d.Origin, new Point3d(200, 200, 0));
                    def.AppendEntity(body);
                    tr.AddNewlyCreatedDBObject(body, true);
                    var field = new AttributeDefinition
                    {
                        Tag = "INFO", Position = new Point3d(1300, 0, 0), Height = 120, TextString = "ABC"
                    };
                    def.AppendEntity(field);
                    tr.AddNewlyCreatedDBObject(field, true);
                    var block = new BlockReference(At(15000, dy), def.Id);
                    string key = Add(block);
                    var attr = new AttributeReference();
                    attr.SetAttributeFromBlock(field, block.BlockTransform);
                    attr.TextString = field.TextString;
                    block.AttributeCollection.AppendAttribute(attr);
                    tr.AddNewlyCreatedDBObject(attr, true);
                    return (key, attr.Handle.ToString());
                }
                var ordinary = Insert("UNCAD_OBST_" + Guid.NewGuid().ToString("N"), 5100);
                var frame = Insert(FrameRegionCollector.CurrentFrameName + "$962551$", 7200);

                DrawingObstacleIndex.Populate(ctx, tr, new[] { a, b, loose });
                CheckRotated(a.CollisionMap, single, Math.PI / 4);
                CheckRotated(b.CollisionMap, multi, -Math.PI / 6);
                Require(!a.CollisionMap.TryGetBox(second, out _) && !b.CollisionMap.TryGetBox(first, out _),
                    "text belongs only to its own frame");
                Require(a.CollisionMap.Collisions(Probe(6000, 2850)).Contains(arc)
                    && !a.CollisionMap.Collisions(Probe(6000, 2200)).Contains(arc),
                    "arc occupies its curve, not its bounding box");
                Require(a.CollisionMap.Collisions(Probe(3000, 6200)).Contains(path)
                    && a.CollisionMap.Collisions(Probe(4000, 7300)).Contains(path)
                    && !a.CollisionMap.Collisions(Probe(3000, 7300)).Contains(path),
                    "all legs of a bent polyline are indexed");
                Require(a.CollisionMap.Collisions(Probe(4000, 8700)).Contains(crossing)
                    && b.CollisionMap.Collisions(Probe(17000, 8700)).Contains(crossing),
                    "a long line crossing both frames reaches both buckets");
                Require(loose.CollisionMap.Collisions(Probe(25500, 2000)).Contains(locked)
                    && !loose.CollisionMap.Collisions(Probe(25500, 3000)).Contains(hidden),
                    "locked visible layer obstructs, invisible geometry does not");
                Require(a.CollisionMap.Collisions(Probe(-10, 200)).Contains(XAutoCollisionMap.FrameKey)
                    && !loose.CollisionMap.Collides(Probe(29000, 200)), "hard frame vs search envelope");
                Require(b.CollisionMap.TryGetBox(ordinary.Body, out var blockBox)
                    && blockBox.Width < 201 && b.CollisionMap.TryGetBox(ordinary.Text, out _),
                    "ordinary block body does not swallow its attribute");
                Require(!b.CollisionMap.TryGetBox(frame.Body, out _)
                    && b.CollisionMap.TryGetBox(frame.Text, out _), "frame body skipped, attribute retained");
                tr.Abort();
            }
        }

        private static void CheckRotated(XAutoCollisionMap map, Entity entity, double angle)
        {
            Require(DrawingObstacleIndex.TryTextBox(entity, out var box, out var center,
                out double width, out double height, out double rotation, out double textHeight, out _)
                && Math.Abs(Math.Sin(rotation - angle)) < 1e-6
                && width > height && textHeight > 0, "rotated glyph bounds measured");
            var inside = new FrameRectangle("inside", center.X - 1, center.Y - 1, center.X + 1, center.Y + 1);
            double cy = angle > 0 ? box.MaxY - 4 : box.MinY + 4;
            var corner = new FrameRectangle("corner", box.MinX + 3, cy - 1, box.MinX + 5, cy + 1);
            string key = entity.Handle.ToString();
            Require(map.Collisions(inside).Contains(key) && !map.Collisions(corner).Contains(key),
                "rotation leaves the empty corner of a text bounding box clear");
        }

        private static void Require(bool value, string message)
        {
            if (!value) throw new InvalidOperationException("Obstacle index: " + message);
        }
    }
}
