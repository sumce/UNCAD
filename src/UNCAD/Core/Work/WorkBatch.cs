using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Core.Work
{
    internal enum WorkRange { Current, AllChecked, VerifiedOnly }

    /// <summary>确认时的一行。保留机台引用和当时的判断，跳转不从显示文字反推机台。</summary>
    internal sealed class WorkReviewItem
    {
        internal WorkReviewItem(WorkMachine machine, WorkRange range)
        {
            Machine = machine;
            NeedsReview = !machine.ReadyForReview;
            string action = range == WorkRange.VerifiedOnly && NeedsReview
                ? "跳过，" : $"勾选 {machine.SelectedCount} 张 · ";
            Text = machine.MachineId + " · " + (machine.SelectedCount == 0
                ? "跳过，未勾选" : action + machine.ReviewSummary);
        }

        internal WorkMachine Machine { get; }
        public bool NeedsReview { get; }
        public string Text { get; }
        public override string ToString() => Text;
    }

    /// <summary>勾选和交付分开。快照只包含本次明确选中的机台，不向同一空间内的其他机台扩展。</summary>
    internal sealed class WorkBatch
    {
        private readonly WorkMachine[] _targets;
        private readonly WorkMachine[] _edit;
        private readonly string[] _handles;

        internal WorkBatch(IReadOnlyList<WorkMachine> machines, WorkMachine current, WorkRange range)
        {
            if (machines == null || current == null || !machines.Contains(current))
                throw new ArgumentException("请重新选择机台。", nameof(current));
            if (!Enum.IsDefined(typeof(WorkRange), range)) throw new ArgumentOutOfRangeException(nameof(range));
            Range = machines.Count == 1 ? WorkRange.Current : range;
            // “仅已核齐”对交付范围做减法，不替用户改勾选。
            _edit = Range == WorkRange.AllChecked ? machines.ToArray() : new[] { current };
            var scope = Range == WorkRange.Current ? _edit : machines.ToArray();
            _targets = scope.Where(m => m.SelectedCount > 0 &&
                (Range != WorkRange.VerifiedOnly || m.ReadyForReview)).ToArray();
            _handles = _targets.SelectMany(m => m.SelectedHandles).ToArray();
            if (_handles.Distinct(StringComparer.OrdinalIgnoreCase).Count() != _handles.Length)
                throw new ArgumentException("图框在多个机台中出现，请重新核对。", nameof(machines));
            MachineCount = _targets.Length;
            IgnoredCount = scope.Length - MachineCount;
            UnverifiedCount = _targets.Count(m => !m.ReadyForReview);
            CandidateCount = _edit.Sum(m => m.CandidateCount);
            Changed = _edit.Any(m => m.Changed);
            Label = (Range == WorkRange.Current ? current.MachineId : MachineCount + " 台")
                + "  ·  " + _handles.Length + " 张";
            if (UnverifiedCount != 0 && Range != WorkRange.Current) Label += "  ·  " + UnverifiedCount + " 台未核齐";
            if (IgnoredCount > 0 && Range != WorkRange.Current) Label += "  ·  跳过 " + IgnoredCount + " 台";
            Review = scope.Select(m => new WorkReviewItem(m, Range)).ToArray();
        }

        internal WorkRange Range { get; }
        internal int MachineCount { get; }
        internal int IgnoredCount { get; }
        internal int UnverifiedCount { get; }
        internal int CandidateCount { get; }
        internal bool Changed { get; }
        internal IReadOnlyList<string> Handles => _handles;
        internal IReadOnlyList<WorkReviewItem> Review { get; }
        internal string Label { get; }
        internal bool NeedsConfirmation => Range != WorkRange.Current || UnverifiedCount != 0;

        internal void AddCandidates()
        {
            foreach (WorkMachine machine in _edit)
                if (machine.CandidateCount > 0) machine.AddCandidates();
        }

        internal void Restore()
        {
            foreach (WorkMachine machine in _edit)
                if (machine.Changed) machine.Restore();
        }

        internal bool IsCurrent(IReadOnlyList<WorkMachine> machines, WorkMachine current)
        {
            var now = new WorkBatch(machines, current, Range);
            // 跳过的机台也可从确认清单打开。重读后即使同名同文案，也不能沿用旧机台引用。
            return Range == now.Range && _targets.SequenceEqual(now._targets)
                && _handles.SequenceEqual(now._handles, StringComparer.OrdinalIgnoreCase)
                && Review.Select(r => (r.Machine, r.Text)).SequenceEqual(now.Review.Select(r => (r.Machine, r.Text)));
        }
    }
}
