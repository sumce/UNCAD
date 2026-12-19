using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Contracts;
using UNCAD.UI;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Submission;
using UNCAD.Features.Shared;
using UNCAD.Infra;

namespace UNCAD.Features.PdfExport
{
    /// <summary>框选图框后核对纸张、比例、页序和文件分组，确认后才开始打印。</summary>
    [Feature("pdf-export", "PDF 出图", Commands = CommandIds.PdfExportFeatureCommands,
        Description = "框选图框，按机台、整批合并或逐框导出彩色 PDF")]
    public sealed class PdfExportFeature : CommandBase
    {
        [CommandMethod(CommandIds.PdfExport, CommandFlags.UsePickSet)]
        public void ExportPdf() => Run();

        protected override void Execute(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.PdfExport);
            ObjectId[] selected = SelectionService.PickFirstOrPrompt(ctx,
                "\n请框选或点选需要输出 PDF 的图框（" + FrameRegionCollector.SupportedFrameDescription + "）: ",
                new TypedValue(0, "INSERT"));
            if (selected == null || selected.Length == 0)
            {
                ctx.Write("\n[U1PDF] 未选择图框，未生成 PDF。");
                return;
            }

            FrameRegionCollection regions = FrameRegionCollector.CollectForExport(ctx, selected);
            if (regions.Errors.Count > 0)
            {
                foreach (string error in regions.Errors)
                    ctx.Write("\n[U1PDF] 图框识别失败: " + error);
                return;
            }
            if (regions.Groups.Count == 0)
            {
                ctx.Write("\n[U1PDF] 未找到有效图框（"
                    + FrameRegionCollector.SupportedFrameDescription + "）。");
                return;
            }

            if (!PdfExportService.TryGetDeviceError(out string deviceError))
            {
                ctx.Write("\n[U1PDF] " + deviceError);
                return;
            }

            List<PdfExportTarget> targets;
            Dictionary<string, FrameRegionGroup> regionsByHandle;
            using (ctx.Operation?.BeginStage("解析图框与输出目录"))
            {
                if (!TryResolveTargets(ctx, regions.Groups, out targets, out regionsByHandle,
                    out string resolveError))
                {
                    ctx.Write("\n[U1PDF] " + resolveError);
                    return;
                }
                PdfOutputPlanner.CheckIdentities(targets);
            }

            string configured = Settings.Get(ConfigKeys.SubmitFolder, "");
            string initialRoot;
            try { initialRoot = OutputLayout.NormalizeRoot(configured); }
            catch (System.Exception) { initialRoot = configured; } // 允许在窗口中修正无效目录。
            string drawing = Path.GetFileNameWithoutExtension(ctx.Doc.Name);
            string combinedName = string.IsNullOrWhiteSpace(drawing) ? "图框汇总.pdf" : drawing + "_汇总.pdf";
            var review = new PdfExportReviewWindow(targets, initialRoot, combinedName, PdfOutputPlanner.Create);
            ModalWindowHost.Show(review);
            if (review.DialogResult != true || review.OutputPlan == null)
            {
                ctx.Write("\n[U1PDF] 已取消，未生成 PDF。");
                return;
            }

            PdfOutputPlan plan = review.OutputPlan;
            // 先预检最终交付路径。锁定任一文件时，整批不出图。
            try
            {
                OutputLayout.ValidateNotLocked(plan.Files.Select(file => file.FilePath));
            }
            catch (System.Exception ex)
            {
                ctx.Write("\n[U1PDF] PDF 输出文件被占用或被锁定，已中止（未出图）：" + ex.Message);
                foreach (var target in targets.Where(t => !t.Skipped))
                    target.MarkSkipped("整批出图已中止：" + ex.Message);
                ModalWindowHost.Show(new PdfExportResultWindow(targets, 0, 0, review.OutputRoot, plan.Mode));
                return;
            }

            // 本次改目录不会改变 BOQ/DWG 的设置。沿用原来的空目录默认值写回语义。
            bool useOriginal = string.Equals(review.OutputRoot, initialRoot, StringComparison.OrdinalIgnoreCase);
            if (!TryPrepareOutputDirectory(() => useOriginal ? configured : review.OutputRoot,
                value => { if (useOriginal) Settings.Set(ConfigKeys.SubmitFolder, value); },
                out _, out string outputDirectory, out string directoryError))
            {
                ctx.Write("\n[U1PDF] " + directoryError);
                return;
            }
            PdfOutputPlanner.PrepareTargetPaths(plan, targets);
            foreach (var target in targets.Where(t => t.Skipped))
                Log.Info("[U1PDF] 跳过图框 " + target.FrameHandle + "：" + target.LastError);

            PdfExportRun run;
            var renderProgress = new ProgressWindow("U1PDF 出图");
            renderProgress.Show();
            try
            {
                using (ctx.Operation?.BeginStage("逐页出图与合并 PDF"))
                {
                    var runner = new PdfBatchRunner((target, path) =>
                        regionsByHandle.TryGetValue(target.FrameHandle, out FrameRegionGroup region)
                            ? PdfExportService.Render(ctx, region, target.CircuitName, path, review.PageOptions)
                            : PdfRenderResult.Fail("找不到图框 " + target.FrameHandle + "。"),
                        message => Log.Info("[U1PDF] " + message));
                    run = runner.Run(plan, targets, (done, total, label) =>
                    {
                        renderProgress.SetStage("逐页渲染 PDF");
                        renderProgress.Update("出图 " + label, done, total);
                    }, (skipped, failed) => renderProgress.ReportIssues(skipped, failed),
                    name =>
                    {
                        renderProgress.SetStage("合并并校验 PDF");
                        renderProgress.SetIndeterminate("正在合并 " + name);
                    });
                }
            }
            finally { renderProgress.CloseByOwner(); }

            ctx.Operation?.Transaction(OperationTransactionResult.NotApplicable);
            var written = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in targets.Where(t => !t.Skipped && string.IsNullOrEmpty(t.LastError)))
            {
                ctx.Operation?.Machine(target.MachineId, target.CircuitName);
                if (written.Add(target.FilePath))
                    ctx.Operation?.Output("PDF", target.FilePath);
            }
            ctx.Write("\n[U1PDF] 已输出 " + written.Count + " 个 PDF，成功 " + run.Rendered
                + " 页，失败 " + run.Failed + " 页，跳过 " + run.Skipped + " 个图框。");
            Log.Info("[U1PDF] 输出目录：" + outputDirectory
                + (run.Failed > 0 ? "；首失败 " + run.FirstFailureLabel + "："
                    + string.Join(" | ", run.FirstFailureDetails) : ""));
            ModalWindowHost.Show(new PdfExportResultWindow(targets, run.Rendered,
                run.Failed, outputDirectory, plan.Mode));
        }

        /// <summary>
        /// 解析 PDF 输出根目录（D-042），空根时默认
        /// &lt;我的文档&gt;\UNCAD输出 并写回 UNC_SUBMIT_FOLDER。失败返回中文原因。
        /// </summary>
        internal static bool TryPrepareOutputDirectory(
            System.Func<string> readConfigured, System.Action<string> saveConfigured,
            out string root, out string outputDirectory, out string error)
        {
            root = "";
            outputDirectory = "";
            error = "";
            try
            {
                string configured = readConfigured().Trim();
                root = OutputLayout.NormalizeRoot(configured);
                Directory.CreateDirectory(root);
                if (!Directory.Exists(root))
                    throw new DirectoryNotFoundException("输出文件夹不存在：" + root);
                if (!string.Equals(configured, root, StringComparison.OrdinalIgnoreCase))
                    saveConfigured(root);
                // D-042：PDF 与 BOQ/DWG 一样落在 <root><机台> 文件夹里，
                // 每份 PDF 的目录在分配路径时按机台创建。
                outputDirectory = root;
                return true;
            }
            catch (System.Exception ex)
            {
                Log.Error("U1PDF 准备输出目录失败", ex);
                error = "无法准备 PDF 输出目录：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 逐图框解析（机台ID, 回路名）。复用 `FillFeature.TryResolveFrameCircuit`，
        /// 与 U1F/U1U 的回路名口径完全一致。
        /// </summary>
        private static bool TryResolveTargets(CadContext ctx,
            IReadOnlyList<FrameRegionGroup> regions,
            out List<PdfExportTarget> targets,
            out Dictionary<string, FrameRegionGroup> regionsByHandle,
            out string error)
        {
            targets = new List<PdfExportTarget>();
            regionsByHandle = new Dictionary<string, FrameRegionGroup>(StringComparer.OrdinalIgnoreCase);
            error = "";

            FillRuntimeOptions options = FillSettings.Current();
            string path = FrameCircuitResolver.ResolveMachineWorkbookPath(ctx,
                options.MachineWorkbookPath);
            if (path == null)
            {
                error = "未配置机台数据源，无法确定回路名；请先在 U1SET 选择并刷新机台 Excel。";
                return false;
            }

            FillWorkbookSnapshot workbook;
            try
            {
                workbook = FillWorkbookSnapshot.Load(path);
            }
            catch (System.Exception ex)
            {
                Log.Error("U1PDF 读取机台 SQLite 快照失败", ex);
                error = "读取机台 SQLite 快照失败：" + ex.Message;
                return false;
            }

            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                var definitions = new CadBlockDefinitionReader(transaction);
                foreach (FrameRegionGroup region in regions)
                {
                    if (!FrameCircuitResolver.TryResolveFrameCircuit(transaction, region, workbook,
                        definitions, out string machineId, out string circuitName,
                        out string upstreamId, out string displayUpstream, out string frameError))
                    {
                        var skipped = new PdfExportTarget
                        {
                            FrameHandle = region.Handle,
                            FrameWidth = region.Boundary?.Width ?? 0,
                            FrameHeight = region.Boundary?.Height ?? 0
                        };
                        skipped.MarkSkipped(frameError);
                        targets.Add(skipped);
                        continue;
                    }
                    targets.Add(new PdfExportTarget
                    {
                        MachineId = machineId,
                        CircuitName = circuitName,
                        // D-057：机台内有同名回路时非空，文件名带上它。
                        UpstreamId = upstreamId,
                        DisplayUpstream = displayUpstream,
                        FrameHandle = region.Handle,
                        FrameWidth = region.Boundary.Width,
                        FrameHeight = region.Boundary.Height
                    });
                    regionsByHandle[region.Handle] = region;
                }
                transaction.Commit();
            }

            return true;
        }
    }
}
