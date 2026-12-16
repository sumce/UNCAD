using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Contracts;
using UNCAD.Core.Dwg;
using UNCAD.Core.Fill;
using UNCAD.Core.Text;
using UNCAD.Features.Shared;
using UNCAD.Infra;

namespace UNCAD.Features.DwgExport
{
    /// <summary>Exports selected frame contents into one horizontal DWG per machine.</summary>
    [Feature("dwg-export", "DWG 自动导出", Commands = CommandIds.DwgExportFeatureCommands,
        Description = "按机台ID分组导出图框内容，并按设备横向排列")]
    public sealed class DwgExportFeature : CommandBase
    {
        [CommandMethod(CommandIds.DwgExport, CommandFlags.UsePickSet)]
        public void ExportDwg() => Run();

        [CommandMethod(CommandIds.DwgExportShort, CommandFlags.UsePickSet)]
        public void ExportDwgShort() => Run();

        protected override void Execute(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.DwgExport);
            ObjectId[] selected = SelectionService.PickFirstOrPrompt(ctx,
                "\n请框选或点选需要导出的图框（" + FrameRegionCollector.SupportedFrameDescription + "）: ",
                new TypedValue(0, "INSERT"));
            if (selected == null || selected.Length == 0)
            {
                ctx.Write("\n[U1DWG] 未选择图框，未生成文件。");
                return;
            }

            FrameRegionCollection regions = FrameRegionCollector.CollectForExport(ctx, selected);
            if (regions.Errors.Count > 0)
            {
                foreach (string error in regions.Errors)
                    ctx.Write("\n[U1DWG] 图框识别失败: " + error);
                return;
            }
            if (regions.Groups.Count == 0)
            {
                ctx.Write("\n[U1DWG] 未找到有效图框（" + FrameRegionCollector.SupportedFrameDescription + "）。");
                return;
            }

            // 事务边界只覆盖身份读取：导出本身是纯磁盘 IO（Wblock 到独立库 +
            // SaveAs + 原子替换），不能在只读事务里跑几分钟。
            List<DwgExportFrame> frames;
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                frames = DwgFrameExportService.ReadFrames(ctx, transaction, regions.Groups);
                transaction.Commit();
            }
            // D-047（2026-11-04）：U1DWG 按机台评估整机回路。旧实现（2.10.0 D-033）
            // 是"任一机台缺回路 → 整条命令中止"，完整机台也被扣住不出图；现在
            // 缺回路的机台默认跳过、完整机台照常导出，弹选择窗供用户勾选强制
            // 导出。U1S 保持硬拦截不变；校验开关 UNC_FILL_REQUIRE_ALL_CIRCUITS
            // 关闭时全部直接导出（显式标记未校验）。过滤必须发生在写盘之前。
            // #32：无快照/关闭设置按历史约定直接放行但标记未校验；读取失败、未知
            // 机台、缺回路都不默认导出——进入同一选择窗由用户显式勾选强制，取消
            // 不出任何文件；快照刷新竞态整条命令中止。
            CircuitCoverageReport coverage = CircuitCoverageGuard.EvaluateCoverage(
                ctx, CommandIds.DwgExport,
                frames.Select(frame => new CircuitSelection
                {
                    MachineId = frame.MachineId,
                    CircuitName = frame.DeviceName,
                    // D-056：带身份键评估，同名回路不塌缩（老图框键为空回退按名）。
                    CircuitKey = frame.CircuitKey,
                    UpstreamId = frame.UpstreamId
                }));
            if (coverage.AbortsBeforeWrite)
            {
                ctx.Write("\n[U1DWG] 整机回路校验未完成，本次未导出任何文件。");
                ctx.Operation?.Fail(coverage.LogDetail + "；导出边界=未生成 DWG 文件");
                return;
            }
            var forcedMachines = new HashSet<string>(IdentityTextNormalizer.Comparer);
            if (!coverage.AllowsDwgExportDirectly)
            {
                var choices = BuildDwgExportChoices(frames, coverage);
                var selectionWindow = new UNCAD.UI.DwgExportSelectionWindow(choices);
                UNCAD.UI.ModalWindowHost.Show(selectionWindow);
                if (!selectionWindow.Confirmed)
                {
                    ctx.Write("\n[U1DWG] 已取消，未生成文件。");
                    ctx.Operation?.Cancel(coverage.LogDetail
                        + "；用户取消机台选择，未生成 DWG 文件");
                    return;
                }
                foreach (UNCAD.UI.DwgExportMachineChoice choice in choices)
                {
                    // 非"已校验通过"却仍被勾选导出 = 用户显式强制导出（D-047）。
                    if (choice.Export && !choice.Complete)
                        forcedMachines.Add(choice.MachineId);
                }
                int beforeFrames = frames.Count;
                frames = SelectFrames(frames, selectionWindow.SelectedMachineIds);
                ctx.Write("\n[U1DWG] 跳过 " + choices.Count(choice => !choice.Export)
                    + " 台未通过/未校验机台"
                    + (beforeFrames != frames.Count
                        ? "（少导出 " + (beforeFrames - frames.Count) + " 个图框）" : "")
                    + (forcedMachines.Count > 0
                        ? "；强制导出 " + forcedMachines.Count
                            + " 台（按图面现有回路出图，未通过整机校验）" : "")
                    + "。");
            }

            DwgExportResult result;
            try
            {
                // 机台 → <root>\<机台>\<机台>.dwg（D-042）；占用预检在写盘之前。
                result = DwgFrameExportService.Export(ctx, frames);
            }
            catch (System.Exception ex)
            {
                Log.Error("U1DWG 导出失败", ex);
                // 批次回滚也可能失败，不能宣称没有写出文件。
                ctx.Write("\n[U1DWG] 导出已中止，请核对输出目录。\n[U1DWG]   " + ex.Message);
                // #34：异常被吞掉后 CommandBase 会补记 SUCCESS——先落 FAILED。
                ctx.Operation?.Fail(coverage.LogDetail
                    + "；导出边界=DWG 导出失败，请核对输出目录", ex);
                return;
            }
            // 操作记录：登记机台与 DWG 输出文件（失败只写日志，不影响导出结果）。
            foreach (DwgExportMachine machine in result.Machines)
            {
                ctx.Operation?.Machine(machine.MachineId);
                foreach (string circuit in machine.Circuits)
                    ctx.Operation?.Machine(machine.MachineId, circuit);
                ctx.Operation?.Output("DWG", machine.FilePath);
            }
            // D-042 UI 信息完整性：结果窗按机台列出图框/回路/文件，命令行只留一行摘要。
            string outputRoot = Core.Submission.OutputLayout.NormalizeRoot(
                Infra.Settings.Get(Infra.ConfigKeys.SubmitFolder, ""));
            string forcedNote = forcedMachines.Count > 0
                ? "；强制导出 " + forcedMachines.Count + " 台（未通过整机校验）" : "";
            // #32/#34：只在文件实际写出后记成功，并把覆盖状态与导出边界一并落盘。
            ctx.Operation?.Complete(coverage.LogDetail + forcedNote
                + "；导出边界=已生成 DWG 文件 " + result.MachineCount + " 份 / 图框 "
                + result.FrameCount + " 个");
            ctx.Write("\n[U1DWG] 已导出 " + result.FrameCount + " 个设备图框 / "
                + result.MachineCount + " 个机台；整机回路校验=" + coverage.StateLabel
                + forcedNote + "；明细见结果窗。");
            var resultWindow = new UNCAD.UI.DwgExportResultWindow(result.Machines,
                result.FrameCount, outputRoot);
            UNCAD.UI.ModalWindowHost.Show(resultWindow);
        }

        // D-021：分组、校验结果索引和确认后筛选使用同一机台比较器，显示保留原文。
        internal static List<UNCAD.UI.DwgExportMachineChoice> BuildDwgExportChoices(
            IEnumerable<DwgExportFrame> frames, CircuitCoverageReport coverage)
        {
            var resultsByMachine = coverage.Machines.ToDictionary(
                result => result.MachineId, IdentityTextNormalizer.Comparer);
            return frames.GroupBy(frame => frame.MachineId, IdentityTextNormalizer.Comparer)
                .Select(group =>
                {
                    resultsByMachine.TryGetValue(group.Key, out CircuitCoverageResult result);
                    return BuildDwgExportChoice(group.Key, group, result, coverage);
                })
                .OrderBy(choice => choice.MachineId, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        internal static List<DwgExportFrame> SelectFrames(IEnumerable<DwgExportFrame> frames,
            IEnumerable<string> selectedMachineIds)
        {
            var chosen = new HashSet<string>(selectedMachineIds, IdentityTextNormalizer.Comparer);
            return frames.Where(frame => chosen.Contains(frame.MachineId)).ToList();
        }

        /// <summary>
        /// 构造 U1DWG 选择窗的一行：只有"已校验通过"才默认导出；缺回路/未知机台/
        /// 读取失败默认不导出并写明原因，用户可显式勾选强制导出（D-047/#32）。
        /// 过滤与评估使用同一份回路身份（D-056：同名回路带上游编号，不塌缩）。
        /// </summary>
        private static UNCAD.UI.DwgExportMachineChoice BuildDwgExportChoice(
            string machineId, IGrouping<string, DwgExportFrame> group,
            CircuitCoverageResult machineResult, CircuitCoverageReport coverage)
        {
            // D-057：按回路身份去重（有键用键）——同机台同名回路（上游编号不同）
            // 是两条回路，旧口径按名字去重会把 2 条数成 1 条。
            int circuitCount = group
                .Select(frame => (frame.CircuitKey ?? "").Length > 0
                    ? "k:" + frame.CircuitKey
                    : "n:" + IdentityTextNormalizer.Key(frame.DeviceName))
                .Distinct(StringComparer.OrdinalIgnoreCase).Count();
            CircuitCoverageState state = machineResult?.State
                ?? CircuitCoverageState.UnknownMachine;
            string reason = machineResult?.Reason ?? "";
            if (machineResult == null && coverage.State == CircuitCoverageState.ReadFailure)
            {
                // 快照加载阶段就读取失败：逐机台结果为空，仍必须显示"未校验（读取失败）"，
                // 不能把读取失败说成"未知机台"或"缺回路"。
                state = CircuitCoverageState.ReadFailure;
                reason = coverage.Reason;
            }
            var choice = new UNCAD.UI.DwgExportMachineChoice
            {
                MachineId = machineId,
                Complete = state == CircuitCoverageState.VerifiedPass,
                CircuitCount = circuitCount,
                MissingNames = state == CircuitCoverageState.IncompleteCircuits
                    ? machineResult.Missing.ToList()
                    : new List<string>(),
                Export = state == CircuitCoverageState.VerifiedPass
            };
            if (state != CircuitCoverageState.VerifiedPass
                && state != CircuitCoverageState.IncompleteCircuits)
            {
                choice.StatusText = CircuitCoverageReport.Label(state);
                choice.StatusReason = reason.Length > 0
                    ? reason
                    : "无法确认该机台的整机回路完整性";
            }
            return choice;
        }
    }
}
