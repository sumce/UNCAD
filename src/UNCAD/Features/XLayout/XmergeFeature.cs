using System;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Search;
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
                () => MergeFiles(ctx, window), () => ctx.Ed.Regen(), ctx.Write,
                result => ShowConflicts(ctx, result));
        }

        private static void ShowConflicts(CadContext ctx, XmergeResult result)
        {
            var window = new XmergeReviewWindow(result.Conflicts, result.FileCount, result.FrameCount);
            window.LocateRequested = row =>
            {
                // 源图句柄可能完全相同。使用本次排版的实际边框，只切换目标图视图。
                double center = 0.5;
                try
                {
                    var drawing = ctx.Doc.Window;
                    var origin = drawing.DeviceIndependentLocation;
                    var size = drawing.DeviceIndependentSize;
                    center = window.RevealDrawing(origin.X, origin.Y, size.Width, size.Height);
                }
                catch (System.Exception) { /* 无宿主尺寸时仍可居中定位。 */ }
                var bounds = row.Target;
                DrawingSearchView.Zoom(ctx, new Extents3d(
                    new Point3d(bounds.MinX, bounds.MinY, row.Elevation),
                    new Point3d(bounds.MaxX, bounds.MaxY, row.Elevation)), center, 1.12);
            };
            ModalWindowHost.Show(window);
        }

        private static XmergeResult MergeFiles(CadContext ctx, XmergeWindow window)
        {
            using var progress = new XmergeProgress();
            // D-051：拒绝跳过是用户取消；全部不可读、图框无效仍是导入失败。
            return XmergeService.Merge(ctx, window.Files, unreadable =>
            {
                progress.HideForConfirmation();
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
            }, progress.Report);
        }

        internal static void RunSelection(OperationLogScope operation, bool confirmed, int count,
            Func<XmergeResult> merge, Action regen, Action<string> write,
            Action<XmergeResult> showReview = null)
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
            Log.Info($"XMERGE 文件 {result.FileCount}，独立定义 {result.IsolatedFileCount}，"
                + $"复用已隔离块 {result.ReusedDefinitionCount} 个，"
                + $"源克隆 {result.SourceCloneAttempts} 次，读取 {result.ReadMilliseconds} ms，"
                + $"临时合并 {result.StageMilliseconds} ms，排版 {result.LayoutMilliseconds} ms，"
                + $"写入 {result.CommitMilliseconds} ms，总用时 {result.TotalMilliseconds} ms。");
            string summary = "已合并 " + result.FileCount + " 个 DWG，导入 "
                + result.FrameCount + " 个图框、" + result.EntityCount
                + " 个实体。当前图纸已按 XLAYOUT 间距排布。"
                + (result.TotalMilliseconds >= 1000 ? $"合并用时 {result.TotalMilliseconds / 1000d:0.0} 秒。" : "")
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
            if (result.Conflicts.Length > 0)
            {
                summary += "\n[Xmerge] 标注冲突 " + result.Conflicts.Length
                    + " 项，已保留全部原标注，源 DWG 未修改。";
                bool shown = false;
                try
                {
                    showReview?.Invoke(result);
                    shown = showReview != null;
                }
                catch (System.Exception ex)
                {
                    summary += "\n[Xmerge] 核对窗打开失败，无需再次合并。" + ex.Message;
                }
                int limit = shown ? 3 : result.Conflicts.Length;
                summary += "\n  " + string.Join("\n  ",
                    result.Conflicts.Take(limit).Select(row => row.Description));
                if (result.Conflicts.Length > limit)
                    summary += "\n  另有 " + (result.Conflicts.Length - limit) + " 项已在核对窗列出。";
            }
            operation?.Complete(summary);
            write("\n[Xmerge] " + summary);
        }
    }
}
