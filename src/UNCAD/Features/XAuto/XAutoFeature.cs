using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Contracts;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Infra;

namespace UNCAD.Features.XAuto
{
    /// <summary>
    /// Xauto：选图框或线路，按毫米标注自动重排等测草图比例并自动开拱桥。
    ///
    /// 重排：复用 3D 预览的等测重建链路，把显示距离换成真实毫米值重新
    /// 展开，再投影回草图平面；草图整体按占用率铺进图框可用空间并联合
    /// 居中（D-053 修订，当前占用率默认 0.88，
    /// UNC_XAUTO_FILL_RATIO 可调，1.0 恢复旧"铺满"），短段钳到"洞+毫米标
    /// 文字都放得下"的下限，占位标只跟缩不跟涨（防棘轮）。
    /// 拱桥：交叉处靠近相机的一侧开半圆洞（直径沿用 U1SET 的 U1R 设置），
    /// 无法判定深度的交叉跳过并点名。整个命令一个写事务，一次 U 全回退。
    /// </summary>
    [Feature("xauto", "自动优化",
        Commands = CommandIds.XAutoFeatureCommands,
        Description = "框选图框，按毫米标注自动重排比例并自动开拱桥")]
    public sealed class XAutoFeature : CommandBase
    {
        [CommandMethod(CommandIds.XAuto, CommandFlags.UsePickSet)]
        public void AutoOptimize() => Run();

        private sealed class FramePlan
        {
            public string Name;
            public FrameRectangle Boundary;
            public FrameRectangle SearchBoundary;
            public bool IsFrameless;
            public List<ObjectId> ScopedBlockCandidateIds = new List<ObjectId>();
            public HashSet<ObjectId> DirectlySelectedBlockIds = new HashSet<ObjectId>();
            /// <summary>框内清单/制图信息表的占位矩形（3.2.0.3：重排目标要扣除）。</summary>
            public List<FrameRectangle> TableRects = new List<FrameRectangle>();
            public List<QuickLineCadSegment> Segments = new List<QuickLineCadSegment>();
            public SketchProportionPlan Proportion;
            public Dictionary<string, SketchSegmentMove> MovesById
                = new Dictionary<string, SketchSegmentMove>(
                    StringComparer.OrdinalIgnoreCase);
            public int MovedCount;

            public XAutoScopeDescriptor ToScopeDescriptor()
                => new XAutoScopeDescriptor
                {
                    Name = Name,
                    TargetBoundary = Boundary,
                    SearchBoundary = SearchBoundary ?? Boundary,
                    IsFrameless = IsFrameless,
                    ScopedBlockCandidateIds = ScopedBlockCandidateIds,
                    DirectlySelectedBlockIds = DirectlySelectedBlockIds,
                    Segments = Segments,
                    MovesById = MovesById
                };
        }

        protected override void Execute(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.XAuto);

            ObjectId[] selected = SelectionService.PickFirstOrPrompt(ctx,
                "\n[Xauto] 框选图框或要优化的线段/区域: ");
            if (selected == null || selected.Length == 0)
            {
                ctx.Write("\n[Xauto] 未选择任何对象，未执行。");
                ctx.Operation?.Cancel("未选择图框或线路");
                return;
            }

            FrameRegionCollection regions = FrameRegionCollector
                .CollectForLayout(ctx, selected);
            CollectDirectSelections(ctx, selected, regions.Groups,
                out HashSet<ObjectId> directCurveIds,
                out List<ObjectId> directBlockIds,
                out FrameRectangle looseSearchBounds);
            if (regions.Errors.Count > 0 && directCurveIds.Count == 0)
                throw new InvalidOperationException(
                    string.Join("\n", regions.Errors));
            if (regions.Groups.Count == 0 && directCurveIds.Count == 0)
            {
                ctx.Write("\n[Xauto] 未找到可优化的图框或 U1L 线段。");
                ctx.Operation?.Fail("未找到可优化的图框或 U1L 线段");
                return;
            }

            double diameter = Settings.GetDouble(ConfigKeys.UnrDiameter, 300.0);
            // 最小可读长度 = 1.5×洞径（洞放得下）；毫米标文字宽度下限在
            // Planner 内按逐段 LabelWidthUnits 再取 max（3.2.0.1）。
            double minFinalUnits = diameter * 1.5;

            var scanBoundsList = new List<FrameRectangle>();
            bool allBoundsKnown = true;
            foreach (FrameRegionGroup group in regions.Groups)
            {
                if (group.Boundary == null) { allBoundsKnown = false; break; }
                scanBoundsList.Add(group.Boundary);
            }
            var frameBoundaries = allBoundsKnown && scanBoundsList.Count > 0
                ? scanBoundsList.ToArray() : null;
            if (allBoundsKnown && directCurveIds.Count > 0)
            {
                if (looseSearchBounds != null) scanBoundsList.Add(looseSearchBounds);
                else allBoundsKnown = false;
            }
            FrameRectangle[] scanBoundaries =
                allBoundsKnown && scanBoundsList.Count > 0
                    ? scanBoundsList.ToArray() : null;

            Fill.DeviceReserveMarkerReader.CollectByFrame(ctx, regions.Groups,
                _ => true, out var reserveMarkers);
            var scanOptions = new QuickLineScanOptions
            {
                IncludeUnlabelled = true,
                ProtectManualHops = true,
                FrameBoundaries = frameBoundaries,
                SearchBounds = scanBoundaries,
                KeepUnframedSegments = directCurveIds.Count > 0,
                ExcludedLabelIds = reserveMarkers
            };
            IReadOnlyList<QuickLineCadSegment> scanned = QuickLineCadService.Scan(ctx, scanOptions);
            List<FramePlan> frames = BucketSegmentsByScope(regions.Groups,
                directCurveIds, directBlockIds, looseSearchBounds, scanned, ctx);
            if (frames.Count == 0 || frames.All(f => f.Segments.Count == 0))
            {
                ctx.Write("\n[Xauto] 选中范围内没有 U1L 线段。");
                ctx.Operation?.Fail("选中范围内没有 U1L 线段");
                return;
            }

            // 先于比例计算识别框内标准 U1Q/U1C 与老图无元数据桥架/线管，并从待重排的
            // 电缆表里剥离被认领的旧偏移线，避免把红/紫线当成“无毫米标电缆线”。
            List<XAutoScopeDescriptor> scopes = frames
                .Select(f => f.ToScopeDescriptor()).ToList();
            XAutoParallelMigrator parallelMigrator = XAutoParallelMigrator.Prepare(
                ctx, scopes, scanned);
            if (parallelMigrator.ClaimedLegacyCurveHandles.Count > 0)
            {
                foreach (FramePlan frame in frames)
                {
                    frame.Segments.RemoveAll(seg => seg != null
                        && parallelMigrator.ClaimedLegacyCurveHandles.Contains(
                            seg.LineId.Handle.ToString()));
                }
            }

            var diagnostics = new List<string>(parallelMigrator.PrepareWarnings);
            // 3.2.0.1（D-053 修订）：短段下限必须放得下自己的毫米标文字
            // （宽≈0.9×字高×字符数），1.5×洞径只保洞放得下不够。
            double textHeight = Settings.GetDouble(ConfigKeys.UnlHeight, 180.0);
            double fillRatio = Settings.GetDouble(ConfigKeys.XAutoFillRatio, 0.88);
            foreach (FramePlan frame in frames)
            {
                if (frame.Segments.Count == 0) continue;
                var inputs = frame.Segments.Select(item => new SketchProportionInput(
                    item.LineId.Handle.ToString(),
                    new QuickLinePoint(item.StartPoint.X, item.StartPoint.Y),
                    new QuickLinePoint(item.EndPoint.X, item.EndPoint.Y),
                    item.HasAmbiguousLabel ? null : item.LabelMillimetres, item.HasCompletionMarker,
                    QuickLineMillimeterText.IsPlaceholder(item.LabelText),
                    EstimateLabelWidthUnits(item.LabelText, textHeight),
                    item.IsPolyline || item.IsManualHop, item.IsBridgePolyline || item.HasAmbiguousLabel,
                    isSpline: item.LineId.ObjectClass.DxfName == "SPLINE"))
                    .ToList();
                // 3.2.0.1（D-053 修订）：重排目标 = 图框可用空间——草图整体按
                // 毫米比例铺进该空间并联合居中，分量相对位置不变；3.2.0.3 起
                // 可用空间扣除框内表格占位，Planner 装后校验保证最终几何不超。
                // 3.8.x 优化：默认占用率 0.88（尽量占满可用矩形），并开启长短动态
                // 压缩（如 300mm~10000mm 极端跨度下让短段清晰可读、长段依然最长）。
                frame.Proportion = SketchProportionPlanner.Plan(inputs,
                    minFinalUnits, 1.0,
                    BuildFrameTarget(frame.Boundary, frame.TableRects, diameter),
                    fillRatio,
                    compressDynamicRange: true);
                foreach (SketchSegmentMove move in frame.Proportion.Moves)
                    frame.MovesById[move.Id] = move;
                frame.MovedCount = frame.Proportion.Moves.Count;
                foreach (string diagnostic in frame.Proportion.Diagnostics)
                    diagnostics.Add(frame.Name + "：" + diagnostic);
            }

            // 交叉检测在全部图框的最终几何上一次完成（跨图框交叉也能识别）。
            var crossingSegments = new List<RouteCrossingSegment>();
            foreach (FramePlan frame in frames)
                foreach (QuickLineCadSegment segment in frame.Segments)
                    crossingSegments.Add(ToCrossingSegment(segment, frame));
            RouteCrossingPlan crossing = RouteCrossingPlanner.Plan(
                crossingSegments, diameter);
            diagnostics.AddRange(crossing.Skipped);
            diagnostics.AddRange(crossing.DroppedHops);

            int totalMoves = frames.Sum(item => item.MovedCount);
            ctx.Write("\n[Xauto] 计划：图框 " + frames.Count + " 个，重排 "
                + totalMoves + " 段，拱桥 " + crossing.HopCount + " 个，跳过 "
                + crossing.Skipped.Count + " 处交叉"
                + (parallelMigrator.PlannedRunCount > 0
                    ? "，检测可迁移桥架/线管 " + parallelMigrator.PlannedRunCount + " 趟。"
                    : "。"));
            bool relayout = totalMoves != 0 || crossing.HopCount != 0;
            if (!relayout && !frames.Any(f => f.Segments.Any(s => s.HasMillimetreLabel || s.IsManualHop)))
            {
                if (diagnostics.Count > 0)
                    foreach (string diagnostic in diagnostics)
                        ctx.Write("\n[Xauto] " + diagnostic);
                ctx.Write("\n[Xauto] 没有需要处理的线路。");
                ctx.Operation?.Complete("重排 0 段，开洞 0 个，提示 " + diagnostics.Count + " 条");
                return;
            }
            string action = Confirm(ctx, diagnostics, relayout);
            if (action == null)
            {
                ctx.Write("\n[Xauto] 已取消，图纸未修改。");
                ctx.Operation?.Cancel("已取消重排，图纸未修改");
                return;
            }

            XAutoParallelMigrator.MigrationStats migrationStats = null;
            int movedEndpointBlocks = 0;
            int opened = 0;
            string adjustments;
            if (action != "Proceed")
            {
                totalMoves = 0;
                foreach (FramePlan frame in frames) frame.MovesById.Clear();
            }
            // 重排始终保护开洞分量。只在迁移结束后，将确认过的标注绑定到完整弦。
            IReadOnlyList<QuickLineCadSegment> grouped = null;
            if (scanned.Any(s => (s.IsManualHop && !s.IsCompleteManualHop)
                || (s.IsPolyline && !s.IsBridgePolyline)))
            {
                scanOptions.RecognizeManualHops = true;
                scanOptions.ProtectManualHops = false;
                scanOptions.SplitBentPolylines = true;
                grouped = QuickLineCadService.Scan(ctx, scanOptions);
            }
            using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
            {
                try
                {
                    if (action == "Proceed")
                    {
                        // 3.2.0.6（审计修复，D-053×D-050 交界）+ 3.8.x 桥架/线管/连接块迁移：
                        // 可整趟重建的标准/老图 U1Q/U1C 交由 XAutoParallelMigrator 在重排+开洞
                        // 后按新几何重绘并保留原文字；仅无法重建的跨选区/无文字实体走原兜底平移改挂。
                        Dictionary<string, List<ObjectId>> allOutputs =
                            ParallelCurveAnnotator.CollectBySourceHandle(ctx, tr);
                        Dictionary<string, List<ObjectId>> fallbackOutputs =
                            parallelMigrator.BuildFallbackOutputMap(allOutputs);
                        var movedHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        var hopHandleMap = new Dictionary<string, string>(
                            StringComparer.OrdinalIgnoreCase);
                        var postMoveMidpoints = new Dictionary<string, Point3d>(
                            StringComparer.OrdinalIgnoreCase);

                        ApplyMoves(ctx, tr, frames, fallbackOutputs,
                            movedHandles, postMoveMidpoints);
                        movedEndpointBlocks = XAutoEndpointBlockMigrator.MoveConnectedBlocks(
                            ctx, tr, frames.Select(f => f.ToScopeDescriptor()).ToList());
                        opened = ApplyHops(ctx, tr, frames, crossing, diameter, fallbackOutputs,
                            hopHandleMap, postMoveMidpoints);
                        migrationStats = parallelMigrator.MigrateAfterRelayoutAndHops(
                            ctx, tr, movedHandles, hopHandleMap, postMoveMidpoints);
                    }
                    if (grouped != null) RouteAnnotationCorrection.UseAnnotationSegments(scopes, grouped);
                    adjustments = RouteAnnotationCorrection.Apply(ctx, tr, scopes);
                    tr.Commit();
                    ctx.Operation?.Transaction(OperationTransactionResult.Committed);
                }
                catch
                {
                    tr.Abort();
                    ctx.Operation?.Transaction(OperationTransactionResult.RolledBack);
                    throw;
                }
            }

            if (migrationStats != null)
                diagnostics.AddRange(migrationStats.Warnings);
            foreach (string diagnostic in diagnostics)
                ctx.Write("\n[Xauto] " + diagnostic);
            int migratedRuns = (migrationStats?.TaggedRunsMigrated ?? 0)
                + (migrationStats?.LegacyRunsMigrated ?? 0);
            string summary = "重排 " + totalMoves + " 段，拱桥 " + opened + " 个"
                + (movedEndpointBlocks > 0
                    ? "，同步移动设备/上游块 " + movedEndpointBlocks + " 个" : "")
                + (migratedRuns > 0 ? "，迁移桥架/线管 " + migratedRuns + " 趟" : "")
                + ((migrationStats?.LegacyTextsMoved ?? 0) > 0
                    ? "，平移独立标注文字 " + migrationStats.LegacyTextsMoved + " 处" : "")
                + "，" + adjustments
                + "（一次 U 可整体撤销）。";
            ctx.Write("\n[Xauto] 完成：" + summary);
            ctx.Operation?.Complete(summary);
        }

        private const int PreviewLimit = 3;

        internal static IEnumerable<string> PreflightDetails(IReadOnlyList<string> diagnostics,
            bool showAll)
            => showAll ? diagnostics : diagnostics.Take(PreviewLimit);

        private static string Confirm(CadContext ctx, IReadOnlyList<string> diagnostics,
            bool relayout)
        {
            if (diagnostics.Count > 0)
            {
                ctx.Write("\n[Xauto] 执行前有 " + diagnostics.Count + " 条提示"
                    + (diagnostics.Count > PreviewLimit ? "，先列前 3 条。" : "。"));
                foreach (string diagnostic in PreflightDetails(diagnostics, false))
                    ctx.Write("\n[Xauto] " + diagnostic);
            }
            while (true)
            {
                var options = new PromptKeywordOptions(relayout
                    ? "\n[Xauto] 执行重排、开洞与标注避让，或选择单项"
                    : "\n[Xauto] 无需重排，选择要处理的标注")
                    { AllowNone = true };
                if (relayout) options.Keywords.Add("Proceed", "Proceed", "执行(P)");
                options.Keywords.Add("Avoid", "Avoid", "只避让(A)");
                if (diagnostics.Count > PreviewLimit)
                    options.Keywords.Add("Details", "Details", "查看全部(D)");
                options.Keywords.Add("Cancel", "Cancel", "取消(C)");
                options.Keywords.Default = relayout ? "Proceed" : "Avoid";
                PromptResult choice = ctx.Ed.GetKeywords(options);
                if (choice.Status != PromptStatus.OK) return null;
                if (!string.Equals(choice.StringResult, "Details",
                        StringComparison.OrdinalIgnoreCase))
                    return new[] { "Proceed", "Avoid" }.FirstOrDefault(k =>
                        string.Equals(k, choice.StringResult, StringComparison.OrdinalIgnoreCase));
                // 查看全部只展开已算出的诊断，返回确认提示，仍未开启写事务。
                foreach (string diagnostic in PreflightDetails(diagnostics, true))
                    ctx.Write("\n[Xauto] " + diagnostic);
            }
        }

        /// <summary>
        /// 毫米标文字宽度估算（图上单位）：≈0.9×字高×字符数（数字与 mm 后缀
        /// 在标准字体下的近似宽）。空标注返回 0（不参与下限）。
        /// </summary>
        private static double EstimateLabelWidthUnits(string labelText,
            double textHeight)
        {
            string text = labelText ?? string.Empty;
            return text.Length == 0 ? 0.0 : 0.9 * textHeight * text.Length;
        }

        /// <summary>
        /// 图框可用空间（3.2.0.3）：FrameUsableArea.Compute——边界内缩一个洞径
        /// 并扣除框内表格占位（右列/左列裁横向、上下条裁纵向）；草图重排铺进
        /// 扣除后的矩形（按占用率，见 UNC_XAUTO_FILL_RATIO）并按它居中。
        /// 图框/可用区非正回退 null（旧行为：原图包络内重排），不抛错。
        /// </summary>
        private static SketchProportionTarget BuildFrameTarget(
            FrameRectangle boundary, List<FrameRectangle> tableRects,
            double diameter)
        {
            if (boundary == null) return null;
            return FrameUsableArea.Compute(boundary, tableRects, diameter);
        }

        private static void CollectDirectSelections(CadContext ctx, ObjectId[] selected,
            IReadOnlyList<FrameRegionGroup> groups,
            out HashSet<ObjectId> directCurveIds,
            out List<ObjectId> directBlockIds,
            out FrameRectangle looseSearchBounds)
        {
            directCurveIds = new HashSet<ObjectId>();
            directBlockIds = new List<ObjectId>();
            looseSearchBounds = null;
            if (ctx == null || selected == null || selected.Length == 0) return;

            var framedEntityIds = new HashSet<ObjectId>();
            foreach (FrameRegionGroup group in groups ?? Array.Empty<FrameRegionGroup>())
            {
                foreach (ObjectId id in group.EntityIds)
                    framedEntityIds.Add(id);
            }

            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
            {
                foreach (ObjectId id in selected.Distinct())
                {
                    if (id.IsNull || !id.IsValid || framedEntityIds.Contains(id))
                        continue;
                    Entity entity;
                    try { entity = tr.GetObject(id, OpenMode.ForRead, false) as Entity; }
                    catch { continue; }
                    if (entity == null || entity.IsErased) continue;

                    // 不可移动的多段线和样条也要进连通图，否则只会移动与它们相接的直线。
                    if ((entity is Line || entity is Polyline || entity is Polyline3d || entity is Spline)
                        && !ParallelAnnotationMetadata.TryRead(entity, out _, out _))
                    {
                        directCurveIds.Add(id);
                        try
                        {
                            Extents3d ext = entity.GeometricExtents;
                            minX = Math.Min(minX, ext.MinPoint.X);
                            minY = Math.Min(minY, ext.MinPoint.Y);
                            maxX = Math.Max(maxX, ext.MaxPoint.X);
                            maxY = Math.Max(maxY, ext.MaxPoint.Y);
                        }
                        catch { }
                    }
                    else if (entity is BlockReference && !(entity is Table))
                    {
                        directBlockIds.Add(id);
                    }
                }
                tr.Commit();
            }

            if (directCurveIds.Count > 0 && !double.IsInfinity(minX))
            {
                const double pad = FrameSpatialBounds.DefaultMargin;
                looseSearchBounds = new FrameRectangle("loose",
                    minX - pad, minY - pad, maxX + pad, maxY + pad);
            }
        }

        /// <summary>
        /// 把整份扫描结果按图框或自由选区分桶；同一线段落入多个范围时只归第一个。
        /// </summary>
        private static List<FramePlan> BucketSegmentsByScope(
            List<FrameRegionGroup> groups,
            HashSet<ObjectId> directCurveIds,
            List<ObjectId> directBlockIds,
            FrameRectangle looseSearchBounds,
            IReadOnlyList<QuickLineCadSegment> scanned, CadContext ctx)
        {
            var names = new List<string>(groups.Count);
            using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
            {
                var definitions = new CadBlockDefinitionReader(tr);
                foreach (FrameRegionGroup group in groups)
                {
                    string name;
                    try
                    {
                        ExistingFillIdentity identity = FrameIdentityReader
                            .ReadIdentity(tr, group, definitions);
                        name = identity != null
                            && !string.IsNullOrWhiteSpace(identity.MachineId)
                            ? identity.MachineId + "-"
                                + (identity.DeviceName ?? string.Empty)
                            : "句柄 " + group.Handle;
                    }
                    catch
                    {
                        name = "句柄 " + group.Handle;
                    }
                    names.Add(name);
                }
                tr.Commit();
            }

            var frameIndexById = new Dictionary<ObjectId, int>();
            for (int index = 0; index < groups.Count; index++)
            {
                foreach (ObjectId id in groups[index].EntityIds)
                    if (!frameIndexById.ContainsKey(id))
                        frameIndexById[id] = index;
            }

            var result = new List<FramePlan>(groups.Count + 1);
            using (Transaction tableTx = ctx.Db.TransactionManager.StartTransaction())
            {
                for (int index = 0; index < groups.Count; index++)
                {
                    // 3.2.0.3：框内表格占位矩形——重排目标空间必须扣除（铺满全框
                    // 会把草图压到清单表/标题栏上，用户现场报告"超了"）。
                    var tableRects = new List<FrameRectangle>();
                    foreach (ObjectId id in groups[index].EntityIds)
                    {
                        if (!(tableTx.GetObject(id, OpenMode.ForRead, true)
                                is Table table))
                            continue;
                        try
                        {
                            Extents3d extents = table.GeometricExtents;
                            tableRects.Add(new FrameRectangle("table",
                                extents.MinPoint.X, extents.MinPoint.Y,
                                extents.MaxPoint.X, extents.MaxPoint.Y));
                        }
                        catch
                        {
                            // 单个表取不到外包框只影响该表的扣除，不炸整框。
                        }
                    }
                    result.Add(new FramePlan
                    {
                        Name = names[index],
                        Boundary = groups[index].Boundary,
                        SearchBoundary = groups[index].Boundary,
                        IsFrameless = false,
                        ScopedBlockCandidateIds = groups[index].EntityIds.ToList(),
                        TableRects = tableRects
                    });
                }
                tableTx.Commit();
            }

            var framelessSegments = new List<QuickLineCadSegment>();
            foreach (QuickLineCadSegment segment in scanned ??
                Array.Empty<QuickLineCadSegment>())
            {
                if (segment == null) continue;
                if (frameIndexById.TryGetValue(segment.LineId, out int frameIndex))
                {
                    result[frameIndex].Segments.Add(segment);
                    continue;
                }
                if (directCurveIds != null && directCurveIds.Contains(segment.LineId))
                    framelessSegments.Add(segment);
            }

            if (framelessSegments.Count > 0)
            {
                FrameRectangle effectiveSearch = looseSearchBounds;
                if (effectiveSearch == null)
                {
                    double minX = framelessSegments.Min(s => Math.Min(s.StartPoint.X, s.EndPoint.X));
                    double minY = framelessSegments.Min(s => Math.Min(s.StartPoint.Y, s.EndPoint.Y));
                    double maxX = framelessSegments.Max(s => Math.Max(s.StartPoint.X, s.EndPoint.X));
                    double maxY = framelessSegments.Max(s => Math.Max(s.StartPoint.Y, s.EndPoint.Y));
                    const double pad = FrameSpatialBounds.DefaultMargin;
                    effectiveSearch = new FrameRectangle("loose",
                        minX - pad, minY - pad, maxX + pad, maxY + pad);
                }
                result.Add(new FramePlan
                {
                    Name = "自由选区",
                    Boundary = null,
                    SearchBoundary = effectiveSearch,
                    IsFrameless = true,
                    ScopedBlockCandidateIds = directBlockIds ?? new List<ObjectId>(),
                    DirectlySelectedBlockIds = new HashSet<ObjectId>(
                        directBlockIds ?? Enumerable.Empty<ObjectId>()),
                    Segments = framelessSegments
                });
            }
            return result;
        }

        private static RouteCrossingSegment ToCrossingSegment(
            QuickLineCadSegment segment, FramePlan frame)
        {
            QuickLinePoint start = new QuickLinePoint(segment.StartPoint.X,
                segment.StartPoint.Y);
            QuickLinePoint end = new QuickLinePoint(segment.EndPoint.X,
                segment.EndPoint.Y);
            SketchSegmentDepth depth = null;
            if (frame.MovesById.TryGetValue(segment.LineId.Handle.ToString(),
                    out SketchSegmentMove move))
            {
                start = move.NewStart;
                end = move.NewEnd;
            }
            frame.Proportion?.Depths.TryGetValue(
                segment.LineId.Handle.ToString(), out depth);
            return new RouteCrossingSegment(segment.LineId.Handle.ToString(),
                start, end, depth);
        }

        private static void ApplyMoves(CadContext ctx, Transaction tr,
            List<FramePlan> frames,
            Dictionary<string, List<ObjectId>> parallelOutputs,
            HashSet<string> movedHandles,
            Dictionary<string, Point3d> postMoveMidpoints)
        {
            // 兜底输出按 SOURCE 和所有 RUN 成员倒排，同一实体只随首个移动成员平移一次。
            var translated = new HashSet<ObjectId>();
            foreach (FramePlan frame in frames)
            {
                int labelSkipped = 0;
                foreach (QuickLineCadSegment segment in frame.Segments)
                {
                    string id = segment.LineId.Handle.ToString();
                    if (!frame.MovesById.TryGetValue(id, out SketchSegmentMove move))
                        continue;

                    var line = tr.GetObject(segment.LineId, OpenMode.ForWrite)
                        as Line;
                    if (line == null || line.IsErased)
                        throw new InvalidOperationException("待重排线段 " + id + " 不可写，已停止以保留端点连接。");
                    double startZ = line.StartPoint.Z;
                    double endZ = line.EndPoint.Z;
                    line.StartPoint = new Point3d(move.NewStart.X,
                        move.NewStart.Y, startZ);
                    line.EndPoint = new Point3d(move.NewEnd.X,
                        move.NewEnd.Y, endZ);

                    Point3d oldMid = segment.MidPoint;
                    var newMid = new Point3d(
                        (move.NewStart.X + move.NewEnd.X) / 2.0,
                        (move.NewStart.Y + move.NewEnd.Y) / 2.0,
                        oldMid.Z);
                    movedHandles?.Add(id);
                    if (postMoveMidpoints != null)
                        postMoveMidpoints[id] = newMid;
                    // 标注随线平移：保留原来的相对偏移（含 U1L 三种贴边位置）。
                    if (!segment.LabelId.IsNull && segment.LabelId.IsValid)
                    {
                        Entity label = tr.GetObject(segment.LabelId,
                            OpenMode.ForRead, false) as Entity;
                        // 属性也是 DBText 子类，只能随所属块一起移动。
                        if (!(label is AttributeReference) && (label is DBText || label is MText))
                        {
                            if (!label.IsWriteEnabled) label.UpgradeOpen();
                            label.TransformBy(Matrix3d.Displacement(
                                newMid - oldMid));
                        }
                        else
                        {
                            labelSkipped++;
                        }
                    }
                    // 3.2.0.6：该线的 U1Q/U1C 旧输出随源线平移（句柄未变，重跑
                    // U1Q/U1C 仍能按 SOURCE/RUN 认出并整趟替换成重排后的新几何）。
                    if (parallelOutputs != null
                        && parallelOutputs.TryGetValue(id, out List<ObjectId> outputs))
                        ParallelCurveAnnotator.TranslateOutputs(tr, outputs.Where(translated.Add),
                            newMid - oldMid);
                }
                if (labelSkipped > 0)
                    ctx.Write("\n[Xauto] " + frame.Name + "：" + labelSkipped
                        + " 个尺寸/属性标注未随线移动。");
            }
        }

        private static int ApplyHops(CadContext ctx, Transaction tr,
            List<FramePlan> frames, RouteCrossingPlan crossing, double diameter,
            Dictionary<string, List<ObjectId>> parallelOutputs,
            Dictionary<string, string> hopHandleMap,
            Dictionary<string, Point3d> postMoveMidpoints)
        {
            if (crossing.HopCount == 0) return 0;
            int opened = 0;
            var labelsByLine = QuickLineCadService.CollectLabelsByLineHandle(ctx, tr);
            var hopById = crossing.Hops.ToDictionary(item => item.SegmentId,
                StringComparer.OrdinalIgnoreCase);
            var segmentById = new Dictionary<string, QuickLineCadSegment>(
                StringComparer.OrdinalIgnoreCase);
            foreach (FramePlan frame in frames)
                foreach (QuickLineCadSegment segment in frame.Segments)
                    segmentById[segment.LineId.Handle.ToString()] = segment;

            foreach (KeyValuePair<string, RouteHopPlan> pair in hopById)
            {
                if (!segmentById.TryGetValue(pair.Key,
                        out QuickLineCadSegment segment)) continue;

                // 3.3.0（D-054）：开洞 Polyline 的弦参与交叉检测，但不在其上
                // 二次开洞（拱桥几何按直线两端规划，替换会丢失原有洞口）——
                // 点名跳过，交用户手动处理。
                if (segment.IsPolyline || segment.IsManualHop || segment.HasAmbiguousLabel)
                {
                    ctx.Write("\n[Xauto] 线段 " + pair.Key
                        + " 是开洞多段线，交叉跳过（不在其上二次开洞）。");
                    continue;
                }

                var line = tr.GetObject(segment.LineId, OpenMode.ForWrite) as Line;
                if (line == null || line.IsErased) continue;

                Point3d start = line.StartPoint;
                Point3d end = line.EndPoint;
                if (!ArchBridgePolyline.TryPlanVertices(start, end,
                        pair.Value.Centers, diameter,
                        out List<KeyValuePair<Point2d, double>> vertices,
                        out string warning))
                {
                    ctx.Write("\n[Xauto] 线段 " + pair.Key + " 开洞失败：" + warning);
                    continue;
                }
                Polyline merged = ArchBridgePolyline.BuildMerged(ctx.Db, line,
                    vertices);
                var owner = tr.GetObject(line.OwnerId, OpenMode.ForWrite)
                    as BlockTableRecord;
                if (owner == null)
                {
                    merged.Dispose();
                    ctx.Write("\n[Xauto] 线段 " + pair.Key + " 无法写入所在空间，开洞跳过。");
                    continue;
                }
                owner.AppendEntity(merged);
                tr.AddNewlyCreatedDBObject(merged, true);
                string newHandle = merged.Id.Handle.ToString();
                if (hopHandleMap != null) hopHandleMap[pair.Key] = newHandle;
                if (postMoveMidpoints != null)
                {
                    postMoveMidpoints[newHandle] = new Point3d(
                        (start.X + end.X) / 2.0,
                        (start.Y + end.Y) / 2.0,
                        (start.Z + end.Z) / 2.0);
                }
                line.Erase();
                opened += pair.Value.Centers.Count;

                // 3.2.0.6：旧线的 U1Q/U1C 输出元数据改挂到新 Polyline——旧
                // SOURCE/RUN 指向已删句柄，不改挂则重跑 U1Q/U1C 也无法回收
                // 旧输出（CollectPrevious 按句柄匹配）；改挂后重跑即整趟替换。
                if (parallelOutputs != null
                    && parallelOutputs.TryGetValue(pair.Key,
                        out List<ObjectId> hopOutputs))
                    ParallelCurveAnnotator.RetargetHandles(tr, hopOutputs,
                        pair.Key, newHandle);

                // Line→Polyline 后只改挂“本来就指向这条线”的 U1LX 关联（3.8.0.16，
                // 现场“Xauto 之后横着的毫米标识别不到（设备预留）”）：扫描会把
                // 几何靠近的毫米数文字配成该段毫米标，其中就有现场手写的设备
                // 预留标（D-043，关联是复制残留的 "0"/悬空）。旧实现无条件补写
                // 关联，预留标从此被 U1F/U1U 的排除口当在役标注，不再吸收。
                // 无关联/垃圾关联的文字保持原样，下次扫描照旧按几何配对。
                // 同一线可能有多份显式关联，扫描只挑一个主标，换线时全部跟随。
                if (!labelsByLine.TryGetValue(pair.Key, out List<ObjectId> labels))
                    labels = new List<ObjectId>();
                if (!segment.LabelId.IsNull && !labels.Contains(segment.LabelId))
                    labels.Add(segment.LabelId);
                foreach (ObjectId labelId in labels)
                {
                    HopLabelRelinkResult relink = RelinkHopLabel(ctx, tr,
                        pair.Key, merged.Id, labelId);
                    if (relink == HopLabelRelinkResult.Failed)
                        Log.Warn("[Xauto] 线段 " + pair.Key
                            + " 毫米标注重挂失败，其元数据仍指向已删除的线。");
                }
            }
            return opened;
        }

        /// <summary>开洞换线后 U1LX 关联改挂的结果。</summary>
        internal enum HopLabelRelinkResult
        {
            /// <summary>文字没有指向旧线的关联（几何配对/预留标）——按设计不动。</summary>
            NotApplicable,
            /// <summary>原本指向旧线的关联已改挂到新实体。</summary>
            Relinked,
            /// <summary>应该改挂但失败。</summary>
            Failed
        }

        /// <summary>
        /// 3.8.0.16：Line→Polyline 后把文字的 U1LX 关联从旧线改挂到新实体。
        /// 只有文字旧关联就是被替换线（<see cref="HopLabelRelinkPolicy"/>）时才写；
        /// 无关联/垃圾关联一律不补，避免把设备预留标或其他几何配对文字变成
        /// “在役 U1L 标注”。internal 供真机自检直接调用。
        /// </summary>
        internal static HopLabelRelinkResult RelinkHopLabel(CadContext ctx,
            Transaction tr, string replacedLineHandle, ObjectId newEntityId,
            ObjectId labelId)
        {
            if (ctx == null || tr == null
                || string.IsNullOrWhiteSpace(replacedLineHandle)
                || newEntityId.IsNull || !newEntityId.IsValid
                || labelId.IsNull || !labelId.IsValid)
                return HopLabelRelinkResult.NotApplicable;
            Entity label;
            try
            {
                label = tr.GetObject(labelId, OpenMode.ForRead, false) as Entity;
            }
            catch
            {
                return HopLabelRelinkResult.NotApplicable;
            }
            if (label == null || label.IsErased) return HopLabelRelinkResult.NotApplicable;
            string associated = UNCAD.Cad.QuickLine.QuickLineMetadataStore
                .ReadAssociatedLineHandle(label);
            if (!HopLabelRelinkPolicy.ShouldRelink(associated, replacedLineHandle))
                return HopLabelRelinkResult.NotApplicable;
            return QuickLineCadService.TryLinkOpenLabel(ctx, tr, newEntityId, label)
                ? HopLabelRelinkResult.Relinked
                : HopLabelRelinkResult.Failed;
        }
    }
}
