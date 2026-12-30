using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Core.Contracts;
using UNCAD.Core.Dwg;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.Report;
using UNCAD.Core.Submission;
using UNCAD.Core.Text;
using UNCAD.Cad.Frame;
using UNCAD.Cad.QuickLine;
using UNCAD.Infra;
using UNCAD.UI;

namespace UNCAD.Features.XLayout
{
    /// <summary>Arranges selected legacy/xframe blocks by machine and shows circuit totals.</summary>
    [Feature("xlayout", "图框自动排版", Commands = CommandIds.XLayoutFeatureCommands,
        Description = "按机台ID将图框分行排版，并统计每个机台的回路数量")]
    public sealed class XLayoutFeature : CommandBase
    {
        [CommandMethod(CommandIds.XLayout, CommandFlags.UsePickSet)]
        public void ArrangeFrames() => Run();

        // Keep one fixed left column for every row; text grows right without alignment recalculation.
        // D-057：标签字高/离框距离与图框间距改为 U1SET「图框与排版」可配
        //（XLayoutRuntimeOptions），默认值即旧常量 25000 / 300000。
        private const short MachineCompleteColorIndex = 3;
        private const short MachineWarningColorIndex = 2;
        private const short MachineMissingColorIndex = 1;

        private static Core.Dwg.XLayoutArrangeMode LoadArrangeMode()
        {
            Core.Dwg.XLayoutArrangeModes.TryParseValue(
                Settings.Get(ConfigKeys.XLayoutArrangeMode, ""),
                out Core.Dwg.XLayoutArrangeMode mode);
            return mode;
        }

        // 只在明显变慢时输出一行 [PERF]；用户交互/对话框时间不计入。
        private const long PerfThresholdMilliseconds = 500;

        protected override void Execute(CadContext ctx)
        {
            try
            {
                ExecuteLayout(ctx);
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
                when (ex.ErrorStatus == ErrorStatus.UserBreak)
            {
                throw;
            }
            catch (System.Exception ex)
            {
                ReportException(ctx, ex);
            }
        }

        private void ExecuteLayout(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.XLayout);
            // D-057：排版参数一次快照（间距/标签字高/标签距离/黄框开关）。
            XLayoutRuntimeOptions layout = XLayoutSettings.Current();
            ObjectId[] selected = SelectionService.PickFirstOrPrompt(ctx,
                "\n请框选或点选需要排版的图框（" + FrameRegionCollector.SupportedFrameDescription + "）: ",
                new TypedValue(0, "INSERT"));
            if (selected == null || selected.Length == 0)
            {
                ctx.Operation?.Cancel("未选择图框");
                Log.Info("[XLAYOUT] cancelled: no frames selected");
                return;
            }

            var phaseWatch = Stopwatch.StartNew();
            FrameRegionCollection regions = FrameRegionCollector.CollectForLayoutSafe(ctx, selected);
            long collectMilliseconds = phaseWatch.ElapsedMilliseconds;
            if (regions.Errors.Count > 0)
            {
                ReportFailure(ctx, "图框识别失败",
                    XLayoutDiagnostics.FormatFailures(regions.Errors));
                return;
            }
            if (regions.Groups.Count == 0)
            {
                ReportFailure(ctx, "未找到有效图框",
                    "所选对象不包含受支持的图框（"
                        + FrameRegionCollector.SupportedFrameDescription + "）。");
                return;
            }

            phaseWatch.Restart();
            var items = new List<XLayoutFrameItem>();
            var groupsByItem = new Dictionary<XLayoutFrameItem, FrameRegionGroup>();
            var summaries = new Dictionary<string, XLayoutMachineSummary>(
                IdentityTextNormalizer.Comparer);
            var identityErrors = new List<string>();
            FrameRegionGroup firstIdentityError = null;
            int index = 0;
            var identityProgress = new ProgressWindow("XLAYOUT 读取机台身份");
            int identityStep = Math.Max(1, regions.Groups.Count / 100);
            try
            {
            using (Transaction readTransaction = ctx.Db.TransactionManager.StartTransaction())
            {
                var definitions = new CadBlockDefinitionReader(readTransaction);
                foreach (FrameRegionGroup group in regions.Groups)
                {
                    index++;
                    if (index % identityStep == 0 || index == regions.Groups.Count)
                        identityProgress.Update("识别图框机台身份", index, regions.Groups.Count);
                    ExistingFillIdentity identity;
                    try
                    {
                        // D-045 修订（2026-11-22）：布局身份只读图框自身属性，
                        // 设备块 DEVICENAME 不参与——全图/单机选择必须读出同一身份。
                        identity = FrameIdentityReader.ReadLayoutIdentity(readTransaction,
                            group, definitions);
                    }
                    catch (System.Exception ex)
                    {
                        string error = DescribeFrameIdentityFailure(group, index,
                            regions.Groups.Count, ex.Message);
                        identityErrors.Add(error);
                        Log.Error("[XLAYOUT] 图框身份读取异常：" + error, ex);
                        if (firstIdentityError == null) firstIdentityError = group;
                        continue;
                    }
                    string machineId = (identity.MachineId ?? "").Trim();
                    if (machineId.Length == 0)
                    {
                        string error = DescribeFrameIdentityFailure(group, index,
                            regions.Groups.Count, "缺少机台ID。");
                        identityErrors.Add(error);
                        if (firstIdentityError == null) firstIdentityError = group;
                        continue;
                    }
                    string deviceName = (identity.DeviceName ?? "").Trim();
                    // D-057：图框带回上游编号与回路身份键（frameinfo_json 明文），
                    // 同机台同名回路靠它们区分；老图框两者为空。
                    var item = new XLayoutFrameItem(machineId, deviceName, group.Boundary,
                        group.Handle, identity.UpstreamId ?? "", identity.CircuitKey ?? "");
                    items.Add(item);
                    groupsByItem[item] = group;
                    if (!summaries.TryGetValue(machineId, out XLayoutMachineSummary summary))
                    {
                        summary = new XLayoutMachineSummary(machineId);
                        summaries.Add(machineId, summary);
                    }
                    summary.CircuitCount++;
                }
                readTransaction.Commit();
            }
            }
            finally { identityProgress.CloseByOwner(); }

            long identityMilliseconds = phaseWatch.ElapsedMilliseconds;
            if (identityErrors.Count > 0)
            {
                if (firstIdentityError?.Boundary != null)
                {
                    Point3d center = new Point3d(
                        (firstIdentityError.Boundary.MinX + firstIdentityError.Boundary.MaxX) / 2d,
                        (firstIdentityError.Boundary.MinY + firstIdentityError.Boundary.MaxY) / 2d,
                        0d);
                    try
                    {
                        QuickLineCadService.TryCenterView(ctx, center);
                    }
                    catch (System.Exception ex)
                    {
                        Log.Error("[XLAYOUT] 无法定位到首个异常图框。", ex);
                    }
                }
                ReportFailure(ctx, "发现 " + identityErrors.Count
                    + " 个图框身份异常，未执行排版",
                    XLayoutDiagnostics.FormatFailures(identityErrors));
                return;
            }

            phaseWatch.Restart();
            // D-057：台账快照一次读取（基准/行序/上游/区域共用）；回路状态走
            // 统一配对内核——同名回路按身份键区分，不再按回路名判重/塌缩。
            XLayoutWorkbookContext workbook = XLayoutWorkbookContext.Load(
                items.Select(item => item.MachineId));
            long prepareMilliseconds = phaseWatch.ElapsedMilliseconds;
            // 选择窗的预勾选/警示上下文用初始选中集（旧行为）；最终参与集的
            // 警告句柄/标签/统计在勾选确认后重新评估（XL-005）。
            Dictionary<string, XLayoutMachineSummary> initialSummaries =
                XLayoutCircuitStatus.Evaluate(items, workbook, null);
            Core.Dwg.XLayoutArrangeContext arrangeContext = XLayoutCircuitStatus
                .BuildArrangeContext(workbook, initialSummaries);

            // 排版前让用户挑选机台/回路：树形勾选 + 关键词筛选（空格/逗号分隔，AND）。
            // #46：搜索只过滤列表显示，用户显式勾选的回路参与重排（与当前搜索无关）。
            IReadOnlyList<XLayoutFrameItem> arrangedItems = items;
            XLayoutArrangeMode arrangeMode = LoadArrangeMode();
            // D-055：导入的机台/回路清单（选择窗「导入清单…」按钮；单框路径
            // 不开选择窗，清单为 null，结果导出退化为全部参与图框为纲）。
            XLayoutFilterList importedFilter = null;
            if (items.Count > 1)
            {
                // 3.0 WPF 窗体（D-038）：确认与否用 Confirmed 表达，取消/关闭/Esc 一律 false。
                // 3.2.0.10：带上台账区域（U_区域）→ 选择窗可按区域筛选（现场：
                // 手拼 AMHS 机台清单防不住同号/近名混入，区域才是可靠口径）。
                // XL-007：带上台账对照（上游解析/清单预勾选与排列、报表同口径）。
                var selector = new XLayoutSelectionWindow(items, arrangeMode,
                    workbook.Available && workbook.RegionByMachine.Count > 0
                        ? workbook.RegionByMachine : null, arrangeContext);
                selector.ImportListRequested = ImportFilterList;
                UNCAD.UI.ModalWindowHost.Show(selector);
                if (!selector.Confirmed)
                {
                    SelectionService.ClearPickFirst(ctx);
                    ctx.Operation?.Cancel("用户取消机台/回路选择");
                    Log.Info("[XLAYOUT] cancelled in machine/circuit selection");
                    return;
                }
                arrangedItems = selector.SelectedItems;
                importedFilter = selector.ImportedFilter;
                arrangeMode = selector.ArrangeMode;
            }
            if (arrangedItems.Count == 0)
            {
                SelectionService.ClearPickFirst(ctx);
                ctx.Operation?.Cancel("没有选择参与排版的回路");
                Log.Info("[XLAYOUT] cancelled: no circuits selected for arrangement");
                return;
            }
            // 就绪度、提示框、标签和统计窗统一取最终参与集。排除原件或副本后重新配对。
            phaseWatch.Restart();
            var warningHandles = new Dictionary<string, XLayoutMarkerKind>(
                StringComparer.OrdinalIgnoreCase);
            Dictionary<string, XLayoutMachineSummary> arrangedSummaries =
                XLayoutCircuitStatus.Evaluate(arrangedItems, workbook, warningHandles);
            arrangeContext = XLayoutCircuitStatus.BuildArrangeContext(workbook,
                arrangedSummaries);
            RegisterParticipants(ctx.Operation, arrangedItems, arrangeContext);
            prepareMilliseconds += phaseWatch.ElapsedMilliseconds;
            phaseWatch.Restart();
            IReadOnlyList<XLayoutPlacement> placements = XLayoutLayout.Arrange(
                arrangedItems, arrangeContext, arrangeMode, layout.Spacing);
            long arrangeMilliseconds = phaseWatch.ElapsedMilliseconds;

            // XL-002：事务前算好移动计划与静止图框碰撞预检。静止图框 = 未选中
            // 图框 + 已选中但最终未参与排版的图框；参与移动的图框之间做合法
            // 目标交换不判碰撞。碰撞时可重新选点或取消，绝不写入一半。
            List<XLayoutStationaryFrame> stationaryFrames = BuildStationaryFrames(
                regions, items, arrangedItems, groupsByItem);
            var sourceElevations = new Dictionary<string, double>(
                StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<XLayoutFrameItem, FrameRegionGroup> pair in groupsByItem)
            {
                string handle = pair.Key?.Handle ?? "";
                if (handle.Length == 0) continue;
                sourceElevations[handle] = pair.Value?.Elevation ?? 0d;
            }

            XLayoutMovePlan movePlan;
            Point3d layoutOrigin;
            while (true)
            {
                if (!TryGetLayoutOrigin(ctx, out layoutOrigin))
                {
                    SelectionService.ClearPickFirst(ctx);
                    ctx.Operation?.Cancel("用户取消位置选择");
                    Log.Info("[XLAYOUT] cancelled while selecting layout origin");
                    return;
                }
                movePlan = XLayoutMovePlan.Build(placements, layoutOrigin.X,
                    layoutOrigin.Y, layoutOrigin.Z, stationaryFrames, sourceElevations);
                if (!movePlan.HasCollisions) break;
                string collisionReport = XLayoutSafetyDiagnostics.FormatCollisionReport(
                    movePlan.Collisions);
                Log.Error("[XLAYOUT] 目标位置碰撞，未写入图形："
                    + collisionReport.Replace("\r\n", " | ").Replace("\n", " | "));
                ShowFailureWindow("XLAYOUT 目标位置冲突（未写入图形）",
                    collisionReport + Environment.NewLine
                    + "请重新指定排版原点，或取消本次排版。");
                if (!PromptRetryAfterCollision(ctx, movePlan.Collisions.Count))
                {
                    SelectionService.ClearPickFirst(ctx);
                    ctx.Operation?.Cancel("目标位置冲突，用户取消排版");
                    Log.Info("[XLAYOUT] cancelled: target collision, user cancelled");
                    return;
                }
            }

            phaseWatch.Restart();
            long commitMilliseconds = 0;
            int skippedInPlace = 0;
            XLayoutManagedWriter.WriteResult writeResult = null;
            bool committed = false;
            try
            {
                using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
                {
                    // 千/万级图框：进度窗 + 边写边刷，替代“无响应到最后一次性蹦完”。
                    var progress = new ProgressWindow("XLAYOUT 排版写入");
                    progress.Show();
                    int progressStep = Math.Max(1, placements.Count / 100);
                    int lastProgress = 0;
                    try
                    {
                        writeResult = XLayoutManagedWriter.Apply(ctx, transaction,
                            movePlan, EntityGroupsByHandle(groupsByItem),
                            row => RowLabelColor(arrangedSummaries, row),
                            layout, warningHandles,
                            onProgress: (movedFrames, total, skipped) =>
                            {
                                skippedInPlace = skipped;
                                if (movedFrames != lastProgress
                                    && (movedFrames % progressStep == 0
                                        || movedFrames == total))
                                {
                                    lastProgress = movedFrames;
                                    progress.Update("排版写入图框（已跳过 "
                                        + skippedInPlace + " 个在位图框）",
                                        movedFrames, total);
                                }
                                // 大批量时边写边刷：定期冲刷图形，替代“憋在
                                // 事务里 30 秒无响应、最后一次性蹦完”。
                                if (movedFrames % 50 == 0)
                                {
                                    ctx.Db.TransactionManager.QueueForGraphicsFlush();
                                    Autodesk.AutoCAD.ApplicationServices.Application
                                        .DocumentManager.MdiActiveDocument.Editor
                                        .UpdateScreen();
                                }
                            });
                        skippedInPlace = writeResult.SkippedInPlace;
                        // 提交段（AutoCAD 统一重生成被移动实体 + 写撤销记录）才是
                        // 真正的重活：1537 框实测约 50s 全在 Commit。进度窗转不
                        // 确定态罩住它，不再“进度条飞完后死画面”。
                        progress.SetIndeterminate("提交变更：AutoCAD 正在重生成 "
                            + writeResult.MovedFrames + " 个图框（大图可能需要几十秒）…");
                        var commitWatch = System.Diagnostics.Stopwatch.StartNew();
                        transaction.Commit();
                        commitWatch.Stop();
                        commitMilliseconds = commitWatch.ElapsedMilliseconds;
                        committed = true;
                        ctx.Operation?.Transaction(OperationTransactionResult.Committed);
                    }
                    finally
                    {
                        progress.CloseByOwner();
                    }
                }
            }
            catch (System.Exception ex) when (committed)
            {
                // 提交后才抛出的异常（如进度窗收尾失败）：图形已落库，不得报成
                // “执行失败”，也不得诱导重试重复移动（移动计划本身幂等）。
                ReportPostCommitFailure(ctx, ex);
                return;
            }
            long writeMilliseconds = phaseWatch.ElapsedMilliseconds;
            long perfTotal = collectMilliseconds + identityMilliseconds
                + prepareMilliseconds + arrangeMilliseconds + writeMilliseconds;
            try
            {
                // 选择窗确认后仍可能取消基点或碰撞重选。只有已提交的排版才记住选择。
                if (items.Count > 1)
                {
                    try { Settings.Set(ConfigKeys.XLayoutArrangeMode, XLayoutArrangeModes.Value(arrangeMode)); }
                    catch (System.Exception ex)
                    {
                        writeResult.Notes.Add("排版已提交，无法记住排列方案：" + ex.Message);
                    }
                }
                if (perfTotal >= PerfThresholdMilliseconds)
                {
                    Log.Info("[PERF] XLAYOUT total=" + perfTotal + "ms"
                        + " collect=" + collectMilliseconds + "ms"
                        + " identity=" + identityMilliseconds + "ms"
                        + " prepare=" + prepareMilliseconds + "ms"
                        + " arrange=" + arrangeMilliseconds + "ms"
                        + " write=" + writeMilliseconds + "ms"
                        + " commit=" + commitMilliseconds + "ms"
                        + " frames=" + regions.SelectedFrameCount
                        + " machines=" + summaries.Count
                        + " arranged=" + arrangedItems.Count);
                }

                // 清隐式选集失败不应把已提交的排版误报成后处理失败；基类 finally 还会再清一次。
                try { SelectionService.ClearPickFirst(ctx); }
                catch (System.Exception ex) { Log.Warn("[XLAYOUT] 清除隐式选集失败：" + ex.Message); }
                var arrangedHandleSet = new HashSet<string>(
                    arrangedItems.Select(item => item.Handle ?? ""),
                    StringComparer.OrdinalIgnoreCase);
                List<XLayoutOwnershipIssue> ownershipIssues =
                    ActiveOwnershipIssues(regions.OwnershipIssues, arrangedHandleSet);
                string ownershipNote = XLayoutSafetyDiagnostics.FormatOwnershipSummary(
                    ownershipIssues);
                foreach (XLayoutOwnershipIssue issue in ownershipIssues)
                    Log.Warn("[XLAYOUT] " + issue.Message);
                foreach (string note in writeResult.Notes)
                    Log.Warn("[XLAYOUT] " + note);
                string writerNote = writeResult.Notes.Count > 0
                    ? string.Join("；", writeResult.Notes) : "";
                string scopeNote = "全图共 " + regions.TotalFrameCount + " 个图框，初始选中 "
                    + items.Count + " 个，本次参与 " + arrangedItems.Count + " 个"
                    + (writeResult.ColumnLabels > 0 ? "，XY 排列 "
                        + placements.Select(p => p.RowIndex).Distinct().Count() + " 行 × "
                        + writeResult.ColumnLabels + " 列" : "")
                    + (writerNote.Length > 0 ? "；" + writerNote : "")
                    + (ownershipNote.Length > 0 ? "；" + ownershipNote : "") + "。";
                Log.Info("[XLAYOUT] 排版完成：" + scopeNote + "原位跳过 "
                    + skippedInPlace + " 个；托管标签新建 " + writeResult.RowLabelsCreated
                    + " / 更新 " + writeResult.RowLabelsUpdated + " / 复用 "
                    + writeResult.RowLabelsReused + " / 原位保留 " + writeResult.RowLabelsPreserved
                    + " / 清理 " + writeResult.RowLabelsErased
                    + "，上游列头 " + writeResult.ColumnLabels + " / 清理 " + writeResult.ColumnLabelsErased
                    + "；清理旧提示线 " + writeResult.MarkersErased + " 条，重画提示框 "
                    + writeResult.MarkersDrawn + " 个（黄 " + writeResult.DuplicateMarkers
                    + "、红 " + writeResult.ConflictMarkers + "、橙 "
                    + writeResult.PendingMarkers + "）。");
                // 统计窗展示所有非完整机台，文件日志保留逐机台诊断。
                foreach (XLayoutMachineSummary summary in arrangedSummaries.Values
                    .Where(item => !item.IsComplete))
                {
                    Log.Info("[XLAYOUT] 机台 " + summary.MachineId + "：应有 "
                        + summary.ExpectedCircuitCount + " 回路，本次参与 "
                        + summary.CircuitCount + " 框，"
                        + summary.StatusText
                        + (summary.DetailText.Length > 0
                            ? "（" + summary.DetailText + "）" : ""));
                }

                // 3.0 WPF 窗体（D-038）：统计窗 + 结果导出（D-055：导入清单时以
                // 清单为纲逐条给出执行/业务完整性；未导入时导出全部参与图框）。
                // XL-007/XL-008/XL-009：带上与排列/筛选共用的台账对照；范围默认
                // = 本次初选图框（allItems 不是全图）。
                // XL-010：全空间安全采集器给出全图受支持图框总数；未读全图身份
                // （FullDrawingItems=null），报表只报“不在本次范围”，不判“图纸不存在”。
                XLayoutResultReport resultReport = XLayoutResultReport.Build(
                    importedFilter, items, arrangedItems, arrangedSummaries,
                    workbook.Available ? workbook.RowsInOrder : null,
                    arrangeContext: arrangeContext,
                    scope: new XLayoutReportScope(items.Count, regions.TotalFrameCount,
                        null));
                // D-057：统计窗“定位图框”用的最终位置（排版原点 + 平移量，含原位
                // 跳过的图框）。只平移视图，不改图形。
                var frameCenters = new Dictionary<string, Point3d>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (XLayoutPlacement placement in placements)
                {
                    FrameRectangle boundary = placement.Item.Boundary;
                    frameCenters[placement.Item.Handle ?? ""] = new Point3d(
                        (boundary.MinX + boundary.MaxX) / 2d + placement.TranslationX
                            + layoutOrigin.X,
                        (boundary.MinY + boundary.MaxY) / 2d + placement.TranslationY
                            + layoutOrigin.Y,
                        layoutOrigin.Z);
                }
                var summaryWindow = new XLayoutSummaryWindow(
                    arrangedSummaries.Values.ToList(), arrangedItems.Count,
                    skippedInPlace, scopeNote, layout.WarningMarker);
                summaryWindow.ExportRequested = () => ExportResultReport(ctx, resultReport);
                summaryWindow.LocateRequested = handle =>
                {
                    try
                    {
                        return frameCenters.TryGetValue(handle ?? "", out Point3d center)
                            && QuickLineCadService.TryCenterView(ctx, center);
                    }
                    catch (System.Exception ex)
                    {
                        Log.Error("[XLAYOUT] 定位图框失败（排版已提交，视图未移动）。", ex);
                        return false;
                    }
                };
                UNCAD.UI.ModalWindowHost.Show(summaryWindow);
                if (summaryWindow.ExportFailure != null)
                {
                    const string detail = "排版已提交，Excel 导出失败";
                    Log.Error("[XLAYOUT] " + detail, summaryWindow.ExportFailure);
                    ctx.Operation?.Fail(detail, summaryWindow.ExportFailure);
                }
                else ctx.Operation?.Complete("排版已提交。" + scopeNote);
            }
            catch (System.Exception ex)
            {
                // XL-013：写入/提交成功后的报表、定位、窗口失败属于“已提交，
                // 后处理失败”，不能误报“执行失败”或诱导用户重试重复移动。
                ReportPostCommitFailure(ctx, ex);
            }
        }

        /// <summary>只登记参与项，按排版使用的身份区分同名回路。待确认框单独计数。</summary>
        internal static void RegisterParticipants(OperationLogScope operation,
            IReadOnlyList<XLayoutFrameItem> participants, XLayoutArrangeContext context)
        {
            if (operation == null) return;
            foreach (XLayoutFrameItem item in participants)
            {
                XLayoutUpstreamResolution identity = XLayoutUpstreamResolver.Resolve(context, item);
                if (identity.IsPending || string.IsNullOrWhiteSpace(item.DeviceName))
                    operation.PendingFrame(item.MachineId, item.Handle);
                else
                    operation.Machine(item.MachineId, item.DeviceName, identity.Upstream);
            }
        }

        /// <summary>
        /// 选择窗「导入清单…」回调（D-055）：文件对话框 + Core 解析都在 Features
        /// （UI 不读文件）。用户关掉对话框 = Cancelled（窗口静默）。
        /// </summary>
        private static XLayoutFilterImportResult ImportFilterList()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = "选择机台/回路清单（Excel 或 CSV：机台ID 必需，回路名称可选）",
                Filter = "机台/回路清单 (*.xlsx;*.csv;*.txt)|*.xlsx;*.csv;*.txt"
                    + "|Excel 工作簿 (*.xlsx)|*.xlsx|CSV 文本 (*.csv;*.txt)|*.csv;*.txt"
            };
            if (dialog.ShowDialog() != true)
                return new XLayoutFilterImportResult(null, "");
            if (!XLayoutFilterListReader.TryRead(dialog.FileName,
                    out XLayoutFilterList list, out string error))
            {
                Log.Error("[XLAYOUT] 清单解析失败：" + error);
                return new XLayoutFilterImportResult(null, error);
            }
            Log.Info("[XLAYOUT] 已导入清单 " + dialog.FileName + "："
                + list.Entries.Count + " 条。");
            return new XLayoutFilterImportResult(list, "");
        }

        /// <summary>结果报表路径（XSTS 同款 D-035 口径：直接放输出根目录 + 时间戳）。</summary>
        internal static string ResolveResultOutputFile(string root, DateTime now)
        {
            return Path.Combine(root, "UNCAD_XLAYOUT_"
                + now.ToString("yyyyMMdd_HHmmss_fff") + ".xlsx");
        }

        /// <summary>
        /// 写出结果报表（D-055）：目录创建 + 默认根写回 + 写占用预检 + Core 原子写。
        /// 失败抛出带中文原因的异常（由结果窗显示），不影响已完成的排版。
        /// </summary>
        private string ExportResultReport(CadContext ctx, XLayoutResultReport report)
        {
            string configuredRoot = Settings.Get(ConfigKeys.SubmitFolder, "").Trim();
            string root = OutputLayout.NormalizeRoot(configuredRoot);
            Directory.CreateDirectory(root);
            if (!string.Equals(configuredRoot, root, StringComparison.OrdinalIgnoreCase))
                Settings.Set(ConfigKeys.SubmitFolder, root);
            string path = ResolveResultOutputFile(root, DateTime.Now);
            OutputLayout.ValidateNotLocked(new[] { path });
            // 时间戳报告只新建，不能覆盖预检后新出现的同名文件。
            XLayoutResultExcelReporter.WriteToFile(report, path, requireNew: true);
            ctx.Operation?.Output("XLAYOUT结果", path);
            Log.Info("[XLAYOUT] 结果已导出：" + path);
            return path;
        }

        private static void ReportFailure(CadContext ctx, string heading, string details)
        {
            string report = heading + Environment.NewLine
                + (details ?? "未提供诊断详情。");
            ctx.Operation?.Fail(report);
            Log.Error("[XLAYOUT] " + report
                .Replace("\r\n", " | ").Replace("\n", " | "));
            ShowFailureWindow(heading, report);
        }

        private static void ReportException(CadContext ctx, System.Exception ex)
        {
            ctx.Operation?.Fail("XLAYOUT 执行失败", ex);
            Log.Error("[XLAYOUT] 执行失败。", ex);
            ShowFailureWindow("XLAYOUT 执行失败",
                ex?.ToString() ?? "未提供异常详情。");
        }

        /// <summary>
        /// XL-013：事务提交后（报表构建/定位/统计窗/窗口收尾）的异常必须报成
        /// “已提交，后处理失败”——图纸已经改了，不能误报“执行失败”，也要明确
        /// 告诉用户重跑 XLAYOUT 不会重复移动（移动计划按绝对目标计算，幂等）。
        /// </summary>
        private static void ReportPostCommitFailure(CadContext ctx, System.Exception ex)
        {
            const string heading = XLayoutSafetyDiagnostics.PostCommitFailureHeading;
            string detail = XLayoutSafetyDiagnostics.DescribePostCommitFailure(ex);
            ctx.Operation?.Fail("排版已提交，后处理失败", ex);
            Log.Error("[XLAYOUT] 排版已提交，后处理失败（图形已写入；重跑不会重复移动）。", ex);
            ShowFailureWindow(heading, detail);
        }

        private static void ShowFailureWindow(string heading, string details)
        {
            try
            {
                UNCAD.UI.ModalWindowHost.Show(
                    new XLayoutFailureWindow(heading, details));
            }
            catch (System.Exception ex)
            {
                Log.Error("[XLAYOUT] 无法显示诊断窗口。", ex);
                try
                {
                    System.Windows.MessageBox.Show(details, heading,
                        System.Windows.MessageBoxButton.OK,
                        System.Windows.MessageBoxImage.Error);
                }
                catch { }
            }
        }

        /// <summary>
        /// 行首标签颜色：绿=完整无异常；黄=重复、待确认或未知；红=缺回路
        /// （现场口径 2026-11-02）。取整行**最差**的机台——上游模式一行跨多台
        /// 机台，只看某一台会把缺回路的机台染成绿。
        /// </summary>
        internal static short RowLabelColor(
            IDictionary<string, XLayoutMachineSummary> summaries,
            IEnumerable<XLayoutPlacement> row)
        {
            XLayoutLabelStatus worst = XLayoutLabelStatus.Complete;
            foreach (XLayoutPlacement placement in row ?? Enumerable.Empty<XLayoutPlacement>())
            {
                if (summaries != null && summaries.TryGetValue(
                        placement.Item.MachineId ?? "",
                        out XLayoutMachineSummary summary)
                    && (int)summary.LabelStatus > (int)worst)
                    worst = summary.LabelStatus;
            }
            switch (worst)
            {
                case XLayoutLabelStatus.Missing: return MachineMissingColorIndex;
                case XLayoutLabelStatus.Warning: return MachineWarningColorIndex;
                default: return MachineCompleteColorIndex;
            }
        }

        internal static string DescribeFrameIdentityFailure(FrameRegionGroup group,
            int index, int total, string reason)
        {
            return XLayoutDiagnostics.DescribeFrameIdentityFailure(group?.Handle,
                group?.Boundary, index, total, group?.EntityIds?.Count ?? 0, reason);
        }

        /// <summary>
        /// 静止图框（目标碰撞预检对象）：未选中图框 + 已选中但最终未参与排版的
        /// 图框。参与移动的图框不在其中——合法目标交换因此不会被预检拦截。
        /// </summary>
        private static List<XLayoutStationaryFrame> BuildStationaryFrames(
            FrameRegionCollection regions,
            IReadOnlyList<XLayoutFrameItem> initialItems,
            IReadOnlyList<XLayoutFrameItem> arrangedItems,
            IDictionary<XLayoutFrameItem, FrameRegionGroup> groupsByItem)
        {
            var arrangedHandles = new HashSet<string>(
                (arrangedItems ?? Array.Empty<XLayoutFrameItem>())
                    .Select(item => item?.Handle ?? ""),
                StringComparer.OrdinalIgnoreCase);
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<XLayoutStationaryFrame>();
            foreach (FrameRegionGroup group in regions?.StationaryFrames
                ?? new List<FrameRegionGroup>())
            {
                if (group?.Boundary == null) continue;
                string handle = group.Handle ?? "";
                if (handle.Length == 0 || !seen.Add(handle)) continue;
                result.Add(new XLayoutStationaryFrame(handle, group.Boundary));
            }
            foreach (XLayoutFrameItem item in initialItems ?? Array.Empty<XLayoutFrameItem>())
            {
                if (item == null) continue;
                string handle = item.Handle ?? "";
                if (handle.Length == 0 || arrangedHandles.Contains(handle)) continue;
                if (!seen.Add(handle)) continue;
                if (groupsByItem == null
                    || !groupsByItem.TryGetValue(item, out FrameRegionGroup group)
                    || group?.Boundary == null) continue;
                result.Add(new XLayoutStationaryFrame(handle, group.Boundary,
                    excludedFromArrangement: true));
            }
            return result;
        }

        private static Dictionary<string, FrameRegionGroup> EntityGroupsByHandle(
            IDictionary<XLayoutFrameItem, FrameRegionGroup> groupsByItem)
        {
            var result = new Dictionary<string, FrameRegionGroup>(
                StringComparer.OrdinalIgnoreCase);
            if (groupsByItem == null) return result;
            foreach (KeyValuePair<XLayoutFrameItem, FrameRegionGroup> pair in groupsByItem)
            {
                string handle = pair.Key?.Handle ?? "";
                if (handle.Length == 0 || pair.Value == null || result.ContainsKey(handle))
                    continue;
                result[handle] = pair.Value;
            }
            return result;
        }

        /// <summary>
        /// 归属诊断只保留与最终参与图框有关的条目：被取消勾选的图框不再参与
        /// 移动，它相关的跨框/歧义提示不再展示；未参与图框自身的预检提醒保留。
        /// </summary>
        private static List<XLayoutOwnershipIssue> ActiveOwnershipIssues(
            IEnumerable<XLayoutOwnershipIssue> issues, ISet<string> arrangedHandles)
        {
            var result = new List<XLayoutOwnershipIssue>();
            foreach (XLayoutOwnershipIssue issue in issues
                ?? Enumerable.Empty<XLayoutOwnershipIssue>())
            {
                if (issue == null) continue;
                if (issue.IsStationaryFrameWarning
                    || issue.FrameHandles.Any(handle => arrangedHandles.Contains(handle)))
                    result.Add(issue);
            }
            return result;
        }

        private static bool PromptRetryAfterCollision(CadContext ctx, int collisionCount)
        {
            var options = new PromptKeywordOptions(
                "\n目标位置与 " + collisionCount + " 个静止图框重叠，未写入图形。"
                + "[重新选点(R)/取消(C)] <取消>: ")
            {
                AllowNone = true
            };
            options.Keywords.Add("R", "R", "重新选点");
            options.Keywords.Add("C", "C", "取消");
            PromptResult result = ctx.Ed.GetKeywords(options);
            return ShouldRetryAfterCollision(result.Status, result.StringResult);
        }

        // GetKeywords 正常选中关键词时返回 OK。仅显式选择 R 才重试，回车和 ESC 均取消。
        internal static bool ShouldRetryAfterCollision(PromptStatus status, string answer)
            => (status == PromptStatus.OK || status == PromptStatus.Keyword)
                && string.Equals(answer, "R", StringComparison.OrdinalIgnoreCase);

        /// <summary>
        /// XL-011 坐标契约：Editor.GetPoint 的返回值是当前 UCS 坐标，图框边界/
        /// 实体坐标/位移矩阵都是 WCS。拾取点先 UCS→WCS 再作为排版原点；
        /// 直接回车仍使用 WCS 原点 (0,0,0)。XY 为 WCS 平面平移，Z 为绝对目标
        /// 标高（原点 WCS Z）。旋转 UCS 下点击同一视觉位置得到同一 WCS 原点。
        /// </summary>
        internal static Point3d ResolveLayoutOrigin(Point3d promptPoint,
            Matrix3d currentUserCoordinateSystem)
            => promptPoint.TransformBy(currentUserCoordinateSystem);

        private static bool TryGetLayoutOrigin(CadContext ctx, out Point3d origin)
        {
            var options = new PromptPointOptions("\n请点击指定排版左上角位置 <原点>: ")
            {
                AllowNone = true
            };
            PromptPointResult result = ctx.Ed.GetPoint(options);
            if (result.Status == PromptStatus.OK)
            {
                // GetPoint 返回当前 UCS 坐标；图框边界与 TransformBy 都是 WCS。
                origin = ResolveLayoutOrigin(result.Value,
                    ctx.Ed.CurrentUserCoordinateSystem);
                return true;
            }
            if (result.Status == PromptStatus.None)
            {
                origin = Point3d.Origin;
                return true;
            }
            origin = Point3d.Origin;
            return false;
        }
    }
}
