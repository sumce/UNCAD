using System;
using System.Linq;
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
            RunSelection(ctx.Operation, window.Confirmed, window.Files.Count,
                () => MergeFiles(ctx, window), () => ctx.Ed.Regen(), ctx.Write);
        }

        private static XmergeResult MergeFiles(CadContext ctx, XmergeWindow window)
        {
            // D-051：拒绝跳过是用户取消；全部不可读、图框无效仍是导入失败。
            return XmergeService.Merge(ctx, window.Files, unreadable =>
            {
                string detail = string.Join("\r\n", unreadable.Select(item =>
                    "  " + item.Path + " —— " + item.Reason));
                System.Windows.Forms.DialogResult choice =
                    System.Windows.Forms.MessageBox.Show(
                        "以下 " + unreadable.Count + " 个文件无法读取：\r\n\r\n"
                        + detail
                        + "\r\n\r\n是否跳过这些文件，继续合并其余文件？",
                        "Xmerge 部分文件无法读取",
                        System.Windows.Forms.MessageBoxButtons.YesNo,
                        System.Windows.Forms.MessageBoxIcon.Warning);
                if (choice != System.Windows.Forms.DialogResult.Yes)
                    throw new OperationCanceledException("已取消合并。以下文件无法读取：\r\n" + detail);
                return true;
            });
        }

        internal static void RunSelection(OperationLogScope operation, bool confirmed, int count,
            Func<XmergeResult> merge, Action regen, Action<string> write)
        {
            if (!confirmed || count == 0)
            {
                operation?.Cancel("未确认 DWG 文件，未执行合并。");
                return;
            }
            XmergeResult result;
            try { result = merge(); }
            catch (OperationCanceledException ex)
            {
                operation?.Cancel(ex.Message);
                write("\n[Xmerge] " + ex.Message);
                return;
            }
            // 合并已提交。刷新显示失败时不能引导用户再次合并同一批图形。
            operation?.Transaction(OperationTransactionResult.Committed);
            string summary = "已合并 " + result.FileCount + " 个 DWG，导入 "
                + result.FrameCount + " 个图框、" + result.EntityCount
                + " 个实体。当前图纸已按 XLAYOUT 间距排布。"
                + (result.UnplacedEntityCount > 0
                    ? "\n[Xmerge] 注意: " + result.UnplacedEntityCount
                        + " 个无可用坐标的实体已按源坐标导入。"
                    : "");
            if (result.SkippedFiles.Length > 0)
                summary += "\n[Xmerge] 已跳过 " + result.SkippedFiles.Length
                    + " 个无法读取的文件：\n  "
                    + string.Join("\n  ", result.SkippedFiles);
            try { regen(); }
            catch (System.Exception ex)
            {
                summary += "\n[Xmerge] 显示刷新失败，请执行 REGEN，无需再次合并。" + ex.Message;
            }
            operation?.Complete(summary);
            write("\n[Xmerge] " + summary);
        }
    }
}
