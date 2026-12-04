using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Core.QuickLine
{
    public enum EndpointBlockRole
    {
        Upstream = 1,
        Device = 2
    }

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
