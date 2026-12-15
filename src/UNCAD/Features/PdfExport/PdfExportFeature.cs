using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Contracts;
using UNCAD.UI;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Submission;
using UNCAD.Features.Shared;
using UNCAD.Infra;

namespace UNCAD.Features.PdfExport
{
    /// <summary>
    /// U1PDF：框选图框 → **每个图框（= 一个回路）出一份彩色 PDF**，
    /// 按输出布局落到 `<root>\<机台>\<机台>_<回路>.pdf`（同批同名冲突加 -2/-3），
    /// 写盘前做占用预检。
    ///
    /// 与 U1DWG 的粒度差异：**DWG 按机台**（一份 DWG 覆盖多个回路），
    /// **PDF 按回路**（一个图框一份）。
    ///
    /// 回路名的推导与 U1F/U1U 上报清单时**完全同一套**
    /// （`FrameIdentityReader` 读图框持久身份 + `ExistingFillIdentityResolver.MatchMachine`），
    /// 避免"PDF 挂到错误的回路"。
    ///
    /// 出图在主线程逐份执行并打印进度（批量较慢，必须让用户看到进度）；
    /// 失败的份只跳过该份并在命令行给出中文原因，绝不影响图纸与其余份。
    /// </summary>
    [Feature("pdf-export", "PDF 出图", Commands = CommandIds.PdfExportFeatureCommands,
        Description = "框选图框，按回路导出彩色 PDF 到输出目录")]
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

            // 图框 →（机台ID, 回路名）：与 U1F/U1U 同一套推导。
            List<PdfExportTarget> targets;
            Dictionary<string, FrameRegionGroup> regionsByHandle;
            string root;
            string outputDirectory;
            using (ctx.Operation?.BeginStage("解析图框与输出目录"))
            {
                if (!TryResolveTargets(ctx, regions.Groups, out targets, out regionsByHandle,
                    out string resolveError))
                {
                    ctx.Write("\n[U1PDF] " + resolveError);
                    return;
                }
                // 输出目录：统一走 OutputLayout（<root>\<机台>），不再使用 %TEMP%。
                if (!TryPrepareOutputDirectory(
                    () => Settings.Get(ConfigKeys.SubmitFolder, ""),
                    value => Settings.Set(ConfigKeys.SubmitFolder, value),
                    out root, out outputDirectory, out string directoryError))
                {
                    ctx.Write("\n[U1PDF] " + directoryError);
                    return;
                }
            }

            // 逐框预检保留原目标及顺序；不可打印的目标仍进入最终结果统计。
            PrepareTargetPaths(root, targets);
            foreach (PdfExportTarget target in targets.Where(target => target.Skipped))
                ctx.Write("\n[U1PDF] 已跳过：图框 " + target.FrameHandle + "：" + target.LastError);
            try
            {
                OutputLayout.ValidateNotLocked(targets.Where(target => !target.Skipped)
                    .Select(target => target.FilePath));
            }
            catch (System.Exception ex)
            {
                ctx.Write("\n[U1PDF] PDF 输出文件被占用或被锁定，已中止（未出图）：");
                ctx.Write("\n[U1PDF]   " + ex.Message);
                foreach (PdfExportTarget target in targets.Where(target => !target.Skipped))
                    target.MarkSkipped("整批出图已中止：" + ex.Message);
            }

            // 渲染在主线程同步逐份执行；进度在进度窗（命令行不再逐份刷屏），
            // PDF 直接写最终输出目录，不做任何上传。
            PdfExportRun run;
            var rendered = new List<PdfExportTarget>();
            var renderProgress = new ProgressWindow("U1PDF 出图");
            renderProgress.Show();
            renderProgress.SetStage("逐份渲染 PDF");
            try
            {
                using (ctx.Operation?.BeginStage("逐份渲染 PDF"))
                {
                    var coordinator = new PdfExportCoordinator(
                        target =>
                        {
                            PdfRenderResult result = regionsByHandle.TryGetValue(target.FrameHandle,
                                out FrameRegionGroup region)
                                ? PdfExportService.Render(ctx, region, target.CircuitName, target.FilePath)
                                : PdfRenderResult.Fail("找不到图框 " + target.FrameHandle + "。");
                            if (result.Ok) rendered.Add(target);
                            return result;
                        },
                        message => Log.Info("[U1PDF] " + message));

                    run = coordinator.Run(targets, (done, total, label) =>
                            renderProgress.Update("出图 " + label, done, total),
                        (done, failed, skipped) =>
                            renderProgress.ReportIssues(skipped, failed));
                }
                renderProgress.SetStage("整理出图结果");
                renderProgress.SetIndeterminate("正在汇总成功 / 失败 / 跳过与输出文件…");
            }
            finally { renderProgress.CloseByOwner(); }
            // PDF 出图不是 CAD/数据库事务：明确记录为不适用，避免被误读为“已提交/未提交”。
            ctx.Operation?.Transaction(OperationTransactionResult.NotApplicable);
            // 操作记录：只登记真正出图成功的回路与 PDF 文件。
            foreach (PdfExportTarget target in rendered)
            {
                ctx.Operation?.Machine(target.MachineId, target.CircuitName);
                ctx.Operation?.Output("PDF", target.FilePath);
            }
            // D-042 UI 信息完整性：每份 PDF 一行的结果窗（状态/原因/文件），
            // 命令行只留一行摘要；失败明细在结果窗与日志里。
            ctx.Write("\n[U1PDF] " + run.BuildSummary() + "；明细见结果窗。");
            Log.Info("[U1PDF] 输出目录：" + outputDirectory
                + (run.Failed > 0
                    ? "；首失败 " + run.FirstFailureLabel + "：" + string.Join(" | ",
                        run.FirstFailureDetails)
                    : ""));
            var resultWindow = new UNCAD.UI.PdfExportResultWindow(targets,
                run.Rendered, run.Failed, outputDirectory);
            UNCAD.UI.ModalWindowHost.Show(resultWindow);
        }

        // 路径计算、目录创建均在逐框异常边界内；不丢弃失败目标。
        internal static void PrepareTargetPaths(string root, IReadOnlyList<PdfExportTarget> targets)
        {
            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (PdfExportTarget target in targets)
            {
                if (target.Skipped) continue;
                try
                {
                    OutputLayout.ValidateMachineId(target.MachineId);
                    string fileName = PdfExportNaming.AllocateFileName(target.MachineId,
                        target.CircuitName, usedNames, target.UpstreamId);
                    target.FilePath = OutputLayout.ComposePdfPath(root, target.MachineId, fileName);
                    Directory.CreateDirectory(Path.GetDirectoryName(target.FilePath));
                }
                catch (System.Exception ex)
                {
                    target.MarkSkipped("无法准备输出路径：" + ex.Message);
                }
            }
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
                        out string upstreamId, out string frameError))
                    {
                        var skipped = new PdfExportTarget { FrameHandle = region.Handle };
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
                        FrameHandle = region.Handle
                    });
                    regionsByHandle[region.Handle] = region;
                }
                transaction.Commit();
            }

            return true;
        }
    }
}
