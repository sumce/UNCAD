using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Geometry;
using UNCAD.Core.Trace;
using UNCAD.Infra;

namespace UNCAD.Features.Fill
{
    /// <summary>整批用一次 U1U 路线识别。定位依据与图面文字求和分离，几何关联绝不产生工程量。</summary>
    internal sealed class TraceRoutes
    {
        private readonly QuickLineScanResult _scan;
        private readonly List<ParallelAnnotationOwnershipEntry> _outputs;
        private readonly List<RouteAnnotationTextEntity> _texts;
        private readonly double _gap;
        private readonly string _error;

        internal TraceRoutes(CadContext ctx, FrameRectangle[] boundaries)
        {
            try
            {
                _gap = QuickLineRouteSettings.GapTolerance();
                _scan = FillRouteInspectionStage.Scan(ctx, FillDrawingStyleSettings.Capture(), boundaries);
                using (var tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    _outputs = ParallelAnnotationOwnership.Collect(ctx, tr, null, boundaries);
                    _texts = RouteAnnotationTextReader.Collect(ctx, tr, boundaries);
                    tr.Commit();
                }
            }
            catch (Exception ex) when (!TraceRead.Cancelled(ex))
            {
                _error = "无法完成整批线路扫描，请单独选择图框重试。";
                Log.Warn("线路扫描失败 " + ex.GetType().Name);
            }
        }

        internal Dictionary<ObjectId, string> Inspect(CadContext ctx, Transaction tr,
            FillSelection selection, TraceTargets targets, List<TraceEvidence> parts)
        {
            var region = selection.Region;
            var byLabel = new Dictionary<ObjectId, string>();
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
                inspection = FillRouteInspectionStage.Inspect(ctx, tr, region.EntityIds, _scan.Segments,
                    region.Boundary, _outputs, _texts, _scan.UnboundLabels, selection,
                    gapTolerance: _gap, includeLayerPlan: false);
            }
            catch (Exception ex) when (!TraceRead.Cancelled(ex))
            {
                Log.Warn("图框线路识别失败 " + ex.GetType().Name);
                Flag("线路未核对", "线路识别失败。请复查线段与标注后刷新。");
                return byLabel;
            }

            // 多个宿主时保留标注本身作定位依据，不任取其中一条线。
            void Link(ObjectId label, string key)
            {
                if (label.IsNull) return;
                if (byLabel.TryGetValue(label, out string prior) && prior != key)
                    byLabel[label] = "";
                else byLabel[label] = key;
            }
            foreach (var segment in inspection.Segments)
            {
                targets.Register(segment);
                if (segment.HasMillimetreLabel) Link(segment.LabelId, segment.Key);
                foreach (var label in segment.RestoredLabelIds ?? Array.Empty<ObjectId>())
                    Link(label, segment.Key);
            }
            foreach (string key in inspection.UnlabelledSegmentHandles)
                Flag("线段缺少毫米标", "未识别到长度标注。请检查是否为电缆线段。", line: key);
            foreach (var label in inspection.UnboundLabels.Where(FillRouteRecognitionStage.IsReportableUnbound))
                Flag("毫米标未关联", "「" + label.Text + "」未找到对应线段。请核对标注位置。", targets.Register(label.EntityId));
            foreach (var error in FillRouteRecognitionStage.BuildAxisBlockIssues(selection))
                Flag("缺少轴位块", error);
            foreach (string text in inspection.OrphanAnnotations)
                Flag("标注缺少宿主", "桥架或线管标注「" + text + "」没有找到对应线路。");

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
