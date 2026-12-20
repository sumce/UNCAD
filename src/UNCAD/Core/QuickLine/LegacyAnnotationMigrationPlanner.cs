using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Dwg;

namespace UNCAD.Core.QuickLine
{
    /// <summary>
    /// 供旧图无元数据桥架/线管识别用的未标注曲线片段快照（支持把多段线拆成
    /// 多个共享同一个 EntityId 的片段，从而让 L 形/Z 形老偏移线也能对齐到每段宿主电缆）。
    /// </summary>
    public sealed class LegacyAnnotationCurvePiece
    {
        public LegacyAnnotationCurvePiece(string pieceId, string entityId,
            QuickLinePoint start, QuickLinePoint end,
            short effectiveColorIndex, string layerName)
        {
            PieceId = pieceId ?? throw new ArgumentNullException(nameof(pieceId));
            EntityId = entityId ?? throw new ArgumentNullException(nameof(entityId));
            Segment = new QuickLineSegment(pieceId, start, end);
            EffectiveColorIndex = effectiveColorIndex;
            LayerName = layerName ?? string.Empty;
        }

        public string PieceId { get; }
        public string EntityId { get; }
        public QuickLineSegment Segment { get; }
        public short EffectiveColorIndex { get; }
        public string LayerName { get; }
    }

    public sealed class LegacyAnnotationRunPlan
    {
        public LegacyAnnotationRunPlan(RouteAnnotationTextKind kind,
            string textEntityId, string text, double textHeight,
            IReadOnlyList<string> curveEntityIds,
            IReadOnlyList<string> hostSegmentIds,
            double? measuredCurveOffset, bool? measuredAbove)
        {
            Kind = kind;
            TextEntityId = textEntityId ?? string.Empty;
            Text = text ?? string.Empty;
            TextHeight = textHeight;
            CurveEntityIds = curveEntityIds ?? Array.Empty<string>();
            HostSegmentIds = hostSegmentIds ?? Array.Empty<string>();
            MeasuredCurveOffset = measuredCurveOffset;
            MeasuredAbove = measuredAbove;
        }

        public RouteAnnotationTextKind Kind { get; }
        public string TextEntityId { get; }
        public string Text { get; }
        public double TextHeight { get; }
        public IReadOnlyList<string> CurveEntityIds { get; }
        public IReadOnlyList<string> HostSegmentIds { get; }
        public double? MeasuredCurveOffset { get; }
        public bool? MeasuredAbove { get; }
    }

    public sealed class LegacyTextMovePlan
    {
        public LegacyTextMovePlan(RouteAnnotationTextKind kind,
            string textEntityId, string text, string hostSegmentId)
        {
            Kind = kind;
            TextEntityId = textEntityId ?? string.Empty;
            Text = text ?? string.Empty;
            HostSegmentId = hostSegmentId ?? string.Empty;
        }

        public RouteAnnotationTextKind Kind { get; }
        public string TextEntityId { get; }
        public string Text { get; }
        public string HostSegmentId { get; }
    }

    public sealed class LegacyOrphanCurvePlan
    {
        public LegacyOrphanCurvePlan(string entityId, RouteAnnotationTextKind kind,
            IReadOnlyList<string> hostSegmentIds)
        {
            EntityId = entityId ?? string.Empty;
            Kind = kind;
            HostSegmentIds = hostSegmentIds ?? Array.Empty<string>();
        }

        public string EntityId { get; }
        public RouteAnnotationTextKind Kind { get; }
        public IReadOnlyList<string> HostSegmentIds { get; }
    }

    public sealed class LegacyMigrationPlan
    {
        public List<LegacyAnnotationRunPlan> Runs { get; }
            = new List<LegacyAnnotationRunPlan>();
        public List<LegacyTextMovePlan> TextMoves { get; }
            = new List<LegacyTextMovePlan>();
        public List<LegacyOrphanCurvePlan> OrphanCurves { get; }
            = new List<LegacyOrphanCurvePlan>();
        /// <summary>已被确认为旧桥架/线管偏移线的实体句柄，应从 Xauto 电缆列表中剔除。</summary>
        public HashSet<string> ClaimedCurveEntityIds { get; }
            = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public List<string> UnresolvedTextSummaries { get; }
            = new List<string>();
    }

    /// <summary>
    /// 3.8.x（Xauto 兼容老图桥架/线管迁移）：在无 UNCAD_PARALLEL 元数据的图纸上，
    /// 联合文字语义、图层/颜色（U_TRAY/红 vs U_CONDUIT/紫/青）、文字外框中心、
    /// 多段链拓扑扩展与平行投影重合度，将老桥架/线管稳健归属到对应的带毫米标电缆宿主。
    /// 纯 Core 实现，零 AutoCAD 依赖。
    /// </summary>
    public static class LegacyAnnotationMigrationPlanner
    {
        public static LegacyMigrationPlan Plan(
            IEnumerable<RouteAnnotationTextStamp> legacyTexts,
            IEnumerable<LegacyAnnotationCurvePiece> unlabelledPieces,
            IEnumerable<QuickLineSegment> labelledCables)
        {
            var plan = new LegacyMigrationPlan();
            List<QuickLineSegment> cables = (labelledCables
                    ?? Array.Empty<QuickLineSegment>())
                .Where(item => item != null).ToList();
            if (cables.Count == 0) return plan;

            List<LegacyAnnotationCurvePiece> pieces = (unlabelledPieces
                    ?? Array.Empty<LegacyAnnotationCurvePiece>())
                .Where(item => item != null && item.Segment.Length > 1e-6).ToList();
            Dictionary<string, QuickLineSegment> cableById = cables
                .ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, LegacyAnnotationCurvePiece> pieceById = pieces
                .ToDictionary(item => item.PieceId, StringComparer.OrdinalIgnoreCase);

            var claimedPieceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var claimedEntityIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var takenHostsByKind = new Dictionary<RouteAnnotationTextKind, HashSet<string>>
            {
                [RouteAnnotationTextKind.Tray] = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                [RouteAnnotationTextKind.Conduit] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            };

            List<RouteAnnotationTextStamp> orderedTexts = (legacyTexts
                    ?? Array.Empty<RouteAnnotationTextStamp>())
                .Where(item => item != null && !item.HasOwnershipMetadata
                    && item.Kind != RouteAnnotationTextKind.None)
                .OrderBy(item => item.EntityId, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (RouteAnnotationTextStamp text in orderedTexts)
            {
                HashSet<string> takenHosts = takenHostsByKind[text.Kind];

                // Pass 1：只从图层/颜色契合当前种类（桥架=U_TRAY/红，线管=U_CONDUIT/紫/青）
                // 的未标注线段里搜索，防止红线穿过白色构图线串链或误绑。
                List<QuickLineSegment> styledCandidates = pieces
                    .Where(p => !claimedEntityIds.Contains(p.EntityId)
                        && MatchesKindStyle(p, text.Kind))
                    .Select(p => p.Segment)
                    .ToList();

                IReadOnlyList<QuickLineSegment> acceptedChain = null;
                List<string> acceptedHosts = null;
                bool besideAnyLine = false;

                if (styledCandidates.Count > 0)
                {
                    IReadOnlyList<IReadOnlyList<QuickLineSegment>> styledChains =
                        RouteAnnotationLineRecovery.FindRedLineChains(text,
                            styledCandidates, claimedPieceIds, out bool besideStyled);
                    besideAnyLine |= besideStyled;
                    SelectBestChain(text, styledChains, cables, takenHosts,
                        out acceptedChain, out acceptedHosts);
                }

                // Pass 2：单色/旧图层兜底——当明确风格的线未命中时，对中性颜色线段再试一次，
                // 但明确排除反方向种类风格的线（桥架绝不抢线管线）。
                if (acceptedHosts == null)
                {
                    List<QuickLineSegment> neutralCandidates = pieces
                        .Where(p => !claimedEntityIds.Contains(p.EntityId)
                            && !MatchesOppositeKindStyle(p, text.Kind))
                        .Select(p => p.Segment)
                        .ToList();
                    if (neutralCandidates.Count > 0)
                    {
                        IReadOnlyList<IReadOnlyList<QuickLineSegment>> neutralChains =
                            RouteAnnotationLineRecovery.FindRedLineChains(text,
                                neutralCandidates, claimedPieceIds, out bool besideNeutral);
                        besideAnyLine |= besideNeutral;
                        SelectBestChain(text, neutralChains, cables, takenHosts,
                            out acceptedChain, out acceptedHosts);
                    }
                }

                if (acceptedHosts != null && acceptedHosts.Count > 0)
                {
                    var curveIds = new List<string>();
                    var curveSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    var acceptedPieces = new List<LegacyAnnotationCurvePiece>();
                    foreach (QuickLineSegment pieceSeg in acceptedChain)
                    {
                        if (!pieceById.TryGetValue(pieceSeg.Id,
                                out LegacyAnnotationCurvePiece piece))
                            continue;
                        if (curveSeen.Add(piece.EntityId))
                            curveIds.Add(piece.EntityId);
                        acceptedPieces.Add(piece);
                    }
                    // 若一条旧多段线被拆出多节，将其余尚未被链走到的节也一并认领，
                    // 确保整条旧多段线都被清理、不会半截残留在 Xauto 电缆表里。
                    foreach (LegacyAnnotationCurvePiece extra in pieces)
                    {
                        if (curveSeen.Contains(extra.EntityId))
                        {
                            claimedPieceIds.Add(extra.PieceId);
                            claimedEntityIds.Add(extra.EntityId);
                            plan.ClaimedCurveEntityIds.Add(extra.EntityId);
                        }
                    }

                    foreach (string host in acceptedHosts) takenHosts.Add(host);
                    EstimateSideAndOffset(acceptedPieces, acceptedHosts, cableById,
                        out double? measuredOffset, out bool? measuredAbove);

                    plan.Runs.Add(new LegacyAnnotationRunPlan(
                        text.Kind, text.EntityId, text.Text, text.Height,
                        curveIds, acceptedHosts, measuredOffset, measuredAbove));
                    continue;
                }

                if (besideAnyLine)
                {
                    // 同规格的两条旧标注也可能分别缺少宿主，保留句柄供写入前定位。
                    string summary = text.EntityId + " · " + FirstLine(text.Text);
                    if (summary.Length > 0 && !plan.UnresolvedTextSummaries.Contains(summary))
                        plan.UnresolvedTextSummaries.Add(summary);
                    continue;
                }

                // Pass 3：没有平行线，只有独立标注文字 -> 就近绑定一根平行带标电缆，随线平移。
                foreach (RouteAnnotationTextBinding binding in RouteAnnotationTextPlanner.Bind(
                    new[] { text }, cables, takenHosts))
                {
                    takenHosts.Add(binding.SegmentId);
                    plan.TextMoves.Add(new LegacyTextMovePlan(
                        text.Kind, text.EntityId, text.Text, binding.SegmentId));
                }
            }

            // Pass 4：无文字的显式治理图层旧线（层名精确为 U_TRAY / U_CONDUIT 且无标签）：
            // 从 Xauto 电缆列表剥离，避免被误当成"无毫米标电缆线"阻断整个连通分支重排。
            foreach (var group in pieces
                .Where(p => !claimedEntityIds.Contains(p.EntityId)
                    && IsExplicitGovernedLayer(p.LayerName, out _))
                .GroupBy(p => p.EntityId, StringComparer.OrdinalIgnoreCase))
            {
                if (!IsExplicitGovernedLayer(group.First().LayerName,
                        out RouteAnnotationTextKind layerKind))
                    continue;
                List<QuickLineSegment> entitySegments = group.Select(p => p.Segment).ToList();
                IReadOnlyList<string> hosts = RouteAnnotationHostRecovery.ResolveHosts(
                    entitySegments, cables);
                if (hosts.Count == 0) continue;

                foreach (LegacyAnnotationCurvePiece piece in group)
                {
                    claimedPieceIds.Add(piece.PieceId);
                    claimedEntityIds.Add(piece.EntityId);
                    plan.ClaimedCurveEntityIds.Add(piece.EntityId);
                }
                plan.OrphanCurves.Add(new LegacyOrphanCurvePlan(
                    group.Key, layerKind, hosts));
            }

            return plan;
        }

        private static void SelectBestChain(RouteAnnotationTextStamp text,
            IReadOnlyList<IReadOnlyList<QuickLineSegment>> chains,
            List<QuickLineSegment> cables, HashSet<string> takenHosts,
            out IReadOnlyList<QuickLineSegment> bestChain,
            out List<string> bestHosts)
        {
            bestChain = null;
            bestHosts = null;
            double bestScore = double.NegativeInfinity;

            foreach (IReadOnlyList<QuickLineSegment> chain in chains
                ?? Array.Empty<IReadOnlyList<QuickLineSegment>>())
            {
                List<string> found = RouteAnnotationHostRecovery.ResolveHosts(chain, cables)
                    .Where(host => !takenHosts.Contains(host))
                    .ToList();
                if (found.Count == 0) continue;

                double minDistance = chain.Min(seg => DistancePointToSegment(text.Center, seg));
                double score = found.Count * 10000.0 - minDistance;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestChain = chain;
                    bestHosts = found;
                }
            }
        }

        private static void EstimateSideAndOffset(
            IReadOnlyList<LegacyAnnotationCurvePiece> pieces,
            IReadOnlyList<string> hostIds,
            Dictionary<string, QuickLineSegment> cableById,
            out double? measuredOffset, out bool? measuredAbove)
        {
            measuredOffset = null;
            measuredAbove = null;
            foreach (string hostId in hostIds)
            {
                if (!cableById.TryGetValue(hostId, out QuickLineSegment host)) continue;
                double readAngle = ReadableAngle(host.Start, host.End);
                double aboveAngle = readAngle + Math.PI / 2.0;
                double ax = Math.Cos(aboveAngle);
                double ay = Math.Sin(aboveAngle);

                IReadOnlyList<string> pieceMatches;
                double bestPerp = double.MaxValue;
                double bestSigned = 0;
                foreach (LegacyAnnotationCurvePiece piece in pieces)
                {
                    pieceMatches = RouteAnnotationHostRecovery.ResolveHosts(
                        new[] { piece.Segment }, new[] { host });
                    if (pieceMatches.Count == 0) continue;
                    QuickLinePoint pMid = piece.Segment.Midpoint;
                    QuickLinePoint hMid = host.Midpoint;
                    double signed = (pMid.X - hMid.X) * ax + (pMid.Y - hMid.Y) * ay;
                    double abs = Math.Abs(signed);
                    if (abs < bestPerp)
                    {
                        bestPerp = abs;
                        bestSigned = signed;
                    }
                }
                if (bestPerp < double.MaxValue)
                {
                    measuredAbove = bestSigned >= 0.0;
                    if (bestPerp >= 3.0 && bestPerp <= 300.0)
                        measuredOffset = Math.Round(bestPerp, 2);
                    return;
                }
            }
        }

        internal static bool MatchesKindStyle(LegacyAnnotationCurvePiece piece,
            RouteAnnotationTextKind kind)
            => kind == RouteAnnotationTextKind.Tray
                ? IsTrayStyle(piece.LayerName, piece.EffectiveColorIndex)
                : IsConduitStyle(piece.LayerName, piece.EffectiveColorIndex);

        internal static bool MatchesOppositeKindStyle(LegacyAnnotationCurvePiece piece,
            RouteAnnotationTextKind kind)
            => kind == RouteAnnotationTextKind.Tray
                ? IsConduitStyle(piece.LayerName, piece.EffectiveColorIndex)
                : IsTrayStyle(piece.LayerName, piece.EffectiveColorIndex);

        private static bool IsTrayStyle(string layerName, short colorIndex)
        {
            if (colorIndex == UncadLayerStandard.TrayColorIndex) return true;
            if (string.IsNullOrWhiteSpace(layerName)) return false;
            return string.Equals(layerName, UncadLayerStandard.TrayLayerName,
                    StringComparison.OrdinalIgnoreCase)
                || layerName.IndexOf("桥架", StringComparison.OrdinalIgnoreCase) >= 0
                || layerName.IndexOf("TRAY", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsConduitStyle(string layerName, short colorIndex)
        {
            if (colorIndex == 6 || colorIndex == UncadLayerStandard.ConduitColorIndex)
                return true;
            if (string.IsNullOrWhiteSpace(layerName)) return false;
            return string.Equals(layerName, UncadLayerStandard.ConduitLayerName,
                    StringComparison.OrdinalIgnoreCase)
                || layerName.IndexOf("线管", StringComparison.OrdinalIgnoreCase) >= 0
                || layerName.IndexOf("CONDUIT", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool IsExplicitGovernedLayer(string layerName,
            out RouteAnnotationTextKind kind)
        {
            if (string.Equals(layerName, UncadLayerStandard.TrayLayerName,
                StringComparison.OrdinalIgnoreCase))
            {
                kind = RouteAnnotationTextKind.Tray;
                return true;
            }
            if (string.Equals(layerName, UncadLayerStandard.ConduitLayerName,
                StringComparison.OrdinalIgnoreCase))
            {
                kind = RouteAnnotationTextKind.Conduit;
                return true;
            }
            kind = RouteAnnotationTextKind.None;
            return false;
        }

        private static double ReadableAngle(QuickLinePoint start, QuickLinePoint end)
        {
            double angle = Math.Atan2(end.Y - start.Y, end.X - start.X);
            if (angle < 0) angle += Math.PI * 2.0;
            if (angle > Math.PI * 0.5 && angle <= Math.PI * 1.5)
                angle += Math.PI;
            return angle;
        }

        private static double DistancePointToSegment(QuickLinePoint point,
            QuickLineSegment segment)
        {
            double dx = segment.End.X - segment.Start.X;
            double dy = segment.End.Y - segment.Start.Y;
            double lenSq = dx * dx + dy * dy;
            if (lenSq <= 1e-18) return point.DistanceTo(segment.Start);
            double t = ((point.X - segment.Start.X) * dx
                + (point.Y - segment.Start.Y) * dy) / lenSq;
            t = Math.Max(0.0, Math.Min(1.0, t));
            return point.DistanceTo(new QuickLinePoint(
                segment.Start.X + t * dx, segment.Start.Y + t * dy));
        }

        private static string FirstLine(string text)
        {
            string normalized = (text ?? string.Empty).Replace("\r\n", "\n");
            int nl = normalized.IndexOf('\n');
            return (nl >= 0 ? normalized.Substring(0, nl) : normalized).Trim();
        }
    }
}
