using System;
using System.IO;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Core.Submission;
using UNCAD.Infra;

namespace UNCAD.Features.PdfExport
{
    /// <summary>
    /// U1PDF 的出图实现：把一个图框（= 一个回路）用 **AutoCAD 自带的 PlotEngine**
    /// 打印成一份彩色 PDF。
    ///
    /// 为什么必须自己出图（不用第三方批量打印插件）：
    /// 第三方批量打印会接管 AutoCAD 的界面与当前布局，用户正画着图会被打断；
    /// 这里全程只用 PlotEngine 输出到文件，**不改动用户的布局打印设置**
    /// （临时设置布局，出图后还原快照，还原不完整时回滚事务），
    /// 无对话框、无 SendCommand、不切布局、不缩放视图。
    ///
    /// 具体设置与逐步诊断见 <see cref="PdfPlotPipeline"/> / <see cref="AutoCadPlotSession"/>。
    /// </summary>
    internal static class PdfExportService
    {
        internal const string DeviceName = PdfExportNaming.DeviceName;

        /// <summary>检查 PDF 打印设备是否可用；不可用时给出可直接展示的中文原因。</summary>
        internal static bool TryGetDeviceError(out string error)
        {
            error = "";
            try
            {
                var devices = PlotSettingsValidator.Current.GetPlotDeviceList();
                if (devices == null) return true;   // 拿不到列表时不武断拒绝，交给打印引擎报错
                foreach (string device in devices)
                    if (string.Equals(device, DeviceName, StringComparison.OrdinalIgnoreCase))
                        return true;
                error = "找不到打印设备“" + DeviceName + "”。请在 AutoCAD 中确认已安装该设备"
                    + "（打印 → 打印设备下拉列表），或安装后重试。当前可用设备："
                    + Join(devices) + "。";
                return false;
            }
            catch (System.Exception ex)
            {
                Log.Warn("读取 PDF 打印设备列表失败: " + ex.Message);
                error = "无法读取 AutoCAD 打印设备列表：" + ex.Message;
                return false;
            }
        }

        /// <summary>
        /// 把图框窗口打印成一份彩色 PDF；<paramref name="outputFile"/> 是**最终输出文件全路径**
        /// （由命令层用 <see cref="UNCAD.Core.Submission.OutputLayout"/> + <see cref="PdfExportNaming"/>
        /// 预先分配，同一批不会互相覆盖）。失败返回中文原因 + 逐步诊断，不抛异常。
        /// </summary>
        internal static PdfRenderResult Render(CadContext ctx, FrameRegionGroup region,
            string circuitName, string outputFile)
            => Render(ctx, region, circuitName, outputFile, null);

        internal static PdfRenderResult Render(CadContext ctx, FrameRegionGroup region,
            string circuitName, string outputFile, PdfPageOptions options)
        {
            PdfRenderResult result = PdfOutputPublisher.RenderAndPublish(outputFile,
                temporary => RenderTemporary(ctx, region, circuitName, temporary, options));
            if (result.Ok)
                Log.Info("U1PDF 出图完成（" + circuitName + "）：" + outputFile);
            else
                Log.Warn("U1PDF 出图失败（" + circuitName + "）：" + result.Error);
            return result;
        }

        private static PdfRenderResult RenderTemporary(CadContext ctx, FrameRegionGroup region,
            string circuitName, string outputFile, PdfPageOptions options)
        {
            if (ctx == null) return PdfRenderResult.Fail("缺少图形上下文。");
            if (region == null || region.Boundary == null)
                return PdfRenderResult.Fail("找不到图框边界。");
            if (string.IsNullOrWhiteSpace(outputFile))
                return PdfRenderResult.Fail("缺少 PDF 输出路径。");
            if (!PdfExportNaming.HasPdfExtension(outputFile))
                return PdfRenderResult.Fail("PDF 输出路径必须以 .pdf 结尾：" + outputFile);
            if (!TryGetDeviceError(out string deviceError))
                return PdfRenderResult.Fail(deviceError);

            string file = outputFile;
            var diagnostics = new PdfPlotDiagnostics();
            string note = "";
            try
            {
                using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
                {
                    if (!TryResolvePlotLayout(ctx.Db, transaction, out ObjectId layoutId,
                        out string layoutName, out bool isModel, out string layoutError))
                    {
                        // 失败分支一律不提交：本次调用对布局打印设置的所有改动都随事务
                        // 回滚丢弃。提交点只有下面成功路径的一个（见文件末尾 Commit）。
                        return PdfRenderResult.Fail(layoutError);
                    }

                    // SetPlotWindowArea 使用 DCS。选纸、方向与固定比例也必须使用同一个窗口。
                    PdfPlotWindow window = PdfPlotWindow.FromBoundary(
                        CadDisplayCoordinates.PlotWindow(ctx, region, isModel));
                    if (!PdfPlotPolicy.TryValidateWindow(window, out string windowError))
                        return PdfRenderResult.Fail(windowError);

                    using (AutoCadPlotSession session = AutoCadPlotSession.Create(transaction,
                        layoutId, out string sessionError))
                    {
                        if (session == null)
                        {
                            // 会话建立失败时可能已经改过设备/介质，同样靠回滚还原。
                            return PdfRenderResult.Fail(sessionError);
                        }
                        if (!PdfPlotPipeline.Run(session, circuitName, file, window, diagnostics, options))
                        {
                            // 真机教训：这里曾经先 transaction.Commit() 再 return，于是
                            // session.Dispose() 的"还原用户布局打印设置"发生在提交之后
                            // ——临时设备/纸张/旋转/窗口被永久写进用户图纸，还原被
                            // AutoCAD 拒绝且只记日志。失败路径必须整体回滚，不提交。
                            ReportFailure(circuitName, diagnostics);
                            PdfRenderResult failure = PdfRenderResult.Fail(
                                diagnostics.FailureReason, diagnostics.Lines);
                            // 3.2.0.6（审计修复）：残件清理必须先释放会话——此前在
                            // using 内直接 return（return 表达式先于 Dispose 求值），
                            // 管线中途失败且引擎仍持有 PDF 句柄时 TryDelete 被吞，
                            // 半个 PDF（有头无尾）留在机台文件夹；这里只清理本次临时文件。
                            session.Dispose();
                            TryDelete(file);
                            return failure;
                        }
                        note = session.Describe();
                        // 还原用户设置 → 只在**还原干净**时提交；不干净就整体回滚
                        // （出图只写文件，事务里没有别的改动需要保留）。
                        bool restored = session.RestoreUserSettings();
                        PdfPlotCommitDecision decision = PdfPlotCommitPolicy.Decide(
                            restored, session.RestoreProblems);
                        if (decision.Commit)
                        {
                            transaction.Commit();
                        }
                        else
                        {
                            transaction.Abort();
                            Log.Warn("U1PDF " + decision.Reason);
                        }
                    }
                }
            }
            catch (System.Exception ex)
            {
                Log.Error("U1PDF 出图异常（" + circuitName + "）", ex);
                diagnostics.Fail("出图（未预期的异常）", ex.GetType().Name + "：" + ex.Message);
                ReportFailure(circuitName, diagnostics);
                TryDelete(file);
                return PdfRenderResult.Fail(diagnostics.FailureReason, diagnostics.Lines);
            }

            if (!PdfExportNaming.IsUsablePdf(file, out string pdfError))
            {
                Log.Warn("U1PDF 出图产物不可用（" + circuitName + "）：" + pdfError);
                TryDelete(file);
                return PdfRenderResult.Fail(pdfError, diagnostics.Lines);
            }
            Log.Info("U1PDF 临时出图已校验（" + circuitName + "）：" + note
                + " 文件=" + PdfExportNaming.DescribeFile(file));
            return PdfRenderResult.Success(file, note + "  文件=" + PdfExportNaming.DescribeFile(file));
        }

        /// <summary>
        /// 找**当前空间**对应的布局：图框是在当前空间里收集的，出图窗口也必须是同一坐标系的
        /// 布局，否则窗口坐标会落在图纸之外（真机上就表现为 eInvalidInput）。
        /// 找不到时停止，避免使用另一个布局的坐标打印。
        /// </summary>
        internal static bool TryResolvePlotLayout(Database database, Transaction transaction,
            out ObjectId layoutId, out string layoutName, out bool isModel, out string error)
        {
            layoutId = ObjectId.Null;
            layoutName = "";
            isModel = false;
            error = "";
            if (database == null || transaction == null)
            {
                error = "缺少图形数据库，无法出图。";
                return false;
            }

            ObjectId spaceId = database.CurrentSpaceId;
            Layout layout;
            try
            {
                var layouts = (DBDictionary)transaction.GetObject(database.LayoutDictionaryId,
                    OpenMode.ForRead);
                foreach (DBDictionaryEntry entry in layouts)
                {
                    layout = transaction.GetObject(entry.Value, OpenMode.ForRead) as Layout;
                    if (layout == null) continue;
                    if (!spaceId.IsNull && layout.BlockTableRecordId == spaceId)
                    {
                        if (layout.ModelType != database.TileMode)
                        {
                            error = "当前处于布局的模型视口中，请切换到模型选项卡后重新选择图框。";
                            return false;
                        }
                        layoutId = entry.Value;
                        layoutName = layout.LayoutName ?? "";
                        isModel = layout.ModelType;
                        return true;
                    }
                }
            }
            catch (System.Exception ex)
            {
                error = "读取布局字典失败：" + ex.Message;
                return false;
            }

            error = "找不到与当前空间对应的布局，无法出图。";
            return false;
        }

        private static void ReportFailure(string circuitName, PdfPlotDiagnostics diagnostics)
        {
            Log.Warn("U1PDF 出图失败（" + circuitName + "）：" + diagnostics.FailureReason);
            foreach (string line in diagnostics.Lines)
                Log.Warn("U1PDF 诊断 | " + line);
        }

        private static string Join(System.Collections.Specialized.StringCollection values)
        {
            if (values == null || values.Count == 0) return "(空)";
            var items = new string[values.Count];
            values.CopyTo(items, 0);
            return string.Join("、", items);
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (System.Exception ex) { Log.Warn("删除无效 PDF 失败: " + ex.Message); }
        }
    }
}
