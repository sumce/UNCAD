using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Core.Fill
{
    /// <summary>
    /// 一次整机回路校验的完整结果：总体状态、台账来源、原因与逐机台结果（#32）。
    /// 供 U1S / U1DWG / U1F / U1U 的命令行、选择/结果窗与操作记录共用。
    /// 纯数据对象：不读配置、不写日志，调用方按命令语义决定阻止或放行。
    /// </summary>
    public sealed class CircuitCoverageReport
    {
        internal CircuitCoverageReport(CircuitCoverageState state, string source,
            string reason, bool sourceConfigured,
            IReadOnlyList<CircuitCoverageResult> machines)
        {
            State = state;
            Source = (source ?? "").Trim();
            Reason = SingleLine(reason);
            SourceConfigured = sourceConfigured;
            Machines = machines ?? Array.Empty<CircuitCoverageResult>();
        }

        /// <summary>总体状态（多机台取最需要处理的状态：快照失效 &gt; 读取失败 &gt; 未知机台 &gt; 缺回路 &gt; 通过）。</summary>
        public CircuitCoverageState State { get; }
        /// <summary>台账来源（刷新时记录的数据源显示名；未配置时为空）。</summary>
        public string Source { get; }
        /// <summary>未校验/失败原因（异常原文、未配置/未刷新说明等）；通过时为空。</summary>
        public string Reason { get; }
        public bool SourceConfigured { get; }
        /// <summary>逐机台结果；无快照/读取失败在加载阶段发生时为空。</summary>
        public IReadOnlyList<CircuitCoverageResult> Machines { get; }

        /// <summary>只有每一个机台都"已校验通过"才是 true；空期望、未知机台、禁用、无快照都不算。</summary>
        public bool IsVerifiedPass => State == CircuitCoverageState.VerifiedPass
            && Machines.Count > 0
            && Machines.All(machine => machine.State == CircuitCoverageState.VerifiedPass);

        /// <summary>未校验（区别于"未通过缺回路"与"已强制输出"）。</summary>
        public bool IsUnverified => State == CircuitCoverageState.UnknownMachine
            || State == CircuitCoverageState.NoSnapshot
            || State == CircuitCoverageState.ReadFailure
            || State == CircuitCoverageState.SnapshotStale
            || State == CircuitCoverageState.DisabledBySetting;

        /// <summary>
        /// U1S 正式提交是否允许：已通过放行；无快照/关闭设置按历史约定放行但标记未校验；
        /// 缺回路、未知机台、读取失败、快照失效一律阻止（D-033 硬门禁 + #32 读取失败不再静默放行）。
        /// </summary>
        public bool AllowsFormalSubmit => State == CircuitCoverageState.VerifiedPass
            || State == CircuitCoverageState.NoSnapshot
            || State == CircuitCoverageState.DisabledBySetting;

        /// <summary>
        /// U1F/U1U 是否可自动写 BOQ：只有已通过（或用户主动关闭校验）才自动写；
        /// 缺回路按 D-034/D-044 跳过（U1U 另走 D-048 确认），未校验/读取失败不自动写。
        /// </summary>
        public bool AllowsAutomaticBoq => State == CircuitCoverageState.VerifiedPass
            || State == CircuitCoverageState.DisabledBySetting;

        /// <summary>
        /// U1DWG 是否可不经选择窗直接导出：已通过，或历史的无快照/关闭设置放行路径。
        /// 缺回路/未知机台/读取失败默认不导出，由 D-047 选择窗显式勾选强制导出。
        /// </summary>
        public bool AllowsDwgExportDirectly => State == CircuitCoverageState.VerifiedPass
            || State == CircuitCoverageState.NoSnapshot
            || State == CircuitCoverageState.DisabledBySetting;

        /// <summary>快照刷新竞态：整条命令必须在任何 CAD/BOQ/文件写入之前中止。</summary>
        public bool AbortsBeforeWrite => State == CircuitCoverageState.SnapshotStale;

        /// <summary>缺回路机台（D-048 强制选择窗只列这些；未知/读取失败不可强制）。</summary>
        public IReadOnlyList<CircuitCoverageResult> IncompleteMachines
            => Machines.Where(machine =>
                machine.State == CircuitCoverageState.IncompleteCircuits).ToList();

        /// <summary>未通过或未校验、默认不可输出的机台（缺回路、未知机台、读取失败、快照失效）。</summary>
        public IReadOnlyList<CircuitCoverageResult> BlockingMachines
            => Machines.Where(machine => machine.State != CircuitCoverageState.VerifiedPass
                && machine.State != CircuitCoverageState.UserForcedOutput).ToList();

        public string StateLabel => Label(State);

        /// <summary>状态短标签（命令行/结果窗/日志共用，不冒充"通过"）。</summary>
        public static string Label(CircuitCoverageState state)
        {
            switch (state)
            {
                case CircuitCoverageState.VerifiedPass: return "已校验通过";
                case CircuitCoverageState.IncompleteCircuits: return "未通过（缺回路）";
                case CircuitCoverageState.UnknownMachine: return "未校验（未知机台）";
                case CircuitCoverageState.NoSnapshot: return "未校验（无快照）";
                case CircuitCoverageState.ReadFailure: return "未校验（读取失败）";
                case CircuitCoverageState.SnapshotStale: return "未校验（快照已刷新）";
                case CircuitCoverageState.DisabledBySetting: return "未校验（已关闭整机回路校验）";
                case CircuitCoverageState.UserForcedOutput: return "已强制输出（缺回路）";
                default: return "未校验";
            }
        }

        /// <summary>
        /// 操作记录（OperationLog.Detail）里的稳定字段：`整机回路校验=…`。
        /// 与命令输出/结果窗同一状态口径，便于在 U1SET 记录里区分"未校验"和"通过"。
        /// </summary>
        public string LogDetail
        {
            get
            {
                // Source 与 Reason 仍供本机界面定位。生成日志时按已知的完整来源替换，
                // 不让文件名或查询值中的标点被误解成校验结果或后续字段。
                string source = Source.Length > 0 ? "<台账来源>" : "（未配置）";
                string reason = Source.Length > 0 ? Reason.Replace(SingleLine(Source), source) : Reason;
                switch (State)
                {
                    case CircuitCoverageState.VerifiedPass:
                        return "整机回路校验=已通过（来源：" + source + "；"
                            + MachineSummary() + "）";
                    case CircuitCoverageState.IncompleteCircuits:
                        return "整机回路校验=未通过（缺回路；来源：" + source + "；"
                            + MissingSummary() + "）";
                    case CircuitCoverageState.UnknownMachine:
                        return "整机回路校验=未校验（未知机台："
                            + MachineIds(CircuitCoverageState.UnknownMachine)
                            + "；来源：" + source + "）";
                    case CircuitCoverageState.NoSnapshot:
                        return "整机回路校验=未校验（无快照："
                            + (reason.Length > 0 ? reason : "未配置或尚未刷新机台数据") + "）";
                    case CircuitCoverageState.ReadFailure:
                        return "整机回路校验=未校验（读取失败："
                            + (reason.Length > 0 ? reason : "读取机台数据失败")
                            + (Source.Length > 0 ? "；来源：" + source : "") + "）";
                    case CircuitCoverageState.SnapshotStale:
                        return "整机回路校验=未校验（快照已刷新："
                            + (reason.Length > 0 ? reason : "机台数据在本次操作期间发生变化") + "）";
                    case CircuitCoverageState.DisabledBySetting:
                        return "整机回路校验=未校验（已关闭整机回路校验）";
                    case CircuitCoverageState.UserForcedOutput:
                        return "整机回路校验=已强制输出（缺回路，未通过校验；来源："
                            + source + "）";
                    default:
                        return "整机回路校验=未校验";
                }
            }
        }

        private string MachineSummary()
        {
            int circuits = Machines.Sum(machine => machine.Expected.Count);
            string ids = string.Join("、", Machines.Take(6).Select(machine => machine.MachineId));
            if (Machines.Count > 6) ids += " 等 " + Machines.Count + " 台";
            return "机台 " + ids + "（" + circuits + " 条回路）";
        }

        private string MissingSummary()
        {
            var parts = new List<string>();
            foreach (CircuitCoverageResult machine in IncompleteMachines.Take(6))
            {
                string missing = string.Join("、", machine.Missing.Take(8));
                if (machine.Missing.Count > 8) missing += " 等";
                parts.Add("机台 " + machine.MachineId + " 缺少 " + missing);
            }
            if (IncompleteMachines.Count > 6)
                parts.Add("另有 " + (IncompleteMachines.Count - 6) + " 台缺回路");
            return string.Join("；", parts);
        }

        private string MachineIds(CircuitCoverageState state)
        {
            string ids = string.Join("、", Machines
                .Where(machine => machine.State == state)
                .Select(machine => machine.MachineId).Take(6));
            int count = Machines.Count(machine => machine.State == state);
            return count > 6 ? ids + " 等 " + count + " 台" : ids;
        }

        private static string SingleLine(string value)
            => (value ?? "").Replace("\r", " ").Replace("\n", " ").Trim();

        // ---- 工厂：状态由校验流程显式给出，调用方不自行拼 bool ----

        internal static CircuitCoverageReport Verified(string source,
            IReadOnlyList<CircuitCoverageResult> machines)
            => new CircuitCoverageReport(CircuitCoverageState.VerifiedPass, source, "",
                true, machines);

        internal static CircuitCoverageReport ForMachines(string source,
            IReadOnlyList<CircuitCoverageResult> machines)
        {
            List<CircuitCoverageResult> list = (machines ?? Array.Empty<CircuitCoverageResult>())
                .Where(machine => machine != null).ToList();
            if (list.Count == 0)
                return new CircuitCoverageReport(CircuitCoverageState.UnknownMachine, source,
                    "本次选集没有可校验的机台回路，未校验。", true, list);
            CircuitCoverageState state = Aggregate(list);
            string reason = list.FirstOrDefault(machine => machine.State == state)?.Reason ?? "";
            return new CircuitCoverageReport(state, source, reason, true, list);
        }

        internal static CircuitCoverageReport Disabled(string source)
            => new CircuitCoverageReport(CircuitCoverageState.DisabledBySetting, source,
                "U1SET 已关闭「整机回路校验」。", (source ?? "").Trim().Length > 0,
                Array.Empty<CircuitCoverageResult>());

        internal static CircuitCoverageReport NoSnapshot(string source, string reason,
            bool sourceConfigured)
            => new CircuitCoverageReport(CircuitCoverageState.NoSnapshot, source, reason,
                sourceConfigured, Array.Empty<CircuitCoverageResult>());

        internal static CircuitCoverageReport ReadFailure(string source, string reason,
            IReadOnlyList<CircuitCoverageResult> machines = null)
            => new CircuitCoverageReport(CircuitCoverageState.ReadFailure, source, reason,
                (source ?? "").Trim().Length > 0,
                machines ?? Array.Empty<CircuitCoverageResult>());

        internal static CircuitCoverageReport Stale(string source, string reason,
            IReadOnlyList<CircuitCoverageResult> machines = null)
            => new CircuitCoverageReport(CircuitCoverageState.SnapshotStale, source, reason,
                true, machines ?? Array.Empty<CircuitCoverageResult>());

        private static CircuitCoverageState Aggregate(IReadOnlyList<CircuitCoverageResult> machines)
        {
            if (machines.Any(machine => machine.State == CircuitCoverageState.SnapshotStale))
                return CircuitCoverageState.SnapshotStale;
            if (machines.Any(machine => machine.State == CircuitCoverageState.ReadFailure))
                return CircuitCoverageState.ReadFailure;
            if (machines.Any(machine => machine.State == CircuitCoverageState.UnknownMachine))
                return CircuitCoverageState.UnknownMachine;
            if (machines.Any(machine => machine.State == CircuitCoverageState.IncompleteCircuits))
                return CircuitCoverageState.IncompleteCircuits;
            if (machines.Any(machine => machine.State == CircuitCoverageState.UserForcedOutput))
                return CircuitCoverageState.UserForcedOutput;
            if (machines.Any(machine => machine.State == CircuitCoverageState.DisabledBySetting))
                return CircuitCoverageState.DisabledBySetting;
            return CircuitCoverageState.VerifiedPass;
        }
    }
}
