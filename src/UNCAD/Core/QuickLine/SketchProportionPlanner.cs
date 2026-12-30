using System;
using System.Collections.Generic;
using System.Linq;

namespace UNCAD.Core.QuickLine
{
    /// <summary>One sketch line entering proportion planning (CAD-independent).</summary>
    public sealed class SketchProportionInput
    {
        public SketchProportionInput(string id, QuickLinePoint start,
            QuickLinePoint end, double? labelMillimetres, bool completed,
            bool placeholderLabel, double labelWidthUnits = 0.0,
            bool isPolyline = false, bool isBridgePolyline = false, bool isSpline = false)
        {
            if (string.IsNullOrWhiteSpace(id))
                throw new ArgumentException("A segment id is required.", "id");
            Id = id;
            Start = start;
            End = end;
            LabelMillimetres = labelMillimetres;
            Completed = completed;
            PlaceholderLabel = placeholderLabel;
            LabelWidthUnits = labelWidthUnits;
            IsPolyline = isPolyline;
            IsBridgePolyline = isBridgePolyline;
            IsSpline = isSpline;
        }

        public string Id { get; }
        public QuickLinePoint Start { get; }
        public QuickLinePoint End { get; }
        /// <summary>Parsed mm label value; null when the line has no label.</summary>
        public double? LabelMillimetres { get; }
        /// <summary>U1LX completion marker for the label.</summary>
        public bool Completed { get; }
        /// <summary>True for unconfirmed trailing-00mm placeholders.</summary>
        public bool PlaceholderLabel { get; }
        /// <summary>
        /// 3.3.0（D-054）：输入是 LWPOLYLINE 而不是 Line。重排只搬 Line 端点，
        /// 分量含 Polyline（无论是否开洞）一律整分量跳过——否则半搬会撕开草图
        /// （3.3.0 前这些线根本不进扫描，邻线重排后已经会撕开，现在是显式防守）。
        /// </summary>
        public bool IsPolyline { get; }
        /// <summary>整条线路必须保护。包括开洞多段线、手画开洞组成线和毫米标归属不明的线。</summary>
        public bool IsBridgePolyline { get; }
        /// <summary>样条弦可用于预览，但不能当独立直线移动端点。</summary>
        public bool IsSpline { get; }
        /// <summary>
        /// Estimated final drawn width of this segment's mm label text (drawing
        /// units). 3.2.0.1（D-053 修订）：短段下限除 1.5×洞径外还必须放得下
        /// 自己的毫米标——现场报告"短段比标注文字还短"。
        /// </summary>
        public double LabelWidthUnits { get; }
        public double Length => Start.DistanceTo(End);
    }

    /// <summary>
    /// 3.2.0.1（D-053 修订）：重排目标空间——图框的可用内部矩形。给了 target，
    /// 整个草图（全部连通分量共用一个比例系数）按毫米比例铺开到该空间的
    /// fillRatio 占用（3.2.0.11 起，默认 0.65；fillRatio=1 即旧"用满"语义）
    /// 并联合居中；没给 target 保持旧行为（包络不超过原图范围、原位锚定）。
    /// </summary>
    public sealed class SketchProportionTarget
    {
        public SketchProportionTarget(double centreX, double centreY,
            double width, double height)
        {
            if (double.IsNaN(centreX) || double.IsInfinity(centreX)
                || double.IsNaN(centreY) || double.IsInfinity(centreY))
                throw new ArgumentException("Target centre must be finite.");
            if (double.IsNaN(width) || double.IsInfinity(width) || width <= 0
                || double.IsNaN(height) || double.IsInfinity(height) || height <= 0)
                throw new ArgumentException("Target size must be positive.");
            CentreX = centreX;
            CentreY = centreY;
            Width = width;
            Height = height;
        }

        public double CentreX { get; }
        public double CentreY { get; }
        public double Width { get; }
        public double Height { get; }
    }

    /// <summary>New absolute endpoints computed for one line.</summary>
    public sealed class SketchSegmentMove
    {
        internal SketchSegmentMove(string id, QuickLinePoint newStart,
            QuickLinePoint newEnd)
        {
            Id = id;
            NewStart = newStart;
            NewEnd = newEnd;
        }

        public string Id { get; }
        public QuickLinePoint NewStart { get; }
        public QuickLinePoint NewEnd { get; }
    }

    /// <summary>Camera closeness of a relaid segment, used for hop decisions.</summary>
    public sealed class SketchSegmentDepth
    {
        internal SketchSegmentDepth(double startCloseness, double endCloseness,
            QuickLineProjectionMode mode)
        {
            StartCloseness = startCloseness;
            EndCloseness = endCloseness;
            Mode = mode;
        }

        // Endpoints follow SketchSegmentMove.NewStart/NewEnd, including reversed runs.
        public double StartCloseness { get; }
        public double EndCloseness { get; }
        public double Closeness => At(0.5);
        internal double At(double fraction)
            => StartCloseness + (EndCloseness - StartCloseness) * fraction;
        public QuickLineProjectionMode Mode { get; }
    }

    /// <summary>Result of proportion planning for one drawing scope.</summary>
    public sealed class SketchProportionPlan
    {
        internal SketchProportionPlan(IReadOnlyList<SketchSegmentMove> moves,
            IReadOnlyDictionary<string, SketchSegmentDepth> depths,
            IReadOnlyList<string> diagnostics)
        {
            Moves = moves;
            Depths = depths;
            Diagnostics = diagnostics;
        }

        public IReadOnlyList<SketchSegmentMove> Moves { get; }
        public IReadOnlyDictionary<string, SketchSegmentDepth> Depths { get; }
        public IReadOnlyList<string> Diagnostics { get; }
        public int RelaidSegmentCount => Moves.Count;
    }

    /// <summary>
    /// Relays a classified isometric/orthographic sketch so every segment's
    /// drawn length is proportional to its real millimetre label, mirroring
    /// the reconstruction QuickLineIsometricSceneBuilder performs for the 3D
    /// preview.  Placeholder labels have no real value and keep their current
    /// drawn length as the display distance, exactly like the preview input.
    ///
    /// Layout rules:
    /// - each connected component is embedded once with display distances to
    ///   read off a uniform scale, then re-embedded with clamped distances
    ///   eff = max(display, floor/k).  The per-segment floor is
    ///   max(minFinalUnits, LabelWidthUnits×1.15)：1.5×洞径保证洞放得下，
    ///   标注宽度保证毫米标放得下（3.2.0.1——旧版只钳洞径，现场出现
    ///   "短段比自己的毫米标还短"）；
    /// - target == null（旧行为）：k = min(current/new width, current/new
    ///   height) keeps the component's 2D bounding box inside its current
    ///   envelope; the box centre is anchored so the sketch stays put;
    /// - target != null（D-053 修订，3.2.0.1）：全部分量共用一个 k，二分求
    ///   最大的 k_fit 使"各分量按当前中心 ± k×投影半幅"的联合包络落在目标
    ///   矩形内，再统一平移使联合包络居中于目标中心——分量之间的相对位置
    ///   不变。3.2.0.11（D-053 修订）：最终 k = k_fit × fillRatio（默认
    ///   0.65）——旧"用满图框可用空间"在横幅图框（如 75000×7500）里 k 完全
    ///   由宽度决定，一条 2m 竖管画出来占半框高（现场"拉的太长了"）；
    ///   fillRatio=1 恢复旧"用满"行为，最终几何仍保证落在目标矩形内；
    /// - a component containing any unlabelled or unclassifiable line is
    ///   skipped and named, never partially moved (a half-moved sketch would
    ///   tear endpoint connections).
    /// </summary>
    public static class SketchProportionPlanner
    {
        private const double BboxEpsilon = 1e-6;
        private const double LabelWidthPaddingFactor = 1.15;
        private const double DynamicCompressionTriggerRatio = 4.0;
        private const double TargetMaxCompressedRatio = 7.0;
        private const double MinCompressionExponent = 0.35;

        public static SketchProportionPlan Plan(
            IReadOnlyList<SketchProportionInput> segments, double minFinalUnits,
            double endpointTolerance = 1.0, SketchProportionTarget target = null,
            double fillRatio = 0.65)
            => Plan(segments, minFinalUnits, endpointTolerance, target,
                fillRatio, compressDynamicRange: false);

        /// <summary>
        /// 重排计划完整入口。<paramref name="compressDynamicRange"/> 开启且在目标
        /// 矩形模式下，对无环拓扑中跨度超过 4:1（如 300mm 与 10000mm 并存）的真实
        /// 毫米段做单调幂次压缩（将极端比值收拢到约 7:1 以内并维持短长顺序），再
        /// 按 <paramref name="fillRatio"/> 铺满可用矩形，避免短段在长段主导下缩成不可读小点。
        /// </summary>
        public static SketchProportionPlan Plan(
            IReadOnlyList<SketchProportionInput> segments, double minFinalUnits,
            double endpointTolerance, SketchProportionTarget target,
            double fillRatio, bool compressDynamicRange)
        {
            if (segments == null)
                throw new ArgumentNullException("segments");
            if (double.IsNaN(minFinalUnits) || double.IsInfinity(minFinalUnits)
                || minFinalUnits <= 0)
                throw new ArgumentOutOfRangeException("minFinalUnits");
            // 3.2.0.11（D-053 修订）：占用率合法域 [0.2, 1.0]——太小草图挤在
            // 图框中心没法读，大于 1 违背"最终几何落在目标矩形内"的承诺。
            if (double.IsNaN(fillRatio) || double.IsInfinity(fillRatio)
                || fillRatio < 0.2 || fillRatio > 1.0)
                throw new ArgumentOutOfRangeException("fillRatio");

            var inputs = new List<SketchProportionInput>();
            var inputsById = new Dictionary<string, SketchProportionInput>(
                StringComparer.OrdinalIgnoreCase);
            foreach (SketchProportionInput segment in segments)
            {
                if (segment == null) continue;
                inputs.Add(segment);
                inputsById[segment.Id] = segment;
            }
            var diagnostics = new List<string>();
            var moves = new List<SketchSegmentMove>();
            var depths = new Dictionary<string, SketchSegmentDepth>(
                StringComparer.OrdinalIgnoreCase);
            if (inputs.Count == 0)
                return new SketchProportionPlan(moves, depths, diagnostics);

            QuickLineGraph graph = QuickLineGraph.Build(inputs.Select(
                item => new QuickLineSegment(item.Id, item.Start, item.End)),
                endpointTolerance);

            var prepared = new List<PreparedComponent>();
            bool allowDynamicCompression = compressDynamicRange && target != null;
            foreach (List<QuickLineSegment> component in CollectComponents(graph))
            {
                PreparedComponent item = TryPrepareComponent(graph, component,
                    inputsById, diagnostics, allowDynamicCompression);
                if (item != null) prepared.Add(item);
            }

            if (target == null)
            {
                foreach (PreparedComponent item in prepared)
                    ApplyComponent(graph, item, minFinalUnits,
                        ResolveLegacyScale(item), new QuickLinePoint(0, 0),
                        moves, depths, diagnostics);
                return new SketchProportionPlan(moves, depths, diagnostics);
            }

            // 3.2.0.11（D-053 修订）：最终 scale = k_fit × fillRatio——二分拟合
            // 出的 k_fit 只解决"塞得下"，占用率解决"画多大"（默认 0.65，
            // UNC_XAUTO_FILL_RATIO 可调；fillRatio=1 恢复旧"铺满"行为）。
            // 下面的钳位撑爆→收缩重装校验环不变：最终几何仍必须落在目标内。
            double scale = ResolveTargetScale(prepared, target) * fillRatio;
            if (!IsUsableScale(scale))
            {
                diagnostics.Add("目标空间内放不下重排草图（k="
                    + scale.ToString("0.###") + "），整帧未重排。");
                return new SketchProportionPlan(moves, depths, diagnostics);
            }
            // 3.2.0.3：钳位下限会撑大二遍包络（二分只按一遍投影估计），装后
            // 校验真实联合包络，超了按比例收缩 k 重装（≤4 轮收敛）——最终
            // 几何保证落在目标矩形内（用户现场报告"超了"的第二个根因）。
            const int MaxFitAttempts = 8;
            int diagnosticsBefore = diagnostics.Count;
            var anchored = new List<SketchSegmentMove>();
            for (int attempt = 0; attempt < MaxFitAttempts; attempt++)
            {
                // 重复尝试会重复追加诊断：每轮先把上一轮的追加段清掉。
                // 3.2.0.6（审计修复）：截断移到本轮 ApplyComponent 之前——原实现
                // 在本轮装配之后才截断，第二轮自己的诊断（三维闭合偏差/包络退化
                // 等）也被一并切掉，收敛失败时用户拿不到任何线索。
                if (attempt > 0 && diagnostics.Count > diagnosticsBefore)
                    diagnostics.RemoveRange(diagnosticsBefore,
                        diagnostics.Count - diagnosticsBefore);
                anchored.Clear();
                foreach (PreparedComponent item in prepared)
                    ApplyComponent(graph, item, minFinalUnits, scale,
                        new QuickLinePoint(0, 0), anchored, depths, diagnostics);
                if (!MovesExtents(anchored, out double extentMinX,
                        out double extentMinY, out double extentMaxX,
                        out double extentMaxY))
                    break;
                double unionWidth = extentMaxX - extentMinX;
                double unionHeight = extentMaxY - extentMinY;
                if (unionWidth <= target.Width + BboxEpsilon
                    && unionHeight <= target.Height + BboxEpsilon)
                    break;
                if (attempt == MaxFitAttempts - 1) break;
                double shrink = Math.Min(
                    target.Width / Math.Max(unionWidth, BboxEpsilon),
                    target.Height / Math.Max(unionHeight, BboxEpsilon)) * 0.995;
                if (shrink >= 1.0) break;
                scale *= shrink;
            }
            if (!IsUsableScale(scale))
            {
                diagnostics.Add("目标空间内放不下重排草图（收缩后 k="
                    + scale.ToString("0.###") + "），整帧未重排。");
                return new SketchProportionPlan(moves, depths, diagnostics);
            }
            // 先按各分量当前中心锚定产出坐标，再统一平移到目标中心居中。
            if (anchored.Count > 0)
            {
                QuickLinePoint unionCentre = MovesUnionCentre(anchored);
                var translation = new QuickLinePoint(
                    target.CentreX - unionCentre.X,
                    target.CentreY - unionCentre.Y);
                foreach (SketchSegmentMove move in anchored)
                    moves.Add(new SketchSegmentMove(move.Id,
                        Translate(move.NewStart, translation),
                        Translate(move.NewEnd, translation)));
                ReportTargetOverflow(anchored, target, diagnostics);
            }
            return new SketchProportionPlan(moves, depths, diagnostics);
        }

        private sealed class PreparedComponent
        {
            public List<QuickLineSegment> Component;
            public Dictionary<string, double> Distances;
            public Dictionary<string, double> Display;
            public Dictionary<string, double> LabelWidths;
            public HashSet<string> Completed;
            /// <summary>占位标段（PlaceholderLabel && !Completed，Display 来自
            /// 当前画长而非真实毫米）——3.2.0.11 防棘轮约束只作用于它们。</summary>
            public HashSet<string> Placeholder;
            public string RootId;
            public QuickLineIsometricScene FirstPass;
            /// <summary>Current drawn bbox centre — per-component anchor.</summary>
            public QuickLinePoint CurrentCentre;
            /// <summary>Unit-scale projected half extents of the first pass.</summary>
            public double HalfWidth;
            public double HalfHeight;
        }

        private static PreparedComponent TryPrepareComponent(QuickLineGraph graph,
            List<QuickLineSegment> component,
            IDictionary<string, SketchProportionInput> inputsById,
            ICollection<string> diagnostics, bool compressDynamicRange)
        {
            // 3.3.0（D-054）：分量含 Polyline（U1R/Xauto 开洞线为带 bulge 的开放
            // LWPOLYLINE，3.3.0 起进入扫描）整分量跳过并点名——重排只搬 Line
            // 端点，Polyline 搬不动；比 3.3.0 前更安全（此前这些线不进扫描，
            // 邻线重排后直接把开洞草图撕开）。
            // 优先点名保护原因，不因普通多段线或无标段先被遍历到就漏掉开洞。
            QuickLineSegment protectedSegment = component.FirstOrDefault(
                item => inputsById[item.Id].IsBridgePolyline);
            if (protectedSegment != null)
            {
                diagnostics.Add("线段 " + protectedSegment.Id
                    + " 含开洞或毫米标归属不明，已保护整条线路。");
                return null;
            }
            foreach (QuickLineSegment segment in component)
            {
                SketchProportionInput current = inputsById[segment.Id];
                if (current.IsPolyline || current.IsSpline)
                {
                    diagnostics.Add("分量包含" + (current.IsSpline ? "样条曲线 " : "多段线 ") + segment.Id
                        + "，整分量未重排（重排只搬独立 Line）。");
                    return null;
                }
            }

            // 分量里只要有一条未标注线就整分量跳过，绝不部分移动：
            // 否则该线端点与已移动邻线脱开，草图被撕烂。
            foreach (QuickLineSegment segment in component)
            {
                if (inputsById[segment.Id].LabelMillimetres.HasValue) continue;
                diagnostics.Add("分量包含未标注毫米的线段 " + segment.Id
                    + "，整分量未重排。");
                return null;
            }

            var distances = new Dictionary<string, double>(
                StringComparer.OrdinalIgnoreCase);
            var display = new Dictionary<string, double>(
                StringComparer.OrdinalIgnoreCase);
            var labelWidths = new Dictionary<string, double>(
                StringComparer.OrdinalIgnoreCase);
            var completed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var placeholder = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (QuickLineSegment segment in component)
            {
                SketchProportionInput input = inputsById[segment.Id];
                // 占位标注没有真实值：沿用当前图上长度参与整体缩放（与 3D
                // 预览的 displayDistances 口径一致）。
                double real = input.LabelMillimetres.Value;
                distances[segment.Id] = real;
                display[segment.Id] = input.PlaceholderLabel && !input.Completed
                    ? input.Length : real;
                labelWidths[segment.Id] = input.LabelWidthUnits;
                if (input.Completed) completed.Add(segment.Id);
                if (input.PlaceholderLabel && !input.Completed)
                    placeholder.Add(segment.Id);
            }

            string rootId = component[0].Id;
            QuickLineIsometricScene firstPass;
            try
            {
                firstPass = QuickLineIsometricSceneBuilder.Build(graph, rootId,
                    distances, display, completed);
            }
            catch (ArgumentException ex)
            {
                diagnostics.Add("分量方向无法归入等测/正交投影，整分量未重排（"
                    + ex.Message + "）。");
                return null;
            }
            if (firstPass.Segments.Count != component.Count)
            {
                var classifiedIds = new HashSet<string>(
                    firstPass.Segments.Select(item => item.Id),
                    StringComparer.OrdinalIgnoreCase);
                var missing = component.Where(item => !classifiedIds.Contains(item.Id))
                    .Select(item => item.Id).ToList();
                diagnostics.Add("分量包含不可分类线段 "
                    + string.Join("、", missing) + "，整分量未重排。");
                return null;
            }
            if (compressDynamicRange
                && TryCompressDynamicRange(firstPass, distances, placeholder, display))
            {
                firstPass = QuickLineIsometricSceneBuilder.Build(graph, rootId,
                    distances, display, completed);
            }

            double currentMinX, currentMaxX, currentMinY, currentMaxY;
            ComponentBounds(component, out currentMinX, out currentMaxX,
                out currentMinY, out currentMaxY);
            double projMinX = double.MaxValue, projMaxX = double.MinValue;
            double projMinY = double.MaxValue, projMaxY = double.MinValue;
            foreach (QuickLineIsometricNode node in firstPass.Nodes)
            {
                QuickLinePoint point = IsometricProjection.Project(node.Position,
                    firstPass.ProjectionMode);
                projMinX = Math.Min(projMinX, point.X);
                projMaxX = Math.Max(projMaxX, point.X);
                projMinY = Math.Min(projMinY, point.Y);
                projMaxY = Math.Max(projMaxY, point.Y);
            }
            return new PreparedComponent
            {
                Component = component,
                Distances = distances,
                Display = display,
                LabelWidths = labelWidths,
                Completed = completed,
                Placeholder = placeholder,
                RootId = rootId,
                FirstPass = firstPass,
                CurrentCentre = new QuickLinePoint(
                    (currentMinX + currentMaxX) / 2.0,
                    (currentMinY + currentMaxY) / 2.0),
                HalfWidth = (projMaxX - projMinX) / 2.0,
                HalfHeight = (projMaxY - projMinY) / 2.0
            };
        }

        private static void ApplyComponent(QuickLineGraph graph,
            PreparedComponent prepared, double minFinalUnits, double scale,
            QuickLinePoint translation, ICollection<SketchSegmentMove> moves,
            IDictionary<string, SketchSegmentDepth> depths,
            ICollection<string> diagnostics)
        {
            if (!IsUsableScale(scale))
            {
                diagnostics.Add("分量包络退化（k=" + scale.ToString("0.###")
                    + "），整分量未重排。");
                return;
            }

            // 第二遍：短段钳到最小可读长度——洞（1.5×洞径）与毫米标文字
            // （LabelWidthUnits×1.15，3.2.0.1）都放得下为止。
            var clamped = new Dictionary<string, double>(
                StringComparer.OrdinalIgnoreCase);
            foreach (QuickLineSegment segment in prepared.Component)
            {
                double labelWidth = prepared.LabelWidths[segment.Id];
                double floor = Math.Max(minFinalUnits,
                    labelWidth > 0 ? labelWidth * LabelWidthPaddingFactor : 0);
                double minEff = floor / scale;
                double display = prepared.Display[segment.Id];
                double distance = Math.Max(display, minEff);
                if (prepared.Placeholder.Contains(segment.Id))
                {
                    // 3.2.0.11（D-053 修订，防棘轮）：占位标的显示距离=当前
                    // 画长，若随 k>1 一起放大，下一次 Xauto 会把拉长后的长度
                    // 当基线——越跑越长回不来。占位段只跟缩不跟涨：第二遍距离
                    // 再钳到 max(当前画长/k, 可读下限)，k>1 时最终画长不超过
                    // max(原画长, 下限)；k≤1 时该上限不约束，行为与旧版一致。
                    // 已确认真实毫米的段不受此约束，行为完全不变。
                    distance = Math.Min(distance,
                        Math.Max(display / scale, minEff));
                }
                clamped[segment.Id] = distance;
            }
            QuickLineIsometricScene secondPass = QuickLineIsometricSceneBuilder
                .Build(graph, prepared.RootId, prepared.Distances, clamped,
                    prepared.Completed);
            foreach (string diagnostic in secondPass.Diagnostics)
                diagnostics.Add(diagnostic);

            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            var projected = new Dictionary<string, QuickLinePoint>(
                StringComparer.OrdinalIgnoreCase);
            foreach (QuickLineIsometricNode node in secondPass.Nodes)
            {
                QuickLinePoint point = IsometricProjection.Project(node.Position,
                    secondPass.ProjectionMode);
                point = new QuickLinePoint(point.X * scale, point.Y * scale);
                projected[node.Id] = point;
                minX = Math.Min(minX, point.X);
                maxX = Math.Max(maxX, point.X);
                minY = Math.Min(minY, point.Y);
                maxY = Math.Max(maxY, point.Y);
            }
            // 分量锚定在各自当前中心（目标模式下分量间相对位置由联合平移保持）。
            var anchor = new QuickLinePoint(
                prepared.CurrentCentre.X - (minX + maxX) / 2.0,
                prepared.CurrentCentre.Y - (minY + maxY) / 2.0);

            foreach (QuickLineIsometricSegment segment in secondPass.Segments)
            {
                moves.Add(new SketchSegmentMove(segment.Id,
                    Translate(Translate(projected[segment.StartNodeId], anchor),
                        translation),
                    Translate(Translate(projected[segment.EndNodeId], anchor),
                        translation)));

                QuickLineSpatialPoint start = NodePosition(secondPass,
                    segment.StartNodeId);
                QuickLineSpatialPoint end = NodePosition(secondPass,
                    segment.EndNodeId);
                depths[segment.Id] = new SketchSegmentDepth(
                    IsometricProjection.ClosenessToCamera(start, secondPass.ProjectionMode),
                    IsometricProjection.ClosenessToCamera(end, secondPass.ProjectionMode),
                    secondPass.ProjectionMode);
            }
        }

        private static QuickLinePoint Translate(QuickLinePoint point,
            QuickLinePoint offset)
            => new QuickLinePoint(point.X + offset.X, point.Y + offset.Y);

        /// <summary>
        /// 旧行为（无目标空间）：k = min(旧宽/新宽, 旧高/新高)，包络不超过原范围。
        /// </summary>
        private static double ResolveLegacyScale(PreparedComponent prepared)
        {
            double newWidth = prepared.HalfWidth * 2.0;
            double newHeight = prepared.HalfHeight * 2.0;
            ComponentEnvelope(prepared.Component,
                out double currentWidth, out double currentHeight);
            if (newWidth < BboxEpsilon && newHeight < BboxEpsilon) return 0.0;
            if (newWidth < BboxEpsilon) return currentHeight / newHeight;
            if (newHeight < BboxEpsilon) return currentWidth / newWidth;
            return Math.Min(currentWidth / newWidth,
                currentHeight / newHeight);
        }

        /// <summary>
        /// 目标空间模式：二分求最大 k_fit，使各分量「当前中心 ± k×投影半幅」
        /// 的联合包络仍落在目标矩形内（包络宽高对 k 单调不减，二分收敛即
        /// 最优）。3.2.0.11 起调用方再乘 fillRatio 得最终 scale（占用率语义）。
        /// </summary>
        private static double ResolveTargetScale(
            IReadOnlyList<PreparedComponent> prepared, SketchProportionTarget target)
        {
            bool Fits(double k)
            {
                double minX = double.MaxValue, maxX = double.MinValue;
                double minY = double.MaxValue, maxY = double.MinValue;
                foreach (PreparedComponent item in prepared)
                {
                    minX = Math.Min(minX, item.CurrentCentre.X - k * item.HalfWidth);
                    maxX = Math.Max(maxX, item.CurrentCentre.X + k * item.HalfWidth);
                    minY = Math.Min(minY, item.CurrentCentre.Y - k * item.HalfHeight);
                    maxY = Math.Max(maxY, item.CurrentCentre.Y + k * item.HalfHeight);
                }
                return maxX - minX <= target.Width + BboxEpsilon
                    && maxY - minY <= target.Height + BboxEpsilon;
            }

            if (!Fits(0)) return 0.0;
            double hi = 1.0;
            while (Fits(hi) && hi < 1e9) hi *= 2.0;
            double lo = 0.0;
            for (int index = 0; index < 60; index++)
            {
                double mid = (lo + hi) / 2.0;
                if (Fits(mid)) lo = mid;
                else hi = mid;
            }
            return lo;
        }

        private static QuickLinePoint MovesUnionCentre(
            IReadOnlyList<SketchSegmentMove> moves)
        {
            MovesExtents(moves, out double minX, out double minY,
                out double maxX, out double maxY);
            return new QuickLinePoint((minX + maxX) / 2.0, (minY + maxY) / 2.0);
        }

        /// <summary>联合包络边界（无 moves 返回 false——调用方据此跳过）。</summary>
        private static bool MovesExtents(IReadOnlyList<SketchSegmentMove> moves,
            out double minX, out double minY, out double maxX, out double maxY)
        {
            minX = double.MaxValue;
            minY = double.MaxValue;
            maxX = double.MinValue;
            maxY = double.MinValue;
            bool any = false;
            foreach (SketchSegmentMove move in moves)
            {
                foreach (QuickLinePoint point in new[] { move.NewStart, move.NewEnd })
                {
                    any = true;
                    minX = Math.Min(minX, point.X);
                    maxX = Math.Max(maxX, point.X);
                    minY = Math.Min(minY, point.Y);
                    maxY = Math.Max(maxY, point.Y);
                }
            }
            if (!any)
            {
                minX = 0; minY = 0; maxX = 0; maxY = 0;
            }
            return any;
        }

        private static void ReportTargetOverflow(
            IReadOnlyList<SketchSegmentMove> moves, SketchProportionTarget target,
            ICollection<string> diagnostics)
        {
            double minX = double.MaxValue, maxX = double.MinValue;
            double minY = double.MaxValue, maxY = double.MinValue;
            foreach (SketchSegmentMove move in moves)
            {
                foreach (QuickLinePoint point in new[] { move.NewStart, move.NewEnd })
                {
                    minX = Math.Min(minX, point.X);
                    maxX = Math.Max(maxX, point.X);
                    minY = Math.Min(minY, point.Y);
                    maxY = Math.Max(maxY, point.Y);
                }
            }
            double width = maxX - minX, height = maxY - minY;
            if (width > target.Width * 1.02 || height > target.Height * 1.02)
                diagnostics.Add("钳位下限把包络撑到 "
                    + width.ToString("0") + "×" + height.ToString("0")
                    + "，略超图框可用空间（" + target.Width.ToString("0") + "×"
                    + target.Height.ToString("0") + "）；短段较多属正常，可按需微调。");
        }

        private static QuickLineSpatialPoint NodePosition(
            QuickLineIsometricScene scene, string nodeId)
        {
            foreach (QuickLineIsometricNode node in scene.Nodes)
                if (string.Equals(node.Id, nodeId,
                        StringComparison.OrdinalIgnoreCase))
                    return node.Position;
            throw new KeyNotFoundException("Unknown scene node: " + nodeId);
        }

        private static List<List<QuickLineSegment>> CollectComponents(
            QuickLineGraph graph)
        {
            var result = new List<List<QuickLineSegment>>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (QuickLineSegment segment in graph.Segments)
            {
                if (visited.Contains(segment.Id)) continue;
                var component = new List<QuickLineSegment>();
                var queue = new Queue<string>();
                visited.Add(segment.Id);
                queue.Enqueue(segment.Id);
                while (queue.Count > 0)
                {
                    string current = queue.Dequeue();
                    component.Add(graph.GetSegment(current));
                    foreach (QuickLineConnection connection in graph
                        .GetConnections(current))
                        if (visited.Add(connection.ConnectedSegmentId))
                            queue.Enqueue(connection.ConnectedSegmentId);
                }
                result.Add(component);
            }
            return result;
        }

        private static void ComponentEnvelope(
            IReadOnlyList<QuickLineSegment> component,
            out double width, out double height)
        {
            double minX, maxX, minY, maxY;
            ComponentBounds(component, out minX, out maxX, out minY, out maxY);
            width = maxX - minX;
            height = maxY - minY;
        }

        private static void ComponentBounds(
            IReadOnlyList<QuickLineSegment> component,
            out double minX, out double maxX, out double minY, out double maxY)
        {
            minX = double.MaxValue; maxX = double.MinValue;
            minY = double.MaxValue; maxY = double.MinValue;
            foreach (QuickLineSegment segment in component)
            {
                minX = Math.Min(minX, Math.Min(segment.Start.X, segment.End.X));
                maxX = Math.Max(maxX, Math.Max(segment.Start.X, segment.End.X));
                minY = Math.Min(minY, Math.Min(segment.Start.Y, segment.End.Y));
                maxY = Math.Max(maxY, Math.Max(segment.Start.Y, segment.End.Y));
            }
        }

        private static bool IsUsableScale(double scale)
            => !double.IsNaN(scale) && !double.IsInfinity(scale) && scale > 0;

        /// <summary>
        /// 当无环（树状）组件同时包含极短（如 300mm）与极长（如 10000mm）真实段且
        /// 跨度比超过 4:1 时，对真实段显示长度施加单调幂次压缩，保证最短段仍清晰可读、
        /// 同时维持严格长短顺序且不引入闭环闭合偏差。占位段（未确认 00mm）不参与压缩。
        /// </summary>
        private static bool TryCompressDynamicRange(
            QuickLineIsometricScene scene,
            IDictionary<string, double> realDistances,
            ISet<string> placeholders,
            IDictionary<string, double> display)
        {
            if (scene == null || scene.Segments.Count == 0
                || scene.Segments.Count > scene.Nodes.Count - 1)
                return false;

            double minMm = double.MaxValue;
            double maxMm = 0.0;
            var compressibleIds = new List<string>();
            foreach (QuickLineIsometricSegment segment in scene.Segments)
            {
                if (placeholders.Contains(segment.Id)) continue;
                if (!realDistances.TryGetValue(segment.Id, out double mm) || mm <= 0.0)
                    continue;
                compressibleIds.Add(segment.Id);
                if (mm < minMm) minMm = mm;
                if (mm > maxMm) maxMm = mm;
            }
            if (compressibleIds.Count < 2 || minMm <= 0.0) return false;

            double ratio = maxMm / minMm;
            if (ratio <= DynamicCompressionTriggerRatio) return false;

            double gamma = Math.Min(1.0, Math.Max(MinCompressionExponent,
                Math.Log(TargetMaxCompressedRatio) / Math.Log(ratio)));
            if (gamma >= 0.999) return false;

            foreach (string id in compressibleIds)
            {
                double mm = realDistances[id];
                display[id] = minMm * Math.Pow(mm / minMm, gamma);
            }
            return true;
        }
    }
}
