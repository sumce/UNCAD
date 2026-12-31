using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Text;

namespace UNCAD.Core.Fill
{
    /// <summary>
    /// 整机回路校验的显式状态（#32）：区分"已校验通过"与各种"未校验/未通过"，
    /// 不再用 bool 把无快照、读取失败、未知机台、空期望混同为通过。
    /// </summary>
    public enum CircuitCoverageState
    {
        /// <summary>快照可用、机台已知、期望回路非空且全部选中：唯一可称为"已校验通过"的状态。</summary>
        VerifiedPass,
        /// <summary>期望回路非空，但本次选集缺少其中一部分。</summary>
        IncompleteCircuits,
        /// <summary>机台在机台数据里没有任何回路（未知机台或台账为空）；空期望绝不算通过。</summary>
        UnknownMachine,
        /// <summary>未配置机台数据源，或数据源尚未刷新到 SQLite：按历史约定跳过校验，标记未校验。</summary>
        NoSnapshot,
        /// <summary>读取机台数据/快照/查询失败：未校验，正式提交默认阻止。</summary>
        ReadFailure,
        /// <summary>校验期间机台快照代次发生变化（刷新/移除竞态）：未校验，整条命令中止。</summary>
        SnapshotStale,
        /// <summary>U1SET 关闭了「整机回路校验」：未校验（用户主动禁用）。</summary>
        DisabledBySetting,
        /// <summary>缺回路，但用户通过 D-048/U1DWG 选择窗明确确认强制输出。</summary>
        UserForcedOutput
    }

    /// <summary>一个机台的回路覆盖检查结果（显示用原始写法，比较忽略空白/大小写）。</summary>
    public sealed class CircuitCoverageResult
    {
        internal CircuitCoverageResult(string machineId, IReadOnlyList<string> expected,
            IReadOnlyList<string> selected, IReadOnlyList<string> missing,
            CircuitCoverageState state = CircuitCoverageState.VerifiedPass,
            string reason = "", CircuitMatchResult match = null)
        {
            MachineId = machineId ?? "";
            Expected = expected ?? Array.Empty<string>();
            Selected = selected ?? Array.Empty<string>();
            Missing = missing ?? Array.Empty<string>();
            State = state;
            Reason = reason ?? "";
            Match = match;
        }

        public string MachineId { get; }
        public IReadOnlyList<string> Expected { get; }
        public IReadOnlyList<string> Selected { get; }
        public IReadOnlyList<string> Missing { get; }
        public CircuitCoverageState State { get; }
        /// <summary>本次校验的原始配对，用于交付明细和待确认图框回查，不再读取台账。</summary>
        internal CircuitMatchResult Match { get; }
        /// <summary>未校验/失败原因（读取异常、未知机台、空期望等）；已通过时为空。</summary>
        public string Reason { get; }
        /// <summary>仅"已校验通过"为 true；空期望、读取失败、未知机台都不算通过。</summary>
        public bool Complete => State == CircuitCoverageState.VerifiedPass;

        internal static CircuitCoverageResult UnknownMachine(string machineId,
            IEnumerable<CircuitSelection> selected, string reason)
        {
            List<string> names = DistinctNames(selected);
            return new CircuitCoverageResult(machineId, Array.Empty<string>(), names,
                Array.Empty<string>(), CircuitCoverageState.UnknownMachine, reason);
        }

        internal static CircuitCoverageResult ReadFailure(string machineId,
            IEnumerable<CircuitSelection> selected, string reason)
        {
            List<string> names = DistinctNames(selected);
            return new CircuitCoverageResult(machineId, Array.Empty<string>(), names,
                Array.Empty<string>(), CircuitCoverageState.ReadFailure, reason);
        }

        internal static CircuitCoverageResult Stale(string machineId,
            IEnumerable<CircuitSelection> selected, string reason)
        {
            List<string> names = DistinctNames(selected);
            return new CircuitCoverageResult(machineId, Array.Empty<string>(), names,
                Array.Empty<string>(), CircuitCoverageState.SnapshotStale, reason);
        }

        private static List<string> DistinctNames(IEnumerable<CircuitSelection> selected)
        {
            var names = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CircuitSelection item in selected ?? Enumerable.Empty<CircuitSelection>())
            {
                string name = (item?.CircuitName ?? "").Trim();
                if (name.Length == 0 || !seen.Add(IdentityTextNormalizer.Key(name))) continue;
                names.Add(name);
            }
            return names;
        }
    }

    /// <summary>
    /// 整机回路完整性校验（2.10.0）：生成 BOQ/DWG 前要求一个机台在机台数据里的
    /// **所有回路**都出现在本次选集中，避免只框选部分回路就输出不完整的清单/图纸。
    /// 比较使用 <see cref="IdentityTextNormalizer"/>（忽略 Unicode 空白与大小写），
    /// 结果里保留原始写法供用户核对。
    /// D-056：带 <see cref="CircuitSelection.CircuitKey"/> 的重载优先按回路身份键
    /// 一一配对（同机台同名回路不再塌缩），无键侧回退按名匹配；名称版重载保持
    /// 旧语义供老调用与测试使用。
    /// </summary>
    public static class CircuitCoverage
    {
        public static CircuitCoverageResult Evaluate(string machineId,
            IEnumerable<string> expectedCircuits, IEnumerable<string> selectedCircuits)
        {
            IReadOnlyList<string> expected = DistinctInOrder(expectedCircuits);
            IReadOnlyList<string> selected = DistinctInOrder(selectedCircuits);
            string id = (machineId ?? "").Trim();
            // 空期望不是"完整"：机台未知或台账为空时不能声称校验通过（#32）。
            if (expected.Count == 0)
                return new CircuitCoverageResult(id, expected, selected, Array.Empty<string>(),
                    CircuitCoverageState.UnknownMachine,
                    "机台数据中没有该机台的回路（未知机台或台账为空），未校验。");
            var selectedKeys = new HashSet<string>(
                selected.Select(IdentityTextNormalizer.Key),
                StringComparer.OrdinalIgnoreCase);
            var missing = expected
                .Where(circuit => !selectedKeys.Contains(IdentityTextNormalizer.Key(circuit)))
                .ToList();
            return Result(id, expected, selected, missing);
        }

        /// <summary>
        /// D-056 键口径（D-057 改走统一配对内核 <see cref="CircuitMatcher"/>）：
        /// 期望侧来自快照行（键必有），已选侧来自图框记录（老图框键为空）。
        /// 身份键一一配对；没配掉的图框只在机台内回路名唯一时按名配对
        /// （上游改挂的过渡态照常放行）。同名回路不按名猜——图框没有可用
        /// 的键时记为待确认，整机校验不放行：放行等于拿一张身份不明的图框
        /// 替另一条回路出清单。缺失行带上游编号后缀，待确认的合并点名。
        /// </summary>
        public static CircuitCoverageResult Evaluate(string machineId,
            IEnumerable<CircuitSelection> expected, IEnumerable<CircuitSelection> selected)
        {
            string id = (machineId ?? "").Trim();
            List<CircuitSelection> selectedRows = (selected ?? Enumerable.Empty<CircuitSelection>())
                .Where(item => item != null && !string.IsNullOrWhiteSpace(item.CircuitName))
                .ToList();
            List<CircuitSelection> expectedRows = (expected ?? Enumerable.Empty<CircuitSelection>())
                .Where(item => item != null && !string.IsNullOrWhiteSpace(item.CircuitName))
                .ToList();
            if (expectedRows.Count == 0)
            {
                List<string> names = selectedRows
                    .Select(item => (item.CircuitName ?? "").Trim())
                    .Where(name => name.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                return new CircuitCoverageResult(id, Array.Empty<string>(), names,
                    Array.Empty<string>(), CircuitCoverageState.UnknownMachine,
                    "机台数据中没有该机台的回路（未知机台或台账为空），未校验。");
            }
            CircuitMatchResult match = CircuitMatcher.Pair(id, expectedRows,
                selectedRows, hasBaseline: true);
            if (expectedRows.Where(row => !string.IsNullOrWhiteSpace(row.CircuitKey))
                .GroupBy(row => row.CircuitKey, StringComparer.OrdinalIgnoreCase)
                .Any(group => group.Count() > 1))
                return CircuitCoverageResult.ReadFailure(id, selectedRows,
                    "机台 " + id + " 的台账有同名同上游的重复行，请修正并刷新台账。");
            List<string> missing = CircuitMatchText.Missing(match).ToList();
            return Result(id,
                match.Expected.Select(item => item.CircuitName).ToList(),
                match.Selected.Select(item => item.CircuitName).ToList(),
                missing, match);
        }

        private static CircuitCoverageResult Result(string machineId,
            IReadOnlyList<string> expected, IReadOnlyList<string> selected,
            IReadOnlyList<string> missing, CircuitMatchResult match = null)
        {
            CircuitCoverageState state = missing.Count == 0
                ? CircuitCoverageState.VerifiedPass
                : CircuitCoverageState.IncompleteCircuits;
            return new CircuitCoverageResult(machineId, expected, selected, missing, state, match: match);
        }

        private static IReadOnlyList<string> DistinctInOrder(IEnumerable<string> values)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<string>();
            foreach (string value in values ?? Enumerable.Empty<string>())
            {
                string text = (value ?? "").Trim();
                if (text.Length == 0 || !seen.Add(IdentityTextNormalizer.Key(text)))
                    continue;
                list.Add(text);
            }
            return list;
        }
    }
}
