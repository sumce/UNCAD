using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Search;

namespace UNCAD.Cad.Search
{
    /// <summary>命中项所在的顶层图元与实际文字位置。路径从最外层插入到文字所在坐标系。</summary>
    internal readonly struct SearchTarget
    {
        internal SearchTarget(ObjectId root, ObjectId leaf, ObjectId[] path, int row = -1, int column = -1)
        {
            Root = root;
            Leaf = leaf;
            Path = path;
            Row = row;
            Column = column;
        }

        internal ObjectId Root { get; }
        internal ObjectId Leaf { get; }
        internal ObjectId[] Path { get; }
        internal int Row { get; }
        internal int Column { get; }
    }

    /// <summary>当前空间一次只读扫描的结果。仅 Items 能交给后台筛选，定位须回到原文档的命令上下文。</summary>
    internal sealed class DrawingSearchSnapshot
    {
        private readonly List<SearchItem> _items = new List<SearchItem>();
        private readonly List<SearchTarget> _targets = new List<SearchTarget>();

        internal DrawingSearchSnapshot(ObjectId space, ObjectId viewport)
        {
            Space = space;
            Viewport = viewport;
        }

        internal ObjectId Space { get; }
        internal ObjectId Viewport { get; }
        internal int Objects { get; set; }
        // 次数按读取事件计，不能推算未读取的对象数或遗漏的匹配数。
        private readonly Dictionary<string, int> _limits = new Dictionary<string, int>();
        internal int Skipped { get; private set; }
        internal string Limits => string.Join("、", _limits.Select(pair => $"{pair.Key} {pair.Value:N0} 次"));

        internal void Skip(string reason)
        {
            Skipped++;
            Exclude(reason);
        }

        internal void Exclude(string reason)
        {
            _limits.TryGetValue(reason, out int count);
            _limits[reason] = count + 1;
        }

        internal IReadOnlyList<SearchItem> Items => _items;

        internal void Add(SearchItem item, SearchTarget target)
        {
            _items.Add(item);
            _targets.Add(target);
        }

        private SearchTarget Target(SearchHit hit)
        {
            if (hit.Index < 0 || hit.Index >= _items.Count || !ReferenceEquals(hit.Item, _items[hit.Index]))
                throw new InvalidOperationException("结果已更新，请重新选择。");
            return _targets[hit.Index];
        }

        internal bool IsCurrent(CadContext ctx)
            => ctx.CurrentSpaceId == Space && ctx.Ed.CurrentViewportObjectId == Viewport;

        internal ObjectId[] MatchingObjects(CadContext ctx, IReadOnlyList<SearchHit> hits)
        {
            if (!IsCurrent(ctx)) throw new InvalidOperationException("当前空间或视口已切换，请刷新。");
            var unique = new HashSet<ObjectId>();
            foreach (SearchHit hit in hits) unique.Add(Target(hit).Root);
            using (Transaction tr = ctx.Db.TransactionManager.StartOpenCloseTransaction())
            {
                foreach (ObjectId id in unique) CheckOwner(tr, id);
                tr.Commit();
            }
            var result = new ObjectId[unique.Count];
            unique.CopyTo(result);
            return result;
        }

        private void CheckOwner(Transaction tr, ObjectId id)
        {
            if (!id.IsValid || id.IsErased || tr.GetObject(id, OpenMode.ForRead).OwnerId != Space)
                throw new InvalidOperationException("对象已移除或不在当前空间，请刷新。");
        }

        internal Extents3d Locate(CadContext ctx, SearchHit hit)
        {
            if (!IsCurrent(ctx)) throw new InvalidOperationException("当前空间或视口已切换，请刷新。");
            SearchTarget target = Target(hit);
            using (Transaction tr = ctx.Db.TransactionManager.StartOpenCloseTransaction())
            {
                CheckOwner(tr, target.Root);
                if (!Viewport.IsNull && tr.GetObject(Viewport, OpenMode.ForRead) is Viewport vp && vp.Locked)
                    throw new InvalidOperationException("当前视口已锁定，请切换到模型空间后再定位。");
                var entity = (Entity)tr.GetObject(target.Leaf, OpenMode.ForRead);
                Extents3d bounds = Bounds(tr, entity, target, hit.Item.Field);
                // 同一定义的多个实例共享叶子 ObjectId。级联变换后才是该实例的世界坐标。
                if (target.Path.Length != 0)
                {
                    Matrix3d transform = Matrix3d.Identity;
                    foreach (ObjectId id in target.Path)
                        transform *= ((BlockReference)tr.GetObject(id, OpenMode.ForRead)).BlockTransform;
                    bounds.TransformBy(transform);
                }
                tr.Commit();
                return bounds;
            }
        }

        private static Extents3d Bounds(Transaction tr, Entity entity, SearchTarget target, SearchField field)
        {
            if (entity is Table table && target.Row >= 0)
            {
                var bounds = new Extents3d();
                var points = table.Cells[target.Row, target.Column].GetExtents();
                foreach (Point3d point in points) bounds.AddPoint(point);
                if (points.Count > 0) return bounds;
            }
            if (field == SearchField.Annotation && entity is MLeader leader && leader.ContentType == ContentType.MTextContent)
                return leader.GetContentGeomExtents();
            return field == SearchField.Annotation ? AnnotationBounds(tr, entity) : entity.GeometricExtents;
        }

        internal static Extents3d AnnotationBounds(Transaction tr, Entity entity)
        {
            // 长尺寸的两条界线可能横跨整张图。查找标注时只围住实际文字，查图层时仍定位整个实体。
            if (entity is Dimension dim && !dim.DimBlockId.IsNull)
            {
                var graphics = (BlockTableRecord)tr.GetObject(dim.DimBlockId, OpenMode.ForRead);
                foreach (ObjectId id in graphics)
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead) is MText mt)
                        || !mt.Visible || string.IsNullOrWhiteSpace(mt.Text)) continue;
                    var extents = mt.GeometricExtents;
                    var half = (extents.MaxPoint - extents.MinPoint) * 0.5;
                    return new Extents3d(dim.TextPosition - half, dim.TextPosition + half);
                }
            }
            return entity.GeometricExtents;
        }
    }
}
