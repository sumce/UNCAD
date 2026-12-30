using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Core.QuickLine
{
    /// <summary>一条标注只产生一趟。歧义和孤立都不领取图元或改变宿主。</summary>
    internal sealed class RoutePreviewMatch
    {
        public RouteAnnotationTextStamp Text;
        public bool Ambiguous;
        public IReadOnlyList<string> Hosts = Array.Empty<string>();
        public IReadOnlyList<QuickLineSegment> Lines = Array.Empty<QuickLineSegment>();
        public RouteAnnotationTextBinding TextBinding;
    }

    /// <summary>
    /// 只读预览。调用方只传入本框的候选与已经证实失效的原归属。
    /// 先找到各类标注的起始线，再沿同类线扩展，最后统一处理竞争。
    /// </summary>
    internal static class RouteAnnotationPreviewRecovery
    {
        private static readonly StringComparer Ids = StringComparer.OrdinalIgnoreCase;

        internal static IReadOnlyList<RoutePreviewMatch> Resolve(
            IEnumerable<RouteAnnotationTextStamp> texts, List<QuickLineSegment> lines,
            List<QuickLineSegment> cables, ISet<string> ownedHosts,
            IDictionary<string, RouteAnnotationTextKind> lineKinds,
            IDictionary<string, string> staleGroups)
        {
            var matches = new List<RoutePreviewMatch>();
            var seeds = new Dictionary<RoutePreviewMatch, List<(QuickLineSegment Line, double Score)>>();
            var starts = new Dictionary<string, RouteAnnotationTextKind>(Ids);
            var labelledGroups = new HashSet<string>(Ids);
            foreach (RouteAnnotationTextStamp text in texts)
            {
                if (text == null) continue;
                bool stale = staleGroups.TryGetValue(text.EntityId, out string group);
                if (stale) labelledGroups.Add(group);
                if ((text.HasOwnershipMetadata && !stale)
                    || text.Kind == RouteAnnotationTextKind.None
                    || RouteAnnotationTextPlanner.IsSharedAnnotation(text.Text)) continue;
                var match = new RoutePreviewMatch { Text = text };
                matches.Add(match);
                bool Own(QuickLineSegment line) => stale
                    && staleGroups.TryGetValue(line.Id, out string key) && Ids.Equals(group, key);
                var candidates = lines.Where(line => !lineKinds.TryGetValue(line.Id, out var kind)
                        || kind == text.Kind).ToList();
                if (stale && candidates.Any(Own)) candidates = candidates.Where(Own).ToList();
                var ranked = candidates
                    .Select(line => (Line: line, Score: RouteAnnotationLineRecovery.SeedScore(text, line, Own(line))))
                    .Where(entry => !double.IsInfinity(entry.Score))
                    .OrderBy(entry => entry.Score).ThenBy(entry => entry.Line.Id, Ids).ToList();
                seeds.Add(match, ranked);
                if (ranked.Count == 0 || (ranked.Count > 1 && RouteAnnotationTextPlanner
                    .ComparableScores(ranked[0].Score, ranked[1].Score))) continue;
                string id = ranked[0].Line.Id;
                starts[id] = starts.TryGetValue(id, out var other) && other != text.Kind
                    ? RouteAnnotationTextKind.None : text.Kind;
            }

            foreach (RoutePreviewMatch match in matches)
            {
                var text = match.Text;
                var ranked = seeds[match];
                if (ranked.Count == 0)
                {
                    // 旁边只有已知属于另一类的偏移线，不能绕过冲突再按文字认领电缆。
                    if (lines.Any(line => lineKinds.TryGetValue(line.Id, out var kind)
                        && kind != text.Kind && !double.IsInfinity(
                            RouteAnnotationLineRecovery.SeedScore(text, line))))
                    {
                        match.Ambiguous = true;
                        continue;
                    }
                    var nearest = RouteAnnotationTextPlanner.Nearest(text, cables, out bool ambiguous,
                        staleSource: staleGroups.ContainsKey(text.EntityId));
                    match.Ambiguous = ambiguous || (nearest != null && ownedHosts.Contains(nearest.SegmentId));
                    if (nearest == null || match.Ambiguous) continue;
                    match.TextBinding = nearest;
                    match.Hosts = new[] { nearest.SegmentId };
                    continue;
                }

                staleGroups.TryGetValue(text.EntityId, out string group);
                bool Available(QuickLineSegment line)
                {
                    if (lineKinds.TryGetValue(line.Id, out var kind) && kind != text.Kind) return false;
                    if (starts.TryGetValue(line.Id, out var other) && other != text.Kind) return false;
                    // 没有自己文字的偏移线可以并入同类邻趟，但不能吞掉别人的完整标注。
                    return !staleGroups.TryGetValue(line.Id, out string key)
                        || !labelledGroups.Contains(key) || Ids.Equals(key, group);
                }
                if (!Available(ranked[0].Line))
                {
                    match.Ambiguous = true;
                    continue;
                }
                var eligible = lines.Where(Available).ToList();
                var visited = new HashSet<string>(Ids);
                double best = double.PositiveInfinity;
                foreach (var candidate in ranked)
                {
                    if (!Available(candidate.Line) || visited.Contains(candidate.Line.Id)) continue;
                    if (!double.IsInfinity(best) && !RouteAnnotationTextPlanner.ComparableScores(
                        best, candidate.Score)) break;
                    var chain = ConnectedOffsets(candidate.Line, eligible);
                    foreach (var line in chain) visited.Add(line.Id);
                    var matchedLines = new List<QuickLineSegment>();
                    var hosts = RouteAnnotationHostRecovery.ResolveForPreview(chain, cables,
                        out bool ambiguous, matchedLines);
                    if (ambiguous)
                    {
                        match.Ambiguous = true;
                        break;
                    }
                    if (hosts.Count == 0) continue;
                    if (!double.IsInfinity(best) || hosts.Any(ownedHosts.Contains))
                    {
                        match.Ambiguous = true;
                        break;
                    }
                    best = candidate.Score;
                    match.Lines = matchedLines;
                    match.Hosts = hosts;
                }
            }

            // 同类多个文字允许共享一条有形偏移线。没有偏移线的文字不可抢占同一段，
            // 类型相冲突时也不能按图元创建顺序把电缆判给先遇到的一方。
            foreach (var group in matches.Where(match => !match.Ambiguous)
                .SelectMany(match => match.Hosts.Select(host => (Host: host, Match: match)))
                .GroupBy(entry => entry.Host, Ids))
            {
                if (group.Count() <= 1) continue;
                var first = group.First().Match;
                if (group.All(entry => entry.Match.Text.Kind == first.Text.Kind
                    && entry.Match.Lines.Any(line => first.Lines.Any(item => Ids.Equals(item.Id, line.Id)))))
                    continue;
                foreach (var entry in group) entry.Match.Ambiguous = true;
            }
            foreach (var match in matches.Where(item => item.Ambiguous))
            {
                match.Hosts = Array.Empty<string>();
                match.Lines = Array.Empty<QuickLineSegment>();
                match.TextBinding = null;
            }
            return matches;
        }

        // 两条并排的偏移线即使同一侧端点离得近，也不能当作前后相接的两段。
        // 队列按每个已接入的段只扩展一次，避免链较长且画线方向相反时反复重扫。
        private static List<QuickLineSegment> ConnectedOffsets(QuickLineSegment seed,
            List<QuickLineSegment> candidates)
        {
            var result = new List<QuickLineSegment> { seed };
            var seen = new HashSet<string>(Ids) { seed.Id };
            for (int index = 0; index < result.Count; index++)
            {
                var line = result[index];
                foreach (var candidate in candidates)
                {
                    if (seen.Contains(candidate.Id)) continue;
                    if (!Continues(line.Start, line.End, candidate.Start, candidate.End)
                        && !Continues(line.Start, line.End, candidate.End, candidate.Start)
                        && !Continues(line.End, line.Start, candidate.Start, candidate.End)
                        && !Continues(line.End, line.Start, candidate.End, candidate.Start)) continue;
                    result.Add(candidate);
                    seen.Add(candidate.Id);
                }
            }
            return result;
        }

        private static bool Continues(QuickLinePoint jointA, QuickLinePoint farA,
            QuickLinePoint jointB, QuickLinePoint farB)
        {
            if (jointA.DistanceTo(jointB) > RouteAnnotationLineRecovery.ChainTolerance) return false;
            double ax = farA.X - jointA.X, ay = farA.Y - jointA.Y;
            double bx = farB.X - jointB.X, by = farB.Y - jointB.Y;
            return Math.Atan2(Math.Abs(ax * by - ay * bx), ax * bx + ay * by)
                > RouteAnnotationHostRecovery.DefaultAngleToleranceRadians;
        }
    }
}
