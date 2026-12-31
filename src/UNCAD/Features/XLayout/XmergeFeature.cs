using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Contracts;
using UNCAD.Infra;
using UNCAD.UI;

namespace UNCAD.Features.XLayout
{
    /// <summary>GUI-driven batch DWG importer using the XLAYOUT placement contract.</summary>
    [Feature("xmerge", "DWG 批量合并", Commands = CommandIds.MergeFeatureCommands,
        Description = "拖入 DWG 或文件夹，递归添加并按 XLAYOUT 规则合并到当前图纸")]
    public sealed class XmergeFeature : CommandBase
    {
        [CommandMethod(CommandIds.Merge)]
        public void Merge() => Run();

        protected override void Execute(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.Merge);

            // 3.0 WPF 窗体（D-038）：确认与否用 Confirmed 表达，取消/关闭/Esc 一律 false。
            var window = new XmergeWindow();
            UNCAD.UI.ModalWindowHost.Show(window);
            if (!window.Confirmed) return;
            if (window.Files.Count == 0)
            {
                ctx.Write("\n[Xmerge] 未选择要合并的 DWG，未执行合并。");
                return;
            }
            if (!ConfirmSkip(window.ScanErrors, "以下路径未能完整扫描",
                "是否跳过未扫描内容，继续合并已列出的文件？")) return;
            // D-051（2026-11-10）：坏文件（需要修复/损坏/被占用）不再炸整批——
            // 逐一点名并让用户决定是否跳过后继续合并其余文件。
            XmergeResult result = XmergeService.Merge(ctx, window.Files, unreadable =>
            {
                return ConfirmSkip(unreadable.Select(item => item.Path + " —— " + item.Reason).ToList(),
                    "以下文件无法完整读取", "是否跳过这些文件，继续合并其余文件？");
            });
            // Cloned AutoCAD tables can keep a stale display cache until the next REGEN.
            // Refresh now so a successful merge is immediately visible to the user.
            ctx.Ed.Regen();
            bool partial = window.ScanErrors.Count > 0 || result.SkippedFiles.Length > 0;
            ctx.Write((partial ? "\n[Xmerge] 部分合并，已合并 " : "\n[Xmerge] 已合并 ") + result.FileCount + " 个 DWG，导入 "
                + result.FrameCount + " 个图框、" + result.EntityCount
                + " 个实体。当前图纸已按 XLAYOUT 间距排布。"
                + (result.UnplacedEntityCount > 0
                    ? "\n[Xmerge] 注意: " + result.UnplacedEntityCount
                        + " 个无可用坐标的实体已按源坐标导入。"
                    : ""));
            if (window.ScanErrors.Count > 0)
                ctx.Write("\n[Xmerge] 已确认跳过以下未扫描内容：\n  "
                    + string.Join("\n  ", window.ScanErrors));
            if (result.SkippedFiles.Length > 0)
                ctx.Write("\n[Xmerge] 已跳过 " + result.SkippedFiles.Length
                    + " 个无法读取的文件：\n  "
                    + string.Join("\n  ", result.SkippedFiles));
        }

        private static bool ConfirmSkip(IReadOnlyList<string> details, string reason, string question)
        {
            // 长清单分页，任一页取消或 Esc 都在目标事务前停止。
            for (int start = 0; start < details.Count;)
            {
                int end = start + 1;
                int length = details[start].Length;
                while (end < details.Count && end - start < 12 && length + details[end].Length <= 900)
                    length += details[end++].Length;
                string detail = string.Join("\r\n", details.Skip(start).Take(end - start));
                if (MessageBox.Show($"{reason}（{start + 1}–{end} / {details.Count}）\r\n\r\n"
                    + detail + "\r\n\r\n" + question + "\r\n确定同意跳过本页，取消则整批不写入。",
                    "Xmerge · 确认跳过", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) != DialogResult.OK) return false;
                start = end;
            }
            return true;
        }
    }
}
