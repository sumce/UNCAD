using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;

namespace UNCAD.Core.Work
{
    /// <summary>
    /// 单机台的临时勾选。全空间配对决定图上哪些框可补选，勾选配对只回答当前覆盖情况。
    /// 两者共用 CircuitMatcher，切换和撤销不修改台账、图纸或初选。
    /// </summary>
    internal sealed class WorkMachine
    {
        private readonly WorkFrame[] _frames;
        private readonly HashSet<string> _initial;
        private readonly HashSet<string> _selected;
        private readonly Dictionary<CircuitSelection, MachineRow> _sources;
        private readonly XLayoutArrangeContext _ledger = new XLayoutArrangeContext();
        private readonly CircuitMatchResult _drawing;
        private readonly XLayoutMachineSummary _summary;
        private readonly HashSet<string> _duplicateKeys;
        private readonly HashSet<CircuitSelection> _duplicates;
        private readonly Dictionary<CircuitSelection, CircuitPair> _pairs;
        private readonly XLayoutUpstreamResolution[] _upstreams;
        private readonly bool _scanComplete;

        private WorkMachine(WorkFrame[] frames, HashSet<string> initial, MachineRow[] expected, bool scanComplete)
        {
            _frames = frames;
            _scanComplete = scanComplete;
            MachineId = frames[0].Item.MachineId;
            _initial = new HashSet<string>(frames.Select(f => f.Item.Handle).Where(initial.Contains),
                StringComparer.OrdinalIgnoreCase);
            _selected = new HashSet<string>(_initial, StringComparer.OrdinalIgnoreCase);
            _sources = new Dictionary<CircuitSelection, MachineRow>();
            foreach (MachineRow row in expected)
            {
                _ledger.AddRow(row, _sources.Count);
                _sources.Add(CircuitSelection.Of(row), row);
            }

            var rows = _sources.Keys.ToList();
            _duplicateKeys = new HashSet<string>(rows.GroupBy(row => row.CircuitKey, StringComparer.OrdinalIgnoreCase)
                .Where(g => g.Count() > 1).Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
            _drawing = CircuitMatcher.Pair(MachineId, rows, frames.Select(f => f.Item.ToSelection()), rows.Count > 0);
            _pairs = _drawing.Pairs.ToDictionary(pair => pair.Drawn);
            _duplicates = new HashSet<CircuitSelection>();
            foreach (CircuitDuplicate d in _drawing.Duplicates.Where(d => d.Certain))
            {
                _duplicates.Add(d.Drawn);
                if (d.Original != null) _duplicates.Add(d.Original);
            }
            _upstreams = frames.Select(f => XLayoutUpstreamResolver.Resolve(_ledger, f.Item)).ToArray();
            _summary = new XLayoutMachineSummary(MachineId);
            _summary.Apply(_drawing, frames.Select((frame, i) => XLayoutFrameRow.From(frame.Item, _upstreams[i])));
            Refresh();
        }

        public string MachineId { get; }
        public string Label => MachineId + "  ·  " + _frames.Length + " 张";
        internal bool HasBaseline => _drawing.HasBaseline;
        internal int ExpectedCount => _drawing.Expected.Count;
        internal int FrameCount => _frames.Length;
        internal int CoveredCount { get; private set; }
        internal int SelectedCount => _selected.Count;
        internal int CandidateCount { get; private set; }
        internal int ReviewCount { get; private set; }
        internal int MissingCount => _drawing.MissingCount;
        internal bool Changed => !_initial.SetEquals(_selected);
        internal bool ReadyForReview => HasBaseline && _scanComplete && ReviewCount == 0
            && CoveredCount == ExpectedCount && SelectedCount == ExpectedCount;
        internal IReadOnlyList<WorkRow> Rows { get; private set; }
        internal string[] SelectedHandles => _frames.Select(f => f.Item.Handle).Where(_selected.Contains).ToArray();

        internal string ReviewSummary
        {
            get
            {
                if (ReadyForReview) return "已核齐";
                if (!HasBaseline) return "无台账基准";
                if (!_scanComplete) return "图框扫描不完整";
                // 勾选覆盖全部回路时，未勾选的重复框仍需核对，不能只显示满覆盖率。
                var notes = ReviewNotes();
                if (CoveredCount < ExpectedCount)
                    notes.Insert(0, $"覆盖 {CoveredCount}/{ExpectedCount}");
                return string.Join("，", notes);
            }
        }

        private List<string> ReviewNotes()
        {
            var notes = new List<string>();
            if (CandidateCount > 0) notes.Add($"可补选 {CandidateCount} 张");
            if (ReviewCount > 0)
            {
                var reasons = new List<string>();
                if (_summary.UpstreamConflictCount > 0) reasons.Add("上游冲突");
                if (_duplicates.Count > 0) reasons.Add("重复组");
                if (_summary.UnresolvedCircuitCount > 0) reasons.Add("上游待确认");
                string detail = reasons.Count == 0 ? "" : "（含" + string.Join("、", reasons) + "）";
                notes.Add($"需核对 {ReviewCount} 张" + detail);
            }
            if (MissingCount > 0) notes.Add($"当前空间尚缺 {MissingCount} 张");
            return notes;
        }

        internal string Guidance
        {
            get
            {
                if (!HasBaseline) return "无台账基准，暂不能判断整机覆盖。请核对机台号或用 U1DATA 刷新台账。";
                if (!_scanComplete) return "部分图框无法识别。请人工核对，暂不自动补选。";
                var notes = ReviewNotes();
                if (notes.Count > 0) return string.Join("  ·  ", notes) + "。双击图框定位。";
                return "当前机台回路已选齐。可交给原命令继续更新或出图。";
            }
        }

        // 只给初选命中的机台建工作台。空身份和跨机台同名回路不能进入同一配对。
        internal static IReadOnlyList<WorkMachine> Create(IEnumerable<WorkFrame> frames,
            IEnumerable<string> initialHandles, IEnumerable<MachineRow> workbook, bool scanComplete = true)
        {
            var initial = new HashSet<string>(initialHandles, StringComparer.OrdinalIgnoreCase);
            var byMachine = workbook.Where(r => !string.IsNullOrWhiteSpace(r.CircuitName))
                .ToLookup(r => r.MachineId, IdentityTextNormalizer.Comparer);
            return frames.Where(f => !string.IsNullOrWhiteSpace(f.Item.MachineId)
                    && !string.IsNullOrWhiteSpace(f.Item.DeviceName) && !string.IsNullOrWhiteSpace(f.Item.Handle))
                .GroupBy(f => f.Item.MachineId, IdentityTextNormalizer.Comparer)
                .Where(g => g.Any(f => initial.Contains(f.Item.Handle)))
                .Select(g => new WorkMachine(g.ToArray(), initial, byMachine[g.Key].ToArray(), scanComplete))
                .ToList();
        }

        internal void Toggle(string handle)
        {
            if (!Rows.Any(row => row.HasFrame && string.Equals(row.Handle, handle,
                    StringComparison.OrdinalIgnoreCase))) return;
            if (!_selected.Remove(handle)) _selected.Add(handle);
            Refresh();
        }

        internal void Restore()
        {
            _selected.Clear();
            _selected.UnionWith(_initial);
            Refresh();
        }

        // 刷新后不能把用户的勾选迁给同号新机台或重定义的图框。身份不稳时恢复新初选。
        internal bool KeepSelection(WorkMachine previous)
        {
            if (previous == null || previous._scanComplete != _scanComplete || previous.FrameCount != FrameCount || !_initial.SetEquals(previous._initial)
                || !IdentityTextNormalizer.Equals(previous.MachineId, MachineId)) return false;
            var now = _frames.ToDictionary(f => f.Item.Handle, f => f, StringComparer.OrdinalIgnoreCase);
            foreach (var frame in previous._frames)
            {
                var old = frame.Item;
                if (!now.TryGetValue(old.Handle, out var match) || match.Warning != frame.Warning)
                    return false;
                var item = match.Item;
                if (!IdentityTextNormalizer.Equals(old.DeviceName, item.DeviceName)
                    || !StringComparer.OrdinalIgnoreCase.Equals(old.CircuitKey, item.CircuitKey)
                    || CircuitIdentityKey.UpstreamKey(old.UpstreamId) != CircuitIdentityKey.UpstreamKey(item.UpstreamId))
                    return false;
            }
            _selected.Clear();
            _selected.UnionWith(previous._selected);
            Refresh();
            return true;
        }

        internal void AddCandidates()
        {
            foreach (WorkRow row in Rows.Where(row => row.State == WorkState.Candidate))
                _selected.Add(row.Handle);
            Refresh();
        }

        private void Refresh()
        {
            CircuitMatchResult selected = CircuitMatcher.Pair(MachineId, _drawing.Expected,
                _drawing.Selected.Where(s => _selected.Contains(s.Handle)), HasBaseline);
            CoveredCount = selected.Pairs.Count;
            var open = new HashSet<CircuitSelection>(selected.Missing);
            var rows = new List<WorkRow>();
            for (int i = 0; i < _frames.Length; ++i)
            {
                CircuitSelection frame = _drawing.Selected[i];
                _pairs.TryGetValue(frame, out CircuitPair pair);
                bool included = _selected.Contains(frame.Handle);
                WorkState state = Classify(i, included, pair, open, out string reason);
                rows.Add(new WorkRow(_frames[i], _duplicates.Contains(frame), _upstreams[i],
                    included, state, pair == null ? null : _sources[pair.Expected], reason));
            }
            // 同名待确认的台账行不能逐一指认为缺图。缺几张由 MissingCount 按组汇总。
            foreach (CircuitSelection missing in _drawing.CertainMissing)
                rows.Add(new WorkRow(missing, _sources[missing].SourceRow, _scanComplete));
            Rows = rows;
            CandidateCount = rows.Count(r => r.State == WorkState.Candidate);
            ReviewCount = rows.Count(r => r.NeedsReview);
        }

        private WorkState Classify(int index, bool included, CircuitPair pair, HashSet<CircuitSelection> open,
            out string reason)
        {
            reason = "";
            switch (_summary.Frames[index].MarkerKind)
            {
                case XLayoutMarkerKind.UpstreamConflict: return WorkState.Conflict;
                case XLayoutMarkerKind.Pending:
                    string name = CircuitMatchResult.NameKey(_frames[index].Item.DeviceName);
                    reason = _scanComplete && _drawing.AmbiguousMissingCounts.TryGetValue(name, out int count)
                        && count > 0 ? $"同名组还缺 {count} 张，需先核实上游才能确定缺哪张。"
                        : "请先核实上游，不能按同名或剩余顺序指认。";
                    return WorkState.Pending;
                case XLayoutMarkerKind.Duplicate:
                    reason = "请对照同组图框，手动勾选应使用的图框。";
                    return WorkState.Duplicate;
            }
            if (!HasBaseline) return WorkState.Unverified;
            if (pair == null) return WorkState.Extra;
            if (_duplicateKeys.Contains(pair.Expected.CircuitKey))
            {
                reason = "台账同机台、同回路且上游相同，请核对重复行。";
                return WorkState.Review;
            }
            if (_frames[index].Warning.Length > 0) return WorkState.Review;
            if (included) return WorkState.Selected;
            if (!open.Contains(pair.Expected) || !_scanComplete)
            {
                reason = !_scanComplete ? "有图框未能识别，请人工核对后勾选。" : "选区已有匹配框，请人工核对。";
                return WorkState.Review;
            }
            reason = pair.ByKey ? "当前空间唯一匹配，未勾选。" : "该机台内回路名唯一，按名称配对。";
            return WorkState.Candidate;
        }
    }
}
