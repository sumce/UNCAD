using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Stat;
using UNCAD.Core.Submission;
using UNCAD.Features.Submit;
using UNCAD.Infra;
using UNCAD.UI;
using AcApplication = Autodesk.AutoCAD.ApplicationServices.Application;
using UNCAD.Features.Shared;
namespace UNCAD.Features.Fill
{
    /// <summary>
    /// Preflights and writes several already-filled frame regions without reopening the machine
    /// picker or one review dialog per frame. New generation remains in FillFeature's single path.
    /// 2026-11-09 拆出 BatchFillUpdatePreflight（单框预检 + BatchFillUpdatePlan DTO），
    /// 本类只留编排：GUI 询问链 → 覆盖门禁 → 写事务 → BOQ → 结果窗。
    /// </summary>
    internal static class BatchFillUpdateCoordinator
    {
        internal static bool TryHandleMultiFrameSelection(CadContext ctx,
            FillSelection selection)
        {
            if (selection == null) return false;
            if (selection?.Region != null)
            {
                Log.Info("U1U 图框分区: 复用选集边界（跳过重复全图扫描）");
                return false;
            }

            var clock = System.Diagnostics.Stopwatch.StartNew();
            FrameRegionCollection regions = FrameRegionCollector.Collect(
                ctx, selection?.SourceIds);
            clock.Stop();
            Log.Info("U1U 图框分区: " + clock.ElapsedMilliseconds + " ms");
            if (regions.Groups.Count == 1)
                selection.Region = regions.Groups[0];
            if (regions.SelectedFrameCount <= 1) return false;
            if (regions.Errors.Count > 0)
            {
                foreach (string error in regions.Errors)
                    ctx.Write("\n[U1U] 图框分区失败: " + error);
                RecordPreflightIssues(ctx.Operation, "图框分区", regions.Errors);
                return true;
            }
            Execute(ctx, regions.Groups);
            return true;
        }

        public static void Execute(CadContext ctx, IReadOnlyList<FrameRegionGroup> regions)
        {
            if (regions == null || regions.Count < 2)
            {
                ctx.Operation?.Fail("批量更新缺少可用的图框分区，图纸与清单均未修改。");
                return;
            }
            FillRuntimeOptions options = FillSettings.Current();
            FillDrawingStyleSettings drawingStyle = FillDrawingStyleSettings.Capture();
            StatisticsSettingsSnapshot statisticsSettings = StatisticsSettings.Current();
            string path = FrameCircuitResolver.ResolveMachineWorkbookPath(ctx,
                options.MachineWorkbookPath, out bool cancelledSource);
            if (path == null)
            {
                if (cancelledSource)
                    ctx.Operation?.Cancel("已取消选择机台数据源，图纸与清单均未修改。");
                else
                    ctx.Operation?.Fail("机台快照不可用，请在 U1SET 检查并刷新数据源，图纸与清单均未修改。");
                return;
            }

            FillWorkbookSnapshot workbook;
            try
            {
                workbook = FillWorkbookSnapshot.Load(path);
            }
            catch (System.Exception ex)
            {
                ctx.Write("\n[U1U] 读取机台 SQLite 快照失败: " + ex.Message);
                Log.Error("U1U batch read machine SQLite snapshot failed", ex);
                ctx.Operation?.Fail("U1U 批量读取机台 SQLite 快照失败，图纸未修改", ex);
                return;
            }
            if (workbook.MachineIds.Count == 0 || workbook.ListItems.Count == 0)
            {
                ctx.Write("\n[U1U] 机台 Excel 或内嵌固定清单没有可用数据。");
                ctx.Operation?.Fail("U1U 批量机台数据或内嵌固定清单为空，图纸未修改");
                return;
            }

            var plans = new List<BatchFillUpdatePlan>();
            var errors = new List<string>();
            var catalogRequests = new List<BatchCatalogRequest>();
            // D-056：同名回路待指认案例（预检读事务里只记录，事务外弹窗）。
            var circuitAmbiguities = new List<CircuitAmbiguityCase>();
            // 分阶段 PERF：大批量“无响应”排查靠这行数据（对齐 XLAYOUT/XSTS 的口径）。
            var perfTotal = System.Diagnostics.Stopwatch.StartNew();
            long perfPreflight = 0, perfWrite = 0, perfBoq = 0;
            ctx.Write("\n[U1U] 正在批量预检 " + regions.Count + " 个图框，请稍候...");
            var perfPhase = System.Diagnostics.Stopwatch.StartNew();
            // 3.3.0（D-054）：整图只扫一次 U1L 线段（含开洞 Polyline），供逐框
            // 连通性/图层矫正/预览场景体检——逐框各扫一遍是 O(图框×实体)；
            // D-059：同一次扫描带回「没有归属线段的毫米标」。
            UNCAD.Core.Geometry.FrameRectangle[] regionBounds =
                regions.All(region => region.Boundary != null)
                    ? regions.Select(region => region.Boundary).ToArray() : null;
            var axisLayout = PlantAxisSettings.Current(message => ctx.Write("\n[U1U] " + message));
            using var positions = FillRouteInspectionStage.OpenPositions(ctx, path);
            var markers = DeviceReserveMarkerReader.CollectByFrame(ctx, regions,
                _ => options.DeviceReserveAutoDetect, out var excludedMarkers);
            UNCAD.Cad.QuickLine.QuickLineScanResult routeScan =
                FillRouteInspectionStage.Scan(ctx, drawingStyle, regionBounds, excludedMarkers);
            // 千/万级图框：进度窗让用户看到进展，不再“无响应”。
            var preflightProgress = new ProgressWindow("U1U 批量预检");
            preflightProgress.Show();
            int preflightStep = Math.Max(1, regions.Count / 100);
            // D-056：同名回路重跑预检需要复用整图扫描结果，声明提到 try 外。
            List<UNCAD.Cad.ParallelAnnotationOwnershipEntry> parallelOutputs = null;
            // D-058：桥架/线管标注文字同样整图只收一次，逐框按图框边界取用。
            List<UNCAD.Cad.QuickLine.RouteAnnotationTextEntity> annotationTexts = null;
            try
            {
            using (Transaction readTransaction = ctx.Db.TransactionManager.StartTransaction())
            {
                var definitions = new CadBlockDefinitionReader(readTransaction);
                // 3.3.3.2（审计 #4）：平行标注归属收集同样整图只做一次——
                // 3.3.0.1 起逐框 Inspect 内部各收一遍是 O(图框×实体)，与上面
                // routeScanned 提批外是同一教训；逐框经 precollectedOutputs 复用。
                var ownershipTimer = System.Diagnostics.Stopwatch.StartNew();
                parallelOutputs =
                    UNCAD.Cad.ParallelAnnotationOwnership.Collect(
                        ctx, readTransaction, null, regionBounds, includeIncomplete: true);
                annotationTexts = UNCAD.Cad.QuickLine.RouteAnnotationTextReader.Collect(
                    ctx, readTransaction, regionBounds);
                ownershipTimer.Stop();
                Log.Info("[PERF] U1U 批量平行标注归属扫描: "
                    + ownershipTimer.ElapsedMilliseconds + " ms，实体 "
                    + parallelOutputs.Count);
                int preflightDone = 0;
                foreach (FrameRegionGroup region in regions)
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    BatchFillUpdatePreflight.Build(ctx, readTransaction, region,
                        options, workbook, plans, errors, catalogRequests,
                        definitions, statisticsSettings, routeScan.Segments, parallelOutputs,
                        null, circuitAmbiguities, annotationTexts, routeScan.UnboundLabels, axisLayout, positions,
                        markers.TryGetValue(region, out var candidates) ? candidates : null);
                    clock.Stop();
                    preflightDone++;
                    Log.Info("U1U 批量预检 图框 " + region.Handle + ": "
                        + clock.ElapsedMilliseconds + " ms");
                    // 上千个图框时没有进度输出会被误认为卡死。
                    if (preflightDone % preflightStep == 0 || preflightDone == regions.Count)
                    {
                        preflightProgress.Update("批量预检图框（机台/回路/统计）",
                            preflightDone, regions.Count);
                        FlushProgress(ctx);
                    }
                }
                readTransaction.Commit();
            }
            }
            finally { preflightProgress.CloseByOwner(); }
            perfPreflight = perfPhase.ElapsedMilliseconds;
            ctx.Write("\n[U1U] 批量预检完成，开始生成更新计划...");

            // D-056：同名回路指认在读事务外统一处理——弹窗确认后用所指回路
            // 重跑该图框预检。取消只跳过本框，后续整机校验只统计成功生成的计划。
            var skippedHandles = new List<string>();
            if (circuitAmbiguities.Count > 0)
            {
                ctx.Write("\n[U1U] 有 " + circuitAmbiguities.Count
                    + " 个图框存在同名回路，请在窗口中指认对应回路...");
                foreach (CircuitAmbiguityCase ambiguity in circuitAmbiguities)
                {
                    MachineRow resolved = CircuitAmbiguityPrompt.Resolve(
                        ambiguity.Identity, ambiguity.Candidates);
                    if (resolved == null)
                    {
                        skippedHandles.Add(ambiguity.Region.Handle);
                        ctx.Operation?.PendingFrame(ambiguity.Identity.MachineId, ambiguity.Region.Handle);
                        ctx.Write("\n[U1U] 已跳过图框 " + ambiguity.Region.Handle + "，未确认同名回路。");
                        continue;
                    }
                    using (Transaction retryTransaction =
                        ctx.Db.TransactionManager.StartTransaction())
                    {
                        BatchFillUpdatePreflight.Build(ctx, retryTransaction,
                            ambiguity.Region, options, workbook, plans, errors,
                            catalogRequests, new CadBlockDefinitionReader(retryTransaction),
                            statisticsSettings, routeScan.Segments, parallelOutputs, resolved, null, annotationTexts,
                            routeScan.UnboundLabels, axisLayout, positions,
                            markers.TryGetValue(ambiguity.Region, out var candidates) ? candidates : null);
                        retryTransaction.Commit();
                    }
                }
                circuitAmbiguities.Clear();
            }

            // 3.0.0.16：预检错误门必须先于一切询问窗——旧顺序先弹设备内预留
            // 填写窗再报“预检失败整批取消”，用户白填一窗。
            if (errors.Count > 0)
            {
                string message = "批量更新预检失败，图纸未修改：\r\n\r\n"
                    + string.Join("\r\n", errors.Take(20));
                if (errors.Count > 20) message += "\r\n其余 " + (errors.Count - 20) + " 项请查看日志。";
                MessageBox.Show(Owner(), message, "U1U 批量预检",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                foreach (string error in errors) ctx.Write("\n[U1U] " + error);
                RecordPreflightIssues(ctx.Operation, "预检", errors);
                return;
            }
            if (!HasResolvedPlans(ctx.Operation, plans.Count, skippedHandles))
            {
                ctx.Write("\n[U1U] 本次没有可更新的图框，图纸与清单均未修改。");
                return;
            }
            if (skippedHandles.Count > 0)
                ctx.Write("\n[U1U] 跳过 " + skippedHandles.Count + " 个未确认图框，仅处理其余 "
                    + plans.Count + " 个，按实际参与的回路核对清单。");

            // D-061：按恢复、吸收横排标记后的实际值核对，已记录的 0 也要进窗。
            // 无实测电缆时 Reserve 为空；复制源建议仍只在窗口预填，等用户确认。
            List<BatchFillUpdatePlan> reserveMissing = plans
                .Where(plan => DeviceReserveMinimum.NeedsBatchReview(plan.Reserve))
                .ToList();
            if (reserveMissing.Count > 0)
            {
                // D-052-B：复制图框的行用源框 CABLE_INFO 解析值预填并标注来源
                // （仍需用户核对确认，不静默继承——3.0.0.8 语义不变）。
                var reserveRows = reserveMissing.ConvertAll(plan =>
                    new DeviceReserveRow(plan.Machine?.MachineId ?? "",
                        plan.Machine?.CircuitName ?? "",
                        plan.DeviceReserveHintMm.HasValue
                            ? UNCAD.Core.Text.TextFormatter.FormatNum(
                                plan.DeviceReserveHintMm.Value)
                            : null,
                        plan.DeviceReserveHintMm.HasValue ? "复制源预填，请核对"
                            : plan.Reserve.InvalidDeviceReserveHistory ? "旧预留无效，请核对" : "")
                    {
                        Upstream = CircuitIdentityKey.UpstreamDisplay(plan.Machine?.Fr)
                    });
                // 3.0 WPF 窗体（D-038）：确认与否用 Confirmed 表达。
                var reserveWindow = new DeviceReserveWindow(reserveRows);
                UNCAD.UI.ModalWindowHost.Show(reserveWindow);
                if (!reserveWindow.Confirmed)
                {
                    ctx.Write("\n[U1U] 已取消批量更新，图纸未修改。");
                    ctx.Operation?.Cancel("用户取消批量更新，图纸未修改");
                    return;
                }
                for (int i = 0; i < reserveMissing.Count; i++)
                {
                    BatchFillUpdatePlan plan = reserveMissing[i];
                    double reserveMillimeters = reserveWindow.ReserveMillimeters(i);
                    FillFeature.ApplyDeviceReserve(plan.Statistics, plan.Reserve,
                        reserveMillimeters);
                    plan.Review.DeviceReserveMm =
                        UNCAD.Core.Text.TextFormatter.FormatNum(reserveMillimeters);
                    plan.Review.SyncCableReserveMeters();
                }
            }

            // 用户口径（D-061）：设备内预留最少 100mm；0/低于最少值的图框进结果窗备注。
            BatchReserveReminderStage.Append(plans);
            if (!BatchFillUpdateCatalogStage.Resolve(ctx, plans, catalogRequests,
                workbook, options.Planning)) return;

            // A merged/deleted material row has no fixed-catalog identity. Do not write it:
            // a CAD row without a BOQ code would make the two sources disagree.
            List<Tuple<BatchFillUpdatePlan, FillReviewItem>> unresolvedDefaults = plans
                .SelectMany(plan => (plan.Review?.Items ?? new List<FillReviewItem>())
                    .Where(item => item.RequiresCatalogConfirmation)
                    .Select(item => Tuple.Create(plan, item)))
                .ToList();
            if (unresolvedDefaults.Count > 0)
            {
                List<string> details = unresolvedDefaults.Select((entry, index) =>
                    (index + 1) + ". 机台：" + PromptValue(entry.Item1.Machine.MachineId)
                    + "；回路：" + PromptValue(entry.Item1.Machine.CircuitName)
                    + "；图框：" + PromptValue(entry.Item1.Region.Handle)
                    + "\r\n   项目：" + PromptValue(entry.Item2.Name)
                    + "；配电信息：" + PromptValue(entry.Item1.Machine.Detail))
                    .ToList();
                foreach (string detail in details)
                    ctx.Write("\n[U1U] 未匹配固定清单："
                        + detail.Replace("\r\n   ", "；"));
                string dialogDetails = string.Join("\r\n", details.Take(12));
                if (details.Count > 12)
                    dialogDetails += "\r\n其余 " + (details.Count - 12)
                        + " 项已输出到 CAD 命令行。";
                MessageBox.Show(Owner(),
                    "批量更新中有 " + unresolvedDefaults.Count
                        + " 个清单项目未匹配固定清单（可能已在现有表格中合并）。\r\n"
                        + "\r\n未匹配明细：\r\n" + dialogDetails + "\r\n\r\n"
                        + "。批量更新已取消。请删除这些行，或在单图 U1U 中选择固定清单替代项后重试。",
                    "U1U 未匹配固定清单", MessageBoxButtons.OK,
                    MessageBoxIcon.Warning);
                ctx.Operation?.Fail("批量更新已取消：存在未匹配固定清单的清单项目，图纸未修改");
                return;
            }

            foreach (BatchFillUpdatePlan plan in plans)
            {
                List<FillReviewItem> unresolved = plan.Review?.Items.Where(item =>
                    item.RequiresCatalogConfirmation).ToList()
                    ?? new List<FillReviewItem>();
                if (unresolved.Count > 0)
                {
                    errors.Add("机台 " + plan.Machine.MachineId + "；设备 "
                        + plan.Machine.CircuitName + "；图框 " + plan.Region.Handle
                        + "：固定清单仍有未匹配项目。" + string.Join("、",
                            unresolved.Select(item => item.Name)));
                    continue;
                }
                plan.Rows = plan.Review.SelectedRows();
                int capacity = plan.Capacity >= 0
                    ? plan.Capacity
                    : FillFeature.ResolveTableWriteCapacity(ctx,
                        plan.Selection.TableIds, options.StartRow, options.ClearRows);
                if (plan.Rows.Count > capacity)
                    errors.Add("机台 " + plan.Machine.MachineId + "；设备 "
                        + plan.Machine.CircuitName + "；图框 " + plan.Region.Handle
                        + "：清单 " + plan.Rows.Count + " 项超出表格容量 " + capacity + " 行。");
            }
            if (errors.Count > 0)
            {
                foreach (string error in errors) ctx.Write("\n[U1U] " + error);
                MessageBox.Show(Owner(), "批量更新确认失败，图纸未修改：\r\n\r\n"
                    + string.Join("\r\n", errors.Take(20)), "U1U 批量确认",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                RecordPreflightIssues(ctx.Operation, "确认", errors);
                return;
            }

            foreach (BatchFillUpdatePlan plan in plans)
                ctx.Operation?.Machine(plan.Machine.MachineId, plan.Machine.CircuitName,
                    plan.Machine.Fr);

            // 2.10.0 整机回路校验（U1SET 可关闭）：缺回路的机台只更新图纸、
            // 跳过该机 BOQ（部分回路的 BOQ 会丢掉未选回路的工程量），不再拦
            // 整批更新；补全回路后由用户执行 U1S 补清单。
            // D-048（2026-11-04）：缺回路机台先弹强制生成选择窗——默认全部不勾
            // 选 = 照旧跳过；用户勾选并确认的机台按已画回路强制生成 BOQ，
            // 结果窗备注列标注。勾选与否都不拦图纸更新。
            // #32：显式状态——缺回路/未知机台/读取失败/快照竞态/关闭设置都区分；
            // 未知机台与读取失败不进入 D-048 强制窗，默认跳过 BOQ 并写明未校验。
            CircuitCoverageReport coverage = FillCoverageGate.EvaluateAndReport(
                ctx, workbook, CommandIds.FillUpdate,
                plans.Select(plan =>
                    UNCAD.Core.Fill.CircuitSelection.Of(plan.Machine)));
            if (coverage.AbortsBeforeWrite)
            {
                ctx.Write("\n[U1U] 整机回路校验因机台数据刷新中止，本次未修改任何图纸与 BOQ；"
                    + "请重跑命令。");
                ctx.Operation?.Fail(CrossResourceOutcomeText.Detail(
                    CadBoqOutcome.CadNotCommittedBoqUntouched, coverage.LogDetail));
                return;
            }
            List<CircuitCoverageResult> coverageFailed = coverage.IncompleteMachines.ToList();
            var coverageSet = new HashSet<string>(
                coverageFailed.Select(result => result.MachineId),
                UNCAD.Core.Text.IdentityTextNormalizer.Comparer);
            var unverifiedSet = new HashSet<string>(
                coverage.Machines
                    .Where(result => result.State == CircuitCoverageState.UnknownMachine
                        || result.State == CircuitCoverageState.ReadFailure)
                    .Select(result => result.MachineId),
                UNCAD.Core.Text.IdentityTextNormalizer.Comparer);
            HashSet<string> forcedSet = FillCoverageGate.OfferForceBoq(
                ctx, CommandIds.FillUpdate, coverageFailed);
            List<BatchFillUpdatePlan> boqPlans = plans.Where(plan =>
                !unverifiedSet.Contains(plan.Machine.MachineId)
                && (!coverageSet.Contains(plan.Machine.MachineId)
                    || forcedSet.Contains(plan.Machine.MachineId))).ToList();
            foreach (BatchFillUpdatePlan plan in plans)
            {
                string machineId = plan.Machine.MachineId;
                plan.BoqPlan = unverifiedSet.Contains(machineId) ? "跳过 BOQ（未校验）"
                    : forcedSet.Contains(machineId) ? "计划生成部分 BOQ（仅含已画回路）"
                    : coverageSet.Contains(machineId) ? "跳过 BOQ（缺回路）"
                    : coverage.State == CircuitCoverageState.DisabledBySetting
                        ? "计划生成 BOQ（未校验）" : "计划生成 BOQ";
            }
            int unverifiedCount = unverifiedSet.Count;
            if (coverageFailed.Count > 0 || unverifiedCount > 0)
            {
                int skippedCount = coverageFailed.Count - forcedSet.Count + unverifiedCount;
                ctx.Write("\n[U1U] 有 " + (coverageFailed.Count + unverifiedCount)
                    + " 台机台未通过或未完成整机回路校验：跳过 " + skippedCount + " 台 BOQ"
                    + (forcedSet.Count > 0
                        ? "，计划生成部分 BOQ " + forcedSet.Count + " 台（仅含已画回路，"
                            + "见结果窗备注）" : "")
                    + "；全部回路画完后执行 " + CommandIds.Submit
                    + " 生成清单（明细见结果窗）。");
            }

            string automaticExcelPath;
            IReadOnlyList<BoqWorkbookRevision> automaticExcelRevisions;
            try
            {
                AutomaticSubmissionService.ValidateIdentityKeys(boqPlans.Select(plan =>
                    new KeyValuePair<string, string>(plan.Machine.MachineId,
                        plan.Machine.CircuitName)));
                (automaticExcelPath, automaticExcelRevisions) = FillBoqOutputStage.PrepareBatch(
                    boqPlans.Select(plan => plan.Machine.MachineId),
                    ids => AutomaticSubmissionService.PrepareTargetPath(ids),
                    (root, ids) => AutomaticSubmissionService.CaptureTargetRevisions(root, ids));
            }
            catch (System.Exception ex)
            {
                ctx.Write("\n[U1U] BOQ 输出路径不可用，图纸未修改: "
                    + ex.Message);
                ctx.Operation?.Fail(CrossResourceOutcomeText.Detail(
                    CadBoqOutcome.CadNotCommittedBoqUntouched, coverage.LogDetail,
                    null, "原因=BOQ 输出路径不可用：" + ex.Message), ex);
                return;
            }

            // U1U 强化:批量确认前展示每框的上次更新时间/用户与清单并排对比。
            // 2026-11-04:门控改 HasChanges——内容没有变化的图框不进对比窗
            // (不再按 HasHistory 打扰);电缆长度卡片数据取 plan.Reserve。
            var compareItems = plans
                .Select(plan => FillFeature.BuildCompareItem(
                    plan.Machine, plan.Rows, plan.ExistingRows, plan.PreviousRecord,
                    plan.Region.Handle, plan.LegacyLastUpdated, plan.Reserve,
                    plan.Review, options.CableLengthDiffThresholdMeters,
                    plan.CurrentDeviceBlockName))
                .Where(item => item.HasChanges)
                .ToList();
            if (compareItems.Count == 0)
                ctx.Write("\n[U1U] 所选图框内容均无变化，跳过对比，直接更新。");
            else
            {
                // 3.0 WPF 窗体（D-038）：结果用 Confirmed 表达。
                var compareWindow = new FillUpdateCompareWindow(compareItems);
                UNCAD.UI.ModalWindowHost.Show(compareWindow);
                if (!compareWindow.Confirmed)
                {
                    ctx.Write("\n[U1U] 已取消批量更新，图纸未修改。");
                    ctx.Operation?.Cancel("用户取消批量更新，图纸未修改");
                    return;
                }
            }
            BatchFillUpdatePreflight.InspectEmptyPlans(ctx, plans, options);
            var confirmationRows = plans.Select(plan =>
                BatchFillUpdatePreflight.BuildConfirmationRow(plan, options)).ToList();
            // 整批图层矫正汇总进底部报告行。
            var layerCounters = new UNCAD.Core.Dwg.UncadLayerCorrectionCounters();
            foreach (BatchFillUpdatePlan plan in plans)
            {
                if (plan.RouteInspection?.LayerPlan != null)
                {
                    layerCounters.CableEntities +=
                        plan.RouteInspection.LayerPlan.Counters.CableEntities;
                    layerCounters.TrayEntities +=
                        plan.RouteInspection.LayerPlan.Counters.TrayEntities;
                    layerCounters.ConduitEntities +=
                        plan.RouteInspection.LayerPlan.Counters.ConduitEntities;
                    // 3.3.4（图层收口）：补软管列——3.3.3 只改了单框侧，批量
                    // 汇总漏加会让整批仅软管待矫正时底部报告行整体消失。
                    layerCounters.HoseEntities +=
                        plan.RouteInspection.LayerPlan.Counters.HoseEntities;
                    layerCounters.UndeterminableEntities +=
                        plan.RouteInspection.LayerPlan.Counters.UndeterminableEntities;
                    layerCounters.UndeterminableHandles.AddRange(
                        plan.RouteInspection.LayerPlan.UndeterminableHandles);
                }
            }
            string layerCorrectionText = layerCounters.IsEmpty
                ? null : layerCounters.Describe();
            // 3.0 WPF 窗体（D-038）：结果用 Confirmed 表达，取消/关闭/Esc 一律 false。
            var confirmationWindow = new BatchFillConfirmationWindow(confirmationRows, layerCorrectionText);
            FillRouteWeb.Attach(confirmationWindow, confirmationRows, plans);
            FillReviewSession.Show(ctx, confirmationWindow, confirmationWindow.ReviewStatus,
                () => confirmationWindow.Confirmed, CommitReview,
                path, workbook, CommandIds.FillUpdate);

            bool CommitReview()
            {
                try
                {
                    if (boqPlans.Count > 0)
                        AutomaticSubmissionService.ValidateTargetRevisions(automaticExcelRevisions);
                }
                catch (System.Exception ex)
                {
                    ctx.Write("\n[U1U] BOQ 文件在确认期间发生变化，图纸未修改: "
                        + ex.Message);
                    ctx.Operation?.Fail(CrossResourceOutcomeText.Detail(
                        CadBoqOutcome.CadNotCommittedBoqUntouched, coverage.LogDetail,
                        BatchBoqTargets(automaticExcelPath, boqPlans),
                        "原因=BOQ 文件在确认期间发生变化：" + ex.Message), ex);
                    return false;
                }

                var pinnedWorkbookRows = boqPlans.Count == 0 ? null : workbook.CaptureRowsForMachines(
                    boqPlans.Select(plan => plan.Machine.MachineId));
                AutomaticSubmissionWriteResult automaticExcel = null;
                var machineStats = new Dictionary<string, BatchUpdateMachineRow>(
                    UNCAD.Core.Text.IdentityTextNormalizer.Comparer);
                int tableRows = 0;
                int frameBlocks = 0;
                int attributeValues = 0;
                int layerGovernorMoved = 0;
                string routeAdjustments = null;
                int correctedCableLabels = 0;
                int correctedTrayRuns = 0;
                int correctedConduitRuns = 0;
                int correctedHoseLabels = 0;
                XFrameMigrationResult xframeMigration = new XFrameMigrationResult(0, 0, 0);
                int deviceColorBlocks = 0;
                int upstreamColorBlocks = 0;
                short deviceColorIndex = FillColorSettings.DeviceColorIndex();
                short upstreamColorIndex = FillColorSettings.UpstreamColorIndex();
                using (var outputBatch = new FileBatchRollback(
                    automaticExcelRevisions.Select(revision => revision.FullPath)))
                {
                // Close the gap between the post-confirmation check and batch snapshot.
                // BeginWrite performs the final check after the CAD work is prepared.
                try
                {
                    if (boqPlans.Count > 0)
                        AutomaticSubmissionService.ValidateTargetRevisions(
                            automaticExcelRevisions, requireWritable: true);
                    perfPhase.Restart();
                    using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
                    {
                        xframeMigration = XFrameMigrationService.Migrate(ctx, transaction,
                            plans.Select(plan => plan.Selection));
                        // 3.3.0（D-054 特性①）：各框图层矫正放进这一个写事务——
                        // 一次 U 连同整批填充一起回退；单框失败不阻断批次。
                        foreach (BatchFillUpdatePlan plan in plans)
                            layerGovernorMoved += LayerGovernorService.Apply(ctx,
                                transaction, plan.RouteInspection?.LayerPlan);
                        foreach (BatchFillUpdatePlan plan in plans)
                        {
                            int migratedCapacity = FillFeature.ResolveTableWriteCapacity(
                                transaction, plan.Selection.TableIds, options.StartRow,
                                options.ClearRows);
                            if (plan.Rows.Count > migratedCapacity)
                                throw new InvalidOperationException("图框 "
                                    + plan.Region.Handle + " 迁移后的新版清单表容量只有 "
                                    + migratedCapacity + " 行，当前清单需要 "
                                    + plan.Rows.Count + " 行；本次已回滚。");
                        }
                        // Shared once-per-batch state: scanning frameinfo_json inserts and
                        // normalizing shared block definitions per frame used to repeat
                        // whole-space/whole-definition walks inside the write transaction.
                        FrameInfoJsonBlockWriter.MetadataBlockIndex metadataIndex =
                            FrameInfoJsonBlockWriter.MetadataBlockIndex.Scan(ctx, transaction);
                        var normalizedDefinitions = new HashSet<ObjectId>();
                        int writeDone = 0;
                        var writeProgress = new ProgressWindow("U1U 写入图纸");
                        writeProgress.Show();
                        int writeStep = Math.Max(1, plans.Count / 100);
                        try
                        {
                        foreach (BatchFillUpdatePlan plan in plans)
                        {
                            writeDone++;
                            if (writeDone % writeStep == 0 || writeDone == plans.Count)
                            {
                                writeProgress.Update("写入图框（表格/块/JSON）",
                                    writeDone, plans.Count);
                                FlushProgress(ctx);
                            }
                            // D-043：删除已吸收的老版设备预留横排标注。
                            FillDrawingSettingsCorrectionResult styleCorrection =
                                FillRouteInspectionStage.CorrectDrawingSettings(ctx,
                                    transaction, plan.RouteInspection, drawingStyle,
                                    correctCableLabelPlacement:
                                        drawingStyle.CorrectCableLabelPlacement,
                                    correctCableTrayConduitStyles: false);
                            correctedCableLabels += styleCorrection.CableLabels;
                            correctedTrayRuns += styleCorrection.TrayRuns;
                            correctedConduitRuns += styleCorrection.ConduitRuns;
                            correctedHoseLabels += styleCorrection.HoseLabels;
                            DeviceReserveMarkerReader.EraseAbsorbed(transaction,
                                plan.DeviceReserveEraseIds.ToArray(), CommandIds.FillUpdate);
                            int filled = FillTableModule.Write(ctx, transaction,
                                plan.Selection.TableIds, options.StartRow, options.ClearRows,
                                plan.Rows, options.TextHeight);
                            if (filled < 0)
                                throw new InvalidOperationException("图框 " + plan.Region.Handle
                                    + " 的清单表写入失败。");
                            tableRows += filled;
                            // D-057：制图信息表六列按 U1SET 模板写（留空的列不动图框里的
                            // 内容）；时间与写进 frameinfo_json 的同源。
                            CadDrawingInfoTableWriter.Write(transaction,
                                plan.Selection.DrawingInfoTableIds, plan.Machine,
                                DateTime.UtcNow, options.DrawingInfo, plan.PreviousRecord,
                                CommandIds.FillUpdate);

                            // 2026-11-06：复制框先清空源框遗留旧信息再写新数据。
                            // 3.0.0.14 修正顺序：清空必须先于 FillFrame。旧代码清空排
                            // 在 FillFrame 之后，把本次刚写入的 CABLE_INFO/CONDUIT_INFO
                            // 一并抹掉——复制框的电缆信息永远为空（用户报告：左下角
                            // 电缆信息直接不出现）。
                            if (plan.CopiedFrame)
                                CadBlockAttributeWriter.ClearStaleInfo(transaction,
                                    plan.Selection.FrameBlockIds);
                            // 3.0.0.16：复制框不走“保留旧值”——旧值刚被清空，“保留”
                            // 保住的是一个空串（CABLE_INFO 停留空，与 U1F 写型号行的
                            // 结果不一致）。复制框一律按 U1F 口径现算现写。
                            FillWriteResult frame = CadBlockAttributeWriter.FillFrame(ctx, transaction,
                                plan.Selection.FrameBlockIds, plan.Machine,
                                plan.Statistics,
                                !plan.CopiedFrame
                                    && plan.Statistics.CableState == MeasurementState.Unknown,
                                !plan.CopiedFrame
                                    && plan.Statistics.ConduitState == MeasurementState.Unknown,
                                !plan.CopiedFrame
                                    && plan.Statistics.BridgeState == MeasurementState.Unknown,
                                !plan.CopiedFrame
                                    && plan.Statistics.ConduitState == MeasurementState.Unknown);
                            FillWriteResult device = CadBlockAttributeWriter.FillDeviceName(ctx,
                                transaction, plan.Selection.DeviceBlockIds,
                                DeviceBlockFiller.BuildValue(plan.Machine));
                            string hoseDiameter = plan.Review?.Machine?.Dia
                                ?? plan.Machine.Dia;
                            FillWriteResult ruanguan = RuanguanBlockWriter.FillModelAndLength(ctx,
                                transaction, plan.Selection.RuanguanBlockIds, hoseDiameter);
                            HoseCadService.UpdateAnnotationDiameters(transaction,
                                plan.RouteInspection?.ParallelOutputs, hoseDiameter);
                            FillWriteResult frameInfo = FrameInfoJsonBlockWriter.FillOrMigrate(ctx,
                                transaction, plan.Selection.FrameBlockIds,
                                plan.Selection.FrameInfoJsonBlockIds, plan.Machine,
                                plan.Review, CommandIds.FillUpdate, metadataIndex,
                                plan.Reserve, plan.PreviousRecord);
                            FillWriteResult upstreamInfo = CadBlockAttributeWriter.FillTagged(ctx,
                                transaction, plan.Selection.UpstreamInfoBlockIds,
                                ConnectionBlockFiller.TagUpstreamInfo,
                                ConnectionBlockFiller.UpstreamInfo(plan.Machine), true);
                            FillWriteResult upstreamState = CadDynamicBlockStateService.FillUpstreamState(
                                ctx, transaction, plan.Selection.UpstreamStateBlockIds,
                                plan.Machine.Next);
                            FillWriteResult upstreamAxis = CadBlockAttributeWriter.FillTagged(ctx,
                                transaction, plan.Selection.UpstreamAxisBlockIds,
                                ConnectionBlockFiller.TagUpstreamAxis,
                                ConnectionBlockFiller.UpstreamAxis(plan.Machine), false);
                            FillWriteResult downstreamAxis = CadBlockAttributeWriter.FillTagged(ctx,
                                transaction, plan.Selection.DownstreamAxisBlockIds,
                                ConnectionBlockFiller.TagDownstreamAxis,
                                ConnectionBlockFiller.DownstreamAxis(plan.Machine), false);
                            deviceColorBlocks += CadBlockColorWriter.Apply(transaction,
                                plan.Selection.DeviceBlockIds.Concat(
                                    plan.Selection.DownstreamAxisBlockIds)
                                    .Concat(plan.Selection.DeviceColorBlockIds),
                                deviceColorIndex, normalizedDefinitions);
                            upstreamColorBlocks += CadBlockColorWriter.Apply(transaction,
                                plan.Selection.UpstreamStateBlockIds
                                    .Concat(plan.Selection.UpstreamInfoBlockIds)
                                    .Concat(plan.Selection.UpstreamAxisBlockIds)
                                    .Concat(plan.Selection.UpstreamColorBlockIds),
                                upstreamColorIndex, normalizedDefinitions);
                            frameBlocks += frame.Blocks + device.Blocks + ruanguan.Blocks
                                + frameInfo.Blocks
                                + upstreamInfo.Blocks
                                + upstreamState.Blocks + upstreamAxis.Blocks + downstreamAxis.Blocks;
                            attributeValues += frame.Values + device.Values + ruanguan.Values
                                + frameInfo.Values
                                + upstreamInfo.Values
                                + upstreamState.Values + upstreamAxis.Values + downstreamAxis.Values;
                            // D-042 批量结果窗：按机台聚合写入量与提示，命令行不再展开。
                            string machineKey = plan.Machine.MachineId ?? "";
                            if (!machineStats.TryGetValue(machineKey,
                                    out BatchUpdateMachineRow machineRow))
                                machineStats[machineKey] = machineRow =
                                    new BatchUpdateMachineRow(machineKey);
                            machineRow.Frames++;
                            machineRow.CountCircuit(
                                UNCAD.Core.Fill.CircuitIdentityKey.Of(plan.Machine),
                                plan.Machine.CircuitName);
                            machineRow.TableRows += filled;
                            machineRow.AttributeValues += frame.Values + device.Values
                                + ruanguan.Values + frameInfo.Values + upstreamInfo.Values
                                + upstreamState.Values + upstreamAxis.Values
                                + downstreamAxis.Values;
                            foreach (string note in plan.Notes) machineRow.AddNote(note);
                            if (plan.ReserveIssue != null)
                                machineRow.ReserveIssues.Add(plan.ReserveIssue);
                        }
                        }
                        finally { writeProgress.CloseByOwner(); }
                        // 提交前只做 CAD：读表会让 AutoCAD 懒重算，提交前先按固定行高回写一次。
                        foreach (BatchFillUpdatePlan plan in plans)
                            CadTableFillWriter.FixGeneratedRowHeights(transaction,
                                plan.Selection.TableIds, options.StartRow, options.ClearRows);
                        routeAdjustments = FillAnnotationStage.Apply(ctx, transaction,
                            plans.Select(p => (p.Selection, p.RouteInspection)),
                            confirmationWindow.AvoidAnnotations);
                        transaction.Commit();
                    }
                }
                catch (System.Exception ex)
                {
                    // 事务没有提交 → 全部图框自动回滚；BOQ 文件此时还没有 BeginWrite。
                    string rollbackStatus = "所有图框和 BOQ 修改均已回滚。";
                    string rollbackDetail = null;
                    try { outputBatch.Rollback(); }
                    catch (System.Exception rollbackError)
                    {
                        rollbackStatus = "所有图框修改均已回滚；BOQ 文件未开始写入。";
                        rollbackDetail = "回滚异常=" + rollbackError.Message;
                        Log.Error("U1U batch rollback failed (CAD already rolled back)",
                            rollbackError);
                    }
                    Log.Error("U1U batch write failed", ex);
                    ctx.Write("\n[U1U] 批量写入失败；" + rollbackStatus + " " + ex.Message);
                    MessageBox.Show(Owner(), "批量写入失败；" + rollbackStatus
                        + "\r\n\r\n" + ex.Message,
                        "U1U", MessageBoxButtons.OK, MessageBoxIcon.Error);
                    // #34：CAD 回滚 + BOQ 未写不是成功，先落 FAILED。
                    ctx.Operation?.Fail(CrossResourceOutcomeText.Detail(
                        CadBoqOutcome.CadNotCommittedBoqUntouched, coverage.LogDetail,
                        BatchBoqTargets(automaticExcelPath, boqPlans), rollbackDetail), ex);
                    return false;
                }
                perfWrite = perfPhase.ElapsedMilliseconds;

                // CAD 已提交：按 docs/DEVELOPMENT.md 的顺序，现在才读真实 CAD 结果并写 BOQ。
                // 这一段失败不再回滚图纸，只回滚本批 BOQ 文件。按完整、缺回路或空清单分别给出重试指引。
                // 3.0.0.16：全部机台都缺回路且没有一个强制生成时 boqPlans 为空——
                // 必须像单图路径一样整段跳过（D-044：图纸照常更新、BOQ 跳过是正常
                // 结果）。旧代码照样调 Write，空记录触发“没有可写入 Excel 的图框
                // 记录”异常，弹“BOQ 输出失败请重跑 U1S”的假错误——而 U1S 的回路
                // 硬门禁又会把用户拦住，等于指了条死路。
                perfPhase.Restart();
                if (boqPlans.Count == 0)
                {
                    outputBatch.Complete();
                }
                else
                try
                {
                    AutomaticSubmissionService.ValidateTargetRevisions(
                        automaticExcelRevisions);
                    using (Transaction readTransaction = ctx.Db.TransactionManager.StartTransaction())
                    {
                        automaticExcel = AutomaticSubmissionService.Write(ctx, readTransaction,
                            automaticExcelPath, boqPlans.Select(plan => plan.Selection.SourceIds),
                            outputBatch, pinnedWorkbookRows, forcedSet);
                        readTransaction.Commit();
                    }
                    // 读清单表会触发 AutoCAD 懒重算，提交后必须再按固定行高回写一次。
                    using (Transaction fixTransaction = ctx.Db.TransactionManager.StartTransaction())
                    {
                        foreach (BatchFillUpdatePlan plan in plans)
                            CadTableFillWriter.FixGeneratedRowHeights(fixTransaction,
                                plan.Selection.TableIds, options.StartRow, options.ClearRows);
                        fixTransaction.Commit();
                    }
                    outputBatch.Complete();
                    FillFeature.RecordOutputs(ctx, "BOQ", automaticExcel.FilePath);
                }
                catch (System.Exception ex)
                {
                    CadBoqOutcome outcome = CadBoqOutcome.CadCommittedBoqRestored;
                    string rollbackStatus = "本批 BOQ 文件已恢复为修改前的版本。";
                    string rollbackDetail = null;
                    try { outputBatch.Rollback(); }
                    catch (System.Exception rollbackError)
                    {
                        outcome = CadBoqOutcome.CadCommittedBoqUnsafe;
                        rollbackStatus = "部分 BOQ 文件无法安全恢复，已保留当前文件。";
                        rollbackDetail = "回滚异常=" + rollbackError.Message;
                        Log.Error("图纸已提交，但部分 BOQ 文件回滚不完整。", new AggregateException(
                            "图纸已提交，但部分 BOQ 文件回滚不完整。", ex, rollbackError));
                    }
                    Log.Error("U1U BOQ 输出失败（CAD 已提交）", ex);
                    var failedRows = machineStats.Values.OrderBy(row => row.MachineId,
                        StringComparer.OrdinalIgnoreCase).ToList();
                    string recovery = FillBoqOutputStage.MarkFailedBatch(outcome, automaticExcelPath,
                        failedRows, boqPlans.Select(plan => plan.Machine.MachineId), forcedSet,
                        boqPlans.Where(plan => plan.Rows.Count == 0).Select(plan => plan.Machine.MachineId),
                        unverifiedSet);
                    string message = "图纸已更新，但 BOQ 输出失败。" + rollbackStatus + " "
                        + ex.Message + (rollbackDetail == null ? "" : "。" + rollbackDetail);
                    ctx.Write("\n[U1U] " + message + " " + recovery + " 受影响文件见结果窗。");
                    // #34：CAD 已提交但 BOQ 失败绝不记成功；受影响文件/保留备份/人工路径入操作记录。
                    ctx.Operation?.Fail(CrossResourceOutcomeText.Detail(outcome,
                        coverage.LogDetail, BatchBoqTargets(automaticExcelPath, boqPlans),
                        rollbackDetail, recovery), ex);
                    ModalWindowHost.Show(new BatchUpdateResultWindow(failedRows, plans.Count,
                        tableRows, frameBlocks, attributeValues, 0, 0, automaticExcelPath,
                        message, recovery)
                    {
                        LocateRequested = handle => BatchReserveReminderStage.TryLocate(ctx, plans, handle)
                    });
                    return false;
                }
                }

                SelectionService.ClearPickFirst(ctx);
                perfBoq = perfPhase.ElapsedMilliseconds;
                perfTotal.Stop();
                Log.Info("[PERF] U1U total=" + perfTotal.ElapsedMilliseconds + "ms"
                    + " preflight=" + perfPreflight + "ms"
                    + " gui+plan=" + (perfTotal.ElapsedMilliseconds - perfPreflight
                        - perfWrite - perfBoq) + "ms"
                    + " write=" + perfWrite + "ms"
                    + " boq=" + perfBoq + "ms"
                    + " frames=" + plans.Count);
                if (xframeMigration.Frames > 0 || xframeMigration.BoqTables > 0
                    || xframeMigration.DrawingInfoTables > 0)
                    ctx.Write("\n[U1U] 图框已升级：" + FrameRegionCollector.CurrentFrameName
                        + " " + xframeMigration.Frames
                        + " 个，BOQ 表替换 " + xframeMigration.BoqTables
                        + " 个，制图信息表替换 " + xframeMigration.DrawingInfoTables + " 个。");
                if (!string.IsNullOrEmpty(routeAdjustments)) ctx.Write("\n[U1U] " + routeAdjustments);
                if (layerGovernorMoved > 0)
                    ctx.Write("\n[U1U] 图层矫正完成：" + layerGovernorMoved
                        + " 个实体已移正到法定图层（U_CABLE/U_TRAY/U_CONDUIT/U_HOSE）。");
                FillRouteInspectionStage.WriteDrawingStyleCorrectionResult(ctx,
                    CommandIds.FillUpdate, correctedCableLabels, correctedTrayRuns,
                    correctedConduitRuns, correctedHoseLabels);
                foreach (BatchFillUpdatePlan plan in plans)
                    foreach (string handle in plan.RouteInspection?.LayerPlan
                        ?.UndeterminableHandles ?? new List<string>())
                        ctx.Write("\n[U1U] 图框 " + plan.Region.Handle + " 实体 " + handle
                            + " 带平行标注元数据但种类无法判定（非 U1Q/U1C/U1B），未移动。");
                if (deviceColorBlocks + upstreamColorBlocks > 0)
                    ctx.Write("\n[U1U] 颜色已校正：设备端 " + deviceColorBlocks
                        + " 个块，上游端 " + upstreamColorBlocks + " 个块。");
                // D-042 交互（2026-11-03）：批量“做了什么/结果如何/文件在哪”在结果窗里看，
                // 命令行只留一行摘要——不再把逐个 BOQ 路径刷进终端。
                List<BatchUpdateMachineRow> resultRows = machineStats.Values
                    .OrderBy(row => row.MachineId, StringComparer.OrdinalIgnoreCase).ToList();
                foreach (BatchUpdateMachineRow row in resultRows)
                {
                    if (coverageSet.Contains(row.MachineId)
                        && forcedSet.Contains(row.MachineId))
                    {
                        // D-048：用户确认强制生成的机台照常出了 BOQ，标注来源。
                        row.BoqStatus = "已强制生成（缺回路）";
                        row.AddNote("BOQ 已强制生成（回路不全，仅含已画回路）；"
                            + "补画后可执行 " + CommandIds.Submit + " 重出完整清单。");
                        row.BoqPath = UNCAD.Core.Submission.BoqWorkbookWriter.ComposeTargetPath(
                            automaticExcelPath, row.MachineId);
                        continue;
                    }
                    if (coverageSet.Contains(row.MachineId))
                    {
                        row.BoqStatus = "跳过（回路不全）";
                        row.AddNote("回路不全：本次只更新图纸、不生成该机 BOQ；全部回路画完后执行 "
                            + CommandIds.Submit + " 生成清单。");
                        continue;
                    }
                    if (unverifiedSet.Contains(row.MachineId))
                    {
                        row.BoqStatus = "跳过（未校验）";
                        row.AddNote("整机回路校验未完成（" + coverage.StateLabel
                            + "）：本次只更新图纸、不生成该机 BOQ；请检查/刷新机台数据后重跑 "
                            + CommandIds.FillUpdate + " 或执行 " + CommandIds.Submit + "。");
                        continue;
                    }
                    row.BoqStatus = "已生成";
                    row.AddNote(coverage.State == CircuitCoverageState.DisabledBySetting
                        ? "整机回路校验：未校验（已关闭整机回路校验）。"
                        : "整机回路校验：已通过。");
                    row.BoqPath = UNCAD.Core.Submission.BoqWorkbookWriter.ComposeTargetPath(
                        automaticExcelPath, row.MachineId);
                }
                ctx.Write("\n[U1U] 批量完成：图框 " + plans.Count + " 个 / 机台 "
                    + resultRows.Count + " 台，表格 " + tableRows + " 行、块 " + frameBlocks
                    + " 个共更新 " + attributeValues + " 项属性"
                    + "；明细见结果窗。"
                    + (coverageFailed.Count + unverifiedCount > 0
                        ? " 有 " + (coverageFailed.Count + unverifiedCount)
                            + " 台未通过或未完成整机回路校验（其中 "
                            + forcedSet.Count + " 台按确认强制生成了 BOQ）。" : ""));
                // #34：只有走到这里才是"CAD 已提交且 BOQ 已写入（或按规则全部/部分跳过）"；
                // 缺回路跳过是 D-044 正常业务结果；读取失败/未知机台导致的跳过是未校验
                // 失败（不得记成功）；覆盖状态与提交边界随操作记录落盘。
                CadBoqOutcome finalOutcome;
                if (unverifiedCount > 0)
                    finalOutcome = CadBoqOutcome.CadCommittedBoqUnverified;
                else if (boqPlans.Count == 0)
                    finalOutcome = CadBoqOutcome.CadCommittedBoqSkipped;
                else
                    finalOutcome = CadBoqOutcome.CadCommittedBoqWritten;
                int skippedBoq = coverageFailed.Count - forcedSet.Count + unverifiedCount;
                // 同机台多张图框共用一份 BOQ，记录按目标机台数统计。
                var writtenTargets = BatchBoqTargets(automaticExcelPath, boqPlans);
                string skipNote = skippedBoq > 0
                    ? "BOQ结果=已写入 " + writtenTargets.Count + " 台，跳过 " + skippedBoq
                        + " 台（缺回路/未校验，见结果窗）" : null;
                string finalDetail = CrossResourceOutcomeText.Detail(finalOutcome,
                    coverage.LogDetail, writtenTargets, skipNote);
                if (finalOutcome == CadBoqOutcome.CadCommittedBoqUnverified)
                    ctx.Operation?.Fail(finalDetail);
                else
                    ctx.Operation?.Complete(finalDetail);
                var resultWindow = new BatchUpdateResultWindow(resultRows, plans.Count,
                    tableRows, frameBlocks, attributeValues,
                    FillBoqOutputStage.CreatedFileCount(writtenTargets, automaticExcel?.ReplacedCount ?? 0),
                    automaticExcel?.ReplacedCount ?? 0,
                    automaticExcelPath)
                {
                    LocateRequested = handle => BatchReserveReminderStage.TryLocate(ctx, plans, handle)
                };
                UNCAD.UI.ModalWindowHost.Show(resultWindow);
                return finalOutcome != CadBoqOutcome.CadCommittedBoqUnverified;
            }
        }

        // 进入非模态评审前，CommandBase 会给尚无终态的操作补记成功。
        internal static void RecordPreflightIssues(OperationLogScope operation, string stage,
            IReadOnlyList<string> errors)
        {
            if (errors == null || errors.Count == 0) return;
            operation?.Fail("U1U 批量" + stage + "失败，图纸与清单均未修改：" + string.Join("；", errors.Take(5)));
        }

        // 调用前已排除真实预检错误。剩余计划仍需全部经过正常的整机核对和批量确认。
        internal static bool HasResolvedPlans(OperationLogScope operation, int planCount,
            IReadOnlyList<string> skippedHandles)
        {
            if (planCount > 0) return true;
            if (skippedHandles.Count > 0)
                operation?.Cancel("已取消同名回路选择，图纸与清单均未修改。跳过图框 "
                    + string.Join("、", skippedHandles.Take(5)));
            else
                operation?.Fail("批量预检未生成可用计划，图纸与清单均未修改。");
            return false;
        }

        /// <summary>本批 BOQ 目标文件（仅拼路径）：失败/成功操作记录点名受影响文件用。</summary>
        private static IReadOnlyList<string> BatchBoqTargets(string outputRoot,
            IEnumerable<BatchFillUpdatePlan> plans)
            => string.IsNullOrWhiteSpace(outputRoot)
                ? (IReadOnlyList<string>)Array.Empty<string>()
                : UNCAD.Core.Submission.BoqWorkbookWriter.ComposeTargetPaths(outputRoot,
                    (plans ?? Enumerable.Empty<BatchFillUpdatePlan>())
                        .Select(plan => plan.Machine.MachineId));

        /// <summary>批量写入时的界面刷新：事务内的改动必须先进图形队列再刷屏，
        /// 否则 UpdateScreen 看不到未提交的修改——大批量时表现为“屏幕死了、
        /// 最后一次性蹦完”。进度文字由 ProgressWindow 展示，命令行不再逐步输出。</summary>
        private static void FlushProgress(CadContext ctx)
        {
            try
            {
                ctx.Db.TransactionManager.QueueForGraphicsFlush();
                ctx.Ed.UpdateScreen();
            }
            catch (System.Exception ex)
            {
                // 进度刷新绝不影响真正的写入。
                Log.Warn("U1U 进度刷新失败: " + ex.Message);
            }
        }

        private static WindowWrapper Owner()
            => new WindowWrapper(AcApplication.MainWindow == null
                ? IntPtr.Zero : AcApplication.MainWindow.Handle);

        private static string PromptValue(string value)
            => string.IsNullOrWhiteSpace(value) ? "（空）" : value.Trim();
    }
}
