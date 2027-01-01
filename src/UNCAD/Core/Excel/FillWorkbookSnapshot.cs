using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UNCAD.Core.Text;
using UNCAD.Core.Fill;

namespace UNCAD.Core.Excel
{
    /// <summary>
    /// U1F / U1U 单次命令使用的 SQLite 快照和按需查询入口。
    /// 这里不持有整个工作簿或全部机台行；刷新时才解析 XLSX，命令只读取
    /// 当前需要的机台数据。
    /// </summary>
    public sealed class FillWorkbookSnapshot
    {
        private readonly MachineWorkbookSnapshotStore _store;
        private readonly string _source;
        private readonly List<string> _machineIds;
        private readonly List<string> _aliases;
        private readonly MachineWorkbookSnapshotInfo _snapshot;
        private readonly HashSet<string> _machineIdSet;
        private readonly Dictionary<string, string> _conflicts =
            new Dictionary<string, string>(IdentityTextNormalizer.Comparer);
        private readonly Dictionary<string, List<MachineRow>> _machineRows =
            new Dictionary<string, List<MachineRow>>(StringComparer.OrdinalIgnoreCase);
        private readonly object _queryGate = new object();

        private FillWorkbookSnapshot(MachineWorkbookSnapshotStore store, string source,
            MachineWorkbookSnapshotInfo snapshot, List<string> aliases, List<ListItem> listItems)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _source = source ?? throw new ArgumentNullException(nameof(source));
            Catalog = new BoqCatalogIndex(listItems);
            ListItems = Catalog.Items;
            MachineSourcePath = snapshot.SourceDisplay;
            LastRefreshUtc = snapshot.RefreshedUtc;
            SnapshotRowCount = snapshot.RowCount;
            // Machine IDs are a small picker list; circuit rows remain query-on-demand.
            _snapshot = snapshot;
            _aliases = aliases;
            _machineIds = MachineWorkbookSnapshotStore.DisplayMachineIds(aliases);
            // SQLite 已按 D-021 展开同机别名。在精确查询过滤掉其它拼写之前，
            // 标记 D-056 键会碰撞的不同机台，只阻断相关机台。
            foreach (var group in _machineIds.GroupBy(CircuitIdentityKey.NormalizeIdentityText)
                .Where(group => group.Count() > 1))
            {
                string owners = string.Join(" / ", group);
                foreach (string id in group) _conflicts[id] = owners;
            }
            _machineIdSet = new HashSet<string>(_machineIds
                .Select(IdentityTextNormalizer.Key),
                StringComparer.OrdinalIgnoreCase);
        }

        public List<string> MachineIds => new List<string>(_machineIds);
        public List<ListItem> ListItems { get; }
        public BoqCatalogIndex Catalog { get; }
        public string MachineSourcePath { get; }
        /// <summary>保留旧调用方的语义名称；现在表示已从 SQLite 快照读取。</summary>
        public bool MachineCacheHit => true;
        public string LastRefreshUtc { get; }
        public int SnapshotRowCount { get; }

        /// <summary>内嵌固定清单的项目数（数据随插件版本固化，不再有外部清单文件）。</summary>
        public int CatalogItemCount => ListItems.Count;

        /// <summary>
        /// 加载上次成功写入的 SQLite 快照并合并内嵌固定清单。
        /// 命令不检查源 Excel 当前内容；仅由 U1DATA/U1SET 手动刷新。
        /// </summary>
        public static FillWorkbookSnapshot Load(string machineSource)
            => Load(machineSource, MachineWorkbookSnapshotStore.Default);

        internal static FillWorkbookSnapshot Load(string machineSource,
            MachineWorkbookSnapshotStore store)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            MachineWorkbookSnapshotInfo snapshot = store.ReadSnapshotHeader(machineSource,
                out List<string> aliases);
            if (snapshot == null)
                throw new InvalidDataException("机台数据尚未刷新到 SQLite。请执行 U1DATA，或在 U1SET 中选择数据源并点击“刷新”。");
            snapshot.EnsureReviewable();
            List<ListItem> listItems = ListItemReader.ReadEmbedded();
            return new FillWorkbookSnapshot(store,
                MachineWorkbookSnapshotStore.NormalizeSource(machineSource), snapshot,
                aliases, listItems);
        }

        public List<MachineRow> FindRows(string keyword)
        {
            string key = IdentityTextNormalizer.Key(keyword);
            if (key.Length == 0) return new List<MachineRow>();
            if (_conflicts.TryGetValue(keyword, out string owners))
                throw new InvalidDataException("不同机台的回路身份键存在归属冲突：" + owners
                    + "。请核对机台 ID 后重新刷新。");
            if (!_machineIdSet.Contains(key))
                return _store.FindRows(_source, keyword, _snapshot, _aliases);

            lock (_queryGate)
            {
                if (!_machineRows.TryGetValue(key, out List<MachineRow> rows))
                {
                    rows = _store.FindRows(_source, keyword, _snapshot, _aliases);
                    _machineRows[key] = rows;
                }
                return rows.Select(MachineWorkbookSnapshotStore.Clone).ToList();
            }
        }

        // Called after review and before any CAD write; cached rows remain
        // from the original generation and uncached reads never mix generations.
        internal bool MatchesReview(MachineWorkbookSnapshotInfo current)
            => _snapshot.IsSameSnapshot(current);

        internal bool IsSource(string configured)
            => !string.IsNullOrWhiteSpace(configured)
                && _snapshot.SourceKey == MachineWorkbookSnapshotStore.SourceKey(configured);

        // Early guidance only. Claim and final guarded validation are still mandatory.
        internal void RequireDeliveryRefresh()
        {
            if (!_store.CanReviewDelivery(_snapshot))
                throw new InvalidOperationException("缺少本批 BOQ 的有效刷新，请在本进程执行 U1DATA 或 U1SET 刷新后重新复核。");
        }

        internal void RevokeDelivery() => _store.RevokeReview(_snapshot);

        internal MachineDelivery BeginDelivery(Func<bool> inputsCurrent)
        {
            ValidateCurrent();
            _snapshot.EnsureReviewable();
            return new MachineDelivery(_store, _snapshot, inputsCurrent);
        }

        internal void ValidateCurrent() => _store.ValidateSnapshot(_source, _snapshot);

        internal List<MachineRow> CaptureRowsForMachines(IEnumerable<string> machineIds)
        {
            var result = new List<MachineRow>();
            foreach (string id in (machineIds ?? Enumerable.Empty<string>())
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(IdentityTextNormalizer.Comparer))
            {
                // 不把“有快照但没有该机台”降级成无快照提交。
                if (!_machineIdSet.Contains(IdentityTextNormalizer.Key(id)))
                    throw new InvalidDataException("当前台账中没有机台：" + id + "。请核对机台 ID。");
                result.AddRange(FindRows(id).Where(row =>
                    IdentityTextNormalizer.Equals(row.MachineId, id)));
            }
            ValidateCurrent();
            return result;
        }
    }
}
