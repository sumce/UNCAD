using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;

namespace UNCAD.Core.Submission
{
    internal enum BoqWriteMode { Incremental, Complete, ForcedPartial }

    /// <summary>只保存固定快照中的回路身份与列名。选集不决定台账是否重名。</summary>
    internal sealed class BoqWriteScope
    {
        private readonly Dictionary<string, string> _labels =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, (string Name, string Qualified)> _aliases =
            new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        internal BoqWriteMode Mode { get; }
        internal string MachineId { get; }

        private BoqWriteScope(string machineId, BoqWriteMode mode)
        {
            MachineId = machineId;
            Mode = mode;
        }

        internal static void Bind(string machineId, IEnumerable<MachineRow> snapshot,
            IReadOnlyList<SubmissionRecord> frames, BoqWriteMode mode)
        {
            var scope = new BoqWriteScope(machineId, mode);
            var byKey = new Dictionary<string, MachineRow>(StringComparer.OrdinalIgnoreCase);
            var uniqueNames = new Dictionary<string, MachineRow>(StringComparer.OrdinalIgnoreCase);
            string NameKey(string name) => CircuitIdentityKey.Of(machineId, name, "");
            var headers = new HashSet<string>(CircuitIdentityKey.NameComparer);
            foreach (var group in snapshot.GroupBy(row => NameKey(row.CircuitName)))
            {
                bool unique = group.Count() == 1;
                if (unique) uniqueNames.Add(group.Key, group.First());
                foreach (MachineRow row in group)
                {
                    string key = CircuitIdentityKey.Of(row);
                    string upstream = CircuitIdentityKey.UpstreamDisplay(row.Fr);
                    if (upstream.Length == 0)
                        throw new InvalidDataException("BOQ 台账回路缺少上游编号：" + machineId
                            + " / " + row.CircuitName + "。请补齐上游并刷新台账后重试。");
                    string label = unique ? row.CircuitName.Trim() : Qualified(row.CircuitName, upstream);
                    if (byKey.ContainsKey(key) || !headers.Add(label))
                        throw new InvalidDataException("BOQ 台账中存在重复回路身份或设备列："
                            + machineId + " / " + label + "。请核对上游编号。");
                    byKey.Add(key, row);
                    scope._labels.Add(key, label);
                    scope._aliases.Add(key, (row.CircuitName.Trim(), Qualified(row.CircuitName, upstream)));
                }
            }

            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SubmissionRecord frame in frames)
            {
                string key = (frame.CircuitKey ?? "").Trim();
                // U1S 只提交已确认的图框。已有键失配不能借唯一名称认领另一条回路。
                // 老框按唯一名称匹配也必须有一致的物理上游，完全无证据先到 U1U 指认。
                MachineRow row;
                if (key.Length == 0) uniqueNames.TryGetValue(NameKey(frame.DeviceName), out row);
                else byKey.TryGetValue(key, out row);
                string physical = CircuitIdentityKey.UpstreamKey(frame.Fr);
                if (row == null || NameKey(row.CircuitName) != NameKey(frame.DeviceName)
                    || ((key.Length == 0 || physical.Length != 0)
                        && physical != CircuitIdentityKey.UpstreamKey(row.Fr)))
                    throw new InvalidDataException("BOQ 图框身份与当前台账不符：" + machineId
                        + " / " + frame.DeviceName + "。请核对撤回或改挂的上游，先用 U1U 确认。");
                key = CircuitIdentityKey.Of(row);
                if (!selected.Add(key))
                    throw new InvalidDataException("BOQ 重复图框：" + machineId + " / " + scope._labels[key]);
                frame.UpstreamId = CircuitIdentityKey.UpstreamDisplay(row.Fr);
                frame.DeviceLabel = scope._labels[key];
                frame.WriteScope = scope;
            }
            if (mode == BoqWriteMode.Complete && selected.Count != scope._labels.Count)
                throw new InvalidDataException("BOQ 完整提交缺少台账回路：" + machineId);
        }

        internal static string Qualified(string name, string upstream)
            => name.Trim() + (upstream.Length > 0 ? "（上游 " + upstream + "）" : "（上游未记录）");

        internal bool TryGetLabel(string key, out string label) => _labels.TryGetValue(key, out label);

        // 旧版可能同时留下裸列、分列或未记录上游的合并行。只有该名称下所有
        // 回路都在本批重写时才能丢弃歧义旧量；不得按列顺序或电缆米数猜测归属。
        internal void ValidateIncrementalHistory(IReadOnlyList<SubmissionRecord> history,
            ISet<string> selected, IDictionary<string, int> columns)
        {
            if (Mode != BoqWriteMode.Incremental) return;
            string NameKey(string name) => CircuitIdentityKey.Of(MachineId, name, "");
            var previous = history.ToLookup(old => NameKey(old.DeviceName));
            foreach (var group in _aliases.GroupBy(pair => NameKey(pair.Value.Name)))
            {
                if (group.All(pair => selected.Contains(pair.Key))) continue;
                string name = group.First().Value.Name;
                var same = previous[group.Key].ToList();
                bool bare = columns.ContainsKey(name) || same.Any(old => columns.ContainsKey(old.DeviceName));
                bool qualified = group.Any(pair => columns.ContainsKey(pair.Value.Qualified))
                    || same.Any(old => columns.ContainsKey(Qualified(old.DeviceName, old.UpstreamId)));
                // 未选回路若没有同键历史，又同时存在失配的旧上游，不能推断
                // 是撤回后新增还是改挂。等 U1U 指认并提交该组后再更新。
                bool stale = same.Any(old => !_labels.ContainsKey(old.CircuitKey));
                if ((bare && (qualified || same.Count != 1))
                    || same.Any(old => old.UpstreamId.Length == 0)
                    || group.Any(pair => !selected.Contains(pair.Key)
                        && (stale || columns.ContainsKey(pair.Value.Qualified))
                        && !same.Any(old => old.CircuitKey == pair.Key)))
                    throw new InvalidDataException("BOQ 增量无法核实旧设备列与 DATA 的归属："
                        + MachineId + " / " + name + "。请核对旧清单及上游，重新提交该名称下全部回路。");
            }
        }

        // 写盘前重新核对实际收到的记录，防止绑定后截断、错组或混用快照。
        internal static BoqWriteScope Check(IReadOnlyList<SubmissionRecord> frames)
        {
            BoqWriteScope scope = frames.FirstOrDefault()?.WriteScope;
            if (scope == null && frames.All(frame => frame.WriteScope == null)) return null;
            foreach (SubmissionRecord frame in frames)
            {
                string key = CircuitIdentityKey.Of(frame.MachineId, frame.DeviceName, frame.UpstreamId);
                if (scope == null || frame.WriteScope == null || frame.WriteScope.Mode != scope.Mode
                    || !IdentityTextNormalizer.Equals(scope.MachineId, frame.MachineId)
                    || !IdentityTextNormalizer.Equals(frame.WriteScope.MachineId, frame.MachineId)
                    || !scope.TryGetLabel(key, out string label) || label != frame.DeviceLabel
                    || ((string.IsNullOrWhiteSpace(frame.CircuitKey) || !string.IsNullOrWhiteSpace(frame.Fr))
                        && key != CircuitIdentityKey.Of(frame.MachineId, frame.DeviceName, frame.Fr))
                    || (!string.IsNullOrWhiteSpace(frame.CircuitKey)
                        && !string.Equals(frame.CircuitKey.Trim(), key, StringComparison.OrdinalIgnoreCase))
                    || (frame.WriteScope != scope && !scope.SameSnapshot(frame.WriteScope)))
                    throw new InvalidDataException("BOQ 写入记录与已核对的台账快照不一致。");
            }
            if (scope.Mode == BoqWriteMode.Complete && frames.Count != scope._labels.Count)
                throw new InvalidDataException("BOQ 写入时完整回路集已改变。");
            return scope;
        }

        private bool SameSnapshot(BoqWriteScope other)
            => _labels.Count == other._labels.Count && _labels.All(pair =>
                other._labels.TryGetValue(pair.Key, out string label) && label == pair.Value);
    }
}
