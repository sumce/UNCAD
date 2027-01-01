using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Cad;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;
using UNCAD.Infra;

namespace UNCAD.Features.Shared
{
    /// <summary>
    /// 阶段3「整机回路校验」门禁（D-033/D-034，2.10.0；#32 显式状态）：
    /// 一个机台必须把机台数据里的所有回路都框选进来才允许生成 BOQ/DWG。
    /// U1S 缺回路硬拦截（D-033）；U1F/U1U 缺回路不拦整条命令，只跳过该机的
    /// BOQ（D-034/D-044）；U1DWG 用评估版按机台取舍，缺回路的默认跳过、
    /// 选择窗可强制导出（D-047）；U1U 缺回路另走 D-048 确认窗强制生成 BOQ。
    /// 校验只读快照、不修改图纸。
    ///
    /// #32：校验结果不再用 bool/空列表混同"通过"与"未校验"。每次校验返回
    /// <see cref="CircuitCoverageReport"/>（显式状态 + 来源 + 原因 + 逐机台结果）：
    /// 已校验通过 / 缺回路 / 未知机台 / 无快照 / 读取失败 / 快照刷新竞态 /
    /// 关闭设置 / 用户强制输出。空期望绝不算通过；读取失败与未知机台在正式
    /// 提交（U1S）与自动 BOQ（U1F/U1U）中默认阻止，而不是静默放行。
    /// 无快照（未配置/尚未刷新）仍按 KNOWN-ISSUES 记录的历史约定放行但显式
    /// 标记"未校验"。
    /// 从 FillFeature 拆出：单框 U1F/U1U、批量 U1U（CoverageIncompleteMachines）
    /// 与 CircuitCoverageGuard（U1S/U1DWG）必须共用同一套判定口径。
    /// </summary>
    internal static class FillCoverageGate
    {
        /// <summary>U1SET「整机回路校验」开关（默认开）。</summary>
        internal static bool RequireAllCircuits()
            => Settings.GetBool(ConfigKeys.FillRequireAllCircuits, true);

        /// <summary>硬拦截版（U1F/U1S/U1DWG 旧调用）：缺回路时列出明细并返回 false。</summary>
        internal static bool EnsureCircuitCoverage(CadContext ctx,
            FillWorkbookSnapshot workbook, string command, string machineId,
            string circuitName)
            => EnsureCircuitCoverage(ctx, workbook, command,
                new[]
                {
                    new KeyValuePair<string, string>(machineId, circuitName)
                });

        /// <summary>硬拦截版（U1F/U1S/U1DWG 旧调用）：缺回路时列出明细并返回 false。</summary>
        internal static bool EnsureCircuitCoverage(CadContext ctx,
            FillWorkbookSnapshot workbook, string command,
            IEnumerable<KeyValuePair<string, string>> machineCircuits)
            => EnsureCircuitCoverage(ctx, workbook, command,
                (machineCircuits ?? Enumerable.Empty<KeyValuePair<string, string>>())
                    .Select(pair => new CircuitSelection
                    {
                        MachineId = pair.Key, CircuitName = pair.Value
                    }));

        /// <summary>
        /// D-056 硬拦截版（带回路身份键）：同名回路按上游编号区分，不再塌缩。
        /// 校验结果写入 <paramref name="report"/>；返回本次是否允许正式输出。
        /// </summary>
        internal static bool EnsureCircuitCoverage(CadContext ctx,
            FillWorkbookSnapshot workbook, string command,
            IEnumerable<CircuitSelection> machineCircuits)
            => EnsureCircuitCoverage(ctx, workbook, command, machineCircuits, out _);

        /// <summary>
        /// #32 硬拦截版：返回报告并决定是否允许正式输出。
        /// 允许：已校验通过、历史无快照/关闭设置放行（显式标记未校验）。
        /// 阻止：缺回路、未知机台、读取失败、快照刷新竞态（后三者不再静默放行）。
        /// </summary>
        internal static bool EnsureCircuitCoverage(CadContext ctx,
            FillWorkbookSnapshot workbook, string command,
            IEnumerable<CircuitSelection> machineCircuits,
            out CircuitCoverageReport report)
            => EnsureCircuitCoverage(ctx, workbook, command, machineCircuits,
                RequireAllCircuits(), out report);

        /// <summary>
        /// #32 硬拦截版（显式开关，便于测试 U1S 的阻止/放行矩阵）：
        /// 放行：已校验通过、无快照/关闭设置（显式未校验）；
        /// 阻止：缺回路、未知机台、读取失败、快照刷新竞态。
        /// </summary>
        internal static bool EnsureCircuitCoverage(CadContext ctx,
            FillWorkbookSnapshot workbook, string command,
            IEnumerable<CircuitSelection> machineCircuits, bool requireAllCircuits,
            out CircuitCoverageReport report)
        {
            report = EvaluateCoverage(workbook, machineCircuits, requireAllCircuits,
                workbook?.MachineSourcePath);
            ReportCoverage(ctx, command, report);
            if (report.AllowsFormalSubmit) return true;
            WriteSubmitBlocked(ctx, command, report);
            return false;
        }

        /// <summary>
        /// #32：评估版（带报告）。只列状态与缺失明细，不打印"中止"类文案，
        /// 也不修改图纸；由调用方按命令语义决定阻止、跳过还是强制。
        /// </summary>
        internal static CircuitCoverageReport EvaluateAndReport(CadContext ctx,
            FillWorkbookSnapshot workbook, string command,
            IEnumerable<CircuitSelection> machineCircuits)
        {
            CircuitCoverageReport report = EvaluateCoverage(workbook, machineCircuits,
                RequireAllCircuits(), workbook?.MachineSourcePath);
            ReportCoverage(ctx, command, report);
            return report;
        }

        /// <summary>
        /// #32 纯评估（无 UI/日志/配置依赖，便于单测）：读取每个机台的期望回路并
        /// 按 D-056 身份键口径比对。空期望 → UnknownMachine；查询异常 → ReadFailure；
        /// 快照代次变化 → SnapshotStale；关闭开关 → DisabledBySetting。
        /// </summary>
        internal static CircuitCoverageReport EvaluateCoverage(FillWorkbookSnapshot workbook,
            IEnumerable<CircuitSelection> machineCircuits, bool requireAllCircuits,
            string source = null)
        {
            string display = string.IsNullOrWhiteSpace(source)
                ? (workbook?.MachineSourcePath ?? "")
                : source.Trim();
            if (!requireAllCircuits) return CircuitCoverageReport.Disabled(display);
            if (workbook == null)
                return CircuitCoverageReport.NoSnapshot(display, "缺少机台快照，未校验。", false);

            List<CircuitSelection> pairs = (machineCircuits
                    ?? Enumerable.Empty<CircuitSelection>())
                .Where(pair => pair != null && !string.IsNullOrWhiteSpace(pair.MachineId))
                .ToList();
            if (pairs.Count == 0)
                return CircuitCoverageReport.ForMachines(display,
                    Array.Empty<CircuitCoverageResult>());

            var results = new List<CircuitCoverageResult>();
            foreach (IGrouping<string, CircuitSelection> group in pairs
                .GroupBy(pair => pair.MachineId.Trim(), IdentityTextNormalizer.Comparer))
            {
                string machineId = group.Key;
                List<CircuitSelection> expected;
                try
                {
                    // FindRows 也服务于选择窗：找不到机台时会按回路名搜索。
                    // 整机校验只接受本机台的行，不能拿别台的搜索结果作为基准。
                    expected = workbook.FindRows(machineId)
                        .Where(row => IdentityTextNormalizer.Equals(row.MachineId, machineId))
                        .Select(CircuitSelection.Of).ToList();
                }
                catch (MachineWorkbookSnapshotChangedException ex)
                {
                    // A known stale generation must not silently bypass coverage.
                    results.Add(CircuitCoverageResult.Stale(machineId, group,
                        "机台数据快照已刷新或移除。"));
                    return CircuitCoverageReport.Stale(display,
                        "机台数据在本次操作期间已刷新或移除（" + ex.Message + "）。", results);
                }
                catch (System.Exception ex)
                {
                    // 快照查询失败：不再 continue 静默放行——该机台标记读取失败/未校验。
                    Log.Warn("整机回路校验读取机台数据失败: " + machineId + " → "
                        + ex.Message);
                    results.Add(CircuitCoverageResult.ReadFailure(machineId, group,
                        ex.Message));
                    continue;
                }
                if (expected.Count == 0)
                {
                    // 空期望不是"完整"：未知机台/空台账不得算已校验通过（#32）。
                    results.Add(CircuitCoverageResult.UnknownMachine(machineId, group,
                        "机台 " + machineId + " 在机台数据中没有回路（未知机台或台账为空）。"));
                    continue;
                }
                results.Add(CircuitCoverage.Evaluate(machineId, expected, group));
            }
            // All lookups may have hit the review's in-memory cache. Recheck the
            // generation once before reporting any of those machines as verified.
            try { workbook.ValidateCurrent(); }
            catch (MachineWorkbookSnapshotChangedException ex)
            {
                return CircuitCoverageReport.Stale(display, ex.Message);
            }
            catch (System.Exception ex)
            {
                return CircuitCoverageReport.ReadFailure(display, ex.Message, results);
            }
            return CircuitCoverageReport.ForMachines(display, results);
        }

        /// <summary>
        /// 把校验报告写到命令行与文件日志（命令、结果页、日志三处口径一致）。
        /// 通过、未通过、未校验都有明确措辞；不再把"未校验"写成"通过"。
        /// </summary>
        internal static void ReportCoverage(CadContext ctx, string command,
            CircuitCoverageReport report)
        {
            if (report == null) return;
            string cmd = NormalizeCommand(command);
            switch (report.State)
            {
                case CircuitCoverageState.DisabledBySetting:
                    Write(ctx, "\n[" + cmd + "] " + report.StateLabel
                        + "：U1SET 关闭了「整机回路校验」；本次输出为未校验输出。");
                    Log.Info(cmd + " " + report.LogDetail);
                    return;
                case CircuitCoverageState.NoSnapshot:
                    Write(ctx, "\n[" + cmd + "] " + report.StateLabel + "：" + report.Reason
                        + "本次输出为未校验输出（无快照按历史约定不拦截；配置 U1DATA 并刷新一次即可启用校验）。");
                    Log.Info(cmd + " " + report.LogDetail);
                    return;
                case CircuitCoverageState.SnapshotStale:
                    Write(ctx, "\n[" + cmd + "] " + report.StateLabel + "：" + report.Reason
                        + "本次未写入，请重新执行命令。");
                    Log.Warn(cmd + " " + report.LogDetail);
                    return;
                case CircuitCoverageState.ReadFailure when report.Machines.Count == 0:
                    Write(ctx, "\n[" + cmd + "] " + report.StateLabel + "：" + report.Reason
                        + "无法验证整机回路完整性。");
                    Log.Warn(cmd + " " + report.LogDetail);
                    return;
                case CircuitCoverageState.VerifiedPass:
                    Write(ctx, "\n[" + cmd + "] 整机回路校验通过："
                        + DescribeMachines(report)
                        + "；数据来源: " + SourceDisplay(report) + "。");
                    Log.Info(cmd + " " + report.LogDetail);
                    return;
                default:
                    break;
            }

            if (report.State == CircuitCoverageState.ReadFailure)
                Write(ctx, "\n[" + cmd + "] " + report.StateLabel + "：" + report.Reason
                    + "以下机台未校验，整机回路完整性无法确认。");
            PrintMachineProblems(ctx, cmd, report);
            if (report.State == CircuitCoverageState.ReadFailure)
                Log.Warn(cmd + " " + report.LogDetail);
            else
                Log.Info(cmd + " " + report.LogDetail);
        }

        /// <summary>U1S 硬门禁的收尾提示：按阻止原因给出可执行下一步。</summary>
        internal static void WriteSubmitBlocked(CadContext ctx, string command,
            CircuitCoverageReport report)
        {
            string cmd = NormalizeCommand(command);
            if (report == null)
            {
                Write(ctx, "\n[" + cmd + "] 整机回路校验未通过，本次未提交。");
                return;
            }
            switch (report.State)
            {
                case CircuitCoverageState.IncompleteCircuits:
                    Write(ctx, "\n[" + cmd + "] 按现场规则：回路不全不生成 BOQ/DWG，"
                        + "本次图纸与 BOQ 均未修改。请补选缺失图框后重试；若该机台不需要"
                        + "绘制全部回路，可在 U1SET 关闭「整机回路校验」。");
                    return;
                case CircuitCoverageState.UnknownMachine:
                    Write(ctx, "\n[" + cmd + "] 按正式提交规则：机台 "
                        + MachineIds(report, CircuitCoverageState.UnknownMachine)
                        + " 在机台数据中没有回路（未知机台或台账为空），无法验证整机回路"
                        + "完整性，本次未提交。请核对图框机台ID，或刷新机台数据后重试。");
                    return;
                case CircuitCoverageState.ReadFailure:
                    Write(ctx, "\n[" + cmd + "] 机台数据读取失败，无法验证整机回路完整性，"
                        + "本次未提交。请检查机台数据/刷新后重试：" + report.Reason);
                    return;
                case CircuitCoverageState.SnapshotStale:
                    Write(ctx, "\n[" + cmd + "] 机台数据在本次操作期间已刷新或移除，"
                        + "整机回路校验未完成，本次未提交；请重跑命令。");
                    return;
                default:
                    Write(ctx, "\n[" + cmd + "] 整机回路校验未通过，本次未提交。");
                    return;
            }
        }

        /// <summary>
        /// 整机回路校验（2.10.0）的评估版（兼容旧调用）：只逐台列出缺失回路并返回
        /// 缺回路的机台结果。新代码请用 <see cref="EvaluateAndReport"/>：未知机台/
        /// 读取失败/快照刷新竞态需要显式状态，不能只靠"缺回路列表"判断。
        /// </summary>
        internal static List<CircuitCoverageResult> EvaluateCircuitCoverage(
            CadContext ctx, FillWorkbookSnapshot workbook, string command,
            IEnumerable<KeyValuePair<string, string>> machineCircuits)
            => EvaluateCircuitCoverage(ctx, workbook, command,
                (machineCircuits ?? Enumerable.Empty<KeyValuePair<string, string>>())
                    .Select(pair => new CircuitSelection
                    {
                        MachineId = pair.Key, CircuitName = pair.Value
                    }));

        /// <summary>兼容旧调用：返回缺回路机台结果；未校验状态由 EvaluateAndReport 给出。</summary>
        internal static List<CircuitCoverageResult> EvaluateCircuitCoverage(
            CadContext ctx, FillWorkbookSnapshot workbook, string command,
            IEnumerable<CircuitSelection> machineCircuits)
            => EvaluateAndReport(ctx, workbook, command, machineCircuits)
                .IncompleteMachines.ToList();

        /// <summary>返回未通过整机回路校验的机台 ID（规范化键，供按机台过滤 BOQ）。</summary>
        internal static List<string> CoverageIncompleteMachines(CadContext ctx,
            FillWorkbookSnapshot workbook, string command,
            IEnumerable<KeyValuePair<string, string>> machineCircuits)
            => CoverageIncompleteMachines(ctx, workbook, command,
                (machineCircuits ?? Enumerable.Empty<KeyValuePair<string, string>>())
                    .Select(pair => new CircuitSelection
                    {
                        MachineId = pair.Key, CircuitName = pair.Value
                    }));

        /// <summary>D-056：带回路身份键的按机台未通过清单（仅缺回路机台）。</summary>
        internal static List<string> CoverageIncompleteMachines(CadContext ctx,
            FillWorkbookSnapshot workbook, string command,
            IEnumerable<CircuitSelection> machineCircuits)
            => EvaluateCircuitCoverage(ctx, workbook, command, machineCircuits)
                .Select(result => result.MachineId).ToList();

        /// <summary>
        /// D-048（2026-11-04）：为缺回路的机台弹“强制生成 BOQ”选择窗。默认全部
        /// 不勾选 = 照旧跳过（只更新图纸）；用户勾选并确认的机台按已画回路强制
        /// 生成 BOQ（缺的行不在清单里，补画后用 U1S 重出完整清单）。窗口取消
        /// 等价于全部跳过。单框 U1U 与批量 U1U 共用这一个实现。
        /// 只接受缺回路结果（未知机台/读取失败不可通过此窗强制）。
        /// 返回用户确认强制生成的机台 ID 集合（规范化键；空 = 全部跳过）。
        /// </summary>
        internal static HashSet<string> OfferForceBoq(CadContext ctx, string command,
            IReadOnlyList<CircuitCoverageResult> coverageFailed)
        {
            var forced = new HashSet<string>(IdentityTextNormalizer.Comparer);
            if (coverageFailed == null || coverageFailed.Count == 0) return forced;
            var forceWindow = new UNCAD.UI.BoqForceSelectionWindow(
                coverageFailed.Select(result => new UNCAD.UI.BoqForceMachineChoice
                {
                    MachineId = result.MachineId,
                    SelectedCircuitCount = result.Selected.Count,
                    ExpectedCircuitCount = result.Expected.Count,
                    MissingNames = result.Missing.ToList()
                }).OrderBy(choice => choice.MachineId,
                    StringComparer.OrdinalIgnoreCase).ToList());
            UNCAD.UI.ModalWindowHost.Show(forceWindow);
            if (!forceWindow.Confirmed) return forced;
            forced = new HashSet<string>(forceWindow.ForcedMachineIds,
                IdentityTextNormalizer.Comparer);
            foreach (CircuitCoverageResult result in coverageFailed)
            {
                if (forced.Contains(result.MachineId))
                    Log.Info("[" + command + "] 机台 " + result.MachineId
                        + " 回路不全：已按用户确认强制生成 BOQ（仅含已画回路）。");
                else
                    Log.Info("[" + command + "] 机台 " + result.MachineId
                        + " 回路不全：本次只更新图纸、不生成该机 BOQ。");
            }
            return forced;
        }

        private static void PrintMachineProblems(CadContext ctx, string cmd,
            CircuitCoverageReport report)
        {
            List<CircuitCoverageResult> incomplete = report.Machines
                .Where(machine => machine.State == CircuitCoverageState.IncompleteCircuits)
                .ToList();
            foreach (CircuitCoverageResult result in incomplete.Take(12))
            {
                string missing = string.Join("、", result.Missing.Take(12));
                if (result.Missing.Count > 12) missing += " 等";
                Write(ctx, "\n[" + cmd + "] 整机回路校验未通过：机台 "
                    + result.MachineId + " 共 " + result.Expected.Count
                    + " 个回路，本次只选中 " + result.Selected.Count
                    + " 个；缺少：" + missing + "。");
            }
            if (incomplete.Count > 12)
                Write(ctx, "\n[" + cmd + "] 另有 " + (incomplete.Count - 12)
                    + " 个机台回路不全，未逐条列出。");

            List<CircuitCoverageResult> unknown = report.Machines
                .Where(machine => machine.State == CircuitCoverageState.UnknownMachine)
                .ToList();
            foreach (CircuitCoverageResult result in unknown.Take(12))
                Write(ctx, "\n[" + cmd + "] 整机回路校验未完成：机台 " + result.MachineId
                    + " 在机台数据中没有回路（未知机台或台账为空），未校验。");
            if (unknown.Count > 12)
                Write(ctx, "\n[" + cmd + "] 另有 " + (unknown.Count - 12)
                    + " 个机台在机台数据中没有回路，未逐条列出。");

            List<CircuitCoverageResult> failed = report.Machines
                .Where(machine => machine.State == CircuitCoverageState.ReadFailure)
                .ToList();
            foreach (CircuitCoverageResult result in failed.Take(12))
                Write(ctx, "\n[" + cmd + "] 整机回路校验未完成：机台 " + result.MachineId
                    + " 的数据读取失败，本轮未校验：" + result.Reason);
            if (failed.Count > 12)
                Write(ctx, "\n[" + cmd + "] 另有 " + (failed.Count - 12)
                    + " 个机台数据读取失败，未逐条列出。");

            List<CircuitCoverageResult> stale = report.Machines
                .Where(machine => machine.State == CircuitCoverageState.SnapshotStale)
                .ToList();
            foreach (CircuitCoverageResult result in stale.Take(12))
                Write(ctx, "\n[" + cmd + "] 机台 " + result.MachineId
                    + " 的校验因快照刷新中断：" + result.Reason);
        }

        private static string DescribeMachines(CircuitCoverageReport report)
        {
            int circuits = report.Machines.Sum(machine => machine.Expected.Count);
            string ids = string.Join("、", report.Machines.Take(6)
                .Select(machine => machine.MachineId));
            if (report.Machines.Count > 6) ids += " 等 " + report.Machines.Count + " 台";
            return "机台 " + ids + "（" + circuits + " 条回路）";
        }

        private static string MachineIds(CircuitCoverageReport report,
            CircuitCoverageState state)
        {
            List<string> ids = report.Machines
                .Where(machine => machine.State == state)
                .Select(machine => machine.MachineId).ToList();
            if (ids.Count == 0)
                return string.Join("、", report.Machines.Take(6)
                    .Select(machine => machine.MachineId));
            string text = string.Join("、", ids.Take(6));
            return ids.Count > 6 ? text + " 等 " + ids.Count + " 台" : text;
        }

        private static string SourceDisplay(CircuitCoverageReport report)
            => report.Source.Length > 0 ? report.Source : "（未记录）";

        private static string NormalizeCommand(string command)
            => string.IsNullOrWhiteSpace(command) ? "整机回路校验" : command.Trim();

        private static void Write(CadContext ctx, string message)
        {
            try { ctx?.Write(message); }
            catch { /* 命令行不可用时只保留文件日志，不影响校验结果 */ }
        }
    }
}
