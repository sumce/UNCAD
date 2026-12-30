using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using CadException = Autodesk.AutoCAD.Runtime.Exception;

namespace UNCAD.Cad.QuickLine
{
    /// <summary>
    /// 在调用方事务内读取最终图面，一次空间扫描分派到各框。可见的锁层图元同样占位；
    /// 能否移动由命令在写入时另行判断。块本体与每个属性独立占位。
    /// </summary>
    internal sealed class DrawingObstacleIndex
    {
        private readonly Transaction _tr;
        private readonly Dictionary<ObjectId, bool> _layers = new Dictionary<ObjectId, bool>();
        private readonly HashSet<ObjectId> _frozen = new HashSet<ObjectId>();
        private readonly Dictionary<ObjectId, Extents3d?> _bodies = new Dictionary<ObjectId, Extents3d?>();
        private readonly Dictionary<FrameRegionGroup, XAutoCollisionMap> _maps =
            new Dictionary<FrameRegionGroup, XAutoCollisionMap>();
        private readonly List<XAutoCollisionMap> _unbounded = new List<XAutoCollisionMap>();
        private readonly FrameRegionCollector.FrameBoundaryIndex _index;
        private readonly FrameRectangle _overall;

        private DrawingObstacleIndex(CadContext ctx, Transaction tr,
            IReadOnlyList<XAutoScopeDescriptor> scopes)
        {
            _tr = tr;
            try
            {
                ObjectId id = ctx.Ed.CurrentViewportObjectId;
                if (!id.IsNull && tr.GetObject(id, OpenMode.ForRead) is Viewport viewport)
                    foreach (ObjectId layer in viewport.GetFrozenLayers()) _frozen.Add(layer);
            }
            catch (CadException) { } // 模型空间有时没有可读的布局视口。
            var groups = new List<FrameRegionGroup>();
            foreach (var scope in scopes)
            {
                if (scope == null) continue;
                var frame = scope.IsFrameless ? null : scope.TargetBoundary;
                var search = frame ?? scope.SearchBoundary;
                scope.CollisionMap = new XAutoCollisionMap(null, null, frame);
                if (search == null)
                {
                    _unbounded.Add(scope.CollisionMap);
                    continue;
                }
                var group = new FrameRegionGroup { Boundary = search };
                groups.Add(group);
                _maps.Add(group, scope.CollisionMap);
            }
            _index = new FrameRegionCollector.FrameBoundaryIndex(groups);
            if (groups.Count > 0)
                _overall = new FrameRectangle("", groups.Min(x => x.Boundary.MinX),
                    groups.Min(x => x.Boundary.MinY), groups.Max(x => x.Boundary.MaxX),
                    groups.Max(x => x.Boundary.MaxY));
        }

        internal static void Populate(CadContext ctx, Transaction tr,
            IReadOnlyList<XAutoScopeDescriptor> scopes)
        {
            if (ctx == null || tr == null || scopes == null || scopes.Count == 0) return;
            var reader = new DrawingObstacleIndex(ctx, tr, scopes);
            var space = (BlockTableRecord)tr.GetObject(ctx.CurrentSpaceId, OpenMode.ForRead);
            foreach (ObjectId id in space)
            {
                try
                {
                    if (reader.OpenVisible(id) is Entity entity) reader.Read(entity);
                }
                catch (CadException) { } // 一个损坏的代理对象不能中止其余图框的读取。
                catch (ArgumentException) { }
            }
        }

        private Entity OpenVisible(ObjectId id)
        {
            if (id.IsNull || !id.IsValid || id.IsErased
                || !(_tr.GetObject(id, OpenMode.ForRead) is Entity entity)
                || entity.IsErased || !entity.Visible || entity is Viewport vp && vp.Number == 1
                || entity is AttributeReference attr && attr.Invisible) return null;
            ObjectId layerId = entity.LayerId;
            if (!_layers.TryGetValue(layerId, out bool visible))
            {
                var layer = _tr.GetObject(layerId, OpenMode.ForRead) as LayerTableRecord;
                visible = layer != null && !layer.IsOff && !layer.IsFrozen && !_frozen.Contains(layerId);
                _layers[layerId] = visible;
            }
            return visible ? entity : null;
        }

        private IEnumerable<XAutoCollisionMap> Targets(double x1, double y1, double x2, double y2)
        {
            foreach (var map in _unbounded) yield return map;
            if (_overall == null || !_overall.Intersects(x1, y1, x2, y2)) yield break;
            foreach (var group in _index.QueryBounds(x1, y1, x2, y2))
                if (group.Boundary.Intersects(x1, y1, x2, y2)) yield return _maps[group];
        }

        private IEnumerable<XAutoCollisionMap> Targets(FrameRectangle box)
            => Targets(box.MinX, box.MinY, box.MaxX, box.MaxY);

        private void Read(Entity entity)
        {
            string key = entity.Handle.ToString();
            if (entity is Line line)
            {
                AddLine(key, Planar(line.StartPoint), Planar(line.EndPoint));
                return;
            }
            var bounds = Bounds(entity);
            if (bounds != null && !Targets(bounds).Any()) return;

            // Table 也继承 BlockReference，整张表都不允许压字。
            if (entity is BlockReference block && !(entity is Table))
            {
                if (!FrameRegionCollector.IsSupportedFrame(_tr, block))
                {
                    var body = Body(block);
                    if (body.HasValue) AddBox(Rectangle(key, body.Value));
                }
                foreach (ObjectId id in block.AttributeCollection)
                {
                    try
                    {
                        if (OpenVisible(id) is AttributeReference attr)
                            AddText(attr, Bounds(attr));
                    }
                    catch (CadException) { }
                }
                return;
            }
            if (entity is DBText || entity is MText)
            {
                AddText(entity, bounds);
                return;
            }

            // 复用连续趟采样，保留每个折点及跳线圆弧；同一实体各小段使用同一障碍键。
            if ((entity is Polyline || entity is Polyline2d || entity is Polyline3d
                    || entity is Arc || entity is Circle || entity is Ellipse)
                && ParallelRunGeometry.TryExtractChain(_tr, entity.ObjectId, out var points, out _))
            {
                for (int i = 1; i < points.Count; i++) AddLine(key, points[i - 1], points[i]);
                return;
            }
            AddBox(bounds);
        }

        private void AddLine(string key, QuickLinePoint a, QuickLinePoint b)
        {
            QuickLineSegment segment = null;
            foreach (var map in Targets(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)))
            {
                if (segment == null) segment = new QuickLineSegment(key, a, b);
                map.AddLine(segment);
            }
        }

        private void AddBox(FrameRectangle box)
        {
            if (box == null) return;
            foreach (var map in Targets(box)) map.SetBox(box);
        }

        private void AddText(Entity entity, FrameRectangle raw)
        {
            if (raw == null || !Targets(raw).Any()) return;
            if (!Measure(entity, raw, out var box, out var center,
                out double width, out double height, out double rotation, out _, out _))
            {
                AddBox(raw);
                return;
            }
            foreach (var map in Targets(box)) map.SetBox(box, center, width, height, rotation);
        }

        private Extents3d? Body(BlockReference block)
        {
            // 动态块用当前可见状态实际引用的匿名定义。先放空项，防嵌套定义循环。
            ObjectId id = block.BlockTableRecord;
            if (!_bodies.TryGetValue(id, out var local))
            {
                _bodies[id] = null;
                if (!(_tr.GetObject(id, OpenMode.ForRead) is BlockTableRecord record)) return null;
                foreach (ObjectId child in record)
                {
                    try
                    {
                        Entity part = OpenVisible(child);
                        if (part == null || part is AttributeDefinition || part is AttributeReference)
                            continue;
                        Extents3d? piece = part is BlockReference nested && !(part is Table)
                            ? Body(nested) : part.GeometricExtents;
                        if (!piece.HasValue || !Valid(piece.Value)) continue;
                        var union = local ?? piece.Value;
                        union.AddExtents(piece.Value);
                        local = union;
                    }
                    catch (CadException) { }
                }
                _bodies[id] = local;
            }
            if (!local.HasValue) return null;
            var result = local.Value;
            result.TransformBy(block.BlockTransform);
            return result;
        }

        private static bool Valid(Extents3d ext)
            => ext.MinPoint.X <= ext.MaxPoint.X && ext.MinPoint.Y <= ext.MaxPoint.Y
                && XAutoCollisionMap.Finite(ext.MaxPoint.X - ext.MinPoint.X)
                && XAutoCollisionMap.Finite(ext.MaxPoint.Y - ext.MinPoint.Y);

        private static FrameRectangle Rectangle(string key, Extents3d ext)
            => Valid(ext) ? new FrameRectangle(key, ext.MinPoint.X, ext.MinPoint.Y,
                ext.MaxPoint.X, ext.MaxPoint.Y) : null;

        private static FrameRectangle Bounds(Entity entity)
        {
            try { return Rectangle(entity.Handle.ToString(), entity.GeometricExtents); }
            catch (CadException) { return null; }
        }

        private static QuickLinePoint Planar(Point3d p) => new QuickLinePoint(p.X, p.Y);

        internal static bool TryTextBox(Entity entity, out FrameRectangle bounds,
            out QuickLinePoint center, out double width, out double height, out double rotation,
            out double textHeight, out QuickLinePoint anchor)
            => Measure(entity, entity == null ? null : Bounds(entity), out bounds, out center,
                out width, out height, out rotation, out textHeight, out anchor);

        private static bool Measure(Entity entity, FrameRectangle raw, out FrameRectangle bounds,
            out QuickLinePoint center, out double width, out double height, out double rotation,
            out double textHeight, out QuickLinePoint anchor)
        {
            bounds = raw;
            center = anchor = default;
            width = height = rotation = textHeight = 0;
            if (raw == null || raw.Width <= 0 || raw.Height <= 0) return false;
            Point3d pivot;
            double angle;
            try
            {
                if (entity is AttributeReference attr && attr.IsMTextAttribute)
                {
                    using (MText mt = attr.MTextAttribute)
                        return Measure(mt, raw, out bounds, out center, out width, out height,
                            out rotation, out textHeight, out anchor);
                }
                if (entity is DBText single)
                {
                    pivot = single.Justify == AttachmentPoint.BaseLeft
                        ? single.Position : single.AlignmentPoint;
                    textHeight = single.Height;
                    angle = single.Rotation;
                }
                else if (entity is MText multi)
                {
                    pivot = multi.Location;
                    textHeight = multi.TextHeight;
                    angle = multi.Rotation;
                }
                else return false;
                anchor = Planar(pivot);
            }
            catch (CadException) { return false; }
            catch (ArgumentException) { return false; }

            center = new QuickLinePoint(raw.MinX + raw.Width / 2, raw.MinY + raw.Height / 2);
            width = raw.Width;
            height = raw.Height;
            if (!XAutoCollisionMap.Finite(angle)) return true;
            double c = Math.Abs(Math.Cos(angle)), s = Math.Abs(Math.Sin(angle));
            if (Math.Min(c, s) < 1e-10)
            {
                // 水平和竖直标注的世界坐标外框已精确，无需克隆。
                rotation = angle;
                if (c < s) { width = raw.Height; height = raw.Width; }
                return true;
            }
            try
            {
                // 仅旋转瞬态副本。围绕文字定位点回正，减少远离世界原点时的误差。
                using (var copy = (Entity)entity.Clone())
                {
                    copy.TransformBy(Matrix3d.Rotation(-angle, Vector3d.ZAxis, pivot));
                    Extents3d flat = copy.GeometricExtents;
                    if (!Valid(flat)) return true;
                    var min = flat.MinPoint;
                    var max = flat.MaxPoint;
                    double w = max.X - min.X, h = max.Y - min.Y;
                    if (w <= 0 || h <= 0) return true;
                    var midpoint = new Point3d(min.X + w / 2, min.Y + h / 2, min.Z);
                    center = Planar(midpoint.TransformBy(Matrix3d.Rotation(angle, Vector3d.ZAxis, pivot)));
                    width = w;
                    height = h;
                    rotation = angle;
                    double x = (c * w + s * h) / 2, y = (s * w + c * h) / 2;
                    bounds = new FrameRectangle(raw.Key, center.X - x, center.Y - y,
                        center.X + x, center.Y + y);
                }
            }
            catch (CadException) { } // 不支持瞬态变换的旧文字保留 WCS 包围盒。
            catch (ArgumentException) { }
            return true;
        }
    }
}
