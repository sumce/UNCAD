using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad.Frame;
using UNCAD.Core.Dwg;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Core.Text;
using UNCAD.Infra;

namespace UNCAD.Cad.QuickLine
{
    /// <summary>
    /// Xauto 桥架/线管一并迁移器：
    /// 1) 重排前抓取所有框内带元数据（UNCAD_PARALLEL）与老图无元数据（红/紫线+文字）的
    ///    桥架（U1Q）/线管（U1C），把认领到的旧偏移线从 Xauto 电缆集合里剔除（避免
    ///    被当成无毫米标电缆阻断优化）；
    /// 2) 重排 + 开洞全部完成后，在同一写事务里按最新线段（含拱桥 Polyline）重新
    ///    生成每趟平行曲线并保留原文字/样式/图层，原实体在确认生成成功后整体替换。
    /// </summary>
    internal sealed class XAutoParallelMigrator
    {
        internal sealed class TaggedRunPlan
        {
            public string Kind;
            public List<string> HostHandles = new List<string>();
            public List<ParallelAnnotationOwnershipEntry> OldEntries
                = new List<ParallelAnnotationOwnershipEntry>();
            public List<ObjectId> OldEntityIds = new List<ObjectId>();
            public string LabelText = string.Empty;
            public double MeasuredTextHeight;
            public string StyleStamp = string.Empty;
            public short CurveColorIndex;
            public ObjectId CurveLayerId = ObjectId.Null;
            public bool UsedRecoveredHosts;
        }

        internal sealed class LegacyRunExecution
        {
            public RouteAnnotationTextKind Kind;
            public ObjectId TextId;
            public string LabelText;
            public double TextHeight;
            public List<ObjectId> CurveIds = new List<ObjectId>();
            public List<string> HostHandles = new List<string>();
            public double? MeasuredCurveOffset;
            public bool? MeasuredAbove;
            public ObjectId CurveLayerId = ObjectId.Null;
            public short CurveColorIndex;
        }

        internal sealed class LegacyTextMoveExecution
        {
            public ObjectId TextId;
            public string HostHandle;
        }

        internal sealed class LegacyOrphanCurveExecution
        {
            public ObjectId CurveId;
            public List<string> HostHandles = new List<string>();
        }

        internal sealed class MigrationStats
        {
            public int TaggedRunsMigrated;
            public int LegacyRunsMigrated;
            public int LegacyTextsMoved;
            public int OrphanCurvesMoved;
            public List<string> Warnings { get; } = new List<string>();
        }

        private readonly List<TaggedRunPlan> _taggedRuns = new List<TaggedRunPlan>();
        private readonly List<LegacyRunExecution> _legacyRuns = new List<LegacyRunExecution>();
        private readonly List<LegacyTextMoveExecution> _legacyTextMoves
            = new List<LegacyTextMoveExecution>();
        private readonly List<LegacyOrphanCurveExecution> _orphanCurves
            = new List<LegacyOrphanCurveExecution>();
        private readonly Dictionary<string, Point3d> _preMoveMidpoints
            = new Dictionary<string, Point3d>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, double> _preMoveMillimetres
            = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<ObjectId> _managedOutputIds = new HashSet<ObjectId>();

        public HashSet<string> ClaimedLegacyCurveHandles { get; }
            = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public List<string> PrepareWarnings { get; } = new List<string>();

        public int PlannedRunCount => _taggedRuns.Count + _legacyRuns.Count;

        public static XAutoParallelMigrator Prepare(CadContext ctx,
            IReadOnlyList<XAutoScopeDescriptor> scopes,
            IReadOnlyList<QuickLineCadSegment> scanned)
        {
            var migrator = new XAutoParallelMigrator();
            if (ctx == null || scopes == null || scopes.Count == 0
                || scanned == null || scanned.Count == 0)
            {
                return migrator;
            }

            var scannedByHandle = new Dictionary<string, QuickLineCadSegment>(
                StringComparer.OrdinalIgnoreCase);
            var scopeIndexBySegmentId = new Dictionary<string, int>(
                StringComparer.OrdinalIgnoreCase);

            var labelledByScope = new List<QuickLineCadSegment>[scopes.Count];
            var unlabelledByScope = new List<QuickLineCadSegment>[scopes.Count];
            for (int i = 0; i < scopes.Count; i++)
            {
                labelledByScope[i] = new List<QuickLineCadSegment>();
                unlabelledByScope[i] = new List<QuickLineCadSegment>();
                foreach (QuickLineCadSegment seg in scopes[i].Segments)
                {
                    if (seg == null) continue;
                    string key = seg.LineId.Handle.ToString();
                    if (!scopeIndexBySegmentId.ContainsKey(key))
                        scopeIndexBySegmentId.Add(key, i);
                }
            }

            foreach (QuickLineCadSegment segment in scanned)
            {
                if (segment == null || segment.IsDimension) continue;
                string handle = segment.LineId.Handle.ToString();
                if (!scannedByHandle.ContainsKey(handle))
                    scannedByHandle[handle] = segment;
                if (!migrator._preMoveMidpoints.ContainsKey(handle))
                    migrator._preMoveMidpoints[handle] = segment.MidPoint;
                if (segment.HasMillimetreLabel && segment.LabelMillimetres.HasValue)
                    migrator._preMoveMillimetres[handle] = segment.LabelMillimetres.Value;

                if (!scopeIndexBySegmentId.TryGetValue(handle, out int scopeIdx))
                    continue;
                if (segment.HasMillimetreLabel)
                    labelledByScope[scopeIdx].Add(segment);
                else
                    unlabelledByScope[scopeIdx].Add(segment);
            }

            FrameRectangle[] regionBounds = scopes.All(s => s.SearchBoundary != null)
                ? scopes.Select(s => s.SearchBoundary).ToArray() : null;

            using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
            {
                List<ParallelAnnotationOwnershipEntry> taggedEntries =
                    ParallelAnnotationOwnership.Collect(ctx, tr, null, regionBounds);
                PrepareTaggedRuns(migrator, tr, scopes, taggedEntries,
                    scannedByHandle, labelledByScope);

                List<RouteAnnotationTextEntity> freeTexts =
                    RouteAnnotationTextReader.Collect(ctx, tr, regionBounds)
                        .Where(item => !item.Stamp.HasOwnershipMetadata
                            && item.Stamp.Kind != RouteAnnotationTextKind.None)
                        .ToList();
                PrepareLegacyRuns(migrator, tr, scopes, freeTexts,
                    labelledByScope, unlabelledByScope);

                tr.Commit();
            }

            return migrator;
        }

        private static void PrepareTaggedRuns(XAutoParallelMigrator migrator,
            Transaction tr, IReadOnlyList<XAutoScopeDescriptor> scopes,
            List<ParallelAnnotationOwnershipEntry> entries,
            Dictionary<string, QuickLineCadSegment> scannedByHandle,
            List<QuickLineCadSegment>[] labelledByFrame)
        {
            List<QuickLineSegment> allLabelledCore = labelledByFrame
                .SelectMany(list => list)
                .Select(seg => new QuickLineSegment(
                    seg.LineId.Handle.ToString(),
                    new QuickLinePoint(seg.StartPoint.X, seg.StartPoint.Y),
                    new QuickLinePoint(seg.EndPoint.X, seg.EndPoint.Y)))
                .ToList();

            IEnumerable<IGrouping<string, ParallelAnnotationOwnershipEntry>> grouped =
                (entries ?? Enumerable.Empty<ParallelAnnotationOwnershipEntry>())
                    .Where(entry => entry != null && IsTrayOrConduit(entry.Kind))
                    .GroupBy(Signature, StringComparer.OrdinalIgnoreCase);

            foreach (IGrouping<string, ParallelAnnotationOwnershipEntry> group in grouped)
            {
                var run = new TaggedRunPlan
                {
                    Kind = group.First().Kind.ToUpperInvariant()
                };
                var orderedHosts = new List<string>();
                var seenHosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var curvePieces = new List<IReadOnlyList<QuickLinePoint>>();

                foreach (ParallelAnnotationOwnershipEntry entry in group)
                {
                    run.OldEntries.Add(entry);
                    run.OldEntityIds.Add(entry.EntityId);
                    foreach (string host in entry.HostHandles)
                    {
                        if (!string.IsNullOrWhiteSpace(host) && seenHosts.Add(host))
                            orderedHosts.Add(host);
                    }

                    Entity entity;
                    try
                    {
                        entity = tr.GetObject(entry.EntityId, OpenMode.ForRead, false)
                            as Entity;
                    }
                    catch { continue; }
                    if (entity == null || entity.IsErased) continue;

                    if (run.StyleStamp.Length == 0
                        && ParallelAnnotationMetadata.TryRead(entity, out _, out _,
                            out _, out string stamp)
                        && !string.IsNullOrWhiteSpace(stamp))
                    {
                        run.StyleStamp = stamp;
                    }

                    if (entity is Curve)
                    {
                        if (run.CurveLayerId.IsNull) run.CurveLayerId = entity.LayerId;
                        if (run.CurveColorIndex == 0 && entity.ColorIndex > 0
                            && entity.ColorIndex < 256)
                        {
                            run.CurveColorIndex = (short)entity.ColorIndex;
                        }
                        IReadOnlyList<QuickLinePoint> pts =
                            RouteAnnotationTextReader.ReadCurvePoints(tr, entry.EntityId);
                        if (pts != null && pts.Count >= 2) curvePieces.Add(pts);
                    }
                    else
                    {
                        string text = ReadCleanLabel(entity, out double height);
                        if (text.Length > 0 && run.LabelText.Length == 0)
                        {
                            run.LabelText = text;
                            run.MeasuredTextHeight = height;
                        }
                    }
                }

                // 若文字缺失（例如手工删掉了文字），不做盲目重写，留给原平移兜底。
                if (run.LabelText.Length == 0) continue;

                // 若元数据宿主手柄全部还在且全部在本批选中图框范围内，直接采用；
                // 若有宿主句柄缺失（历史改线/合线造成的断链），用 D-058 红线几何恢复一次。
                List<string> liveInSelection = orderedHosts
                    .Where(scannedByHandle.ContainsKey)
                    .ToList();
                if (liveInSelection.Count == 0 && curvePieces.Count > 0)
                {
                    IReadOnlyList<string> recovered =
                        RouteAnnotationHostRecovery.ResolveHosts(curvePieces, allLabelledCore);
                    if (recovered.Count > 0)
                    {
                        liveInSelection = recovered.ToList();
                        run.UsedRecoveredHosts = true;
                    }
                }

                if (liveInSelection.Count == 0) continue;
                // 只整趟都在本批选中范围内的才交给重建；跨出选中边界的留给兜底平移+改挂。
                if (liveInSelection.Count < orderedHosts.Count
                    && orderedHosts.Any(h => !scannedByHandle.ContainsKey(h)))
                {
                    bool allInBounds = orderedHosts.All(h =>
                        scannedByHandle.ContainsKey(h) || scopes.Any(s => s?.SearchBoundary != null
                            && curvePieces.Any(p => p.Any(pt => s.SearchBoundary.Contains(pt.X, pt.Y)))));
                    if (!allInBounds) continue;
                }

                run.HostHandles.AddRange(liveInSelection);
                migrator._taggedRuns.Add(run);
                foreach (ObjectId oldId in run.OldEntityIds)
                    migrator._managedOutputIds.Add(oldId);
            }
        }

        private static void PrepareLegacyRuns(XAutoParallelMigrator migrator,
            Transaction tr, IReadOnlyList<XAutoScopeDescriptor> scopes,
            List<RouteAnnotationTextEntity> freeTexts,
            List<QuickLineCadSegment>[] labelledByFrame,
            List<QuickLineCadSegment>[] unlabelledByFrame)
        {
            if (freeTexts.Count == 0 && unlabelledByFrame.All(list => list.Count == 0))
                return;

            var layerColors = new Dictionary<ObjectId, short>();
            var curveByHandle = new Dictionary<string, (ObjectId Id, ObjectId LayerId, short Color)>(
                StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < scopes.Count; i++)
            {
                FrameRectangle boundary = scopes[i].SearchBoundary;
                if (boundary == null) continue;
                List<QuickLineCadSegment> frameLabelled = labelledByFrame[i];
                if (frameLabelled.Count == 0) continue;

                List<RouteAnnotationTextEntity> frameTexts = freeTexts
                    .Where(item => boundary.Contains(item.Stamp.Anchor.X, item.Stamp.Anchor.Y)
                        || boundary.Contains(item.Stamp.Center.X, item.Stamp.Center.Y))
                    .ToList();
                List<QuickLineCadSegment> frameUnlabelled = unlabelledByFrame[i];
                if (frameTexts.Count == 0 && frameUnlabelled.Count == 0) continue;

                var textEntityByHandle = new Dictionary<string, RouteAnnotationTextEntity>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (RouteAnnotationTextEntity t in frameTexts)
                    textEntityByHandle[t.Stamp.EntityId] = t;

                var pieces = new List<LegacyAnnotationCurvePiece>();
                foreach (QuickLineCadSegment seg in frameUnlabelled)
                {
                    Entity entity;
                    try
                    {
                        entity = tr.GetObject(seg.LineId, OpenMode.ForRead, false)
                            as Entity;
                    }
                    catch { continue; }
                    if (entity == null || entity.IsErased) continue;
                    if (ParallelAnnotationMetadata.TryRead(entity, out _, out _))
                        continue;

                    string handle = seg.LineId.Handle.ToString();
                    short effectiveColor = ResolveEffectiveColor(tr, entity, layerColors);
                    string layerName = entity.Layer ?? string.Empty;
                    curveByHandle[handle] = (seg.LineId, entity.LayerId, effectiveColor);

                    IReadOnlyList<QuickLinePoint> points =
                        RouteAnnotationTextReader.ReadCurvePoints(tr, seg.LineId);
                    if (points != null && points.Count >= 2)
                    {
                        for (int p = 0; p + 1 < points.Count; p++)
                        {
                            if (points[p].DistanceTo(points[p + 1]) <= 1e-6) continue;
                            pieces.Add(new LegacyAnnotationCurvePiece(
                                handle + "#" + p.ToString(CultureInfo.InvariantCulture),
                                handle, points[p], points[p + 1],
                                effectiveColor, layerName));
                        }
                    }
                    else
                    {
                        pieces.Add(new LegacyAnnotationCurvePiece(
                            handle + "#0", handle,
                            new QuickLinePoint(seg.StartPoint.X, seg.StartPoint.Y),
                            new QuickLinePoint(seg.EndPoint.X, seg.EndPoint.Y),
                            effectiveColor, layerName));
                    }
                }

                List<QuickLineSegment> coreCables = frameLabelled
                    .Select(seg => new QuickLineSegment(
                        seg.LineId.Handle.ToString(),
                        new QuickLinePoint(seg.StartPoint.X, seg.StartPoint.Y),
                        new QuickLinePoint(seg.EndPoint.X, seg.EndPoint.Y)))
                    .ToList();

                LegacyMigrationPlan framePlan = LegacyAnnotationMigrationPlanner.Plan(
                    frameTexts.Select(item => item.Stamp), pieces, coreCables);

                foreach (string claimed in framePlan.ClaimedCurveEntityIds)
                    migrator.ClaimedLegacyCurveHandles.Add(claimed);
                foreach (string unresolved in framePlan.UnresolvedTextSummaries)
                    migrator.PrepareWarnings.Add("旧标注「" + unresolved + "」旁有离线段但找不到宿主电缆，已保持原位。");

                foreach (LegacyAnnotationRunPlan runPlan in framePlan.Runs)
                {
                    if (!textEntityByHandle.TryGetValue(runPlan.TextEntityId,
                            out RouteAnnotationTextEntity textEntity))
                        continue;
                    string labelText = ReadEntityCleanLabel(tr, textEntity.EntityId,
                        runPlan.Text);
                    if (labelText.Length == 0) continue;

                    var exec = new LegacyRunExecution
                    {
                        Kind = runPlan.Kind,
                        TextId = textEntity.EntityId,
                        LabelText = labelText,
                        TextHeight = runPlan.TextHeight,
                        MeasuredCurveOffset = runPlan.MeasuredCurveOffset,
                        MeasuredAbove = runPlan.MeasuredAbove
                    };
                    exec.HostHandles.AddRange(runPlan.HostSegmentIds);
                    foreach (string curveHandle in runPlan.CurveEntityIds)
                    {
                        if (!curveByHandle.TryGetValue(curveHandle, out var info))
                            continue;
                        exec.CurveIds.Add(info.Id);
                        if (exec.CurveLayerId.IsNull) exec.CurveLayerId = info.LayerId;
                        if (exec.CurveColorIndex == 0 && info.Color > 0 && info.Color < 256)
                            exec.CurveColorIndex = info.Color;
                    }
                    if (exec.CurveIds.Count > 0 && exec.HostHandles.Count > 0)
                        migrator._legacyRuns.Add(exec);
                }

                foreach (LegacyTextMovePlan textMove in framePlan.TextMoves)
                {
                    if (!textEntityByHandle.TryGetValue(textMove.TextEntityId,
                            out RouteAnnotationTextEntity textEntity))
                        continue;
                    migrator._legacyTextMoves.Add(new LegacyTextMoveExecution
                    {
                        TextId = textEntity.EntityId,
                        HostHandle = textMove.HostSegmentId
                    });
                }

                foreach (LegacyOrphanCurvePlan orphan in framePlan.OrphanCurves)
                {
                    if (!curveByHandle.TryGetValue(orphan.EntityId, out var info))
                        continue;
                    migrator._orphanCurves.Add(new LegacyOrphanCurveExecution
                    {
                        CurveId = info.Id,
                        HostHandles = orphan.HostSegmentIds.ToList()
                    });
                }
            }
        }

        /// <summary>
        /// 过滤掉将由本迁移器重建的旧输出，仅保留无法整趟重建的兜底实体给原 TranslateOutputs/RetargetHandles。
        /// </summary>
        public Dictionary<string, List<ObjectId>> BuildFallbackOutputMap(
            Dictionary<string, List<ObjectId>> allBySource)
        {
            var result = new Dictionary<string, List<ObjectId>>(
                StringComparer.OrdinalIgnoreCase);
            if (allBySource == null) return result;
            foreach (KeyValuePair<string, List<ObjectId>> pair in allBySource)
            {
                List<ObjectId> remaining = pair.Value
                    .Where(id => !_managedOutputIds.Contains(id))
                    .ToList();
                if (remaining.Count > 0)
                    result[pair.Key] = remaining;
            }
            return result;
        }

        public MigrationStats MigrateAfterRelayoutAndHops(CadContext ctx,
            Transaction tr, HashSet<string> movedHandles,
            Dictionary<string, string> hopHandleMap,
            IReadOnlyDictionary<string, Point3d> postMoveMidpoints)
        {
            var stats = new MigrationStats();
            if (ctx == null || tr == null) return stats;

            movedHandles = movedHandles ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            hopHandleMap = hopHandleMap ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            postMoveMidpoints = postMoveMidpoints ?? new Dictionary<string, Point3d>(StringComparer.OrdinalIgnoreCase);

            var changedHandles = new HashSet<string>(movedHandles,
                StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in hopHandleMap)
            {
                changedHandles.Add(pair.Key);
                changedHandles.Add(pair.Value);
            }

            var liveMillimetres = new Dictionary<string, double>(_preMoveMillimetres,
                StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in hopHandleMap)
            {
                if (_preMoveMillimetres.TryGetValue(pair.Key, out double mm))
                    liveMillimetres[pair.Value] = mm;
            }

            FillDrawingStyleSettings styleSettings = FillDrawingStyleSettings.Capture();
            ParallelAnnotationMetadata.EnsureApplication(ctx.Db, tr);

            // ① 迁移带 UNCAD_PARALLEL 元数据的标准 U1Q/U1C 趟。
            foreach (TaggedRunPlan run in _taggedRuns)
            {
                if (!run.HostHandles.Any(h => changedHandles.Contains(h)
                    || hopHandleMap.ContainsKey(h)))
                {
                    continue;
                }
                List<ObjectId> hostIds = ResolveLiveHostIds(ctx.Db, tr,
                    run.HostHandles, hopHandleMap);
                if (hostIds.Count == 0)
                {
                    FallbackRetargetTaggedRun(tr, run, hopHandleMap);
                    stats.Warnings.Add("桥架/线管「" + FirstLine(run.LabelText)
                        + "」宿主线段失效，已保留旧标注并尝试改挂句柄。");
                    continue;
                }

                ParallelAnnotationOptions options = BuildOptionsForTaggedRun(
                    ctx, tr, run, styleSettings);
                int created = ParallelCurveAnnotator.AddRunsForSettingsCorrection(
                    ctx, tr, hostIds.ToArray(), options, _ => run.LabelText,
                    run.UsedRecoveredHosts
                        ? Array.Empty<ParallelAnnotationOwnershipEntry>()
                        : (IReadOnlyList<ParallelAnnotationOwnershipEntry>)run.OldEntries,
                    liveMillimetres);
                if (created > 0)
                {
                    if (run.UsedRecoveredHosts)
                        EraseEntities(tr, run.OldEntityIds);
                    stats.TaggedRunsMigrated++;
                }
                else
                {
                    FallbackRetargetTaggedRun(tr, run, hopHandleMap);
                    stats.Warnings.Add("桥架/线管「" + FirstLine(run.LabelText)
                        + "」新几何偏移未成功，已保留旧标注。");
                }
            }

            // ② 迁移无元数据的老图桥架/线管（红/紫线 + 文字）并升级写上 UNCAD_PARALLEL 元数据。
            foreach (LegacyRunExecution run in _legacyRuns)
            {
                if (!run.HostHandles.Any(changedHandles.Contains)) continue;
                List<ObjectId> hostIds = ResolveLiveHostIds(ctx.Db, tr,
                    run.HostHandles, hopHandleMap);
                if (hostIds.Count == 0) continue;

                ParallelAnnotationOptions options = BuildOptionsForLegacyRun(
                    ctx, tr, run, styleSettings);
                int created = ParallelCurveAnnotator.AddRunsForSettingsCorrection(
                    ctx, tr, hostIds.ToArray(), options, _ => run.LabelText,
                    Array.Empty<ParallelAnnotationOwnershipEntry>(), liveMillimetres);
                if (created > 0)
                {
                    EraseEntities(tr, run.CurveIds);
                    EraseEntities(tr, new[] { run.TextId });
                    stats.LegacyRunsMigrated++;
                }
                else
                {
                    stats.Warnings.Add("老图桥架/线管「" + FirstLine(run.LabelText)
                        + "」重绘跳过，旧标注保留原位。");
                }
            }

            // ③ 只有文字没有红/紫线的老标注：随宿主电缆中点位移平移，不凭空造线。
            foreach (LegacyTextMoveExecution move in _legacyTextMoves)
            {
                if (!changedHandles.Contains(move.HostHandle)) continue;
                if (!TryComputeDelta(move.HostHandle, hopHandleMap,
                        postMoveMidpoints, out Vector3d delta)
                    || delta.IsZeroLength())
                    continue;
                try
                {
                    Entity textEntity = tr.GetObject(move.TextId, OpenMode.ForWrite,
                        false) as Entity;
                    if (textEntity != null && !textEntity.IsErased)
                    {
                        textEntity.TransformBy(Matrix3d.Displacement(delta));
                        stats.LegacyTextsMoved++;
                    }
                }
                catch { }
            }

            // ④ U_TRAY/U_CONDUIT 图层上没有文字的孤立旧偏移线：随关联宿主中点平移保护。
            foreach (LegacyOrphanCurveExecution orphan in _orphanCurves)
            {
                if (!orphan.HostHandles.Any(changedHandles.Contains)) continue;
                Vector3d delta = ComputeAverageDelta(orphan.HostHandles, hopHandleMap,
                    postMoveMidpoints);
                if (delta.IsZeroLength()) continue;
                try
                {
                    Entity curve = tr.GetObject(orphan.CurveId, OpenMode.ForWrite,
                        false) as Entity;
                    if (curve != null && !curve.IsErased)
                    {
                        curve.TransformBy(Matrix3d.Displacement(delta));
                        stats.OrphanCurvesMoved++;
                    }
                }
                catch { }
            }

            return stats;
        }

        private bool TryComputeDelta(string origHostHandle,
            Dictionary<string, string> hopHandleMap,
            IReadOnlyDictionary<string, Point3d> postMoveMidpoints,
            out Vector3d delta)
        {
            delta = default(Vector3d);
            if (!_preMoveMidpoints.TryGetValue(origHostHandle, out Point3d oldMid))
                return false;
            string currentHandle = hopHandleMap.TryGetValue(origHostHandle, out string mapped)
                ? mapped : origHostHandle;
            if (!postMoveMidpoints.TryGetValue(currentHandle, out Point3d newMid))
                return false;
            delta = newMid - oldMid;
            return true;
        }

        private Vector3d ComputeAverageDelta(IReadOnlyList<string> hostHandles,
            Dictionary<string, string> hopHandleMap,
            IReadOnlyDictionary<string, Point3d> postMoveMidpoints)
        {
            Vector3d sum = new Vector3d(0, 0, 0);
            int count = 0;
            foreach (string handle in hostHandles)
            {
                if (TryComputeDelta(handle, hopHandleMap, postMoveMidpoints, out Vector3d d))
                {
                    sum += d;
                    count++;
                }
            }
            return count == 0 ? new Vector3d(0, 0, 0) : sum / count;
        }

        private static ParallelAnnotationOptions BuildOptionsForTaggedRun(
            CadContext ctx, Transaction tr, TaggedRunPlan run,
            FillDrawingStyleSettings styleSettings)
        {
            bool isTray = string.Equals(run.Kind, UncadLayerStandard.TrayAnnotationKind,
                StringComparison.OrdinalIgnoreCase);
            double curveOff = isTray
                ? styleSettings.TrayLineOffset : styleSettings.ConduitLineOffset;
            double textOff = isTray
                ? styleSettings.TrayTextOffset : styleSettings.ConduitTextOffset;
            double textHeight = run.MeasuredTextHeight > 0
                ? run.MeasuredTextHeight
                : (isTray ? styleSettings.TrayTextHeight : styleSettings.ConduitTextHeight);
            bool above = isTray ? styleSettings.TrayAbove : styleSettings.ConduitAbove;
            short color = run.CurveColorIndex > 0
                ? run.CurveColorIndex
                : (isTray ? UncadLayerStandard.TrayColorIndex : (short)6);

            if (ParallelAnnotationMetadata.TryParseStyleStamp(run.StyleStamp,
                out double sCurveOff, out double sTextOff, out double sHeight,
                out bool sAbove, out short sColor))
            {
                curveOff = sCurveOff;
                textOff = sTextOff;
                textHeight = sHeight;
                above = sAbove;
                if (sColor > 0) color = sColor;
            }

            ObjectId layerId = ResolveTargetLayer(ctx, tr, run.CurveLayerId, isTray);
            return new ParallelAnnotationOptions
            {
                CurveOffset = curveOff,
                TextOffset = textOff,
                TextHeight = textHeight,
                Above = above,
                ColorIndex = color,
                AnnotationKind = isTray
                    ? UncadLayerStandard.TrayAnnotationKind
                    : UncadLayerStandard.ConduitAnnotationKind,
                LegacyLabelKey = AnnotationLabelPair.CollapseText,
                TargetLayerIdFactory = _ => layerId
            };
        }

        private static ParallelAnnotationOptions BuildOptionsForLegacyRun(
            CadContext ctx, Transaction tr, LegacyRunExecution run,
            FillDrawingStyleSettings styleSettings)
        {
            bool isTray = run.Kind == RouteAnnotationTextKind.Tray;
            double curveOff = run.MeasuredCurveOffset
                ?? (isTray ? styleSettings.TrayLineOffset : styleSettings.ConduitLineOffset);
            double textOff = isTray
                ? styleSettings.TrayTextOffset : styleSettings.ConduitTextOffset;
            double textHeight = run.TextHeight > 0
                ? run.TextHeight
                : (isTray ? styleSettings.TrayTextHeight : styleSettings.ConduitTextHeight);
            bool above = run.MeasuredAbove
                ?? (isTray ? styleSettings.TrayAbove : styleSettings.ConduitAbove);
            short color = run.CurveColorIndex > 0
                ? run.CurveColorIndex
                : (isTray ? UncadLayerStandard.TrayColorIndex : (short)6);

            ObjectId layerId = ResolveTargetLayer(ctx, tr, run.CurveLayerId, isTray);
            return new ParallelAnnotationOptions
            {
                CurveOffset = curveOff,
                TextOffset = textOff,
                TextHeight = textHeight,
                Above = above,
                ColorIndex = color,
                AnnotationKind = isTray
                    ? UncadLayerStandard.TrayAnnotationKind
                    : UncadLayerStandard.ConduitAnnotationKind,
                LegacyLabelKey = AnnotationLabelPair.CollapseText,
                TargetLayerIdFactory = _ => layerId
            };
        }

        private static ObjectId ResolveTargetLayer(CadContext ctx, Transaction tr,
            ObjectId existingLayerId, bool isTray)
        {
            if (!existingLayerId.IsNull && existingLayerId.IsValid)
            {
                try
                {
                    LayerTableRecord layer = tr.GetObject(existingLayerId,
                        OpenMode.ForRead, false) as LayerTableRecord;
                    if (layer != null && !layer.IsErased
                        && !string.Equals(layer.Name, "0",
                            StringComparison.OrdinalIgnoreCase))
                    {
                        return existingLayerId;
                    }
                }
                catch { }
            }
            string governed = isTray
                ? UncadLayerStandard.TrayLayerName
                : UncadLayerStandard.ConduitLayerName;
            return LayerGovernorService.EnsureLayer(ctx, tr, governed);
        }

        private static void FallbackRetargetTaggedRun(Transaction tr, TaggedRunPlan run,
            Dictionary<string, string> hopHandleMap)
        {
            foreach (KeyValuePair<string, string> pair in hopHandleMap)
            {
                if (run.HostHandles.Any(h => string.Equals(h, pair.Key,
                    StringComparison.OrdinalIgnoreCase)))
                {
                    ParallelCurveAnnotator.RetargetHandles(tr, run.OldEntityIds,
                        pair.Key, pair.Value);
                }
            }
        }

        private static List<ObjectId> ResolveLiveHostIds(Database db, Transaction tr,
            IReadOnlyList<string> handles, Dictionary<string, string> hopHandleMap)
        {
            var result = new List<ObjectId>();
            var seen = new HashSet<ObjectId>();
            foreach (string rawHandle in handles ?? Array.Empty<string>())
            {
                string current = hopHandleMap.TryGetValue(rawHandle, out string hopped)
                    ? hopped : rawHandle;
                if (string.IsNullOrWhiteSpace(current)
                    || !long.TryParse(current.Trim(), NumberStyles.HexNumber,
                        CultureInfo.InvariantCulture, out long value))
                {
                    continue;
                }
                try
                {
                    ObjectId id = db.GetObjectId(false, new Handle(value), 0);
                    if (id.IsNull || !id.IsValid) continue;
                    Entity entity = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                    if (entity is Curve && !entity.IsErased && seen.Add(id))
                        result.Add(id);
                }
                catch { }
            }
            return result;
        }

        private static void EraseEntities(Transaction tr, IEnumerable<ObjectId> ids)
        {
            foreach (ObjectId id in ids ?? Array.Empty<ObjectId>())
            {
                if (id.IsNull || !id.IsValid) continue;
                try
                {
                    Entity entity = tr.GetObject(id, OpenMode.ForWrite, true) as Entity;
                    if (entity != null && !entity.IsErased) entity.Erase();
                }
                catch { }
            }
        }

        private static short ResolveEffectiveColor(Transaction tr, Entity entity,
            Dictionary<ObjectId, short> cache)
        {
            int idx = entity.ColorIndex;
            if (idx > 0 && idx < 256) return (short)idx;
            if (idx == 256 && !entity.LayerId.IsNull)
            {
                if (cache.TryGetValue(entity.LayerId, out short cached))
                    return cached;
                try
                {
                    LayerTableRecord layer = tr.GetObject(entity.LayerId,
                        OpenMode.ForRead, false) as LayerTableRecord;
                    short layerColor = (short)(layer?.Color?.ColorIndex ?? 7);
                    cache[entity.LayerId] = layerColor;
                    return layerColor;
                }
                catch { }
            }
            return 7;
        }

        private static bool IsTrayOrConduit(string kind)
            => string.Equals(kind, UncadLayerStandard.TrayAnnotationKind,
                   StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, UncadLayerStandard.ConduitAnnotationKind,
                   StringComparison.OrdinalIgnoreCase);

        private static string Signature(ParallelAnnotationOwnershipEntry entry)
            => (entry?.Kind ?? "").ToUpperInvariant() + "|"
                + string.Join("|", (entry?.HostHandles ?? new List<string>())
                    .OrderBy(handle => handle, StringComparer.OrdinalIgnoreCase));

        private static string ReadEntityCleanLabel(Transaction tr, ObjectId id,
            string fallback)
        {
            try
            {
                Entity entity = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                string cleaned = ReadCleanLabel(entity, out _);
                if (cleaned.Length > 0) return cleaned;
            }
            catch { }
            return FormatLabelLines(fallback);
        }

        private static string ReadCleanLabel(Entity entity, out double height)
        {
            height = 0;
            if (entity == null || entity.IsErased) return string.Empty;
            try
            {
                if (entity is DBText dbText)
                {
                    height = dbText.Height;
                    return (dbText.TextString ?? string.Empty).Trim();
                }
                if (entity is MText mText)
                {
                    height = mText.TextHeight;
                    return FormatLabelLines(TextParser.CleanMText(mText.Contents ?? string.Empty));
                }
            }
            catch { }
            return string.Empty;
        }

        private static string FormatLabelLines(string text)
        {
            List<string> lines = TextParser.SplitMTextLines(
                TextParser.CleanMText(text ?? string.Empty));
            if (lines.Count == 0) return string.Empty;
            if (lines.Count == 1) return lines[0];
            return string.Join(AnnotationLabelPair.Separator, lines);
        }

        private static string FirstLine(string text)
        {
            string normalized = (text ?? string.Empty)
                .Replace(AnnotationLabelPair.Separator, "\n")
                .Replace("\r\n", "\n");
            int nl = normalized.IndexOf('\n');
            return (nl >= 0 ? normalized.Substring(0, nl) : normalized).Trim();
        }
    }
}
