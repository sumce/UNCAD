using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad.Frame;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;

namespace UNCAD.Cad.QuickLine
{
    internal sealed class XAutoScopeDescriptor
    {
        public string Name;
        public FrameRectangle TargetBoundary;
        public FrameRectangle SearchBoundary;
        public bool IsFrameless;
        public List<ObjectId> ScopedBlockCandidateIds = new List<ObjectId>();
        public HashSet<ObjectId> DirectlySelectedBlockIds = new HashSet<ObjectId>();
        public List<QuickLineCadSegment> Segments = new List<QuickLineCadSegment>();
        public Dictionary<string, SketchSegmentMove> MovesById
            = new Dictionary<string, SketchSegmentMove>(StringComparer.OrdinalIgnoreCase);
        public XAutoCollisionMap CollisionMap;
        public int AdjustedAxisBlocks;
        public int AdjustedInfoLabels;
    }

    /// <summary>
    /// Xauto 线端连接块（设备块/上游块/软管块）同步迁移器：
    /// 重排导致线段两端端点变化后，按原本端点到块的相对位移 (E_new - E_old)
    /// 同步移动设备块和上游块，保持原距离与方位不变。
    /// </summary>
    internal static class XAutoEndpointBlockMigrator
    {
        public static int MoveConnectedBlocks(CadContext ctx, Transaction tr,
            IReadOnlyList<XAutoScopeDescriptor> scopes)
        {
            if (ctx == null || tr == null || scopes == null || scopes.Count == 0)
                return 0;

            var definitions = new CadBlockDefinitionReader(tr);
            var movedBlocks = new HashSet<ObjectId>();
            int totalMoved = 0;

            foreach (XAutoScopeDescriptor scope in scopes)
            {
                if (scope == null || scope.Segments.Count == 0
                    || scope.MovesById.Count == 0)
                    continue;

                List<MovedRouteEndpoint> endpoints = BuildMovedEndpoints(scope);
                if (endpoints.Count == 0) continue;

                Dictionary<string, ObjectId> blockIdsByHandle =
                    new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
                List<EndpointBlockCandidate> candidates = CollectBlockCandidates(
                    ctx, tr, definitions, scope, endpoints, blockIdsByHandle);
                if (candidates.Count == 0) continue;

                List<EndpointBlockMove> moves = RouteEndpointBlockPlanner.Plan(
                    endpoints, candidates);
                foreach (EndpointBlockMove move in moves)
                {
                    if (!blockIdsByHandle.TryGetValue(move.BlockId, out ObjectId blockId)
                        || movedBlocks.Contains(blockId))
                        continue;
                    try
                    {
                        BlockReference block = tr.GetObject(blockId, OpenMode.ForWrite,
                            false) as BlockReference;
                        if (block == null || block.IsErased) continue;
                        block.TransformBy(Matrix3d.Displacement(
                            new Vector3d(move.DeltaX, move.DeltaY, 0.0)));
                        movedBlocks.Add(blockId);
                        totalMoved++;
                    }
                    catch { }
                }
            }

            return totalMoved;
        }

        private sealed class Annotation
        {
            public BlockReference Block;
            public AttributeReference Label;
            public MovedRouteEndpoint Owner;
            public bool IsAxis;
        }

        /// <summary>
        /// Xauto 在重排后、U1U 在确认矫正后调用。只对本框已识别的独立轴号和上游
        /// 信息属性做平移，不重新执行线端迁移，也不改变物理连接块、文字值或动态属性。
        /// </summary>
        public static int AvoidAnnotations(CadContext ctx, Transaction tr, XAutoScopeDescriptor scope)
        {
            if (scope == null) return 0;
            scope.AdjustedAxisBlocks = scope.AdjustedInfoLabels = 0;
            var map = scope.CollisionMap;
            if (ctx == null || tr == null || map == null || scope.Segments.Count == 0
                || (!scope.IsFrameless && map.Frame == null)) return 0;

            var unsupported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var ends = BuildMovedEndpoints(scope, unsupported).Where(e => e.IsTerminal).ToList();
            if (ends.Count == 0) return 0;

            // 这里不能沿用刚性迁移对选区周边的扩搜范围。自由选区仅调整选中的图块。
            var pool = (scope.IsFrameless ? scope.DirectlySelectedBlockIds.AsEnumerable()
                    : scope.ScopedBlockCandidateIds)
                .Where(id => !id.IsNull && id.IsValid && !id.IsErased
                    && id.ObjectClass.DxfName == "INSERT").Distinct().ToArray();
            if (pool.Length == 0) return 0;
            var definitions = new CadBlockDefinitionReader(tr);
            var split = FillSelectionCollector.Split(tr, pool, false, definitions);
            var exclusions = new HashSet<ObjectId>(split.FrameBlockIds);
            exclusions.UnionWith(split.FrameInfoJsonBlockIds);
            exclusions.UnionWith(split.RuanguanBlockIds);
            exclusions.UnionWith(split.UpstreamColorBlockIds.Intersect(split.DeviceColorBlockIds));
            var annotations = new List<Annotation>();
            foreach (var id in split.UpstreamInfoBlockIds.Concat(split.UpstreamAxisBlockIds)
                .Concat(split.DownstreamAxisBlockIds).Distinct())
            {
                if (exclusions.Contains(id)) continue;
                var block = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
                if (block == null || block.IsErased || !block.Visible) continue;
                map.TryGetBox(id.Handle.ToString(), out var body);
                foreach (ObjectId attrId in block.AttributeCollection)
                {
                    var attr = tr.GetObject(attrId, OpenMode.ForRead) as AttributeReference;
                    if (attr == null || attr.IsErased || attr.Invisible || !attr.Visible) continue;
                    bool axis = string.Equals(attr.Tag, ConnectionBlockFiller.TagUpstreamAxis,
                            StringComparison.OrdinalIgnoreCase)
                        || string.Equals(attr.Tag, ConnectionBlockFiller.TagDownstreamAxis,
                            StringComparison.OrdinalIgnoreCase);
                    if (!axis && !string.Equals(attr.Tag, ConnectionBlockFiller.TagUpstreamInfo,
                        StringComparison.OrdinalIgnoreCase)) continue;
                    if (!map.TryGetBox(attr.Handle.ToString(), out var box)) continue;
                    var owner = RouteEndpointBlockPlanner.AnnotationOwner(body ?? box, map.Frame, ends);
                    if (owner == null || unsupported.Contains(owner.ComponentId)) continue;
                    annotations.Add(new Annotation
                        { Block = block, Label = attr, Owner = owner, IsAxis = axis });
                }
            }

            // 同一回路中出现多个同类标注时，不能仅凭距离替用户二选一。
            foreach (var group in annotations.GroupBy(a => a.Owner.ComponentId + ":" + a.Label.Tag,
                StringComparer.OrdinalIgnoreCase).OrderBy(g => g.First().IsAxis)
                .ThenBy(g => g.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (group.Count() != 1) continue;
                var item = group.First();
                var block = item.Block;
                var label = item.Label;
                if (!RouteAnnotationCorrection.Writable(block, tr)
                    || !RouteAnnotationCorrection.Writable(label, tr) || label.IsConstant) continue;
                var definition = definitions.Read(block.IsDynamicBlock
                    ? block.DynamicBlockTableRecord : block.BlockTableRecord);
                var choice = RouteEndpointBlockPlanner.AnnotationTarget(definition.Name, label.Tag,
                    Math.Max(block.AttributeCollection.Count, definition.Attributes.Count),
                    label.LockPositionInBlock);
                if (choice == EndpointAnnotationTarget.None) continue;
                bool moveBlock = choice == EndpointAnnotationTarget.Block;
                string blockKey = block.Handle.ToString(), labelKey = label.Handle.ToString();
                if (!map.TryGetBox(labelKey, out var box)
                    || !RouteEndpointBlockPlanner.TryAnnotationOffset(map, box, blockKey,
                        moveBlock, item.Owner, ends, out var offset)) continue;
                var target = (Entity)tr.GetObject(moveBlock ? block.ObjectId : label.ObjectId,
                    OpenMode.ForWrite);
                target.TransformBy(Matrix3d.Displacement(new Vector3d(offset.X, offset.Y, 0)));
                map.TranslateBox(labelKey, offset.X, offset.Y);
                if (moveBlock) map.TranslateBox(blockKey, offset.X, offset.Y);
                if (item.IsAxis) scope.AdjustedAxisBlocks++;
                else scope.AdjustedInfoLabels++;
            }
            return scope.AdjustedAxisBlocks + scope.AdjustedInfoLabels;
        }

        private static List<MovedRouteEndpoint> BuildMovedEndpoints(
            XAutoScopeDescriptor scope, HashSet<string> unsupported = null)
        {
            var result = new List<MovedRouteEndpoint>();
            var coreSegments = new List<QuickLineSegment>(scope.Segments.Count);
            var byId = new Dictionary<string, QuickLineCadSegment>(
                StringComparer.OrdinalIgnoreCase);

            foreach (QuickLineCadSegment seg in scope.Segments)
            {
                if (seg == null) continue;
                string id = unsupported == null ? seg.LineId.Handle.ToString() : seg.Key;
                if (byId.ContainsKey(id)) continue;
                byId[id] = seg;
                coreSegments.Add(new QuickLineSegment(id,
                    new QuickLinePoint(seg.StartPoint.X, seg.StartPoint.Y),
                    new QuickLinePoint(seg.EndPoint.X, seg.EndPoint.Y)));
            }
            if (coreSegments.Count == 0) return result;

            QuickLineGraph graph = QuickLineGraph.Build(coreSegments, 1.0);
            Dictionary<string, string> componentById = AssignComponentIds(
                coreSegments, graph);

            foreach (QuickLineSegment seg in coreSegments)
            {
                QuickLineCadSegment cadSeg = byId[seg.Id];
                QuickLinePoint oldStart = seg.Start;
                QuickLinePoint oldEnd = seg.End;
                QuickLinePoint newStart = oldStart;
                QuickLinePoint newEnd = oldEnd;
                if (scope.MovesById.TryGetValue(seg.Id, out SketchSegmentMove move))
                {
                    newStart = move.NewStart;
                    newEnd = move.NewEnd;
                }
                string componentId = componentById[seg.Id];
                if (unsupported != null && (!cadSeg.HasMillimetreLabel
                    || cadSeg.HasAmbiguousLabel || cadSeg.IsDimension))
                    unsupported.Add(componentId);
                bool startTerminal = graph.GetConnections(seg.Id, QuickLineEndpoint.Start)
                    .Count == 0;
                bool endTerminal = graph.GetConnections(seg.Id, QuickLineEndpoint.End)
                    .Count == 0;

                result.Add(new MovedRouteEndpoint(componentId, seg.Id + ":S",
                    oldStart, newStart, startTerminal));
                result.Add(new MovedRouteEndpoint(componentId, seg.Id + ":E",
                    oldEnd, newEnd, endTerminal));
            }
            return result;
        }

        private static Dictionary<string, string> AssignComponentIds(
            List<QuickLineSegment> segments, QuickLineGraph graph)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            int componentIndex = 0;
            foreach (QuickLineSegment seed in segments)
            {
                if (result.ContainsKey(seed.Id)) continue;
                string label = componentIndex.ToString(CultureInfo.InvariantCulture);
                componentIndex++;
                var queue = new Queue<string>();
                result[seed.Id] = label;
                queue.Enqueue(seed.Id);
                while (queue.Count > 0)
                {
                    foreach (QuickLineConnection conn in graph.GetConnections(queue.Dequeue()))
                    {
                        if (!result.ContainsKey(conn.ConnectedSegmentId))
                        {
                            result[conn.ConnectedSegmentId] = label;
                            queue.Enqueue(conn.ConnectedSegmentId);
                        }
                    }
                }
            }
            return result;
        }

        private static List<EndpointBlockCandidate> CollectBlockCandidates(
            CadContext ctx, Transaction tr, CadBlockDefinitionReader definitions,
            XAutoScopeDescriptor scope, List<MovedRouteEndpoint> endpoints,
            Dictionary<string, ObjectId> blockIdsByHandle)
        {
            var candidates = new List<EndpointBlockCandidate>();
            var candidatePool = new List<ObjectId>(scope.ScopedBlockCandidateIds);
            if (scope.IsFrameless && scope.SearchBoundary != null)
                candidatePool.AddRange(CollectBlocksInBoundary(ctx, tr, scope.SearchBoundary));
            ObjectId[] pool = candidatePool.Distinct().ToArray();
            if (pool.Length == 0) return candidates;

            FillSelection split = FillSelectionCollector.Split(
                tr, pool, false, definitions);
            var excluded = new HashSet<ObjectId>(split.FrameBlockIds);
            excluded.UnionWith(split.FrameInfoJsonBlockIds);

            var added = new HashSet<ObjectId>();
            AddRoleBlocks(tr, endpoints, split.UpstreamInfoBlockIds,
                EndpointBlockRole.Upstream, excluded, added, blockIdsByHandle, candidates);
            AddRoleBlocks(tr, endpoints, split.UpstreamStateBlockIds,
                EndpointBlockRole.Upstream, excluded, added, blockIdsByHandle, candidates);
            AddRoleBlocks(tr, endpoints, split.UpstreamAxisBlockIds,
                EndpointBlockRole.Upstream, excluded, added, blockIdsByHandle, candidates);
            AddRoleBlocks(tr, endpoints, split.UpstreamColorBlockIds,
                EndpointBlockRole.Upstream, excluded, added, blockIdsByHandle, candidates);

            AddRoleBlocks(tr, endpoints, split.DeviceBlockIds,
                EndpointBlockRole.Device, excluded, added, blockIdsByHandle, candidates);
            AddRoleBlocks(tr, endpoints, split.DownstreamAxisBlockIds,
                EndpointBlockRole.Device, excluded, added, blockIdsByHandle, candidates);
            AddRoleBlocks(tr, endpoints, split.DeviceColorBlockIds,
                EndpointBlockRole.Device, excluded, added, blockIdsByHandle, candidates);
            AddRoleBlocks(tr, endpoints, split.RuanguanBlockIds,
                EndpointBlockRole.Device, excluded, added, blockIdsByHandle, candidates);

            // 自由选区模式下，若用户直接框选了不带 UNCAD 属性的普通图块在端点旁，也一并随端点移动。
            if (scope.IsFrameless && scope.DirectlySelectedBlockIds.Count > 0)
            {
                AddRoleBlocks(tr, endpoints, scope.DirectlySelectedBlockIds.ToArray(),
                    EndpointBlockRole.Device, excluded, added, blockIdsByHandle, candidates);
            }
            return candidates;
        }

        private static void AddRoleBlocks(Transaction tr,
            List<MovedRouteEndpoint> endpoints, ObjectId[] ids,
            EndpointBlockRole role, HashSet<ObjectId> excluded,
            HashSet<ObjectId> added, Dictionary<string, ObjectId> blockIdsByHandle,
            List<EndpointBlockCandidate> candidates)
        {
            foreach (ObjectId id in ids ?? Array.Empty<ObjectId>())
            {
                if (id.IsNull || !id.IsValid || excluded.Contains(id) || !added.Add(id))
                    continue;
                BlockReference block;
                try
                {
                    block = tr.GetObject(id, OpenMode.ForRead, false) as BlockReference;
                }
                catch { continue; }
                if (block == null || block.IsErased || block is Table) continue;

                QuickLinePoint anchor = BestBlockAnchor(block, endpoints);
                if (anchor == null) continue;
                string handle = id.Handle.ToString();
                blockIdsByHandle[handle] = id;
                candidates.Add(new EndpointBlockCandidate(handle, role, anchor));
            }
        }

        private static QuickLinePoint BestBlockAnchor(BlockReference block,
            List<MovedRouteEndpoint> endpoints)
        {
            var pos = new QuickLinePoint(block.Position.X, block.Position.Y);
            try
            {
                Extents3d ext = block.GeometricExtents;
                var center = new QuickLinePoint(
                    (ext.MinPoint.X + ext.MaxPoint.X) / 2.0,
                    (ext.MinPoint.Y + ext.MaxPoint.Y) / 2.0);
                double posMin = endpoints.Min(e => e.OldPoint.DistanceTo(pos));
                double centerMin = endpoints.Min(e => e.OldPoint.DistanceTo(center));
                return centerMin < posMin ? center : pos;
            }
            catch
            {
                return pos;
            }
        }

        private static ObjectId[] CollectBlocksInBoundary(CadContext ctx,
            Transaction tr, FrameRectangle boundary)
        {
            var ids = new List<ObjectId>();
            BlockTableRecord space;
            try
            {
                space = tr.GetObject(ctx.Db.CurrentSpaceId, OpenMode.ForRead, false)
                    as BlockTableRecord;
            }
            catch { return Array.Empty<ObjectId>(); }
            if (space == null) return Array.Empty<ObjectId>();
            FrameSpatialFilter filter = FrameSpatialFilter.Create(new[] { boundary });

            foreach (ObjectId id in space)
            {
                if (id.IsNull || !id.IsValid) continue;
                try
                {
                    if (!(tr.GetObject(id, OpenMode.ForRead, false)
                            is BlockReference block)
                        || block.IsErased || block is Table)
                        continue;
                    if (filter != null && !filter.MayOverlap(block)) continue;
                    ids.Add(id);
                }
                catch { }
            }
            return ids.ToArray();
        }
    }
}
