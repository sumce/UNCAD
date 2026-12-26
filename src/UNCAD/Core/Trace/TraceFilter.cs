using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Search;

namespace UNCAD.Core.Trace
{
    /// <summary>按整框筛选，按证据定位。筛选不裁剪清单、明细或导出数据。</summary>
    internal sealed class TraceFilter
    {
        private readonly Dictionary<TraceFrame, HashSet<TraceEvidence>> _hits = new();
        private readonly TraceMode _mode;

        internal TraceFilter(IReadOnlyList<TraceFrame> frames, TraceMode mode, string query)
        {
            _mode = mode;
            var words = SearchItem.FoldWidth(SearchItem.SingleLine(query))
                .Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var visible = new List<TraceFrame>();
            foreach (var frame in frames)
            {
                if (mode == TraceMode.Issues && !frame.HasIssues
                    || mode == TraceMode.Changes && !frame.Changed
                    || mode == TraceMode.Unknown && frame.Comparable) continue;
                if (words.Length > 0 && !Match(frame, words)) continue;
                visible.Add(frame);
                if (!CanNavigate && (mode == TraceMode.Changes || frame.Parts.Any(p => Navigable(frame, p))))
                    CanNavigate = true;
            }
            Frames = visible;
        }

        internal IReadOnlyList<TraceFrame> Frames { get; }
        internal bool CanNavigate { get; }

        private bool Match(TraceFrame frame, string[] words)
        {
            // 只查机台号、图框句柄等时保持整框导航。剩余关键词允许分布在不同明细。
            var details = words.Where(word => !frame.HeaderMatches(word)).ToArray();
            if (details.Length == 0) return true;
            var all = new HashSet<TraceEvidence>();
            var any = new HashSet<TraceEvidence>();
            var found = new bool[details.Length];
            foreach (var part in frame.Parts)
            {
                int count = 0;
                for (int i = 0; i < details.Length; i++)
                {
                    if (!part.Matches(details[i])) continue;
                    found[i] = true;
                    count++;
                }
                if (count == details.Length) all.Add(part);
                else if (count > 0) any.Add(part);
            }
            if (found.Contains(false)) return false;
            _hits[frame] = all.Count > 0 ? all : any;
            return true;
        }

        internal bool Navigable(TraceFrame frame, TraceEvidence part) =>
            part.CanLocate && (_mode != TraceMode.Issues || part.IsIssue) &&
            (!_hits.TryGetValue(frame, out var hits) || hits.Contains(part));

        internal TraceEvidence FirstHit(TraceFrame frame)
        {
            if (frame == null || !_hits.TryGetValue(frame, out var hits)) return null;
            // 没有图面对象的命中仍可查看，不能暗中改选第一条可定位的无关证据。
            return frame.Parts.FirstOrDefault(p => Navigable(frame, p))
                ?? frame.Parts.First(hits.Contains);
        }
    }
}
