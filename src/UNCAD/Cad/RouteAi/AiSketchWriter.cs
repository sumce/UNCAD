using System;
using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Dwg;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Core.RouteAi;

namespace UNCAD.Cad.RouteAi
{
    internal sealed class AiSketchOverlapException : InvalidOperationException
    {
        internal AiSketchOverlapException() : base("新草图与原图框重叠，请在更远的空白处放置。") { }
    }

    internal static class AiSketchWriter
    {
        internal static int Insert(CadContext ctx, Transaction tr, AiDrawingCapture source,
            AiRoutePlan plan, Point3d upstream)
        {
            var strokes = AiRouteSketch.Build(plan, source.Side);
            var layers = new Dictionary<string, ObjectId>();
            var count = 0;
            Point3d At(QuickLinePoint p) => upstream + new Vector3d(p.X, p.Y, 0);
            ObjectId Layer(string name)
            {
                if (layers.TryGetValue(name, out var layer)) return layer;
                layer = LayerGovernorService.EnsureLayer(ctx, tr, name);
                if (layer.IsNull) throw new InvalidOperationException("无法创建图层 " + name + "。");
                var record = (LayerTableRecord)tr.GetObject(layer, OpenMode.ForRead);
                if (record.IsLocked || record.IsFrozen || record.IsOff)
                    throw new InvalidOperationException("请先解锁、解冻并打开图层 " + name + "。");
                return layers[name] = layer;
            }
            void Add(Entity entity, ObjectId layer)
            {
                entity.LayerId = layer;
                ctx.AddToCurrentSpace(tr, entity);
                if (entity is DBText label) label.AdjustAlignment(ctx.Db);
                var b = entity.GeometricExtents;
                if (source.Frame.Intersects(b.MinPoint.X, b.MinPoint.Y, b.MaxPoint.X, b.MaxPoint.Y))
                    throw new AiSketchOverlapException();
                count++;
            }
            foreach (var stroke in strokes)
            {
                ObjectId layer = Layer(stroke.Run == null ? UncadLayerStandard.CableLayerName
                    : stroke.Run.Tray ? UncadLayerStandard.TrayLayerName : UncadLayerStandard.ConduitLayerName);
                using var line = EntityFactory.Line(ctx, At(stroke.A), At(stroke.B));
                Add(line, layer);
                if (stroke.Text == null) continue;
                var vector = line.EndPoint - line.StartPoint;
                var normal = new Vector3d(-vector.Y, vector.X, 0).GetNormal();
                double height = source.Side * .009;
                var point = line.StartPoint + vector * .5 + normal * (height * .94 * stroke.Side);
                var rotation = QuickLineLabelPlacementPlanner.ReadableAngle(stroke.A, stroke.B);
                using var text = EntityFactory.DBText(ctx, stroke.Text, point, height, rotation, AttachmentPoint.MiddleCenter);
                Add(text, layer);
            }
            return count;
        }
    }
}
