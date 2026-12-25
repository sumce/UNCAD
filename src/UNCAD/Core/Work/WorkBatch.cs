using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Core.Work
{
    internal enum WorkRange { Current, AllChecked, VerifiedOnly }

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
            Review = scope.Select(m =>
                m.MachineId + "   ·   " + (m.SelectedCount == 0 ? "跳过，未勾选" :
                Range == WorkRange.VerifiedOnly && !m.ReadyForReview ? "跳过，未核齐" :
                $"勾选 {m.SelectedCount} 张   ·   " + (m.ReadyForReview ? "已核齐" :
                !m.HasBaseline ? "无台账基准" : $"未核齐，覆盖 {m.CoveredCount}/{m.ExpectedCount} 个回路")))
                .ToArray();
        }

        internal WorkRange Range { get; }
        internal int MachineCount { get; }
        internal int IgnoredCount { get; }
        internal int UnverifiedCount { get; }
        internal int CandidateCount { get; }
        internal bool Changed { get; }
        internal IReadOnlyList<string> Handles => _handles;
        internal IReadOnlyList<string> Review { get; }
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
            return Range == now.Range && _targets.SequenceEqual(now._targets)
                && _handles.SequenceEqual(now._handles, StringComparer.OrdinalIgnoreCase)
                && Review.SequenceEqual(now.Review);
        }
    }
}
