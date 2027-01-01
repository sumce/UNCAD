using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using UNCAD.Core.Submission;
using UNCAD.Core.Text;
using UNCAD.Infra;
using UNCAD.UI;

namespace UNCAD.Features.Fill
{
    /// <summary>只准备确实要写的 BOQ。图纸提交后，按实际输出范围给出重试指引。</summary>
    internal static class FillBoqOutputStage
    {
        internal static (string Root, IReadOnlyList<BoqWorkbookRevision> Revisions) PrepareBatch(
            IEnumerable<string> outputMachines, Func<IReadOnlyList<string>, string> preparePath,
            Func<string, IReadOnlyList<string>, IReadOnlyList<BoqWorkbookRevision>> capture)
        {
            var machines = outputMachines.Distinct(IdentityTextNormalizer.Comparer).ToList();
            if (machines.Count == 0) return (null, Array.Empty<BoqWorkbookRevision>());
            string root = preparePath(machines);
            return (root, capture(root, machines));
        }

        // AddedCount 是逐框记录数。按实际目标文件数扣除覆盖数，才是新建文件数。
        internal static int CreatedFileCount(IReadOnlyList<string> targets, int replaced)
            => Math.Max(0, targets.Count - replaced);

        internal static string RecoveryAdvice(CadBoqOutcome outcome, bool complete,
            bool partial, bool empty)
        {
            var steps = new List<string>();
            if (outcome == CadBoqOutcome.CadCommittedBoqUnsafe)
                steps.Add("先核对受影响文件与保留备份，必要时手工恢复。确认前不要覆盖外部最新版本。");
            if (complete)
                steps.Add($"完整机台可重跑 {CommandIds.Submit} 重新导出清单。");
            if (partial)
                steps.Add($"缺回路机台请补齐回路或扩大选集。仍需部分清单时，重跑 {CommandIds.FillUpdate} 并再次确认强制生成。");
            if (empty)
                steps.Add($"需要同步空清单的机台请重跑 {CommandIds.FillUpdate}，核对清空范围后确认。");
            return string.Join(" ", steps);
        }

        internal static string MarkFailedBatch(CadBoqOutcome outcome, string root,
            IEnumerable<BatchUpdateMachineRow> results, IEnumerable<string> outputMachines,
            ISet<string> partialMachines, IEnumerable<string> emptyMachines, ISet<string> unverified,
            IReadOnlyDictionary<string, string> reviewed = null)
        {
            var output = new HashSet<string>(outputMachines, IdentityTextNormalizer.Comparer);
            var empty = new HashSet<string>(emptyMachines, IdentityTextNormalizer.Comparer);
            bool complete = false, partial = false, clear = false;
            foreach (BatchUpdateMachineRow row in results)
            {
                string id = row.MachineId;
                if (!output.Contains(id))
                {
                    row.BoqStatus = unverified.Contains(id) ? "跳过（未校验）" : "跳过（回路不全）";
                    row.AddNote("图纸已更新，本机未计划输出 BOQ。");
                    continue;
                }
                bool forced = partialMachines.Contains(id);
                bool needsClear = !forced && empty.Contains(id);
                bool regular = !forced && !needsClear;
                complete |= regular;
                partial |= forced;
                clear |= needsClear;
                row.BoqPath = reviewed == null ? BoqWorkbookWriter.ComposeTargetPath(root, id)
                    : reviewed[id];
                row.BoqStatus = outcome == CadBoqOutcome.CadCommittedBoqUnsafe
                    ? "失败（待核对）" : "失败（已回滚）";
                row.AddNote(RecoveryAdvice(outcome, regular, forced, needsClear));
            }
            return RecoveryAdvice(outcome, complete, partial, clear);
        }

        internal static void ShowSingleFailure(string command, string message, string recovery,
            IReadOnlyList<string> targets, string exception, string rollback)
        {
            var owner = new WindowWrapper(
                Autodesk.AutoCAD.ApplicationServices.Application.MainWindow.Handle);
            MessageBox.Show(owner, message + "\r\n\r\n" + recovery
                + "\r\n\r\n受影响文件：" + string.Join("\r\n", targets)
                + "\r\n" + exception + (rollback == null ? "" : "\r\n" + rollback),
                command + " · BOQ 输出失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }
}
