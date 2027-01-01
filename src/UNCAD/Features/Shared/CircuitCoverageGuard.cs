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
    /// U1S/U1DWG 的整机回路校验入口（2.10.0；#32 显式状态）。
    /// 只读上次成功刷新的 SQLite 快照，并委托 <see cref="FillCoverageGate"/> 执行校验。
    /// 加载阶段显式区分：无快照（未配置/尚未刷新）、读取失败（配置/快照/查询异常）、
    /// 关闭设置；调用方据报告状态决定阻止或显式标记"未校验"后放行。
    /// </summary>
    internal static class CircuitCoverageGuard
    {
        /// <summary>
        /// 登记实际核对的选集。配对、重复和待确认都沿用本次门禁快照。
        /// 没有台账时只用图框自身的身份，不按同名猜测上游。交付文件另在写出后登记。
        /// </summary>
        internal static void RecordSelection(OperationLogScope operation,
            IEnumerable<CircuitSelection> selections, CircuitCoverageReport coverage)
        {
            if (operation == null) return;
            var byMachine = coverage.Machines.ToDictionary(m => m.MachineId, IdentityTextNormalizer.Comparer);
            foreach (var group in selections.GroupBy(s => s.MachineId, IdentityTextNormalizer.Comparer))
            {
                operation.Machine(group.Key);
                byMachine.TryGetValue(group.Key, out CircuitCoverageResult assessment);
                var match = assessment?.Match;
                if (match != null)
                {
                    foreach (var pair in match.Pairs)
                        operation.Machine(group.Key, pair.Expected.CircuitName, pair.Expected.UpstreamId);
                    foreach (var pending in match.Unresolved)
                        operation.PendingFrame(group.Key, pending.Handle);
                    continue;
                }
                foreach (var frame in group)
                {
                    if (string.IsNullOrWhiteSpace(frame.CircuitKey))
                        operation.PendingFrame(group.Key, frame.Handle);
                    else operation.Machine(group.Key, frame.CircuitName, frame.UpstreamId);
                }
            }
        }

        internal static bool Ensure(CadContext ctx, string command,
            IEnumerable<KeyValuePair<string, string>> machineCircuits)
            => Ensure(ctx, command, ToSelections(machineCircuits));

        internal static bool Ensure(CadContext ctx, string command,
            IEnumerable<CircuitSelection> machineCircuits)
            => Ensure(ctx, command, machineCircuits, out _);

        internal static bool Ensure(CadContext ctx, string command,
            IEnumerable<CircuitSelection> machineCircuits, out List<MachineRow> pinnedWorkbookRows)
            => Ensure(ctx, command, machineCircuits, out pinnedWorkbookRows, out _);

        // U1S uses the very same generation for coverage and BOQ labels/lengths.
        // D-073: disabling coverage does not waive the fresh ledger or review.
        internal static bool Ensure(CadContext ctx, string command,
            IEnumerable<CircuitSelection> machineCircuits, out List<MachineRow> pinnedWorkbookRows,
            out CircuitCoverageReport report)
            => Ensure(ctx, command, machineCircuits, out pinnedWorkbookRows, out report, out _);

        internal static bool Ensure(CadContext ctx, string command,
            IEnumerable<CircuitSelection> machineCircuits, out List<MachineRow> pinnedWorkbookRows,
            out CircuitCoverageReport report, out FillWorkbookSnapshot workbook)
        {
            pinnedWorkbookRows = new List<MachineRow>();
            List<CircuitSelection> selections = (machineCircuits
                ?? Enumerable.Empty<CircuitSelection>()).ToList();
            report = LoadAndReport(ctx, command, out workbook,
                pinForSubmit: true);
            if (workbook == null)
            {
                if (report == null)
                    report = CircuitCoverageReport.NoSnapshot("", "缺少机台快照，未校验。", false);
                ctx.Write("\n[U1S] 缺少本次交付台账，请在本进程执行 U1DATA 或 U1SET 刷新后重新核对。");
                FillCoverageGate.WriteSubmitBlocked(ctx, command, report);
                return false;
            }
            // 先评估与阻止（缺回路/未知机台/读取失败/快照失效），再取固定台账行；
            // "已通过"只在取行成功后才输出——避免先报通过、随后又发现快照已刷新。
            // 关掉门禁时仍用同一代台账区分 BOQ 同名回路，不能把可用快照当空台账。
            report = report ?? FillCoverageGate.EvaluateCoverage(workbook, selections,
                requireAllCircuits: true, source: workbook.MachineSourcePath);
            if (!report.AllowsFormalSubmit)
            {
                FillCoverageGate.ReportCoverage(ctx, command, report);
                FillCoverageGate.WriteSubmitBlocked(ctx, command, report);
                return false;
            }
            try
            {
                pinnedWorkbookRows = workbook.CaptureRowsForMachines(
                    selections.Select(selection => selection.MachineId));
            }
            catch (MachineWorkbookSnapshotChangedException ex)
            {
                // 校验通过后、取固定台账行之前快照被刷新：仍按刷新竞态阻止，不写盘。
                report = CircuitCoverageReport.Stale(workbook.MachineSourcePath,
                    "读取台账行时快照已刷新或移除（" + ex.Message + "）。", report.Machines);
                FillCoverageGate.ReportCoverage(ctx, command, report);
                FillCoverageGate.WriteSubmitBlocked(ctx, command, report);
                return false;
            }
            catch (System.Exception ex)
            {
                report = CircuitCoverageReport.ReadFailure(workbook.MachineSourcePath,
                    "读取台账行失败：" + ex.Message, report.Machines);
                FillCoverageGate.ReportCoverage(ctx, command, report);
                FillCoverageGate.WriteSubmitBlocked(ctx, command, report);
                return false;
            }
            FillCoverageGate.ReportCoverage(ctx, command, report);
            return true;
        }

        internal static List<CircuitCoverageResult> Evaluate(CadContext ctx, string command,
            IEnumerable<KeyValuePair<string, string>> machineCircuits)
            => Evaluate(ctx, command, ToSelections(machineCircuits));

        /// <summary>
        /// U1DWG 评估（D-047）：返回结构化报告；无快照/关闭设置按历史约定放行
        /// （报告仍为未校验），读取失败/未知机台/缺回路默认不导出、由选择窗显式确认。
        /// </summary>
        internal static List<CircuitCoverageResult> Evaluate(CadContext ctx, string command,
            IEnumerable<CircuitSelection> machineCircuits)
            => EvaluateCoverage(ctx, command, machineCircuits).BlockingMachines.ToList();

        /// <summary>#32：U1DWG/U1F/U1U 可用的结构化评估入口。</summary>
        internal static CircuitCoverageReport EvaluateCoverage(CadContext ctx, string command,
            IEnumerable<CircuitSelection> machineCircuits)
        {
            List<CircuitSelection> selections = (machineCircuits
                ?? Enumerable.Empty<CircuitSelection>()).ToList();
            CircuitCoverageReport report = LoadAndReport(ctx, command,
                out FillWorkbookSnapshot workbook);
            if (report != null) return report;
            return FillCoverageGate.EvaluateAndReport(ctx, workbook, command, selections);
        }

        /// <summary>
        /// 加载机台数据源快照（可测试接缝）：明确区分关闭设置、未配置、尚未刷新、
        /// 读取/解析失败与成功。成功时返回 null 并给出 <paramref name="workbook"/>。
        /// U1S 关闭校验时返回禁用状态，同时为 BOQ 列名和参考长度保留已有快照。
        /// 生产调用只传 SQLite 快照读取（不刷新源 Excel）。
        /// </summary>
        internal static CircuitCoverageReport LoadSource(string configuredSource,
            bool requireAllCircuits,
            Func<string, bool> hasSnapshot,
            Func<string, FillWorkbookSnapshot> loadSnapshot,
            out FillWorkbookSnapshot workbook, bool pinForSubmit = false)
        {
            workbook = null;
            string source = (configuredSource ?? "").Trim();
            CircuitCoverageReport disabled = requireAllCircuits
                ? null : CircuitCoverageReport.Disabled(source);
            if (disabled != null && (!pinForSubmit || source.Length == 0)) return disabled;
            if (source.Length == 0)
                return CircuitCoverageReport.NoSnapshot("", "未配置机台数据源。", false);
            try
            {
                if (!hasSnapshot(source))
                    return disabled ?? CircuitCoverageReport.NoSnapshot(source,
                        "机台数据尚未刷新到 SQLite（源: " + source + "）。", true);
                workbook = loadSnapshot(source);
                if (workbook == null)
                    return disabled ?? CircuitCoverageReport.NoSnapshot(source,
                        "机台数据快照为空（源: " + source + "）。", true);
                return disabled;
            }
            catch (System.Exception ex)
            {
                return CircuitCoverageReport.ReadFailure(source, ex.Message);
            }
        }

        private static CircuitCoverageReport LoadAndReport(CadContext ctx, string command,
            out FillWorkbookSnapshot workbook, bool pinForSubmit = false)
        {
            workbook = null;
            string configured;
            try
            {
                configured = (FillSettings.Current().MachineWorkbookPath ?? "").Trim();
            }
            catch (System.Exception ex)
            {
                string message = "读取机台数据源配置失败（跳过整机回路校验）: " + ex.Message;
                Log.Warn(command + " " + message);
                CircuitCoverageReport configReport = CircuitCoverageReport.ReadFailure(
                    "", message);
                FillCoverageGate.ReportCoverage(ctx, command, configReport);
                return configReport;
            }
            bool requireAll = FillCoverageGate.RequireAllCircuits();
            CircuitCoverageReport loadReport = LoadSource(configured, requireAll,
                sourcePath => MachineWorkbookSource.TryGetSnapshot(sourcePath, out _),
                source => FillWorkbookSnapshot.Load(source),
                out workbook, pinForSubmit);
            // U1S 已固定快照时，待取完台账行再一次性报告最终状态。
            if (loadReport != null && workbook == null)
                FillCoverageGate.ReportCoverage(ctx, command, loadReport);
            return loadReport;
        }

        private static IEnumerable<CircuitSelection> ToSelections(
            IEnumerable<KeyValuePair<string, string>> machineCircuits)
            => (machineCircuits ?? new KeyValuePair<string, string>[0])
                .Select(pair => new CircuitSelection
                {
                    MachineId = pair.Key, CircuitName = pair.Value
                });
    }
}
