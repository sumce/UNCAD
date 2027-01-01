using System;
using System.Collections.Generic;
using UNCAD.Core.Excel;

namespace UNCAD.Core.Work
{
    /// <summary>只用现有本地快照。未配置、尚未刷新和刷新后的快照必须彼此区分。</summary>
    internal sealed class WorkLedger
    {
        private readonly string _source;
        private readonly MachineWorkbookSnapshotStore _store;
        private readonly MachineWorkbookSnapshotInfo _snapshot;

        internal WorkLedger(string source, IEnumerable<string> machines, MachineWorkbookSnapshotStore store)
        {
            _source = (source ?? "").Trim();
            _store = store;
            Rows = Array.Empty<MachineRow>();
            if (_source.Length == 0 || !_store.TryGetSnapshot(_source, out _snapshot)) return;
            if (EmptyRefreshRejected) return;
            Rows = _store.ReadRowsForMachines(_source, machines);
            _store.ValidateSnapshot(_source, _snapshot);
        }

        internal IReadOnlyList<MachineRow> Rows { get; }
        internal bool HasSnapshot => _snapshot != null;
        internal bool RefreshIncomplete => _snapshot?.RefreshIncomplete == true;
        internal bool EmptyRefreshRejected => _snapshot?.EmptyRefreshRejected == true;

        internal bool IsCurrent(string source)
        {
            if (!string.Equals(_source, (source ?? "").Trim(), StringComparison.Ordinal)) return false;
            if (_source.Length == 0) return true;
            if (!_store.TryGetSnapshot(_source, out var now)) return !HasSnapshot;
            return HasSnapshot && _snapshot.IsSameSnapshot(now);
        }

        internal bool SameAs(WorkLedger previous)
            => previous != null && previous._source == _source &&
                (HasSnapshot ? _snapshot.IsSameSnapshot(previous._snapshot) : !previous.HasSnapshot);
    }
}
