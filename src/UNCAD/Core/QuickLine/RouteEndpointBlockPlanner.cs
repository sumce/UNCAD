using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;

namespace UNCAD.Core.QuickLine
{
    public enum EndpointBlockRole
    {
        Upstream = 1,
        Device = 2
    }

    internal enum EndpointAnnotationTarget { None, Attribute, Block }

    public sealed class MovedRouteEndpoint
    {
        public MovedRouteEndpoint(string componentId, string nodeId,
            QuickLinePoint oldPoint, QuickLinePoint newPoint, bool isTerminal)
        {
            ComponentId = componentId ?? string.Empty;
            NodeId = nodeId ?? string.Empty;
            OldPoint = oldPoint;
            NewPoint = newPoint;
            IsTerminal = isTerminal;
        }

        public string ComponentId { get; }
        public string NodeId { get; }
        public QuickLinePoint OldPoint { get; }
        public QuickLinePoint NewPoint { get; }
        public bool IsTerminal { get; }
    }

    public sealed class EndpointBlockCandidate
    {
        public EndpointBlockCandidate(string blockId, EndpointBlockRole role,
            QuickLinePoint anchorPoint)
        {
            BlockId = blockId ?? string.Empty;
            Role = role;
            AnchorPoint = anchorPoint;
        }

        public string BlockId { get; }
        public EndpointBlockRole Role { get; }
        public QuickLinePoint AnchorPoint { get; }
    }

    public sealed class EndpointBlockMove
    {
        public EndpointBlockMove(string blockId, EndpointBlockRole role,
            string endpointNodeId, double deltaX, double deltaY)
        {
            BlockId = blockId ?? string.Empty;
            Role = role;
            EndpointNodeId = endpointNodeId ?? string.Empty;
            DeltaX = deltaX;
            DeltaY = deltaY;
        }

        public string BlockId { get; }
        public EndpointBlockRole Role { get; }
        public string EndpointNodeId { get; }
        public double DeltaX { get; }
        public double DeltaY { get; }
    }

    /// <summary>
    /// Xauto 端点连接块（设备块/上游块）随线端点同步位移规划器：
    /// 保持每只块相对于原本最近线端点的距离与方位不变（P_new = E_new + (P_old - E_old)）。
    /// 对只含两个外端点的连通组件优先联合匹配上游/设备两簇块与两个外端点，防止短路线
    /// （如 300mm）两端块的最近距离交叉错配。
    /// </summary>
    public static class RouteEndpointBlockPlanner
    {
        public const double DefaultMaximumDistanceMillimetres = 5000.0;

        // LockPositionInBlock 限制的是属性相对插入点的位置。独立编号和信息块必须
        // 连同锁定的属性一起移动，不能解锁属性，也不能拿主设备块代替独立标注。
        internal static EndpointAnnotationTarget AnnotationTarget(string definitionName,
            string tag, int attributeCount, bool positionLocked)
        {
            bool info = string.Equals(tag, ConnectionBlockFiller.TagUpstreamInfo,
                StringComparison.OrdinalIgnoreCase);
            if (!info && !string.Equals(tag, ConnectionBlockFiller.TagUpstreamAxis,
                    StringComparison.OrdinalIgnoreCase)
                && !string.Equals(tag, ConnectionBlockFiller.TagDownstreamAxis,
                    StringComparison.OrdinalIgnoreCase))
                return EndpointAnnotationTarget.None;
            string name = BlockNameNormalizer.RemoveMangledSuffix((definitionName ?? "").Trim());
            if (attributeCount == 1 && name.StartsWith(tag, StringComparison.OrdinalIgnoreCase)
                && (name.Length == tag.Length || name[tag.Length] == '_'
                    || name[tag.Length] == '-' || name[tag.Length] == ' '))
                return EndpointAnnotationTarget.Block;
            return info && !positionLocked
                ? EndpointAnnotationTarget.Attribute : EndpointAnnotationTarget.None;
        }

        // 仅用于标注避让。长信息块的插入点可能离端头数万毫米，但文字末端就在端头下方。
        // 以可见外框到端点的最短距离判定，按标注短边和图框短边调整邻域，仍限制在 15m 内。
        private static double AnnotationReach(FrameRectangle box, FrameRectangle frame)
        {
            double size = Math.Min(box.Width, box.Height);
            double margin = frame == null ? 0 : Math.Min(frame.Width, frame.Height) * 0.1;
            const double normal = DefaultMaximumDistanceMillimetres;
            return Math.Min(3 * normal, Math.Max(normal,
                Math.Max(2.5 * size, Math.Min(normal + size, margin))));
        }

        internal static MovedRouteEndpoint AnnotationOwner(FrameRectangle box,
            FrameRectangle frame, IReadOnlyList<MovedRouteEndpoint> endpoints)
        {
            MovedRouteEndpoint nearest = null;
            double distance = double.PositiveInfinity, second = double.PositiveInfinity;
            foreach (var end in endpoints)
            {
                if (!end.IsTerminal) continue;
                var point = end.NewPoint;
                double dx = Math.Max(0, Math.Max(box.MinX - point.X, point.X - box.MaxX));
                double dy = Math.Max(0, Math.Max(box.MinY - point.Y, point.Y - box.MaxY));
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d < distance)
                {
                    second = distance;
                    distance = d;
                    nearest = end;
                }
                else if (d < second) second = d;
            }
            if (nearest == null || distance > AnnotationReach(box, frame)
                || second - distance <= 1.0) return null;
            return frame == null || frame.Contains(nearest.NewPoint.X, nearest.NewPoint.Y)
                ? nearest : null;
        }

        /// <summary>
        /// 只为有碰撞的标注寻找附近空位。独立标注块按图形和属性的联合包围盒避让；
        /// 主块上的上游信息只移动属性，单独与本体相交视为原有排版，不触发移动。
        /// </summary>
        internal static bool TryAnnotationOffset(XAutoCollisionMap map,
            FrameRectangle label, string blockKey, bool moveWholeBlock,
            MovedRouteEndpoint owner, IReadOnlyList<MovedRouteEndpoint> endpoints,
            out QuickLinePoint offset)
        {
            offset = default;
            if (map == null || owner == null || label == null
                || label.Width <= 0 || label.Height <= 0) return false;
            FrameRectangle box = label;
            if (moveWholeBlock && map.TryGetBox(blockKey, out var body))
                box = new FrameRectangle(label.Key,
                    Math.Min(body.MinX, label.MinX), Math.Min(body.MinY, label.MinY),
                    Math.Max(body.MaxX, label.MaxX), Math.Max(body.MaxY, label.MaxY));

            var center = new QuickLinePoint(box.MinX + box.Width / 2, box.MinY + box.Height / 2);
            if (map.Frame != null && !map.Frame.Contains(center.X, center.Y)) return false;
            bool Blocked(FrameRectangle candidate, double gap, bool ignoreBody)
            {
                if (!ignoreBody) return map.Collides(candidate, gap, label.Key);
                return map.Collisions(candidate, gap, label.Key).Any(key =>
                    !string.Equals(key, blockKey, StringComparison.OrdinalIgnoreCase));
            }
            if (!Blocked(box, 0, true)) return false;

            // 先选最小的平移距离。同样远时优先靠近所属端，且不得改归另一个线端。
            double shortSide = Math.Min(box.Width, box.Height);
            double gap = Math.Max(2, Math.Min(60, shortSide / 8));
            double radius = Math.Min(AnnotationReach(box, map.Frame) * 0.8,
                Math.Max(shortSide * 3, Math.Max(box.Width, box.Height) * 1.1));
            double step = Math.Max(radius / 16, shortSide / 3);
            for (double distance = step; distance <= radius + 1e-6; distance += step)
            {
                double best = double.PositiveInfinity;
                for (int i = 0; i < 16; i++)
                {
                    double angle = Math.PI * i / 8;
                    double dx = distance * Math.Sin(angle), dy = distance * Math.Cos(angle);
                    var trial = new QuickLinePoint(center.X + dx, center.Y + dy);
                    double score = owner.NewPoint.DistanceSquaredTo(trial);
                    if (score >= best - 1e-6) continue;
                    var moved = XAutoCollisionMap.Translate(box, dx, dy);
                    if (AnnotationOwner(moved, map.Frame, endpoints) != owner
                        || Blocked(moved, gap, moveWholeBlock)) continue;
                    best = score;
                    offset = new QuickLinePoint(dx, dy);
                }
                if (!double.IsPositiveInfinity(best)) return true;
            }
            return false;
        }

        public static List<EndpointBlockMove> Plan(
            IEnumerable<MovedRouteEndpoint> endpoints,
            IEnumerable<EndpointBlockCandidate> blocks,
            double maximumDistanceMillimetres = DefaultMaximumDistanceMillimetres)
        {
            var result = new List<EndpointBlockMove>();
            List<MovedRouteEndpoint> allEndpoints = (endpoints
                    ?? Array.Empty<MovedRouteEndpoint>())
                .Where(e => e != null && e.OldPoint != null && e.NewPoint != null)
                .ToList();
            List<EndpointBlockCandidate> allBlocks = (blocks
                    ?? Array.Empty<EndpointBlockCandidate>())
                .Where(b => b != null && !string.IsNullOrEmpty(b.BlockId)
                    && b.AnchorPoint != null)
                .ToList();
            if (allEndpoints.Count == 0 || allBlocks.Count == 0)
                return result;

            List<MovedRouteEndpoint> terminalPool = allEndpoints
                .Where(e => e.IsTerminal).ToList();
            if (terminalPool.Count == 0)
                terminalPool = allEndpoints;

            // 先按块所属的最近连通组件与外端点分桶；对只有 2 个开口外端点的组件，
            // 若上游/设备两类块都落在范围内，则按总距离最小联合指定上游端与设备端。
            var nearestTerminalByBlock = new Dictionary<string, MovedRouteEndpoint>(
                StringComparer.OrdinalIgnoreCase);
            var blocksByComponent = new Dictionary<string, List<EndpointBlockCandidate>>(
                StringComparer.OrdinalIgnoreCase);
            foreach (EndpointBlockCandidate block in allBlocks)
            {
                MovedRouteEndpoint nearest = FindNearest(block.AnchorPoint,
                    terminalPool, maximumDistanceMillimetres);
                if (nearest == null && !ReferenceEquals(terminalPool, allEndpoints))
                    nearest = FindNearest(block.AnchorPoint, allEndpoints,
                        maximumDistanceMillimetres);
                if (nearest == null) continue;
                nearestTerminalByBlock[block.BlockId] = nearest;

                if (!blocksByComponent.TryGetValue(nearest.ComponentId,
                        out List<EndpointBlockCandidate> list))
                {
                    list = new List<EndpointBlockCandidate>();
                    blocksByComponent[nearest.ComponentId] = list;
                }
                list.Add(block);
            }

            var terminalsByComponent = terminalPool
                .GroupBy(e => e.ComponentId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.ToList(),
                    StringComparer.OrdinalIgnoreCase);
            var assignedEndpointByBlock = new Dictionary<string, MovedRouteEndpoint>(
                StringComparer.OrdinalIgnoreCase);

            foreach (KeyValuePair<string, List<EndpointBlockCandidate>> pair in blocksByComponent)
            {
                if (!terminalsByComponent.TryGetValue(pair.Key,
                        out List<MovedRouteEndpoint> compTerminals)
                    || compTerminals.Count != 2)
                {
                    continue;
                }

                List<EndpointBlockCandidate> upstreamBlocks = pair.Value
                    .Where(b => b.Role == EndpointBlockRole.Upstream).ToList();
                List<EndpointBlockCandidate> deviceBlocks = pair.Value
                    .Where(b => b.Role == EndpointBlockRole.Device).ToList();
                if (upstreamBlocks.Count == 0 || deviceBlocks.Count == 0)
                    continue;

                MovedRouteEndpoint e0 = compTerminals[0];
                MovedRouteEndpoint e1 = compTerminals[1];
                double d01 = ClusterDistance(upstreamBlocks, e0.OldPoint)
                    + ClusterDistance(deviceBlocks, e1.OldPoint);
                double d10 = ClusterDistance(upstreamBlocks, e1.OldPoint)
                    + ClusterDistance(deviceBlocks, e0.OldPoint);
                MovedRouteEndpoint upstreamEnd = d01 <= d10 ? e0 : e1;
                MovedRouteEndpoint deviceEnd = d01 <= d10 ? e1 : e0;

                foreach (EndpointBlockCandidate block in upstreamBlocks)
                    assignedEndpointByBlock[block.BlockId] = upstreamEnd;
                foreach (EndpointBlockCandidate block in deviceBlocks)
                    assignedEndpointByBlock[block.BlockId] = deviceEnd;
            }

            var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (EndpointBlockCandidate block in allBlocks)
            {
                if (!emitted.Add(block.BlockId)) continue;
                if (!assignedEndpointByBlock.TryGetValue(block.BlockId,
                        out MovedRouteEndpoint chosen)
                    && !nearestTerminalByBlock.TryGetValue(block.BlockId, out chosen))
                {
                    continue;
                }

                double dx = chosen.NewPoint.X - chosen.OldPoint.X;
                double dy = chosen.NewPoint.Y - chosen.OldPoint.Y;
                if (Math.Sqrt(dx * dx + dy * dy) <= 1e-6) continue;
                result.Add(new EndpointBlockMove(block.BlockId, block.Role,
                    chosen.NodeId, dx, dy));
            }
            return result;
        }

        private static double ClusterDistance(List<EndpointBlockCandidate> blocks,
            QuickLinePoint point)
        {
            double best = double.PositiveInfinity;
            foreach (EndpointBlockCandidate block in blocks)
            {
                double d = block.AnchorPoint.DistanceTo(point);
                if (d < best) best = d;
            }
            return best;
        }

        private static MovedRouteEndpoint FindNearest(QuickLinePoint point,
            List<MovedRouteEndpoint> candidates, double maxDistance)
        {
            MovedRouteEndpoint best = null;
            double bestDistance = double.PositiveInfinity;
            foreach (MovedRouteEndpoint candidate in candidates)
            {
                double d = point.DistanceTo(candidate.OldPoint);
                if (d <= maxDistance && d < bestDistance)
                {
                    bestDistance = d;
                    best = candidate;
                }
            }
            return best;
        }
    }
}
