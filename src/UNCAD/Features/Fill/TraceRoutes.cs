using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Dwg;
using UNCAD.Core.Stat;
using UNCAD.Core.Trace;
using UNCAD.Infra;

namespace UNCAD.Features.Fill
{
    /// <summary>整批用一次 U1U 路线识别。定位依据与图面文字求和分离，几何关联绝不产生工程量。</summary>
    internal sealed class TraceRoutes
    {
        private sealed class FrameScan
        {
            internal readonly List<QuickLineCadSegment> Segments = new List<QuickLineCadSegment>();
            internal readonly List<RouteAnnotationTextEntity> Texts = new List<RouteAnnotationTextEntity>();
            internal readonly List<QuickLineUnboundLabel> Unbound = new List<QuickLineUnboundLabel>();
        }

        private readonly Dictionary<FrameRegionGroup, FrameScan> _frames;
        private readonly List<ParallelAnnotationOwnershipEntry> _outputs;
        private readonly double _gap;
        private readonly string _error;
        private readonly Dictionary<FrameRegionGroup, DeviceReserveMarkerReader.Result> _markers;

        internal DeviceReserveMarkerReader.Result Markers(FrameRegionGroup region)
            => _markers != null && _markers.TryGetValue(region, out var result) ? result : null;

        internal TraceRoutes(CadContext ctx, IReadOnlyList<FrameRegionGroup> regions,
            Func<FrameRegionGroup, bool> excludeSoleMarker)
        {
            try
            {
                var boundaries = regions.Select(r => r.Boundary).ToArray();
                _gap = QuickLineRouteSettings.GapTolerance();
                _markers = DeviceReserveMarkerReader.CollectByFrame(ctx, regions, excludeSoleMarker,
                    out var excludedMarkers);
                var scan = FillRouteInspectionStage.Scan(ctx, FillDrawingStyleSettings.Capture(), boundaries,
                    excludedMarkers);
                List<RouteAnnotationTextEntity> texts;
                using (var tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    _outputs = ParallelAnnotationOwnership.Collect(ctx, tr, null, boundaries, includeIncomplete: true);
                    texts = RouteAnnotationTextReader.Collect(ctx, tr, boundaries);
                    tr.Commit();
                }
                _frames = Partition(regions, scan, texts);
            }
            catch (Exception ex) when (!TraceRead.Cancelled(ex))
            {
                _error = "无法完成整批线路扫描，请单独选择图框重试。";
                Log.Warn("线路扫描失败 " + ex.GetType().Name);
            }
        }

        // CAD 只扫一次。把候选按图框预分组，后续 Inspect 仍做 U1U 的精确判定。
        // 保留原扫描顺序和边界交叠时的全部候选，不取最近框。平行输出仍须按整趟宿主解析。
        private static Dictionary<FrameRegionGroup, FrameScan> Partition(
            IReadOnlyList<FrameRegionGroup> regions, QuickLineScanResult scan,
            List<RouteAnnotationTextEntity> texts)
        {
            var frames = regions.ToDictionary(region => region, _ => new FrameScan());
            if (regions.Count == 1)
            {
                var only = frames[regions[0]];
                only.Segments.AddRange(scan.Segments);
                only.Texts.AddRange(texts);
                only.Unbound.AddRange(scan.UnboundLabels);
                return frames;
            }
            var index = new FrameRegionCollector.FrameBoundaryIndex(regions);
            foreach (var segment in scan.Segments)
            {
                double x = (segment.StartPoint.X + segment.EndPoint.X) / 2d;
                double y = (segment.StartPoint.Y + segment.EndPoint.Y) / 2d;
                foreach (var region in index.QueryPoint(x, y))
                    if (region.Boundary.Contains(x, y)) frames[region].Segments.Add(segment);
            }
            foreach (var text in texts)
            {
                // 长标注的插入点和外框中心可能不在同一图框。两者均送回原识别器复核。
                var a = text.Stamp.Anchor;
                var b = text.Stamp.Center;
                foreach (var region in index.QueryBounds(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y),
                    Math.Max(a.X, b.X), Math.Max(a.Y, b.Y)))
                    if (region.Boundary.Contains(a.X, a.Y) || region.Boundary.Contains(b.X, b.Y))
                        frames[region].Texts.Add(text);
            }
            // 孤立毫米标按统计实体归属，不能按几何中心把一条问题分发给相邻图框。
            if (scan.UnboundLabels.Count > 0)
            {
                var labels = scan.UnboundLabels.ToLookup(label => label.EntityId);
                foreach (var region in regions)
                    foreach (var id in region.EntityIds)
                        if (labels.Contains(id)) frames[region].Unbound.AddRange(labels[id]);
            }
            return frames;
        }

        internal Dictionary<(ObjectId Source, StatKind Kind), TraceRouteLink> Inspect(CadContext ctx, Transaction tr,
            FillSelection selection, TraceTargets targets, List<TraceEvidence> parts,
            IReadOnlyCollection<ObjectId> reserveMarkerIds)
        {
            var region = selection.Region;
            var byLabel = new Dictionary<(ObjectId, StatKind), TraceRouteLink>();
            void Flag(string title, string note, string source = "", string line = "")
                => parts.Add(new TraceEvidence(TraceKind.Issue, title, note,
                    handle: source.Length == 0 && line.Length == 0 ? region.Handle : source, line: line));
            if (_error != null)
            {
                Flag("线路未核对", _error);
                return byLabel;
            }
            FillRouteInspection inspection;
            try
            {
                var frame = _frames[region];
                inspection = FillRouteInspectionStage.Inspect(ctx, tr, region.EntityIds, frame.Segments,
                    region.Boundary, _outputs, frame.Texts, frame.Unbound, selection,
                    gapTolerance: _gap, includeLayerPlan: false, reserveMarkerIds: reserveMarkerIds);
            }
            catch (Exception ex) when (!TraceRead.Cancelled(ex))
            {
                Log.Warn("图框线路识别失败 " + ex.GetType().Name);
                Flag("线路未核对", "线路识别失败。请复查线段与标注后刷新。");
                return byLabel;
            }

            // 多个宿主时保留标注本身作定位依据，不任取其中一条线。
            void Link(ObjectId label, string key, StatKind kind = StatKind.Cable,
                bool byPosition = false, bool manualHop = false)
            {
                if (label.IsNull) return;
                var source = (label, kind);
                var link = new TraceRouteLink(key, byPosition, manualHop);
                byLabel[source] = byLabel.TryGetValue(source, out var prior) ? prior.Merge(link) : link;
            }
            var hosts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var segment in inspection.Segments)
            {
                string key = targets.Register(segment);
                if (segment.HasAmbiguousLabel)
                {
                    Link(segment.LabelId, "");
                    foreach (var label in segment.RestoredLabelIds ?? Array.Empty<ObjectId>())
                        Link(label, "");
                    if (segment.HasMillimetreLabel)
                        Flag("毫米标归属不明确", "同一线段存在冲突的长度标注，请核对。", line: key);
                    continue;
                }
                if (segment.HasMillimetreLabel)
                    Link(segment.LabelId, key, byPosition: segment.IsGeometricLabel,
                        manualHop: segment.IsManualHop);
                if (segment.HasMillimetreLabel && segment.PartIndex == 0 && inspection.ParallelOutputs.Count > 0)
                    foreach (ObjectId id in segment.PhysicalIds)
                        hosts.Add(id.Handle.ToString());
                foreach (var label in segment.RestoredLabelIds ?? Array.Empty<ObjectId>())
                    Link(label, key, byPosition: true, manualHop: segment.IsManualHop);
            }
            // 平行标注只关联本框元数据明确、与统计类别相符的唯一宿主。
            // 多段趟、拆腿、无效 RUN 和预览的就近恢复都不能指认某一根线。
            foreach (var output in inspection.ParallelOutputs)
            {
                if (output.InvalidRun || output.HostHandles.Count != 1 || !hosts.Contains(output.SourceHandle))
                    continue;
                if (StringComparer.OrdinalIgnoreCase.Equals(output.Kind, UncadLayerStandard.TrayAnnotationKind))
                    Link(output.EntityId, output.SourceHandle, StatKind.Bridge);
                else if (StringComparer.OrdinalIgnoreCase.Equals(output.Kind, UncadLayerStandard.ConduitAnnotationKind))
                    Link(output.EntityId, output.SourceHandle, StatKind.Conduit);
            }
            foreach (string key in inspection.UnlabelledSegmentHandles)
                Flag("线段缺少毫米标", "未识别到长度标注。请检查是否为电缆线段。", line: key);
            foreach (var label in inspection.UnboundLabels.Where(FillRouteRecognitionStage.IsReportableUnbound))
                if (label.IsAmbiguous)
                {
                    Link(label.EntityId, "");
                    Flag("毫米标归属不明确", "「" + label.Text + "」存在相互竞争的线段或标注，已跳过自动配对。请核对位置。",
                        targets.Register(label.EntityId));
                }
                else
                    Flag("毫米标未关联", "「" + label.Text + "」未找到对应线段。请核对标注位置。", targets.Register(label.EntityId));
            foreach (var error in FillRouteRecognitionStage.BuildAxisBlockIssues(selection))
                Flag("缺少轴位块", error);
            // 只从本框本轮确实扫描到的实体取定位目标，不按文字相同或旧来源句柄猜。
            if (inspection.AnnotationIssues.Count > 0)
            {
                var local = region.EntityIds.Concat(_frames[region].Texts.Select(t => t.EntityId))
                    .Where(id => !id.IsNull).Distinct().ToDictionary(id => id.Handle.ToString(),
                        StringComparer.OrdinalIgnoreCase);
                foreach (var issue in inspection.AnnotationIssues)
                    Flag(issue.Value.Title, issue.Value.Note, local.TryGetValue(issue.Key, out var id)
                        ? targets.Register(id) : "");
            }

            var connectivity = inspection.Connectivity;
            if (connectivity?.Components.Count > 1)
                Flag("线路不连续", connectivity.ToDisplayText(), line: connectivity.IsolatedSegmentIds.FirstOrDefault() ?? "");
            if (connectivity != null)
                foreach (var join in connectivity.GapJoins)
                    Flag("端点有间隙", $"与线段 {join.ConnectedSegmentId} 相距 {join.Gap:0.##}。预览按容差连接。",
                        line: join.SegmentId);
            return byLabel;
        }
    }
}
