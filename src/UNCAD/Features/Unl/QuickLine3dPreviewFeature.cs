using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Contracts;
using UNCAD.Core.Excel;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Cad.Frame;
using UNCAD.Core.Text;
using UNCAD.Infra;
using UNCAD.UI;

namespace UNCAD.Features.Unl
{
    /// <summary>
    /// Collects complete frames, reconstructs their U1L routes and shows the
    /// last refreshed machine axes in a read-only 3D preview.
    /// </summary>
    [Feature("unl-3d-preview", "U1L 三维预览",
        Commands = CommandIds.QuickLine3dPreviewFeatureCommands,
        Description = "框选完整图框并预览其中的 U1L 等测路线、机台上下游轴位。")]
    public sealed class QuickLine3dPreviewFeature : CommandBase
    {
        // 只在明显变慢时输出一行 [PERF]；正常单图框预览不写日志。
        private const long PerfThresholdMilliseconds = 500;

        private static readonly Lazy<AnnotationModelIndex> AnnotationModels =
            new Lazy<AnnotationModelIndex>(
                () => AnnotationModelIndex.Build(ListItemReader.ReadEmbedded()), true);

        // 3.3.8（用户指令「U1L3D 这个删掉 一个也不留」）：单图框预览命令
        // U1L3D 已整体摘除；批量 U13D 预览仅使用本地绘图和快照。
        [CommandMethod(CommandIds.Line3dBatchPreview, CommandFlags.UsePickSet)]
        public void BatchPreview() => Run(true);

        protected override void Execute(CadContext ctx)
        {
            // U1L3D 已于 3.3.8 摘除：无状态 Run() 入口不复存在，此重写只为
            // 满足抽象基类（不可达）。
            ctx.Write("\n[U13D] 请使用 U13D 框选图框批量预览。");
        }

        protected override void Execute(CadContext ctx, object state)
        {
            if (state is bool && (bool)state)
            {
                ExecuteBatch(ctx);
                return;
            }
            Execute(ctx);
        }

        private static void ExecuteBatch(CadContext ctx)
        {
            ProductMetadata.EnsureCommandAllowed(CommandIds.Line3dBatchPreview);
            ctx.Operation?.Transaction(OperationTransactionResult.NotApplicable);
            ObjectId[] selected = SelectionService.PickFirstOrPrompt(ctx,
                "\n[U13D] 框选多个完整图框: ", new TypedValue(0, "INSERT"));
            if (selected == null || selected.Length == 0)
            {
                ctx.Write("\n[U13D] 未选择图框，未生成预览。");
                ctx.Operation?.Cancel("未选择图框");
                return;
            }

            var perfWatch = Stopwatch.StartNew();
            FrameRegionCollection regions = FrameRegionCollector.CollectForLayout(ctx,
                selected);
            long collectMilliseconds = perfWatch.ElapsedMilliseconds;
            if (regions.Errors.Count > 0)
                throw new InvalidOperationException(string.Join("\n", regions.Errors));
            if (regions.Groups.Count == 0)
            {
                ctx.Write("\n[U13D] 未找到完整的 frame/frame_20260812/xframe/xframe_v2 图框。");
                ctx.Operation?.Fail("未找到完整图框");
                return;
            }

            perfWatch.Restart();
            IReadOnlyList<QuickLineCadSegment> scanned = QuickLineCadService.Scan(ctx,
                new QuickLineScanOptions
                {
                    IncludeUnlabelled = true,
                    RecognizeManualHops = true,
                    SplitMultiLabelLines = Settings.GetBool(ConfigKeys.FillSplitMultiLabelLines, true),
                    FrameBoundaries = regions.Groups.Select(group => group.Boundary).ToArray()
                });
            long scanMilliseconds = perfWatch.ElapsedMilliseconds;
            var frames = new List<BatchFrameData>();
            var ordered = regions.Groups
                .OrderBy(item => item.Boundary,
                    Comparer<FrameRectangle>.Create(FrameRectangle.CompareReadingOrder))
                .ThenBy(item => item.Handle, StringComparer.OrdinalIgnoreCase)
                .ToList();
            // 逐帧对整份扫描结果做 Where 过滤是 O(图框×线段)：1000 图框 × 数千线段
            // 时白白重复扫描百万元素。先把实体归属到图框，再按扫描顺序一次分桶，
            // 每个图框拿到的线段顺序与原来的 Where 完全相同。
            List<List<QuickLineCadSegment>> labelledByFrame =
                BucketLabelledLinesByFrame(ordered, scanned);

            perfWatch.Restart();
            using (Transaction transaction = ctx.Db.TransactionManager.StartTransaction())
            {
                var definitions = new CadBlockDefinitionReader(transaction);
                for (int frameIndex = 0; frameIndex < ordered.Count; frameIndex++)
                {
                    FrameRegionGroup region = ordered[frameIndex];
                    var frame = new BatchFrameData
                    {
                        Id = string.IsNullOrWhiteSpace(region.Handle)
                            ? "FRAME-" + frames.Count.ToString()
                            : region.Handle,
                        Boundary = region.Boundary,
                        Diagnostics = new List<string>()
                    };
                    try
                    {
                        frame.Identity = FrameIdentityReader.ReadIdentity(transaction,
                            region, definitions);
                    }
                    catch (System.Exception ex)
                    {
                        frame.Diagnostics.Add("图框身份读取失败：" + ex.Message);
                    }

                    frame.Labelled = labelledByFrame[frameIndex];
                    FillSelection selection = FillSelectionCollector.Split(transaction,
                        region.EntityIds.ToArray(), true, definitions);
                    frame.DownstreamAnchor = ReadAnchorPoint(transaction,
                        selection.DeviceBlockIds, selection.DownstreamAxisBlockIds);
                    frame.UpstreamAnchor = ReadAnchorPoint(transaction,
                        selection.UpstreamInfoBlockIds, selection.UpstreamAxisBlockIds);
                    frame.Bridges = ReadBridges(transaction, region);
                    frames.Add(frame);
                }
                transaction.Commit();
            }
            long inspectMilliseconds = perfWatch.ElapsedMilliseconds;

            perfWatch.Restart();
            double gapTolerance = QuickLineRouteSettings.GapTolerance();
            LoadMachines(frames);
            foreach (BatchFrameData frame in frames)
            {
                if (frame.Labelled.Count == 0)
                {
                    frame.Diagnostics.Add("当前图框内没有带毫米标注的 U1L 线段。");
                    continue;
                }
                try
                {
                    // 一个图框只建一次端点图：场景、路线端点锚定和路线分组
                    // 以前各自重建同一张图（每帧 3 次多余的全量图构建）。
                    frame.Graph = BuildRouteGraph(frame.Labelled, gapTolerance);
                    frame.Scene = BuildScene(frame.Labelled, frame.Graph);
                    frame.Diagnostics.AddRange(frame.Scene.Diagnostics);
                }
                catch (System.Exception ex)
                {
                    frame.Diagnostics.Add("U1L 路由重建失败：" + ex.Message);
                }
                if (frame.Scene != null)
                    frame.RouteAnchors = ResolveRouteAnchorPositions(
                        frame.Scene, frame.Graph,
                        frame.DownstreamAnchor, frame.UpstreamAnchor,
                        frame.Diagnostics);
            }

            if (frames.All(item => item.Scene == null))
            {
                ctx.Write("\n[U13D] 选中的图框内没有可识别的等测 U1L 路由。");
                ctx.Operation?.Fail("选中的图框内没有可识别的等测 U1L 路由");
                return;
            }

            long sceneMilliseconds = perfWatch.ElapsedMilliseconds;
            perfWatch.Restart();
            var axisLayout = PlantAxisSettings.Current(message => ctx.Write("\n[U13D] " + message));
            Dictionary<string, object> envelope = BuildBatchEnvelope(frames, axisLayout);
            long envelopeMilliseconds = perfWatch.ElapsedMilliseconds;
            long perfTotal = collectMilliseconds + scanMilliseconds
                + inspectMilliseconds + sceneMilliseconds + envelopeMilliseconds;
            if (perfTotal >= PerfThresholdMilliseconds)
            {
                Log.Info("[PERF] U13D total=" + perfTotal + "ms"
                    + " collect=" + collectMilliseconds + "ms"
                    + " scan=" + scanMilliseconds + "ms"
                    + " inspect=" + inspectMilliseconds + "ms"
                    + " scene=" + sceneMilliseconds + "ms"
                    + " envelope=" + envelopeMilliseconds + "ms"
                    + " frames=" + frames.Count
                    + " scanned=" + scanned.Count);
            }
            UNCAD.UI.ModalWindowHost.Show(new QuickLine3dWindow(envelope));
            ctx.Operation?.Complete("只读预览 " + frames.Count(item => item.Scene != null)
                + " / " + frames.Count + " 个图框");
        }

        private static QuickLineIsometricScene BuildScene(
            IReadOnlyList<QuickLineCadSegment> labelled, QuickLineGraph graph)
        {
            var distances = labelled.ToDictionary(
                item => item.Key,
                item => item.LabelMillimetres.Value,
                StringComparer.OrdinalIgnoreCase);
            var completed = new HashSet<string>(labelled
                .Where(item => item.HasCompletionMarker)
                .Select(item => item.Key),
                StringComparer.OrdinalIgnoreCase);
            return QuickLineIsometricSceneBuilder.BuildMetricPreview(graph, distances,
                completed);
        }

        /// <summary>
        /// 一次扫描得到整批线段后，按图框把带毫米标注的线段分桶。
        /// 逐帧 Where 过滤是 O(图框×线段)，分桶后是 O(线段+图框实体)，
        /// 而且每个图框内的线段顺序保持扫描顺序（与旧实现一致）。
        /// </summary>
        private static List<List<QuickLineCadSegment>> BucketLabelledLinesByFrame(
            IReadOnlyList<FrameRegionGroup> orderedGroups,
            IReadOnlyList<QuickLineCadSegment> scanned)
        {
            var frameIndexById = new Dictionary<ObjectId, List<int>>();
            for (int frameIndex = 0; frameIndex < orderedGroups.Count; frameIndex++)
            {
                FrameRegionGroup group = orderedGroups[frameIndex];
                if (group?.EntityIds == null) continue;
                foreach (ObjectId id in group.EntityIds)
                {
                    if (!frameIndexById.TryGetValue(id, out List<int> owners))
                    {
                        owners = new List<int>(1);
                        frameIndexById[id] = owners;
                    }
                    if (!owners.Contains(frameIndex)) owners.Add(frameIndex);
                }
            }

            var result = new List<List<QuickLineCadSegment>>(orderedGroups.Count);
            for (int frameIndex = 0; frameIndex < orderedGroups.Count; frameIndex++)
                result.Add(new List<QuickLineCadSegment>());
            foreach (QuickLineCadSegment segment in scanned ??
                Array.Empty<QuickLineCadSegment>())
            {
                if (segment == null || !segment.HasMillimetreLabel) continue;
                if (!frameIndexById.TryGetValue(segment.LineId, out List<int> owners))
                    continue;
                foreach (int frameIndex in owners) result[frameIndex].Add(segment);
            }
            return result;
        }

        /// <summary>
        /// 由同一份 U1L 线段快照构建端点图。批量场景构建里场景重建、端点锚定
        /// 和路线分组必须共用这一张图，否则每帧要重复三次全量建图。
        /// D-058：与 U1U 预览同一口径——带毫米标的线段按 U1SET 断口容差相接。
        /// </summary>
        private static QuickLineGraph BuildRouteGraph(
            IReadOnlyList<QuickLineCadSegment> labelled, double gapTolerance)
            => QuickLineRouteConnector.Build((labelled ?? Array.Empty<QuickLineCadSegment>())
                .Select(item => new QuickLineSegment(
                    item.Key,
                    new QuickLinePoint(item.StartPoint.X, item.StartPoint.Y),
                    new QuickLinePoint(item.EndPoint.X, item.EndPoint.Y))),
                gapTolerance).Graph;

        private static Dictionary<string, string> BuildRouteGroupIds(
            IReadOnlyList<QuickLineCadSegment> labelled, QuickLineGraph graph)
        {
            var result = new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int routeNumber = 0;
            foreach (QuickLineSegment segment in graph.Segments)
            {
                if (!visited.Add(segment.Id)) continue;
                string group = "R" + (++routeNumber).ToString();
                var queue = new Queue<string>();
                queue.Enqueue(segment.Id);
                while (queue.Count > 0)
                {
                    string current = queue.Dequeue();
                    result[current] = group;
                    foreach (QuickLineConnection connection in graph.GetConnections(current))
                        if (visited.Add(connection.ConnectedSegmentId))
                            queue.Enqueue(connection.ConnectedSegmentId);
                }
            }
            return result;
        }

        // 一次批量取本地快照，避免同一预览中不同图框读到刷新前后的不同版本。
        private static void LoadMachines(IEnumerable<BatchFrameData> frames)
        {
            var targets = frames.Where(frame => frame.Identity != null && frame.Labelled.Count > 0)
                .ToList();
            if (targets.Count == 0) return;
            string source = Settings.Get(ConfigKeys.FillExcelPath, "").Trim();
            string failure;
            try
            {
                if (source.Length == 0)
                    failure = "尚未配置机台工作簿；请在 U1SET 中配置并刷新数据。";
                else if (!MachineWorkbookSource.TryGetSnapshot(source, out var snapshot))
                    failure = "机台工作簿尚无成功的 SQLite 快照；请执行 U1DATA 刷新。";
                else
                {
                    var store = MachineWorkbookSnapshotStore.Default;
                    var rows = store.ReadRowsForMachines(source, targets.Select(frame => frame.Identity.MachineId))
                        .ToLookup(row => row.MachineId, IdentityTextNormalizer.Comparer);
                    store.ValidateSnapshot(source, snapshot);
                    foreach (var frame in targets)
                    {
                        frame.Machine = ExistingFillIdentityResolver.MatchMachine(frame.Identity,
                            rows[frame.Identity.MachineId], out string error);
                        if (frame.Machine == null) frame.Diagnostics.Add(error);
                    }
                    return;
                }
            }
            catch (System.Exception ex)
            {
                failure = "读取机台 SQLite 快照失败：" + ex.Message;
            }
            foreach (var frame in targets) frame.Diagnostics.Add(failure);
        }

        private static List<BridgePreviewInfo> ReadBridges(Transaction transaction,
            FrameRegionGroup region)
        {
            var bySource = new Dictionary<string, BridgePreviewInfo>(
                StringComparer.OrdinalIgnoreCase);
            var unlinked = new List<BridgePreviewInfo>();
            if (transaction == null || region == null) return unlinked;

            foreach (ObjectId id in region.EntityIds.Distinct())
            {
                Entity entity;
                try
                {
                    entity = transaction.GetObject(id, OpenMode.ForRead, true) as Entity;
                }
                catch
                {
                    continue;
                }
                if (entity == null || entity.IsErased) continue;

                bool tagged = ParallelAnnotationMetadata.TryRead(entity, out string kind,
                    out string sourceHandle);
                bool generated = string.Equals(kind, "U1Q",
                    StringComparison.OrdinalIgnoreCase);
                if (tagged && !generated) continue;
                if (generated && entity is Curve curve)
                {
                    BridgePreviewInfo bridge = GetOrCreateBridge(bySource,
                        sourceHandle);
                    try
                    {
                        bridge.GeometryLengthMm = Math.Max(bridge.GeometryLengthMm,
                            Math.Abs(curve.GetDistanceAtParameter(curve.EndParam)
                                - curve.GetDistanceAtParameter(curve.StartParam)));
                    }
                    catch { }
                    continue;
                }

                if (!(entity is DBText) && !(entity is MText)) continue;
                string raw = entity is DBText dbText
                    ? dbText.TextString : ((MText)entity).Contents;
                if (!TryReadBridgeLength(raw, out string spec,
                    out double millimetres)) continue;

                BridgePreviewInfo label = string.IsNullOrWhiteSpace(sourceHandle)
                    ? new BridgePreviewInfo()
                    : GetOrCreateBridge(bySource, sourceHandle);
                label.Spec = spec;
                label.LabelLengthMm = millimetres;
                label.SourceHandle = sourceHandle ?? string.Empty;
                if (string.IsNullOrWhiteSpace(sourceHandle))
                    unlinked.Add(label);
            }

            var result = bySource.Values
                .Concat(unlinked)
                .Where(item => item.LabelLengthMm > 0 || item.GeometryLengthMm > 0)
                .ToList();
            foreach (BridgePreviewInfo bridge in result)
                if (bridge.LabelLengthMm <= 0)
                    bridge.LabelLengthMm = bridge.GeometryLengthMm;
            return result;
        }

        private static BridgePreviewInfo GetOrCreateBridge(
            IDictionary<string, BridgePreviewInfo> values, string sourceHandle)
        {
            string key = sourceHandle ?? string.Empty;
            if (!values.TryGetValue(key, out BridgePreviewInfo result))
            {
                result = new BridgePreviewInfo { SourceHandle = key };
                values[key] = result;
            }
            return result;
        }

        private static bool TryReadBridgeLength(string raw, out string spec,
            out double millimetres)
        {
            spec = null;
            millimetres = 0;
            string clean = TextParser.CleanMText(raw ?? string.Empty);
            List<string> lines = TextParser.SplitMTextLines(clean);
            List<string> collapsed = AnnotationLabelPair.CollapseStatisticsLines(lines);
            foreach (string line in collapsed)
            {
                if (TextParser.TryExtractBridgeLabel(line, 250.0,
                    out spec, out double grids))
                {
                    millimetres = grids * 250.0;
                    return millimetres > 0;
                }
                MatchBoqBridgeModel(line, out spec, out millimetres);
                if (!string.IsNullOrWhiteSpace(spec) && millimetres > 0)
                    return true;
            }
            return false;
        }

        private static void MatchBoqBridgeModel(string line, out string spec,
            out double millimetres)
        {
            spec = null;
            millimetres = 0;
            string value = (line ?? string.Empty).Trim();
            int split = value.LastIndexOf(' ');
            if (split <= 0) return;
            string model = value.Substring(0, split).Trim();
            string length = value.Substring(split + 1).Trim();
            if (!TextParser.IsBareLengthToken(length)) return;
            if (!AnnotationModels.Value.TryCollapse(model, length,
                out string legacy)
                || !TextParser.TryExtractBridgeLabel(legacy, 250.0,
                    out spec, out double grids)) return;
            millimetres = grids * 250.0;
        }

        private static Dictionary<string, object> BuildBatchEnvelope(
            IReadOnlyList<BatchFrameData> frames, PlantAxisLayout axisLayout)
        {
            var inputs = frames.Select(item => new QuickLineAxisPlacementInput(
                item.Id, item.Machine?.DownstreamAxis ?? string.Empty,
                item.Machine?.UpstreamAxis ?? string.Empty)).ToList();
            IReadOnlyList<QuickLineAxisPlacement> placements =
                QuickLineAxisPlacementPlanner.Plan(inputs, layout: axisLayout);
            var placementById = placements.ToDictionary(item => item.Id,
                StringComparer.OrdinalIgnoreCase);
            var nodes = new List<object>();
            var segments = new List<object>();
            var bridgeValues = new List<object>();
            var frameValues = new List<object>();
            var directionMarkers = new List<object>();
            var diagnostics = new List<string>();
            QuickLineAxisGrid batchAxes = QuickLineAxisGridPlanner.PlanCombined(inputs, layout: axisLayout);
            diagnostics.AddRange(batchAxes.Diagnostics);
            int routeFrameCount = 0;
            int frameIndex = 0;

            foreach (BatchFrameData frame in frames)
            {
                if (!placementById.TryGetValue(frame.Id,
                    out QuickLineAxisPlacement placement))
                    continue;
                string circuitName = frame.Machine?.CircuitName
                    ?? frame.Identity?.DeviceName ?? string.Empty;
                diagnostics.AddRange(frame.Diagnostics.Select(item =>
                    "图框 " + frame.Id + "：" + item));
                diagnostics.AddRange(placement.Diagnostics.Select(item =>
                    "图框 " + frame.Id + "：" + item));
                QuickLineAxisGrid axes = QuickLineAxisGridPlanner.Plan(
                    frame.Machine?.UpstreamAxis, frame.Machine?.DownstreamAxis, layout: axisLayout);
                diagnostics.AddRange(axes.Diagnostics.Select(item =>
                    "图框 " + frame.Id + "：" + item));

                string framePrefix = "F" + (++frameIndex) + "_";
                Dictionary<string, string> routeGroups = frame.Graph == null
                    ? new Dictionary<string, string>()
                    : BuildRouteGroupIds(frame.Labelled, frame.Graph);
                double sceneOffsetX = placement.OffsetXMillimetres;
                double sceneOffsetY = placement.OffsetYMillimetres;
                if (frame.RouteAnchors != null
                    && frame.RouteAnchors.TryGetValue("downstream",
                        out QuickLineSpatialPoint downstreamPoint))
                {
                    // BuildAll roots a scene at the first collected segment. Move
                    // that arbitrary local origin so the resolved downstream node
                    // lands on the workbook axis placement.
                    sceneOffsetX -= downstreamPoint.X;
                    sceneOffsetY -= downstreamPoint.Y;
                }
                var nodeMap = new Dictionary<string, string>(
                    StringComparer.OrdinalIgnoreCase);
                if (frame.Scene != null)
                {
                    routeFrameCount++;
                    foreach (QuickLineIsometricNode node in frame.Scene.Nodes)
                    {
                        string nodeId = framePrefix + node.Id;
                        nodeMap[node.Id] = nodeId;
                        nodes.Add(new Dictionary<string, object>
                        {
                            ["id"] = nodeId,
                            ["position"] = new Dictionary<string, object>
                            {
                                ["x"] = node.Position.X + sceneOffsetX,
                                ["y"] = node.Position.Y + sceneOffsetY,
                                ["z"] = node.Position.Z
                            }
                        });
                    }
                    foreach (QuickLineIsometricSegment segment in frame.Scene.Segments)
                    {
                        string routeId = framePrefix + segment.Id;
                        segments.Add(new Dictionary<string, object>
                        {
                            ["id"] = routeId,
                            ["frameId"] = frame.Id,
                            ["frameLabel"] = string.IsNullOrWhiteSpace(
                                frame.Identity?.MachineId)
                                    ? frame.Id : frame.Identity.MachineId,
                            ["circuitName"] = circuitName,
                            ["startNodeId"] = nodeMap[segment.StartNodeId],
                            ["endNodeId"] = nodeMap[segment.EndNodeId],
                            ["routeGroupId"] = framePrefix
                                + (routeGroups.TryGetValue(segment.Id,
                                    out string routeGroup) ? routeGroup : "R0"),
                            ["axis"] = segment.Axis.ToString(),
                            ["distanceMm"] = segment.DistanceMillimetres,
                            ["displayDistanceMm"] = segment.DisplayDistanceMillimetres
                        });
                    }
                }

                frameValues.Add(new Dictionary<string, object>
                {
                    ["id"] = frame.Id,
                    ["machineId"] = frame.Identity?.MachineId ?? string.Empty,
                    ["deviceName"] = circuitName,
                    ["upstreamAxis"] = frame.Machine?.UpstreamAxis ?? string.Empty,
                    ["downstreamAxis"] = frame.Machine?.DownstreamAxis ?? string.Empty,
                    ["offsetXMillimetres"] = placement.OffsetXMillimetres,
                    ["offsetYMillimetres"] = placement.OffsetYMillimetres,
                    ["resolvedAxis"] = placement.Resolved
                });
                directionMarkers.AddRange(BuildDirectionMarkers(
                    frame.Id,
                    string.IsNullOrWhiteSpace(frame.Identity?.MachineId)
                        ? frame.Id : frame.Identity.MachineId,
                    circuitName,
                    axes,
                    sceneOffsetX,
                    sceneOffsetY,
                    frame.RouteAnchors));

                // 桥架关联只查一次场景线段集合，不再对每个桥架线性扫描整条路线。
                HashSet<string> sceneSegmentIds = new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);
                if (frame.Scene != null)
                    foreach (QuickLineIsometricSegment segment in frame.Scene.Segments)
                        sceneSegmentIds.Add(segment.Id);
                foreach (BridgePreviewInfo bridge in frame.Bridges)
                {
                    string routeId = string.Empty;
                    bool associated = bridge.SourceHandle != null
                        && sceneSegmentIds.Contains(bridge.SourceHandle);
                    if (associated)
                        routeId = framePrefix + bridge.SourceHandle;
                    bridgeValues.Add(new Dictionary<string, object>
                    {
                        ["frameId"] = frame.Id,
                        ["spec"] = bridge.Spec ?? "桥架",
                        ["lengthMm"] = bridge.LengthMm,
                        ["lengthM"] = bridge.LengthMm / 1000.0,
                        ["sourceLineHandle"] = bridge.SourceHandle ?? string.Empty,
                        ["routeId"] = routeId,
                        ["associated"] = associated
                    });
                }
            }

            var sceneValue = new Dictionary<string, object>
            {
                ["rootNodeId"] = nodes.Count > 0
                    ? Convert.ToString(((Dictionary<string, object>)nodes[0])["id"])
                    : "N1",
                ["projectionMode"] = "Auto",
                ["nodes"] = nodes.ToArray(),
                ["segments"] = segments.ToArray(),
                ["directionMarkers"] = directionMarkers.ToArray(),
                ["diagnostics"] = diagnostics.ToArray()
            };
            return new Dictionary<string, object>
            {
                ["type"] = "initialize",
                ["schemaVersion"] = 2,
                ["mode"] = "batch",
                ["scene"] = sceneValue,
                ["frames"] = frameValues.ToArray(),
                ["bridges"] = bridgeValues.ToArray(),
                ["axisGrid"] = new Dictionary<string, object>
                {
                    ["upstreamAxis"] = batchAxes.UpstreamAxis,
                    ["downstreamAxis"] = batchAxes.DownstreamAxis,
                    ["spacingMillimetres"] = batchAxes.SpacingMillimetres,
                    ["spacingDescription"] = axisLayout.Description,
                    ["numericMarks"] = batchAxes.NumericMarks.Select(item => (object)
                        new Dictionary<string, object>
                        {
                            ["label"] = item.Label,
                            ["offsetMillimetres"] = item.OffsetMillimetres
                        }).ToArray(),
                    ["alphabeticMarks"] = batchAxes.AlphabeticMarks.Select(item => (object)
                        new Dictionary<string, object>
                        {
                            ["label"] = item.Label,
                            ["offsetMillimetres"] = item.OffsetMillimetres
                        }).ToArray(),
                    ["diagnostics"] = diagnostics.ToArray()
                },
                ["metadata"] = new Dictionary<string, object>
                {
                    ["frameCount"] = frames.Count,
                    ["routeFrameCount"] = routeFrameCount
                },
                ["diagnostics"] = diagnostics.ToArray()
            };
        }

        private sealed class BatchFrameData
        {
            public string Id { get; set; }
            public FrameRectangle Boundary { get; set; }
            public ExistingFillIdentity Identity { get; set; }
            public MachineRow Machine { get; set; }
            public List<QuickLineCadSegment> Labelled { get; set; }
                = new List<QuickLineCadSegment>();
            /// <summary>本帧唯一的端点图，场景/锚定/路线分组共用。</summary>
            public QuickLineGraph Graph { get; set; }
            public QuickLineIsometricScene Scene { get; set; }
            public QuickLinePoint? DownstreamAnchor { get; set; }
            public QuickLinePoint? UpstreamAnchor { get; set; }
            public IReadOnlyDictionary<string, QuickLineSpatialPoint> RouteAnchors
                { get; set; }
            public List<BridgePreviewInfo> Bridges { get; set; }
                = new List<BridgePreviewInfo>();
            public List<string> Diagnostics { get; set; }
                = new List<string>();
        }

        private sealed class BridgePreviewInfo
        {
            public string SourceHandle { get; set; } = string.Empty;
            public string Spec { get; set; } = string.Empty;
            public double LabelLengthMm { get; set; }
            public double GeometryLengthMm { get; set; }
            public double LengthMm => LabelLengthMm > 0
                ? LabelLengthMm : GeometryLengthMm;
        }

        internal static IReadOnlyList<object> BuildDirectionMarkers(
            string frameId, string frameLabel, string circuitName,
            QuickLineAxisGrid axes, double offsetX, double offsetY,
            IReadOnlyDictionary<string, QuickLineSpatialPoint> routeAnchors = null)
        {
            var result = new List<object>();
            // 快照缺失或轴位无效并不影响由连接块唯一确定的两个真实端点。
            if (routeAnchors != null
                && routeAnchors.TryGetValue("downstream", out QuickLineSpatialPoint device)
                && routeAnchors.TryGetValue("upstream", out QuickLineSpatialPoint panel))
            {
                result.Add(DirectionMarker("downstream", "下游", axes?.DownstreamAxis,
                    frameId, frameLabel, circuitName, offsetX + device.X, offsetY + device.Y, device.Z));
                result.Add(DirectionMarker("upstream", "上游", axes?.UpstreamAxis,
                    frameId, frameLabel, circuitName, offsetX + panel.X, offsetY + panel.Y, panel.Z));
                return result;
            }
            if (axes == null
                || !QuickLineAxisGridPlanner.TryParseAxis(axes.DownstreamAxis,
                    out QuickLineAxisCoordinate downstream, axes.Layout)
                || !QuickLineAxisGridPlanner.TryParseAxis(axes.UpstreamAxis,
                    out QuickLineAxisCoordinate upstream, axes.Layout))
                return result;

            double downstreamX = FindAxisOffset(axes.NumericMarks,
                downstream.Number.ToString());
            double upstreamX = FindAxisOffset(axes.NumericMarks,
                upstream.Number.ToString());
            double downstreamY = FindAxisOffset(axes.AlphabeticMarks,
                downstream.Letter);
            double upstreamY = FindAxisOffset(axes.AlphabeticMarks,
                upstream.Letter);
            result.Add(DirectionMarker("downstream", "下游",
                axes.DownstreamAxis, frameId, frameLabel, circuitName,
                offsetX + downstreamX, offsetY + downstreamY));
            result.Add(DirectionMarker("upstream", "上游",
                axes.UpstreamAxis, frameId, frameLabel, circuitName,
                offsetX + upstreamX, offsetY + upstreamY));
            return result;
        }

        private static double FindAxisOffset(
            IReadOnlyList<QuickLineAxisMark> marks, string label)
        {
            QuickLineAxisMark mark = (marks ?? Array.Empty<QuickLineAxisMark>())
                .FirstOrDefault(item => string.Equals(item.Label, label,
                    StringComparison.OrdinalIgnoreCase));
            return mark?.OffsetMillimetres ?? 0.0;
        }

        private static object DirectionMarker(string kind, string title,
            string axis, string frameId, string frameLabel, string circuitName,
            double x, double y, double z = 0.0)
        {
            return new Dictionary<string, object>
            {
                ["kind"] = kind,
                ["title"] = title,
                ["axis"] = axis ?? string.Empty,
                ["frameId"] = frameId ?? string.Empty,
                ["frameLabel"] = frameLabel ?? string.Empty,
                ["circuitName"] = circuitName ?? string.Empty,
                ["position"] = new Dictionary<string, object>
                {
                    ["x"] = x,
                    ["y"] = y,
                    ["z"] = z
                }
            };
        }

        private static QuickLinePoint? ReadAnchorPoint(Transaction transaction,
            IEnumerable<ObjectId> primary, IEnumerable<ObjectId> fallback)
        {
            if (transaction == null) return null;
            IEnumerable<ObjectId> ids = (primary ?? Enumerable.Empty<ObjectId>())
                .Concat(fallback ?? Enumerable.Empty<ObjectId>())
                .Distinct();
            foreach (ObjectId id in ids)
            {
                BlockReference block;
                try
                {
                    block = transaction.GetObject(id, OpenMode.ForRead, true)
                        as BlockReference;
                }
                catch
                {
                    continue;
                }
                if (block == null || block.IsErased) continue;
                try
                {
                    return new QuickLinePoint(block.Position.X, block.Position.Y);
                }
                catch
                {
                    // A damaged proxy block should not prevent route preview.
                }
            }
            return null;
        }

        internal static IReadOnlyDictionary<string, QuickLineSpatialPoint> ResolveRouteAnchorPositions(
            QuickLineIsometricScene scene, QuickLineGraph graph,
            QuickLinePoint? downstreamAnchor, QuickLinePoint? upstreamAnchor,
            ICollection<string> diagnostics)
        {
            var result = new Dictionary<string, QuickLineSpatialPoint>(StringComparer.OrdinalIgnoreCase);
            if (downstreamAnchor == null && upstreamAnchor == null)
            {
                diagnostics.Add("图框没有可定位的设备块或上游块，标记按轴位显示。");
                return result;
            }

            var terminals = new List<QuickLineRouteEndpointCandidate>();
            foreach (QuickLineIsometricSegment segment in scene.Segments)
            {
                QuickLineSegment line = graph.GetSegment(segment.Id);
                if (graph.GetConnections(segment.Id, QuickLineEndpoint.Start).Count == 0)
                    terminals.Add(new QuickLineRouteEndpointCandidate(
                        segment.Id, segment.StartNodeId, line.Start));
                if (graph.GetConnections(segment.Id, QuickLineEndpoint.End).Count == 0)
                    terminals.Add(new QuickLineRouteEndpointCandidate(
                        segment.Id, segment.EndNodeId, line.End));
            }

            // D-026：不传闭环折点作为候选。U13D 的轴位回退由共享轴网负责；
            // 这里只按块匹配开口末端，一端缺块时允许两端点路线唯一补全。
            var direction = QuickLineRouteDirectionPlanner.ResolveFromAnchors(scene, terminals,
                Array.Empty<QuickLineRouteEndpointCandidate>(),
                upstreamAnchor.HasValue ? new[] { upstreamAnchor.Value } : null,
                downstreamAnchor.HasValue ? new[] { downstreamAnchor.Value } : null, null, null);
            if (!direction.IsResolved)
            {
                foreach (string reason in direction.Diagnostics) diagnostics.Add(reason);
                diagnostics.Add("不能唯一定位上下游端点，标记按轴位显示。");
                return result;
            }
            foreach (QuickLineIsometricNode node in scene.Nodes)
            {
                if (node.Id == direction.DownstreamNodeId) result["downstream"] = node.Position;
                if (node.Id == direction.UpstreamNodeId) result["upstream"] = node.Position;
            }
            return result;
        }

    }
}
