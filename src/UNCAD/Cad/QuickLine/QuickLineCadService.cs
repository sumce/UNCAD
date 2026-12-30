using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Core.Geometry;
using UNCAD.Core.Text;
using UNCAD.Infra;

namespace UNCAD.Cad.QuickLine
{
    /// <summary>Options controlling discovery of U1L lines and mm labels.</summary>
    public sealed class QuickLineScanOptions
    {
        /// <summary>
        /// Maximum perpendicular distance used when matching a text label to a
        /// line.  A zero value derives a conservative limit from the
        /// text height (the U1L offset is normally no more than two heights).
        /// </summary>
        public double LabelSearchDistance { get; set; }

        /// <summary>Retained for existing callers. Creation order no longer proves ownership.</summary>
        public double AdjacentLabelAngleToleranceRadians { get; set; } = 0.18;

        /// <summary>
        /// Maximum distance for restoring an explicitly associated label after
        /// its original entity was deleted. Null disables this recovery path.
        /// </summary>
        public double? StaleAssociationMaximumDistance { get; set; }

        /// <summary>
        /// Include lines for which no mm label could be found.  This is useful
        /// for diagnostics; U1LX can choose to stop or report these lines.
        /// </summary>
        public bool IncludeUnlabelled { get; set; } = true;

        /// <summary>
        /// When set, only the endpoint-connected component containing this line is returned.
        /// Nearby lines still compete for labels before the result is restricted to the route.
        /// </summary>
        public ObjectId RootLineId { get; set; } = ObjectId.Null;

        /// <summary>Per-frame matching and result scope. Line midpoints and text
        /// anchors must belong to the same frame for geometric matching.</summary>
        public IReadOnlyList<FrameRectangle> FrameBoundaries { get; set; }

        /// <summary>Optional coarse read window only. Unlike FrameBoundaries it
        /// does not partition geometry or reject explicitly linked remote text.</summary>
        public IReadOnlyList<FrameRectangle> SearchBounds { get; set; }

        /// <summary>Allow a mixed selection to retain segments outside all known frames.</summary>
        public bool KeepUnframedSegments { get; set; }

        /// <summary>Confirmed non-cable sources, e.g. this frame's reserve marker.</summary>
        public IReadOnlyCollection<ObjectId> ExcludedLabelIds { get; set; }

        /// <summary>
        /// 3.8.0.1：把没有对应实线的线性标注（DIMALIGNED/DIMLINEAR）当成一段
        /// 电缆路由（两个尺寸界线原点之间），让标注文字能归属到它。填充/U1U
        /// 扫描打开；U1LX 默认关闭，不改变画线工具的行为。
        /// </summary>
        public bool IncludeDimensionSegments { get; set; }

        /// <summary>
        /// 3.8.0.2：带拐角的多段线（每一段都落在等测轴或正交轴上）按段拆开，各段
        /// 各有自己的毫米标。填充/U1U 扫描打开；U1LX 默认关闭。拆出的段用
        /// <see cref="QuickLineCadSegment.Key"/>（句柄/序号）当唯一键。
        /// </summary>
        public bool SplitBentPolylines { get; set; }

        /// <summary>仅在填充预检和只读统计中展开一线多标，绘制、逐段编辑保持物理线身份。</summary>
        public bool SplitMultiLabelLines { get; set; }

        /// <summary>填充和核对只读识别手画的直线—圆弧—直线，不补普通缺口。</summary>
        public bool RecognizeManualHops { get; set; }

        /// <summary>Xauto 保留物理线和端点，仅标记开洞所在分量不可改写。</summary>
        public bool ProtectManualHops { get; set; }

        public double EndpointTolerance { get; set; } = 1.0;
    }

    /// <summary>One validated distance edit returned by the 3D editor.</summary>
    public sealed class QuickLineLabelUpdate
    {
        public QuickLineLabelUpdate(ObjectId labelId, double millimetres)
        {
            LabelId = labelId;
            Millimetres = millimetres;
        }

        public ObjectId LabelId { get; }
        public double Millimetres { get; }
    }

    /// <summary>
    /// D-059：一个认得出是毫米标、却没有归属到任何线段的文字（「每个毫米标必须
    /// 有自己的归属线段，没有就报警」）。值拷贝，事务关闭后仍可用。
    /// </summary>
    public sealed class QuickLineUnboundLabel
    {
        internal QuickLineUnboundLabel(ObjectId entityId, string text, double millimetres,
            Point3d anchor, double rotation, double height, string sourceKind,
            bool associationDangling, bool associationDead)
        {
            EntityId = entityId;
            Text = text ?? string.Empty;
            Millimetres = millimetres;
            Anchor = anchor;
            Rotation = rotation;
            Height = height;
            SourceKind = sourceKind ?? string.Empty;
            AssociationDangling = associationDangling;
            AssociationDead = associationDead;
        }

        public ObjectId EntityId { get; }
        public bool IsAmbiguous { get; internal set; }
        public string Handle => EntityId.Handle.ToString();
        public string Text { get; }
        public double Millimetres { get; }
        /// <summary>定位点（DBText 对齐点 / MText 位置）。</summary>
        public Point3d Anchor { get; }
        public double Rotation { get; }
        public double Height { get; }
        public string SourceKind { get; }
        /// <summary>带着关联元数据，但关联指向的线段不在本次扫描结果里（源线已删除/合并）。</summary>
        public bool AssociationDangling { get; }
        /// <summary>句柄为 0 或确认源实体已不存在。仅未匹配、指向在役对象或查不到状态不算。</summary>
        internal bool AssociationDead { get; }
    }

    /// <summary>一次扫描的完整结果：线段（含各自归属的毫米标）+ 没有归属的毫米标。</summary>
    public sealed class QuickLineScanResult
    {
        internal QuickLineScanResult(IReadOnlyList<QuickLineCadSegment> segments,
            IReadOnlyList<QuickLineUnboundLabel> unboundLabels)
        {
            Segments = segments ?? Array.Empty<QuickLineCadSegment>();
            UnboundLabels = unboundLabels ?? Array.Empty<QuickLineUnboundLabel>();
        }

        public IReadOnlyList<QuickLineCadSegment> Segments { get; }
        public IReadOnlyList<QuickLineUnboundLabel> UnboundLabels { get; }
    }

    /// <summary>
    /// AutoCAD adapter used by U1LX.  It deliberately keeps the scan and each
    /// mutation in a short transaction so a cancelled interaction does not
    /// hold database objects open.
    /// </summary>
    public static partial class QuickLineCadService
    {
        private const double Epsilon = 1e-9;
        // 整图扫描是 U13D/U1LX 的固定成本；只在明显变慢时输出一行 [PERF]。
        private const long PerfLogThresholdMilliseconds = 300;
        // ObjectClass lookups avoid opening entities that can never be scan
        // candidates.  IsDerivedFrom covers proxy-safe subclasses the same way
        // the "as" casts below would.
        // Resolve AutoCAD runtime classes only when a drawing scan actually runs.
        // Keeping these lookups lazy lets text-only helpers remain usable in tests
        // and non-AutoCAD tooling where AcDbMgd is not loaded.
        private static Autodesk.AutoCAD.Runtime.RXClass LineClass
            => Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Line));
        private static Autodesk.AutoCAD.Runtime.RXClass PolylineClass
            => Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Polyline));
        private static Autodesk.AutoCAD.Runtime.RXClass LeaderClass
            => Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Leader));
        private static Autodesk.AutoCAD.Runtime.RXClass Polyline3dClass
            => Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Polyline3d));
        private static Autodesk.AutoCAD.Runtime.RXClass SplineClass
            => Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Spline));
        private static Autodesk.AutoCAD.Runtime.RXClass DbTextClass
            => Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(DBText));
        private static Autodesk.AutoCAD.Runtime.RXClass MTextClass
            => Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(MText));
        private static Autodesk.AutoCAD.Runtime.RXClass DimensionClass
            => Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Dimension));
        private static Autodesk.AutoCAD.Runtime.RXClass BlockClass
            => Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(BlockReference));
        /// <summary>
        /// Registered application used for U1L/U1LX metadata.  Keeping the
        /// association in the drawing makes the scanner reliable after a
        /// label is moved. Values ending in 00mm remain editable placeholders
        /// even when an earlier U1LX run marked them complete.
        /// </summary>
        public const string MetadataApplicationName = QuickLineMetadataStore.ApplicationName;

        /// <summary>
        /// Scans only the active model/paper space.  Every Line is returned;
        /// text, native linear dimensions and block attributes are matched
        /// one-to-one to a line.  Native dimensions are treated as measured
        /// observations and take precedence over a still-unedited U1L
        /// placeholder label when both are present.
        /// </summary>
        public static IReadOnlyList<QuickLineCadSegment> Scan(CadContext ctx,
            QuickLineScanOptions options = null)
            => ScanDetailed(ctx, options).Segments;

        /// <summary>
        /// D-059：与 <see cref="Scan(CadContext, QuickLineScanOptions)"/> 同一次扫描，
        /// 另外带回没有归属到任何线段的毫米标（给了 FrameBoundaries 时只报框内的）。
        /// 线段的归属规则完全不变。
        /// </summary>
        public static QuickLineScanResult ScanDetailed(CadContext ctx,
            QuickLineScanOptions options = null)
        {
            if (ctx == null) throw new ArgumentNullException(nameof(ctx));
            options = options ?? new QuickLineScanOptions();
            ValidateScanOptions(options);

            var lines = new List<LineSnapshot>();
            var labels = new List<LabelSnapshot>();
            var manual = options.RecognizeManualHops || options.ProtectManualHops
                ? new ManualHopScan() : null;
            // 3.8.0.2：被按段拆开的带拐角多段线的句柄——它们的标注回到几何配对。
            var splitHandles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long scanStarted = Stopwatch.GetTimestamp();
            int order = 0;
            int candidateCount = 0;
            FrameSpatialFilter spatialFilter = FrameSpatialFilter.Create(options.SearchBounds
                ?? (options.RootLineId.IsNull && !options.KeepUnframedSegments
                    ? options.FrameBoundaries : null));
            using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
            {
                var space = tr.GetObject(ctx.CurrentSpaceId, OpenMode.ForRead, false)
                    as BlockTableRecord;
                if (space == null)
                {
                    tr.Commit();
                    return new QuickLineScanResult(Array.Empty<QuickLineCadSegment>(),
                        Array.Empty<QuickLineUnboundLabel>());
                }

                // 文字可被手工移到框外。先保留显式关联，等本次候选线齐全后再解析其内容。
                var remoteLabels = new List<(Entity Text, string Host, int Order)>();
                foreach (ObjectId id in space)
                {
                    int entityOrder = order++;
                    if (id.IsNull || !id.IsValid) continue;
                    // Type-filter on the ObjectClass first: opening every entity
                    // ForRead dominates scan time on dense drawings, and only
                    // lines, labels and blocks can ever become scan candidates.
                    if (!IsCandidateClass(id) && (manual == null || !ManualHopScan.IsArc(id))) continue;
                    candidateCount++;
                    Entity entity;
                    try
                    {
                        entity = tr.GetObject(id, OpenMode.ForRead, false) as Entity;
                    }
                    catch
                    {
                        // A stale/erased id should not prevent the remaining
                        // drawing from being scanned.
                        continue;
                    }
                    if (entity == null || entity.IsErased) continue;
                    // 框外的无关联文字不参加几何竞争，块和多段线仍免于展开。
                    if (spatialFilter != null && !spatialFilter.MayOverlap(entity))
                    {
                        if (entity is DBText || entity is MText)
                        {
                            string host = QuickLineMetadataStore.ReadAssociatedLineHandle(entity);
                            if (host.Length != 0 && host != "0")
                                remoteLabels.Add((entity, host, entityOrder));
                        }
                        continue;
                    }
                    // U1LX operates on U1L design lines. Ignore U1Q/U1C generated
                    // geometry and labels so a later scan cannot treat an annotation
                    // as a new cable route. Only output classes ever carry UNCAD_PARALLEL.
                    if ((IsParallelOutputClass(id) || entity is Arc)
                        && ParallelAnnotationMetadata.TryRead(entity, out _, out _)) continue;

                    if (entity is Arc arc)
                    {
                        manual?.ReadArc(arc);
                        continue;
                    }

                    var line = entity as Line;
                    if (line != null)
                    {
                        try
                        {
                            Point3d start = line.StartPoint;
                            Point3d end = line.EndPoint;
                            if (start.DistanceTo(end) > Epsilon)
                            {
                                lines.Add(new LineSnapshot(id, start, end,
                                        entityOrder, ReadLayer(line), false, false,
                                        new[] { start, end }));
                                manual?.Add(id, new[] { start, end }, null);
                            }
                        }
                        catch
                        {
                            // A damaged line must not hide otherwise usable
                            // U1L segments from the quick-drawing command.
                        }
                        continue;
                    }

                    // 3.3.0（D-054）：U1R/Xauto 开洞后的线是带 bulge 的开放
                    // LWPOLYLINE——作为一个段返回（起点=首顶点、终点=末顶点，
                    // 弧段按弦长参与端点连接/交叉检测）。闭合 Polyline 默认不是
                    // 电缆路由；3.8.0.1 例外：所有顶点共线（视觉上就是一根线）
                    // 时按首尾顶点取一段——旧图框里常见这种画法。
                    var polyline = entity as Polyline;
                    if (polyline != null)
                    {
                        try
                        {
                            if (polyline.NumberOfVertices >= 2)
                            {
                                bool hasBulge = false;
                                double[] sweeps = manual != null && !polyline.Closed
                                    ? new double[polyline.NumberOfVertices - 1] : null;
                                var vertices = new List<Point3d>(
                                    polyline.NumberOfVertices);
                                for (int vertex = 0;
                                    vertex < polyline.NumberOfVertices; vertex++)
                                {
                                    vertices.Add(polyline.GetPoint3dAt(vertex));
                                    double bulge = polyline.GetBulgeAt(vertex);
                                    if (sweeps != null && vertex < sweeps.Length)
                                        sweeps[vertex] = 4.0 * Math.Atan(bulge);
                                    if (Math.Abs(bulge) > Epsilon)
                                    {
                                        hasBulge = true;
                                    }
                                }
                                Point3d start;
                                Point3d end;
                                if (!polyline.Closed)
                                {
                                    start = vertices[0];
                                    end = vertices[vertices.Count - 1];
                                    manual?.Add(id, vertices, sweeps);
                                }
                                else if (!hasBulge
                                    && TryGetCollinearChord(vertices,
                                        out start, out end))
                                {
                                    // 闭合但退化为一根线：照常作为一段。
                                }
                                else
                                {
                                    start = end = Point3d.Origin;
                                }
                                // 3.8.0.2：带拐角的多段线＝一条画成一笔的路线（斜 3400 /
                                // 竖 2000 / 平 3000）。每一段都落在等测轴或正交轴上时
                                // 按段拆开，各段各有自己的毫米标；不拆的话它只是「首点
                                // 到末点」的一条斜线，只挂得上一个标注，3D 里还会因为
                                // 方向不是等测轴被整根丢掉。只在填充/U1U 的扫描里拆
                                //（U1LX/Xauto/U1R 口径不变）；开洞绕行的多段线（腿不在
                                // 轴上）不拆。
                                List<Point3d[]> legs = null;
                                if (options.SplitBentPolylines && !polyline.Closed
                                    && !hasBulge
                                    && TrySplitIntoRouteLegs(vertices, out legs))
                                {
                                    string polylineLayer = ReadLayer(polyline);
                                    for (int leg = 0; leg < legs.Count; leg++)
                                        lines.Add(new LineSnapshot(id, legs[leg][0],
                                            legs[leg][1], entityOrder, polylineLayer,
                                            true, false, legs[leg], false, leg + 1));
                                    splitHandles.Add(ReadHandle(id));
                                }
                                else if (start.DistanceTo(end) > Epsilon)
                                {
                                    lines.Add(new LineSnapshot(id, start, end,
                                        entityOrder, ReadLayer(polyline), true,
                                        hasBulge, vertices));
                                }
                            }
                        }
                        catch
                        {
                            // Damaged polyline geometry is isolated to this entity.
                        }
                        continue;
                    }

                    // 3.8.0.1：三维多段线 / 样条曲线也可能是电缆路由（旧图框、
                    // 导入图常见）。开口的取首尾点；闭合的三维多段线只在所有
                    // 顶点共线时收（否则是轮廓，不是路由）。
                    var polyline3d = entity as Polyline3d;
                    if (polyline3d != null)
                    {
                        try
                        {
                            var vertices = new List<Point3d>();
                            foreach (ObjectId vertexId in polyline3d)
                            {
                                var vertex = tr.GetObject(vertexId,
                                    OpenMode.ForRead, false) as PolylineVertex3d;
                                if (vertex != null) vertices.Add(vertex.Position);
                            }
                            if (vertices.Count >= 2)
                            {
                                Point3d start = vertices[0];
                                Point3d end = vertices[vertices.Count - 1];
                                if (polyline3d.Closed
                                    && !TryGetCollinearChord(vertices,
                                        out start, out end))
                                    start = end = Point3d.Origin;
                                if (start.DistanceTo(end) > Epsilon)
                                    lines.Add(new LineSnapshot(id, start, end,
                                        entityOrder, ReadLayer(polyline3d), true,
                                        false, vertices));
                            }
                        }
                        catch
                        {
                            // 损坏的三维多段线只跳过它自己。
                        }
                        continue;
                    }

                    var spline = entity as Spline;
                    if (spline != null)
                    {
                        try
                        {
                            if (!spline.Closed)
                            {
                                Point3d start = spline.StartPoint;
                                Point3d end = spline.EndPoint;
                                if (start.DistanceTo(end) > Epsilon)
                                    lines.Add(new LineSnapshot(id, start, end,
                                        entityOrder, ReadLayer(spline), false,
                                        false, new[] { start, end }));
                            }
                        }
                        catch
                        {
                            // 样条曲线几何读不出来只跳过它自己。
                        }
                        continue;
                    }

                    if (entity is DBText || entity is MText)
                    {
                        TryAddTextLabel(entity, entityOrder, labels);
                        continue;
                    }

                    var dimension = entity as Dimension;
                    if (dimension != null)
                    {
                        TryAddDimensionLabel(dimension, id, entityOrder, labels);
                        continue;
                    }

                    var block = entity as BlockReference;
                    if (block != null)
                        TryAddBlockAttributeLabels(block, tr, labels, ref order);
                }
                if (remoteLabels.Count > 0)
                {
                    var hosts = new HashSet<string>(lines.Where(line => line.PartIndex == 0)
                        .Select(line => line.Handle), StringComparer.OrdinalIgnoreCase);
                    int localCount = labels.Count;
                    foreach (var remote in remoteLabels)
                    {
                        if (!hosts.Contains(remote.Host)
                            || ParallelAnnotationMetadata.TryRead(remote.Text, out _, out _)) continue;
                        TryAddTextLabel(remote.Text, remote.Order, labels);
                    }
                    // 同一线有多个关联时，仍按原图实体顺序选择，不能让框内的后写值抢占。
                    if (labels.Count != localCount) labels.Sort((a, b) => a.Order.CompareTo(b.Order));
                }
                tr.Commit();
            }
            long readMilliseconds = (long)((Stopwatch.GetTimestamp() - scanStarted)
                * 1000.0 / Stopwatch.Frequency);

            // A native DIMENSION describes the measured geometry itself.  Keep
            // it separate from ordinary text labels so a dimension can enrich
            // an existing U1L DBText without stealing the writable label id.
            // If a drawing has no U1L text, the dimension remains a valid
            // writable label and is handled by the type-aware update path.
            var textLabels = labels.Where(item => !item.IsDimension).ToList();
            var dimensionLabels = labels.Where(item => item.IsDimension).ToList();
            var frames = new ScanFrameMap(options.FrameBoundaries);
            manual?.Find(lines, frames, options);

            // 3.8.0.1：旧图框会用一根线性标注代替短线（两个尺寸界线原点就是
            // 那段电缆的两端）。没有对应实线时，把尺寸界线之间的那段当成一个
            // 线段，标注文字才能归属到它；有实线的话仍用实线。
            if (options.IncludeDimensionSegments)
            {
                foreach (LabelSnapshot dimension in dimensionLabels)
                {
                    if (!dimension.WitnessStart.HasValue
                        || !dimension.WitnessEnd.HasValue) continue;
                    Point3d witnessStart = dimension.WitnessStart.Value;
                    Point3d witnessEnd = dimension.WitnessEnd.Value;
                    if (witnessStart.DistanceTo(witnessEnd) <= Epsilon) continue;
                    // 有明确关联（哪怕关联的线已经删了）就不替它造线段——
                    // 旧行为保持不变，避免把悬空关联的标注变成一段没有标签的线。
                    if (!string.IsNullOrEmpty(dimension.AssociatedLineHandle))
                        continue;
                    if (lines.Any(line => SameEndpoints(line, witnessStart,
                        witnessEnd, options.EndpointTolerance))
                        || manual?.HasAxis(witnessStart, witnessEnd, options.EndpointTolerance) == true)
                        continue;
                    lines.Add(new LineSnapshot(dimension.Id, witnessStart,
                        witnessEnd, dimension.Order, dimension.Layer, false,
                        false, new[] { witnessStart, witnessEnd }, true));
                }
            }

            // 图框按线段中点和文字锚点分区。尺寸文字可被拖远，用界线中点判框。
            if (frames.HasBoundaries)
            {
                foreach (LineSnapshot line in lines)
                    line.Frame = frames.FrameAt(
                        (line.Start.X + line.End.X) * 0.5, (line.Start.Y + line.End.Y) * 0.5);
                foreach (LabelSnapshot label in labels)
                {
                    Point3d anchor = label.WitnessStart.HasValue && label.WitnessEnd.HasValue
                        ? label.WitnessStart.Value
                            + (label.WitnessEnd.Value - label.WitnessStart.Value) * 0.5
                        : label.InsertionPoint;
                    label.Frame = frames.FrameAt(anchor.X, anchor.Y);
                }
            }

            // 同框复制可能使多张文字指向同一条线，先用图面判断哪些副本需要重新配对。
            // 3.8.0.2：扫描里认线段用「实体 + 多段线拆出的第几段」当身份——带拐角的
            // 多段线拆出的各段共用一个实体句柄，各自要有自己的毫米标。
            var assignedLines = new Dictionary<LineKey, LabelSnapshot>();
            var assignedLabels = new HashSet<ObjectId>();
            var ambiguousLines = new HashSet<LineKey>();
            var ambiguousLabels = new HashSet<ObjectId>();
            var linesByHandle = new Dictionary<string, LineSnapshot>(
                StringComparer.OrdinalIgnoreCase);
            foreach (LineSnapshot line in lines)
            {
                // 拆出的段不按句柄认领关联：它的标注回到几何配对，各归各段。
                if (line.Key.Part > 0 || line.IsDimension || string.IsNullOrEmpty(line.Handle)
                    || linesByHandle.ContainsKey(line.Handle)) continue;
                linesByHandle.Add(line.Handle, line);
            }
            var splitHosts = lines.Where(line => line.PartIndex > 0)
                .ToLookup(line => line.Handle, StringComparer.OrdinalIgnoreCase);
            var displaced = FindDisplacedCopies(textLabels, linesByHandle, options);
            foreach (LabelSnapshot label in textLabels
                .Where(item => !string.IsNullOrEmpty(item.AssociatedLineHandle)))
            {
                if (displaced.ContainsKey(label.Id)) continue;
                if (splitHandles.Contains(label.AssociatedLineHandle))
                {
                    // 活着的多段线只在自身各腿间配对。复制到另一框时才放开。
                    label.RestrictToHost = splitHosts[label.AssociatedLineHandle].Any(part =>
                        !QuickLineLabelMatching.CopiedToAnotherFrame(part.Frame, label.Frame));
                    continue;
                }
                if (!linesByHandle.TryGetValue(label.AssociatedLineHandle,
                    out LineSnapshot line))
                    continue;
                if (QuickLineLabelMatching.CopiedToAnotherFrame(line.Frame, label.Frame))
                {
                    label.ForeignHost = true;
                    continue;
                }
                if (assignedLabels.Contains(label.Id)) continue;
                if (assignedLines.TryGetValue(line.Key, out LabelSnapshot previous))
                {
                    // 复制文字有时保留同一来源。如果原标明确在本线上、后来的标连
                    // 宽松候选范围都不满足，保留原标的编辑能力；副本仍单独提示。
                    // 两张都像本线的标时，即使数值暂时一样也不能只改一张。
                    ambiguousLabels.Add(label.Id);
                    if (!Beside(line, previous)
                        || TryScore(line, label, options.LabelSearchDistance, out _))
                        ambiguousLines.Add(line.Key);
                    continue;
                }
                assignedLines[line.Key] = label;
                assignedLabels.Add(label.Id);
            }

            var unresolvedAssociationLabels = new HashSet<ObjectId>(textLabels
                .Where(item => !string.IsNullOrEmpty(item.AssociatedLineHandle)
                    && !linesByHandle.ContainsKey(item.AssociatedLineHandle)
                    // 关联指向被拆开的多段线：线就在，只是分成了几段——去几何配对。
                    && !splitHandles.Contains(item.AssociatedLineHandle))
                .Select(item => item.Id));
            // 3.8.0.2：关联指向的实体已经不存在（句柄 0 或被删除）＝ 这段文字其实
            // 没有归属。复制图框/标注时 AutoCAD 会把没一起复制的 XData 句柄置 0，
            // 现场每个图框的「300mm」都是这样：文字就压在线的中点上，却因为
            // 「带着关联」被排除出几何配对，线和标各报一次（识别不到）。这种
            // 文字和从来没有元数据的旧图一样回到几何配对；活非线实体和
            // 不可读的关联仍不猜。明确指向另一图框的活线只在本框内重找。
            HashSet<ObjectId> deadAssociationLabels =
                unresolvedAssociationLabels.Count == 0
                    ? new HashSet<ObjectId>()
                    : FindDeletedAssociationLabels(ctx.Db, textLabels,
                        linesByHandle, frames);
            if (options.ExcludedLabelIds?.Count > 0)
            {
                // 仅本框已确认为预留的独立/失效标记退出竞争。活关联仍有效，
                // 指向活非线实体或状态不可读的记录也仍要留给诊断。
                var excluded = new HashSet<ObjectId>(options.ExcludedLabelIds);
                textLabels.RemoveAll(item => excluded.Contains(item.Id)
                    && (string.IsNullOrEmpty(item.AssociatedLineHandle)
                        || deadAssociationLabels.Contains(item.Id)));
            }
            HashSet<ObjectId> staleAssociationLabels =
                options.StaleAssociationMaximumDistance.HasValue
                    ? new HashSet<ObjectId>(deadAssociationLabels)
                    : new HashSet<ObjectId>();
            var additionalLabels = new Dictionary<LineKey, List<LabelSnapshot>>();
            AssociateStaleLabelsWithJoinedPolylines(lines, textLabels,
                staleAssociationLabels,
                options.StaleAssociationMaximumDistance,
                unresolvedAssociationLabels, assignedLines, assignedLabels,
                additionalLabels, ambiguousLabels, ambiguousLines);
            // 同框内冲突的副本最后处理，不能挤掉手绘标或参与自动拆线。
            List<LabelSnapshot> matchableTextLabels = textLabels
                .Where(item => string.IsNullOrEmpty(item.AssociatedLineHandle)
                    || splitHandles.Contains(item.AssociatedLineHandle)
                    || item.ForeignHost
                    || deadAssociationLabels.Contains(item.Id))
                .ToList();

            // 旧图和复制失联文字一同参与几何竞争。实体写入顺序不是位置证据。
            // 占位标的实测值也在这里竞争，不能先拿走相邻线自己的标。
            var labelLines = manual?.ForLabels(lines, matchableTextLabels, assignedLines,
                assignedLabels, ambiguousLines, ambiguousLabels, options.LabelSearchDistance) ?? lines;
            var multiParts = options.SplitMultiLabelLines
                ? FindMultiLabelLines(labelLines, matchableTextLabels, frames, manual, options,
                    assignedLines, assignedLabels, ambiguousLines, ambiguousLabels)
                : null;
            if (multiParts?.Count > 0)
                labelLines = labelLines.Where(line => !multiParts.ContainsKey(line.Key)).ToList();
            AssignRemainingLabels(labelLines, matchableTextLabels, options.LabelSearchDistance,
                assignedLines, assignedLabels, ambiguousLines, ambiguousLabels);

            // Resolve dimensions independently.  A dimension may point to a
            // line that already has a U1L placeholder; in that case its value
            // is copied onto the DBText/MTEXT/attribute snapshot while the
            // writable target id is retained.  This is what makes an ordinary
            // DIMALIGNED/DIMLINEAR annotation visible in U1LX immediately.
            // U1DT 保留尺寸界线作为几何证据，但抑制了原尺寸文字，不能再拿隐藏的
            // Measurement 覆盖可编辑单行文字，也不能把它作为 U1LX 的写入目标。
            dimensionLabels.RemoveAll(item => DimensionTextFormatter.IsSuppressed(item.Text));
            var assignedDimensions = new Dictionary<LineKey, LabelSnapshot>();
            var ambiguousDimensions = new HashSet<LineKey>();
            AssignRemainingLabels(manual?.ForDimensions(lines, dimensionLabels,
                    options.EndpointTolerance, assignedLines) ?? lines, dimensionLabels,
                options.LabelSearchDistance, assignedDimensions,
                new HashSet<ObjectId>(), ambiguousDimensions, new HashSet<ObjectId>());

            if (displaced.Count != 0)
            {
                var vacant = labelLines.Where(line => line.Frame >= 0 && !line.IsDimension
                    && !assignedLines.ContainsKey(line.Key) && !assignedDimensions.ContainsKey(line.Key)
                    && !ambiguousDimensions.Contains(line.Key)
                    && frames.FrameAt(line.Start.X, line.Start.Y) == line.Frame
                    && frames.FrameAt(line.End.X, line.End.Y) == line.Frame).ToList();
                AssignRemainingLabels(vacant, displaced.Values.ToList(), options.LabelSearchDistance,
                    assignedLines, assignedLabels, ambiguousLines, ambiguousLabels, requireBeside: true);
                foreach (ObjectId id in displaced.Keys)
                    if (!assignedLabels.Contains(id)) ambiguousLabels.Add(id);
            }

            // U1LX 只返回所选组件，但判标前保留其它近线，防止隔壁回路的标被抢走。
            if (!options.RootLineId.IsNull)
                lines = ConnectedComponent(lines, options.RootLineId, options.EndpointTolerance);
            if (options.FrameBoundaries != null && !options.KeepUnframedSegments)
                lines = lines.Where(line => line.Frame != QuickLineLabelMatching.Outside).ToList();

            var result = new List<QuickLineCadSegment>(lines.Count);
            foreach (LineSnapshot line in lines)
            {
                if (multiParts != null && multiParts.TryGetValue(line.Key, out var parts))
                {
                    result.AddRange(parts);
                    continue;
                }
                assignedLines.TryGetValue(line.Key, out LabelSnapshot label);
                // 只有无标或明确关联的未确认占位标才允许引用尺寸测量值。
                // 手写的 2000mm 也是明确值，不因恰好以 00 结尾被尺寸替换。
                if (!ambiguousLines.Contains(line.Key)
                    && (label == null || CanObserve(line, label))
                    && assignedDimensions.TryGetValue(line.Key, out LabelSnapshot dimension))
                    label = label == null ? dimension : label.WithObservation(dimension);
                if (label == null && !options.IncludeUnlabelled && manual == null) continue;
                var segment = new QuickLineCadSegment(line.Id, line.Start, line.End,
                    label?.Id ?? ObjectId.Null,
                    label?.Text ?? string.Empty,
                    label?.Millimetres,
                    label?.HasCompletionMarker ?? false,
                    label?.SourceKind ?? string.Empty,
                    line.IsPolyline, line.IsBridgePolyline || manual?.Contains(line.Key) == true,
                    line.IsDimension,
                    line.Key.Part)
                {
                    HasAmbiguousLabel = ambiguousLines.Contains(line.Key)
                        || (label == null && ambiguousDimensions.Contains(line.Key)),
                    IsGeometricLabel = label != null && !label.IsDimension && !line.IsDimension
                        && (line.PartIndex != 0 || !string.Equals(line.Handle,
                            label.AssociatedLineHandle, StringComparison.OrdinalIgnoreCase))
                };
                if (additionalLabels.TryGetValue(line.Key,
                        out List<LabelSnapshot> related))
                    segment.RestoredLabelIds = related.Select(item => item.Id).ToArray();
                result.Add(segment);
            }
            manual?.Apply(result, options);
            long scanMilliseconds = (long)((Stopwatch.GetTimestamp() - scanStarted)
                * 1000.0 / Stopwatch.Frequency);
            if (scanMilliseconds >= PerfLogThresholdMilliseconds)
            {
                Log.Info("[PERF] U1L Scan " + scanMilliseconds + "ms"
                    + " entities=" + order
                    + " candidates=" + candidateCount
                    + " lines=" + lines.Count
                    + " labels=" + labels.Count
                    + " read=" + readMilliseconds + "ms"
                    + " match=" + (scanMilliseconds - readMilliseconds) + "ms"
                    + " segments=" + result.Count);
            }

            // D-059：认得出是毫米标、却没归属到任何线段的文字。观察值（占位标旁
            // 的实测值）与尺寸标注不算——它们本来就不是线段的归属标。
            var unbound = new List<QuickLineUnboundLabel>();
            foreach (LabelSnapshot label in textLabels)
            {
                if (assignedLabels.Contains(label.Id)) continue;
                if (options.FrameBoundaries != null && label.Frame == QuickLineLabelMatching.Outside)
                    continue;
                unbound.Add(new QuickLineUnboundLabel(label.Id, label.Text,
                    label.Millimetres, label.InsertionPoint, label.Rotation,
                    label.Height, label.SourceKind,
                    !string.IsNullOrEmpty(label.AssociatedLineHandle),
                    deadAssociationLabels.Contains(label.Id))
                    { IsAmbiguous = ambiguousLabels.Contains(label.Id) });
            }
            return new QuickLineScanResult(result, unbound);
        }

        /// <summary>
        /// Cheap pre-filter: true when the entity class can be a scan candidate
        /// (a Line, one of the label kinds, or a block with attribute labels).
        /// Avoids opening obviously unrelated entities (polylines, hatches,
        /// xrefs' local geometry, proxy objects) on dense drawings.
        /// </summary>
        internal static bool IsCandidateClass(ObjectId id)
        {
            try
            {
                Autodesk.AutoCAD.Runtime.RXClass cls = id.ObjectClass;
                return cls == LineClass
                    || cls == PolylineClass
                    || cls == Polyline3dClass
                    || cls == SplineClass
                    || cls == DbTextClass
                    || cls.IsDerivedFrom(DbTextClass)   // includes AttributeReference
                    || cls == MTextClass
                    || cls.IsDerivedFrom(DimensionClass)
                    || cls.IsDerivedFrom(BlockClass);
            }
            catch
            {
                return true; // cannot classify: keep the old open-and-check path
            }
        }

        /// <summary>
        /// D-058：文字类实体（DBText / 块属性 / MTEXT）——桥架、线管标注文字的
        /// 收集只开这些实体，不碰线段和块引用。
        /// </summary>
        internal static bool IsTextClass(ObjectId id)
        {
            try
            {
                Autodesk.AutoCAD.Runtime.RXClass cls = id.ObjectClass;
                return cls == DbTextClass
                    || cls.IsDerivedFrom(DbTextClass)   // includes AttributeReference
                    || cls == MTextClass;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>
        /// 只有 Line / Polyline / Leader / DBText / MText 会写入 UNCAD_PARALLEL 扩展数据；
        /// 块引用、标注、块属性、三维多段线等无需开对象查 XData。
        /// </summary>
        internal static bool IsParallelOutputClass(ObjectId id)
        {
            try
            {
                Autodesk.AutoCAD.Runtime.RXClass cls = id.ObjectClass;
                return cls == LineClass
                    || cls == PolylineClass
                    || cls == LeaderClass
                    || cls == DbTextClass
                    || cls == MTextClass;
            }
            catch
            {
                return true;
            }
        }

        private static List<LineSnapshot> ConnectedComponent(
            IReadOnlyList<LineSnapshot> lines, ObjectId rootLineId, double tolerance)
        {
            LineSnapshot root = lines.FirstOrDefault(line => line.Id == rootLineId);
            if (root == null) return new List<LineSnapshot>();

            var byHandle = lines.Where(line => line.Frame == root.Frame
                    && !string.IsNullOrEmpty(line.Handle))
                .ToDictionary(line => line.Handle, StringComparer.OrdinalIgnoreCase);
            QuickLineGraph graph = QuickLineGraph.Build(byHandle.Values.Select(line =>
                new UNCAD.Core.QuickLine.QuickLineSegment(line.Handle,
                    new QuickLinePoint(line.Start.X, line.Start.Y),
                    new QuickLinePoint(line.End.X, line.End.Y))), tolerance);
            var connected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var queue = new Queue<string>();
            connected.Add(root.Handle);
            queue.Enqueue(root.Handle);
            while (queue.Count > 0)
            {
                foreach (QuickLineConnection connection in graph.GetConnections(queue.Dequeue()))
                    if (connected.Add(connection.ConnectedSegmentId))
                        queue.Enqueue(connection.ConnectedSegmentId);
            }
            return lines.Where(line => connected.Contains(line.Handle)).ToList();
        }

        private static void AssociateStaleLabelsWithJoinedPolylines(
            IReadOnlyList<LineSnapshot> lines,
            IReadOnlyList<LabelSnapshot> labels,
            ISet<ObjectId> staleAssociationLabels,
            double? maximumDistance,
            ISet<ObjectId> unresolvedAssociationLabels,
            IDictionary<LineKey, LabelSnapshot> assignedLines,
            ISet<ObjectId> assignedLabels,
            IDictionary<LineKey, List<LabelSnapshot>> additionalLabels,
            ISet<ObjectId> ambiguousLabels, ISet<LineKey> ambiguousLines)
        {
            if (!maximumDistance.HasValue || staleAssociationLabels.Count == 0) return;
            // 只有整个多段线可接收额外的旧标。普通手画线、拆出的各腿仍要参与
            // 距离比较，否则附近一条多段线会抢走压在普通线上的复制标。
            bool CanRestore(LineSnapshot item)
                => item.IsPolyline && !item.IsBridgePolyline && item.PartIndex == 0;
            var affected = new HashSet<int>(labels.Where(item => staleAssociationLabels.Contains(item.Id))
                .Select(item => item.Frame));
            var groups = lines
                .Where(item => item.Frame != QuickLineLabelMatching.Overlap && affected.Contains(item.Frame))
                .GroupBy(item => item.Frame).Where(group => group.Any(CanRestore))
                .ToDictionary(group => group.Key, group => new
                {
                    Lines = group.ToArray(),
                    Paths = group.Select(candidate => (IReadOnlyList<QuickLinePoint>)
                        candidate.Points.Select(point => new QuickLinePoint(point.X, point.Y))
                            .ToArray()).ToArray()
                });
            foreach (LabelSnapshot label in labels)
            {
                if (!staleAssociationLabels.Contains(label.Id)
                    || !groups.TryGetValue(label.Frame, out var group)) continue;

                int bestIndex = QuickLineStaleLabelMatcher.FindUniqueNearestPath(
                    new QuickLinePoint(label.InsertionPoint.X,
                        label.InsertionPoint.Y), group.Paths,
                    Math.Max(maximumDistance.Value, label.Height * 2.0), 1.0,
                    out IReadOnlyList<int> tied);
                if (bestIndex < 0)
                {
                    if (tied.Any(index => CanRestore(group.Lines[index])))
                    {
                        ambiguousLabels.Add(label.Id);
                        foreach (int index in tied)
                            if (!assignedLines.ContainsKey(group.Lines[index].Key))
                                ambiguousLines.Add(group.Lines[index].Key);
                    }
                    continue;
                }
                LineSnapshot best = group.Lines[bestIndex];
                if (!CanRestore(best)) continue;

                if (assignedLines.TryGetValue(best.Key, out LabelSnapshot primary))
                {
                    if (primary.Id == label.Id) continue;
                    if (!additionalLabels.TryGetValue(best.Key,
                            out List<LabelSnapshot> related))
                    {
                        related = new List<LabelSnapshot>();
                        additionalLabels.Add(best.Key, related);
                    }
                    related.Add(label);
                }
                else
                {
                    assignedLines[best.Key] = label;
                }
                assignedLabels.Add(label.Id);
                unresolvedAssociationLabels.Remove(label.Id);
            }
        }

        private static HashSet<ObjectId> FindDeletedAssociationLabels(
            Database database, IReadOnlyList<LabelSnapshot> labels,
            IDictionary<string, LineSnapshot> linesByHandle,
            ScanFrameMap frames)
        {
            var result = new HashSet<ObjectId>();
            var missingHandles = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            foreach (LabelSnapshot label in labels ?? Array.Empty<LabelSnapshot>())
                if (!string.IsNullOrWhiteSpace(label.AssociatedLineHandle)
                    && !linesByHandle.ContainsKey(label.AssociatedLineHandle))
                    missingHandles.Add(label.AssociatedLineHandle);
            if (database == null || missingHandles.Count == 0) return result;

            var deletedHandles = new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);
            var hostFrames = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            using (Transaction transaction =
                database.TransactionManager.StartTransaction())
            {
                foreach (string handle in missingHandles)
                {
                    if (!long.TryParse(handle, NumberStyles.HexNumber,
                            CultureInfo.InvariantCulture, out long raw) || raw < 0)
                        continue;
                    ObjectId sourceId;
                    if (raw == 0)
                    {
                        // 句柄 0 = AutoCAD 复制时置空的 XData 句柄，必然是死的。
                        deletedHandles.Add(handle);
                        continue;
                    }
                    try
                    {
                        sourceId = database.GetObjectId(false, new Handle(raw), 0);
                    }
                    catch (Autodesk.AutoCAD.Runtime.Exception ex) when (
                        ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.UnknownHandle
                        || ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.KeyNotFound
                        || ex.ErrorStatus == Autodesk.AutoCAD.Runtime.ErrorStatus.PermanentlyErased)
                    {
                        // 跨图复制有时留下非零句柄，本库明确查无此对象才算失效。
                        deletedHandles.Add(handle);
                        continue;
                    }
                    catch { continue; }
                    if (sourceId.IsNull || !sourceId.IsValid)
                    {
                        deletedHandles.Add(handle);
                        continue;
                    }
                    try
                    {
                        DBObject source = transaction.GetObject(sourceId,
                            OpenMode.ForRead, true);
                        if (source == null || source.IsErased)
                            deletedHandles.Add(handle);
                        else if (frames.HasBoundaries && source is Curve curve
                            && (curve is Line || curve is Polyline || curve is Polyline3d || curve is Spline)
                            && !ParallelAnnotationMetadata.TryRead(curve, out _, out _))
                        {
                            // 粗筛窗口可能未展开旧框内的活线。仅确认为另一框的线路
                            // 才能解除旧关联，活着的非线实体、无法读取的句柄仍不猜。
                            Point3d start = curve.StartPoint, end = curve.EndPoint;
                            hostFrames[handle] = frames.FrameAt(
                                (start.X + end.X) * 0.5, (start.Y + end.Y) * 0.5);
                        }
                    }
                    catch
                    {
                        // An unreadable handle is not proof that its source was deleted.
                    }
                }
                transaction.Commit();
            }

            foreach (LabelSnapshot label in labels ?? Array.Empty<LabelSnapshot>())
                if (deletedHandles.Contains(label.AssociatedLineHandle))
                    result.Add(label.Id);
                else if (hostFrames.TryGetValue(label.AssociatedLineHandle, out int frame))
                    label.ForeignHost = QuickLineLabelMatching.CopiedToAnotherFrame(frame, label.Frame);
            return result;
        }

        /// <summary>
        /// Links a newly-created U1L label to its line inside an existing
        /// transaction.  The method intentionally does not commit or abort
        /// the transaction; the caller retains ownership of that decision.
        /// A metadata failure is reported as false so drawing creation can
        /// still fall back to the legacy geometry scanner.
        /// </summary>
        public static bool TryLinkLineAndLabel(CadContext ctx,
            Transaction transaction, ObjectId lineId, ObjectId labelId)
        {
            if (ctx == null || transaction == null || lineId.IsNull
                || !lineId.IsValid || labelId.IsNull || !labelId.IsValid)
                return false;

            try
            {
                // 3.2.0.6（审计修复）：放宽到 Entity——此前只认 DBText，MText 毫米标
                //（扫描链路明确支持）重挂恒 false，Xauto 开洞后其元数据仍指向已删
                // 的 Line，U1Q/U1C 趟长度推算取不到标签退回几何长度。
                // HasCompletionMarker/Build 都基于 DBObject，本就类型无关。
                Entity label = transaction.GetObject(labelId, OpenMode.ForWrite, false)
                    as Entity;
                if (label == null || label.IsErased) return false;
                return WriteLineAssociation(ctx, transaction, lineId, label);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>
        /// 3.8.0.16：调用方已经持有文字实体（先读旧关联再决定是否改挂时，
        /// 不能在同一事务里用 ForWrite 二次打开）。必要时升写、写回关联；
        /// 语义与 <see cref="TryLinkLineAndLabel"/> 一致。
        /// </summary>
        internal static bool TryLinkOpenLabel(CadContext ctx,
            Transaction transaction, ObjectId lineId, Entity label, bool confirm = false)
        {
            if (ctx == null || transaction == null || lineId.IsNull
                || !lineId.IsValid || label == null || label.IsErased)
                return false;
            try
            {
                if (!label.IsWriteEnabled) label.UpgradeOpen();
                return WriteLineAssociation(ctx, transaction, lineId, label, confirm);
            }
            catch
            {
                return false;
            }
        }

        private static bool WriteLineAssociation(CadContext ctx,
            Transaction transaction, ObjectId lineId, Entity label, bool confirm = false)
        {
            bool completed = confirm || QuickLineMetadataStore.HasCompletionMarker(label);
            if (!QuickLineMetadataStore.EnsureApplication(ctx.Db, transaction)) return false;
            label.XData = QuickLineMetadataStore.Build(label,
                lineId.Handle.ToString(), completed);
            return true;
        }

        /// <summary>
        /// 3.3.3.2（审计 #2）：收集当前空间里带 UNCAD_U1LX 线关联的标注实体，
        /// 按"关联的线句柄"建倒排表。U1R 开洞换线（Line→带洞 Polyline）前收集
        /// 一次，换线后按旧句柄查到标注，经 TryLinkLineAndLabel 重挂新实体
        /// （镜像 Xauto ApplyHops 的收尾）。手工 U1R 此前不重挂，关联悬空：
        /// 扫描器退回几何配对可容忍，但 3.3.3.1 起 U1U/U1F 的 D-043 排除口按
        /// "关联解析到活线"判——悬空即判不在役，横排毫米标会被当设备预留误吸收。
        /// </summary>
        internal static Dictionary<string, List<ObjectId>> CollectLabelsByLineHandle(
            CadContext ctx, Transaction transaction)
        {
            var result = new Dictionary<string, List<ObjectId>>(
                StringComparer.OrdinalIgnoreCase);
            if (ctx == null || transaction == null) return result;
            BlockTableRecord space;
            try
            {
                space = transaction.GetObject(ctx.Db.CurrentSpaceId,
                    OpenMode.ForRead, false) as BlockTableRecord;
            }
            catch { return result; }
            if (space == null) return result;
            foreach (ObjectId id in space)
            {
                DBObject source;
                try { source = transaction.GetObject(id, OpenMode.ForRead, true); }
                catch { continue; }
                // ReadAssociatedLineHandle 对无该 RegApp 的实体返回空串
                // （GetXDataForApplication null → string.Empty），任意实体直读安全。
                string associated = source == null
                    ? string.Empty
                    : QuickLineMetadataStore.ReadAssociatedLineHandle(source);
                if (string.IsNullOrWhiteSpace(associated)) continue;
                if (!result.TryGetValue(associated, out List<ObjectId> labels))
                {
                    labels = new List<ObjectId>();
                    result[associated] = labels;
                }
                if (!labels.Contains(id)) labels.Add(id);
            }
            return result;
        }

        /// <summary>Reads a selected Line without retaining an AutoCAD object.</summary>
        public static bool TryReadLine(CadContext ctx, ObjectId lineId,
            out Point3d startPoint, out Point3d endPoint)
        {
            startPoint = Point3d.Origin;
            endPoint = Point3d.Origin;
            if (ctx == null || lineId.IsNull || !lineId.IsValid) return false;
            try
            {
                using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    var line = tr.GetObject(lineId, OpenMode.ForRead, false) as Line;
                    if (line == null || line.IsErased)
                    {
                        tr.Commit();
                        return false;
                    }
                    startPoint = line.StartPoint;
                    endPoint = line.EndPoint;
                    tr.Commit();
                    return startPoint.DistanceTo(endPoint) > Epsilon;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Parses the strict mm form emitted by U1L (for example 2000mm).</summary>
        public static bool TryParseMillimetres(string value, out double millimetres)
            => QuickLineMillimeterText.TryParse(value, out millimetres);

        /// <summary>
        /// Replaces a supported text or linear dimension label while retaining
        /// its style, layer, placement and rotation.
        /// </summary>
        public static bool TryUpdateMillimetreLabel(CadContext ctx, ObjectId labelId,
            double millimetres)
        {
            if (ctx == null || labelId.IsNull || !labelId.IsValid)
                return false;

            if (double.IsNaN(millimetres) || double.IsInfinity(millimetres)
                || millimetres < 0.0)
                return false;

            try
            {
                using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    var entity = tr.GetObject(labelId, OpenMode.ForWrite, false)
                        as Entity;
                    if (entity == null || entity.IsErased)
                    {
                        tr.Commit();
                        return false;
                    }
                    if (!TryPrepareLabelUpdate(entity, millimetres,
                            out LabelMutation mutation)) return false;
                    mutation.Apply();
                    // Persist completion for compatibility. Placeholder status
                    // is still derived from a trailing 00mm on the next scan.
                    if (QuickLineMetadataStore.EnsureApplication(ctx.Db, tr))
                        entity.XData = QuickLineMetadataStore.Build(entity,
                            QuickLineMetadataStore.ReadAssociatedLineHandle(entity), true);
                    tr.Commit();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Updates a segment's associated label, if one was discovered.</summary>
        public static bool TryUpdateMillimetreLabel(CadContext ctx,
            QuickLineCadSegment segment, double millimetres)
            => segment != null && !segment.HasAmbiguousLabel
                && TryUpdateMillimetreLabel(ctx, segment.LabelId, millimetres);

        /// <summary>
        /// U1LX 回车传 null，手输数值即使等于测量值也按显式修改处理。
        /// 真实尺寸上的回车不打开写事务，保留自动测量、&lt;&gt; 占位符及前后缀。
        /// </summary>
        internal static bool TryWriteSegmentMillimetre(CadContext ctx,
            QuickLineCadSegment segment, double? enteredMillimetres, out bool keptDimension)
        {
            keptDimension = false;
            if (ctx == null || segment == null || segment.HasAmbiguousLabel) return false;
            if (!enteredMillimetres.HasValue && segment.HasMillimetreLabel
                && segment.LabelKind == "Dimension")
            {
                // WithObservation 也会把尺寸的测量值和来源提供给 U1L 占位文字。
                // 只看来源会漏填占位文字，须核对实际写入对象。
                try
                {
                    ObjectId target = segment.LabelId;
                    if (!target.IsValid || target.IsErased) return false;
                    if (target.ObjectClass.IsDerivedFrom(DimensionClass))
                    {
                        keptDimension = true;
                        return true;
                    }
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { return false; }
            }
            return TryWriteSegmentMillimetre(ctx, segment,
                enteredMillimetres ?? segment.LabelMillimetres ?? segment.Length);
        }

        /// <summary>
        /// 快速标注:更新线段已有标注;没有标注时在线段中点新建一个并写
        /// XData 关联。供 U1LX 逐段命令行填写使用。
        /// </summary>
        public static bool TryWriteSegmentMillimetre(CadContext ctx,
            QuickLineCadSegment segment, double millimetres)
        {
            if (segment == null || segment.HasAmbiguousLabel) return false;
            // 已有关联或按位置找到旧标时，更新失败不能按“无标段”再次新建。
            // 否则同一段会留下两个数值，下次扫描还可能优先读取旧值。
            if (!segment.LabelId.IsNull)
                return TryUpdateMillimetreLabel(ctx, segment, millimetres);
            if (double.IsNaN(millimetres)
                || double.IsInfinity(millimetres) || millimetres < 0.0)
                return false;
            try
            {
                using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    ObjectId styleId = StyleManager.GetDrawingStandardStyle(ctx, tr);
                    double height = Settings.GetDouble(ConfigKeys.UnlHeight, 180.0);
                    if (!IsFinite(height) || height <= 0.0) height = 180.0;
                    double offset = Settings.GetDouble(ConfigKeys.UnlOffset, 0.0);
                    if (!IsFinite(offset) || offset < 0.0) offset = 0.0;
                    string pos = Settings.Get(ConfigKeys.UnlPos, "1");
                    Point3d midpoint = segment.MidPoint;
                    double angle = GeoMath.ReadableAngle(segment.StartPoint,
                        segment.EndPoint);
                    AttachmentPoint alignment;
                    bool above = string.Equals(pos, "2",
                        StringComparison.OrdinalIgnoreCase);
                    if (string.Equals(pos, "0", StringComparison.OrdinalIgnoreCase))
                    {
                        alignment = AttachmentPoint.MiddleCenter;
                    }
                    else
                    {
                        alignment = above ? AttachmentPoint.BottomCenter
                            : AttachmentPoint.TopCenter;
                        midpoint = GeoMath.Polar(midpoint,
                            GeoMath.SideDirection(angle, above), offset);
                    }
                    DBText label = EntityFactory.DBText(ctx,
                        QuickLineMillimeterText.Format(millimetres), midpoint,
                        height, angle, alignment, textStyleId: styleId);
                    // 3.3.0（D-054 特性①）：U1LX 新生成的毫米标与 U1L 同层
                    // （U_CABLE，缺则建；建层失败回退当前图层，不阻断标注）。
                    ObjectId cableLayerId = LayerGovernorService.EnsureLayer(ctx, tr,
                        UNCAD.Core.Dwg.UncadLayerStandard.CableLayerName);
                    if (!cableLayerId.IsNull) label.LayerId = cableLayerId;
                    ctx.AddToCurrentSpace(tr, label);
                    // XData is an acceleration/association hint, not a prerequisite for
                    // drawing the label. Restricted or legacy drawings may reject RegApp
                    // registration; keep the visible measurement and let the next scan
                    // fall back to geometric matching.
                    // 与更新旧标一致，U1LX 新建的数值已经确认，尾数 00 也不再是占位值。
                    if (!TryLinkOpenLabel(ctx, tr, segment.LineId, label, confirm: true))
                        Log.Warn("U1LX 无法写入线段关联元数据，已保留毫米标注: "
                            + segment.LineId.Handle);
                    tr.Commit();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        /// <summary>只在逐段写入失败时回查旧标图层，提供可操作的定位信息。</summary>
        internal static string DescribeWriteFailure(CadContext ctx, QuickLineCadSegment segment)
        {
            string line = "线段 " + segment.Key;
            if (segment.LabelId.IsNull)
                return line + " 无法新建标注，请检查 U_CABLE 图层是否可写。";
            try
            {
                line += " 的旧标 " + segment.LabelId.Handle;
                using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    var label = (Entity)tr.GetObject(segment.LabelId, OpenMode.ForRead);
                    var layer = (LayerTableRecord)tr.GetObject(label.LayerId, OpenMode.ForRead);
                    return line + " 所在图层「" + layer.Name + "」"
                        + (layer.IsLocked ? "已锁定，请解锁后重试。"
                            : "无法更新，请核对文字格式和图层写入权限。");
                }
            }
            catch
            {
                // 旧标在扫描后不可用时同样不新建，避免与尚未识别的旧数据重复。
                return line + " 无法读取，请重新选择线段核对原标注。";
            }
        }

        /// <summary>
        /// Applies a batch of label edits in a single transaction.
        /// Every object and value is validated before the first text is changed;
        /// disposal without Commit rolls the complete batch back on any failure.
        /// </summary>
        public static bool TryUpdateMillimetreLabels(CadContext ctx,
            IEnumerable<QuickLineLabelUpdate> updates)
        {
            if (ctx == null || updates == null) return false;

            List<QuickLineLabelUpdate> batch;
            try
            {
                batch = updates.ToList();
            }
            catch
            {
                return false;
            }
            if (batch.Count == 0) return true;

            var seen = new HashSet<ObjectId>();
            foreach (QuickLineLabelUpdate update in batch)
            {
                if (update == null || update.LabelId.IsNull
                    || !update.LabelId.IsValid || !seen.Add(update.LabelId)
                    || double.IsNaN(update.Millimetres)
                    || double.IsInfinity(update.Millimetres)
                    || update.Millimetres < 0.0)
                    return false;
            }

            try
            {
                using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
                {
                    var mutations = new List<LabelMutation>(batch.Count);
                    foreach (QuickLineLabelUpdate update in batch)
                    {
                        var entity = tr.GetObject(update.LabelId,
                            OpenMode.ForWrite, false) as Entity;
                        if (entity == null || entity.IsErased) return false;
                        if (!TryPrepareLabelUpdate(entity, update.Millimetres,
                                out LabelMutation mutation)) return false;
                        mutations.Add(mutation);
                    }

                    bool metadataReady = QuickLineMetadataStore.EnsureApplication(ctx.Db, tr);
                    foreach (LabelMutation mutation in mutations)
                    {
                        string associatedLine = QuickLineMetadataStore.ReadAssociatedLineHandle(
                            mutation.Entity);
                        mutation.Apply();
                        if (metadataReady)
                            mutation.Entity.XData = QuickLineMetadataStore.Build(mutation.Entity,
                                associatedLine, true);
                    }
                    tr.Commit();
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        private static bool TryPrepareLabelUpdate(Entity entity,
            double millimetres, out LabelMutation mutation)
        {
            mutation = null;
            var attribute = entity as AttributeReference;
            if (attribute != null)
            {
                if (!TryBuildTextReplacement(attribute.TextString, millimetres,
                        out string replacement)) return false;
                mutation = new LabelMutation(attribute, () =>
                {
                    attribute.TextString = replacement;
                    if (attribute.IsMTextAttribute)
                    {
                        using (MText mtext = attribute.MTextAttribute)
                        {
                            if (mtext != null)
                            {
                                mtext.Contents = replacement;
                                attribute.MTextAttribute = mtext;
                            }
                        }
                        attribute.UpdateMTextAttribute();
                    }
                    try { attribute.AdjustAlignment(entity.Database); }
                    catch { }
                });
                return true;
            }

            var dbText = entity as DBText;
            if (dbText != null)
            {
                if (!TryBuildTextReplacement(dbText.TextString, millimetres,
                        out string replacement)) return false;
                mutation = new LabelMutation(dbText,
                    () => dbText.TextString = replacement);
                return true;
            }

            var mText = entity as MText;
            if (mText != null)
            {
                string original = string.IsNullOrWhiteSpace(mText.Contents)
                    ? mText.Text : mText.Contents;
                if (!TryBuildTextReplacement(original, millimetres,
                        out string replacement)) return false;
                mutation = new LabelMutation(mText,
                    () => mText.Contents = replacement);
                return true;
            }

            var dimension = entity as Dimension;
            if (dimension != null && (dimension is AlignedDimension
                || dimension is RotatedDimension))
            {
                string formatted = QuickLineMillimeterText.Format(millimetres);
                mutation = new LabelMutation(dimension,
                    () => dimension.DimensionText = formatted);
                return true;
            }
            return false;
        }

        private static bool TryBuildTextReplacement(string original,
            double millimetres, out string replacement)
        {
            if (QuickLineMillimeterText.TryReplaceSingleCad(original,
                    millimetres, out replacement)) return true;
            if (QuickLineMillimeterText.TryParseNumber(original, out _))
            {
                replacement = QuickLineMillimeterText.Format(millimetres);
                return true;
            }
            replacement = string.Empty;
            return false;
        }

        public static string FormatMillimetres(double millimetres)
            => QuickLineMillimeterText.Format(millimetres);

        private static bool IsFinite(double value)
            => !double.IsNaN(value) && !double.IsInfinity(value);

        /// <summary>
        /// Moves the current AutoCAD view so that the supplied WCS point is at
        /// the viewport centre while preserving zoom, target and twist.
        /// </summary>
        public static bool TryCenterView(CadContext ctx, Point3d center)
        {
            if (ctx == null) return false;
            try
            {
                using (ViewTableRecord view = ctx.Ed.GetCurrentView())
                {
                    if (view == null) return false;
                    // CenterPoint is expressed in DCS, while entity geometry
                    // and the supplied midpoint are WCS.  Target translation
                    // and view twist are both part of the WCS-to-DCS transform;
                    // omitting either pans to the wrong point in a rotated or
                    // oblique view.
                    Point3d dcs = center.TransformBy(CadDisplayCoordinates.WorldToDisplay(view));
                    view.CenterPoint = new Point2d(dcs.X, dcs.Y);
                    ctx.Ed.SetCurrentView(view);
                    return true;
                }
            }
            catch
            {
                // View changes are a convenience; an unavailable viewport
                // must not discard a successfully edited annotation.
                return false;
            }
        }

        public static bool TryCenterView(CadContext ctx, QuickLineCadSegment segment)
            => segment != null && TryCenterView(ctx, segment.MidPoint);

        private static void ValidateScanOptions(QuickLineScanOptions options)
        {
            if (double.IsNaN(options.LabelSearchDistance)
                || double.IsInfinity(options.LabelSearchDistance)
                || options.LabelSearchDistance < 0.0)
                throw new ArgumentOutOfRangeException(nameof(options.LabelSearchDistance),
                    "Label search distance must be finite and non-negative.");
            if (double.IsNaN(options.AdjacentLabelAngleToleranceRadians)
                || double.IsInfinity(options.AdjacentLabelAngleToleranceRadians)
                || options.AdjacentLabelAngleToleranceRadians < 0.0
                || options.AdjacentLabelAngleToleranceRadians > Math.PI / 2.0)
                throw new ArgumentOutOfRangeException(
                    nameof(options.AdjacentLabelAngleToleranceRadians),
                    "Adjacent label angle tolerance must be between 0 and 90 degrees.");
            if (double.IsNaN(options.EndpointTolerance)
                || double.IsInfinity(options.EndpointTolerance)
                || options.EndpointTolerance < 0.0)
                throw new ArgumentOutOfRangeException(nameof(options.EndpointTolerance),
                    "Endpoint tolerance must be finite and non-negative.");
            if (options.StaleAssociationMaximumDistance.HasValue
                && (double.IsNaN(options.StaleAssociationMaximumDistance.Value)
                    || double.IsInfinity(options.StaleAssociationMaximumDistance.Value)
                    || options.StaleAssociationMaximumDistance.Value < 0.0))
                throw new ArgumentOutOfRangeException(
                    nameof(options.StaleAssociationMaximumDistance),
                    "Stale association distance must be finite and non-negative.");
        }

        private static void TryAddTextLabel(Entity text, int order, ICollection<LabelSnapshot> labels)
        {
            // AttributeReference 继承 DBText，先匹配以保留属性类型和可写的 ObjectId。
            if (text is AttributeReference attribute)
                TryAddAttributeLabel(attribute, text.ObjectId, order, labels);
            else if (text is DBText single)
                TryAddDbTextLabel(single, text.ObjectId, order, labels);
            else if (text is MText multi)
                TryAddMTextLabel(multi, text.ObjectId, order, labels);
        }

        private static void TryAddDbTextLabel(DBText text, ObjectId id,
            int order, ICollection<LabelSnapshot> labels)
        {
            try
            {
                // 3.8.0.1：桥架/线管的标注文字（「桥架200*100 2500mm」、
                // 「梯形桥架200Wx100H\P3500mm」等）里的毫米数是这一趟的总长，
                // 不是电缆毫米标——不能让它绑到红线上，否则红线会被当成电缆。
                // 3.8.0.2：软管长度文字同理。
                if (IsHoseText(null, text.TextString)
                    || RouteAnnotationTextPlanner.IsSharedAnnotation(text.TextString)
                    || RouteAnnotationTextPlanner.Classify(text.TextString)
                    != RouteAnnotationTextKind.None) return;
                string associatedLineHandle = QuickLineMetadataStore.ReadAssociatedLineHandle(text);
                bool parsed = TryParseTextValue(text.TextString, out double mm);
                // A user may have edited a linked U1L label from "2000mm" to
                // a bare number.  Bare numbers are accepted only with the
                // persisted line association; otherwise machine IDs would be
                // indistinguishable from distances.
                if (!parsed && !string.IsNullOrEmpty(associatedLineHandle))
                    parsed = QuickLineMillimeterText.TryParseBareNumber(
                        text.TextString, out mm);
                if (!parsed) return;
                labels.Add(new LabelSnapshot(id, text.TextString, mm,
                    GetTextInsertionPoint(text),
                    GetTextReferences(text), Math.Max(0.0, text.Height), order,
                    ReadLayer(text), associatedLineHandle,
                    QuickLineMetadataStore.HasCompletionMarker(text), ReadRotation(text), false,
                    null, null, "DBText"));
            }
            catch
            {
                // Legacy/corrupt DBText can throw while its text or height is
                // regenerated.  Ignore that label only.
            }
        }

        private static void TryAddAttributeLabel(AttributeReference attribute,
            ObjectId id, int order, ICollection<LabelSnapshot> labels)
        {
            try
            {
                // 3.8.0.2：Ruanguan 软管块的「软管长度」属性（「1500mm」「软管1500mm」）
                // 是软管长度，不是电缆毫米标——收进来既会被报成「没有归属线段」，
                // 又可能被就近的线抢走。
                if (IsHoseText(attribute.Tag, attribute.TextString)
                    || RouteAnnotationTextPlanner.IsSharedAnnotation(attribute.TextString)) return;
                if (RouteAnnotationTextPlanner.Classify(attribute.TextString)
                    != RouteAnnotationTextKind.None) return;
                string associatedLineHandle = QuickLineMetadataStore.ReadAssociatedLineHandle(attribute);
                bool parsed = TryParseTextValue(attribute.TextString,
                    out double mm);
                if (!parsed && !string.IsNullOrEmpty(associatedLineHandle))
                    parsed = QuickLineMillimeterText.TryParseBareNumber(
                        attribute.TextString, out mm);
                if (!parsed) return;
                labels.Add(new LabelSnapshot(id, attribute.TextString, mm,
                    GetTextInsertionPoint(attribute),
                    GetTextReferences(attribute), Math.Max(0.0, attribute.Height),
                    order, ReadLayer(attribute), associatedLineHandle,
                    QuickLineMetadataStore.HasCompletionMarker(attribute), ReadRotation(attribute), false,
                    null, null, "Attribute"));
            }
            catch
            {
                // A malformed block attribute must not abort the complete scan.
            }
        }

        private static void TryAddMTextLabel(MText text, ObjectId id, int order,
            ICollection<LabelSnapshot> labels)
        {
            try
            {
                string raw = text.Contents;
                if (string.IsNullOrWhiteSpace(raw)) raw = text.Text;
                if (IsHoseText(null, raw)
                    || RouteAnnotationTextPlanner.IsSharedAnnotation(raw)
                    || RouteAnnotationTextPlanner.Classify(raw)
                    != RouteAnnotationTextKind.None) return;
                string associatedLineHandle = QuickLineMetadataStore.ReadAssociatedLineHandle(text);
                bool parsed = TryParseTextValue(raw, out double mm);
                if (!parsed && !string.IsNullOrEmpty(associatedLineHandle))
                    parsed = QuickLineMillimeterText.TryParseBareNumber(
                        raw, out mm);
                if (!parsed) return;
                labels.Add(new LabelSnapshot(id, raw, mm, text.Location,
                    GetTextReferences(text), Math.Max(0.0, text.TextHeight), order,
                    ReadLayer(text), associatedLineHandle,
                    QuickLineMetadataStore.HasCompletionMarker(text), ReadRotation(text), false,
                    null, null, "MText"));
            }
            catch
            {
                // MTEXT formatting/column corruption is isolated to this label.
            }
        }

        private static void TryAddDimensionLabel(Dimension dimension, ObjectId id,
            int order, ICollection<LabelSnapshot> labels)
        {
            // Angular/radial/ordinate dimensions do not represent a linear
            // U1L segment.  Aligned and rotated dimensions expose two witness
            // points that can be matched exactly to a Line's endpoints.
            if (!TryGetLinearDimensionPoints(dimension,
                    out Point3d first, out Point3d second)) return;
            try
            {
                if (!QuickLineMillimeterText.TryResolveDimensionValue(
                        dimension.DimensionText, dimension.Measurement,
                        out double mm)) return;
                var references = new List<Point3d>
                {
                    first,
                    second
                };
                AddReference(references, dimension.TextPosition);
                AddReference(references, GetExtentsCenter(dimension));
                labels.Add(new LabelSnapshot(id, dimension.DimensionText,
                    mm, dimension.TextPosition, references,
                    Math.Max(0.0, dimension.Dimtxt), order,
                    ReadLayer(dimension), QuickLineMetadataStore.ReadAssociatedLineHandle(dimension),
                    QuickLineMetadataStore.HasCompletionMarker(dimension), ReadRotation(dimension), true,
                    first, second, "Dimension"));
            }
            catch
            {
                // Proxy/obsolete dimension data may throw on Measurement or
                // witness points; ignore only that object.
            }
        }

        private static void TryAddBlockAttributeLabels(BlockReference block,
            Transaction transaction, ICollection<LabelSnapshot> labels,
            ref int order)
        {
            try
            {
                // 图框里的 INFO2、BRIDGE_FRAME_INFO、CONDUIT_INFO 是回填后的汇总。
                // 复制后它们可能只剩一个长度，不能抢走手绘线或被反报为孤立标。
                // 按所属块判定，保留普通标注块里同名的真实毫米标。
                if (block is Table || FrameRegionCollector.IsSupportedFrame(transaction, block))
                    return;
                foreach (ObjectId attributeId in block.AttributeCollection)
                {
                    int attributeOrder = order++;
                    if (attributeId.IsNull || !attributeId.IsValid) continue;
                    try
                    {
                        var attribute = transaction.GetObject(attributeId,
                            OpenMode.ForRead, false) as AttributeReference;
                        if (attribute != null && !attribute.IsErased)
                            TryAddAttributeLabel(attribute, attributeId,
                                attributeOrder, labels);
                    }
                    catch
                    {
                        // A single stale attribute id must not hide other labels.
                    }
                }
            }
            catch
            {
                // AttributeCollection is unavailable for anonymous/proxy blocks.
            }
        }

        private static bool TryGetLinearDimensionPoints(Dimension dimension,
            out Point3d first, out Point3d second)
        {
            first = Point3d.Origin;
            second = Point3d.Origin;
            var aligned = dimension as AlignedDimension;
            if (aligned != null)
            {
                first = aligned.XLine1Point;
                second = aligned.XLine2Point;
                return first.DistanceTo(second) > Epsilon;
            }
            var rotated = dimension as RotatedDimension;
            if (rotated != null)
            {
                first = rotated.XLine1Point;
                second = rotated.XLine2Point;
                return first.DistanceTo(second) > Epsilon;
            }
            return false;
        }

        /// <summary>
        /// 3.8.0.2：软管长度文字（Ruanguan 块的「软管长度」属性、自由文字
        /// 「软管1500mm」）不是电缆毫米标——标签名或文字里带「软管」即排除。
        /// U1B 的「100mm软管:2500mm」本身带两个 mm 词，另有元数据跳过，不在这里。
        /// </summary>
        internal static bool IsHoseText(string tag, string text)
            => (tag ?? string.Empty).IndexOf("软管", StringComparison.Ordinal) >= 0
                || (text ?? string.Empty).IndexOf("软管", StringComparison.Ordinal) >= 0;

        private static bool TryParseTextValue(string value, out double mm)
        {
            if (QuickLineMillimeterText.TryParseCad(value, out mm)) return true;
            return QuickLineMillimeterText.TryExtractSingleCad(value, out mm);
        }

        /// <summary>
        /// 3.8.0.2：带拐角的多段线是不是「一条画成一笔的路线」——每一腿都落在
        /// 制图轴上（水平 0°、等测 30°/90°/150°，容差 5°；现场路线会混用），而且
        /// 顶点不是全共线。是就返回逐腿的端点。开洞绕行的多段线带弧或斜腿，不在
        /// 这里拆；全共线的也不拆（本来就是一段）。
        /// </summary>
        private const double RouteLegAngleToleranceDegrees = 5.0;

        internal static bool TrySplitIntoRouteLegs(IReadOnlyList<Point3d> vertices,
            out List<Point3d[]> legs)
        {
            legs = null;
            if (vertices == null || vertices.Count < 3) return false;
            int legCount = vertices.Count - 1;
            bool allCollinear = true;
            Point3d first = vertices[0];
            double chordX = vertices[legCount].X - first.X;
            double chordY = vertices[legCount].Y - first.Y;
            double chordLength = Math.Sqrt(chordX * chordX + chordY * chordY);
            double tolerance = RouteLegAngleToleranceDegrees;
            var result = new List<Point3d[]>(legCount);
            for (int index = 0; index < legCount; index++)
            {
                Point3d start = vertices[index];
                Point3d end = vertices[index + 1];
                double deltaX = end.X - start.X;
                double deltaY = end.Y - start.Y;
                if (Math.Sqrt(deltaX * deltaX + deltaY * deltaY) <= Epsilon)
                    return false;
                double degrees = Math.Atan2(deltaY, deltaX) * 180.0 / Math.PI;
                double axial = degrees < 0.0 ? degrees + 180.0 : degrees;
                bool onAxis = axial <= tolerance
                    || Math.Abs(axial - 30.0) <= tolerance
                    || Math.Abs(axial - 90.0) <= tolerance
                    || Math.Abs(axial - 150.0) <= tolerance
                    || axial >= 180.0 - tolerance;
                if (!onAxis) return false;
                if (chordLength > Epsilon)
                {
                    double offset = Math.Abs((start.X - first.X) * chordY
                        - (start.Y - first.Y) * chordX) / chordLength;
                    if (offset > Math.Max(1.0, chordLength * 0.01)) allCollinear = false;
                }
                result.Add(new[] { start, end });
            }
            if (allCollinear) return false;
            legs = result;
            return true;
        }

        /// <summary>
        /// 3.8.0.2：扫描里认线段的身份——实体 + 多段线拆出的第几段（整条线是 0）。
        /// 带拐角的多段线拆出的各段共用一个实体句柄，各自的毫米标、观测值得分开记。
        /// </summary>
        private struct LineKey : IEquatable<LineKey>
        {
            internal LineKey(ObjectId id, int part)
            {
                Id = id;
                Part = part;
            }

            internal ObjectId Id { get; }
            internal int Part { get; }

            public bool Equals(LineKey other)
                => Part == other.Part && Id == other.Id;

            public override bool Equals(object obj)
                => obj is LineKey other && Equals(other);

            public override int GetHashCode()
            {
                unchecked
                {
                    return (Id.GetHashCode() * 397) ^ Part;
                }
            }
        }

        /// <summary>线段的两个端点是否就是这两个点（顺序不限）。</summary>
        private static bool SameEndpoints(LineSnapshot line, Point3d start,
            Point3d end, double tolerance)
        {
            double limit = Math.Max(tolerance, Epsilon);
            return (line.Start.DistanceTo(start) <= limit
                    && line.End.DistanceTo(end) <= limit)
                || (line.Start.DistanceTo(end) <= limit
                    && line.End.DistanceTo(start) <= limit);
        }

        /// <summary>
        /// 顶点是否全部共线（闭合多段线退化为一根线的旧画法）。返回最远那对
        /// 顶点作为弦；有任何一个顶点离线超过 max(1mm, 长度×0.1%) 就不算。
        /// </summary>
        private static bool TryGetCollinearChord(IReadOnlyList<Point3d> vertices,
            out Point3d start, out Point3d end)
        {
            start = Point3d.Origin;
            end = Point3d.Origin;
            if (vertices == null || vertices.Count < 3) return false;
            int first = 0;
            int second = 1;
            double best = 0.0;
            for (int left = 0; left < vertices.Count; left++)
                for (int right = left + 1; right < vertices.Count; right++)
                {
                    double distance = vertices[left].DistanceTo(vertices[right]);
                    distance *= distance;
                    if (distance <= best) continue;
                    best = distance;
                    first = left;
                    second = right;
                }
            if (best <= Epsilon * Epsilon) return false;
            Point3d a = vertices[first];
            Point3d b = vertices[second];
            double length = Math.Sqrt(best);
            Vector3d direction = (b - a) / length;
            double tolerance = Math.Max(1.0, length * 1e-3);
            foreach (Point3d vertex in vertices)
            {
                Vector3d offset = vertex - a;
                double along = offset.DotProduct(direction);
                double perpendicular = (offset - direction * along).Length;
                if (perpendicular > tolerance) return false;
            }
            start = a;
            end = b;
            return true;
        }

        private static bool IsMeasuredObservation(LabelSnapshot label)
        {
            if (label == null || !string.IsNullOrEmpty(
                    label.AssociatedLineHandle)) return false;
            return !QuickLineMillimeterText.IsPlaceholder(label.Text);
        }

        private static Point3d GetExtentsCenter(Entity entity)
        {
            try
            {
                Extents3d extents = entity.GeometricExtents;
                return new Point3d(
                    (extents.MinPoint.X + extents.MaxPoint.X) / 2.0,
                    (extents.MinPoint.Y + extents.MaxPoint.Y) / 2.0,
                    (extents.MinPoint.Z + extents.MaxPoint.Z) / 2.0);
            }
            catch
            {
                return Point3d.Origin;
            }
        }

        private static string ReadLayer(Entity entity)
        {
            try { return entity.Layer ?? string.Empty; }
            catch { return string.Empty; }
        }

        private static double ReadRotation(Entity entity)
        {
            try
            {
                var dbText = entity as DBText;
                if (dbText != null) return dbText.Rotation;
                var mText = entity as MText;
                if (mText != null) return mText.Rotation;
                var dimension = entity as Dimension;
                if (dimension != null) return dimension.TextRotation;
            }
            catch
            {
                // Fall through to the invalid marker used by adjacency matching.
            }
            return double.NaN;
        }

        internal static bool IsLabelAngleWithinTolerance(double lineAngle,
            double labelAngle, double toleranceRadians)
        {
            if (double.IsNaN(lineAngle) || double.IsInfinity(lineAngle)
                || double.IsNaN(labelAngle) || double.IsInfinity(labelAngle)
                || double.IsNaN(toleranceRadians)
                || double.IsInfinity(toleranceRadians)
                || toleranceRadians < 0.0 || toleranceRadians > Math.PI / 2.0)
                return false;
            double difference = Math.Abs(NormalizeAngle(lineAngle)
                - NormalizeAngle(labelAngle));
            difference = Math.Min(difference, Math.PI - difference);
            return difference <= toleranceRadians;
        }

        private static double NormalizeAngle(double angle)
        {
            double normalized = angle % Math.PI;
            if (normalized < 0.0) normalized += Math.PI;
            return normalized;
        }

        private static IReadOnlyList<Point3d> GetTextReferences(Entity entity)
        {
            var references = new List<Point3d>();
            if (entity == null) return references;
            try
            {
                Extents3d extents = entity.GeometricExtents;
                AddReference(references, new Point3d(
                    (extents.MinPoint.X + extents.MaxPoint.X) / 2.0,
                    (extents.MinPoint.Y + extents.MaxPoint.Y) / 2.0,
                    (extents.MinPoint.Z + extents.MaxPoint.Z) / 2.0));
            }
            catch
            {
                // Position/alignment are still useful when extents need
                // regeneration, so the fallback below is intentionally broad.
            }

            var dbText = entity as DBText;
            if (dbText != null)
            {
                try
                {
                    if (dbText.Justify != AttachmentPoint.BaseLeft)
                        AddReference(references, dbText.AlignmentPoint);
                }
                catch { }
                try { AddReference(references, dbText.Position); }
                catch { }
            }

            var attribute = entity as AttributeReference;
            if (attribute != null)
            {
                try { AddReference(references, attribute.AlignmentPoint); }
                catch { }
                try { AddReference(references, attribute.Position); }
                catch { }
            }

            var mText = entity as MText;
            if (mText != null)
            {
                try { AddReference(references, mText.Location); }
                catch { }
            }

            var dimension = entity as Dimension;
            if (dimension != null)
            {
                try { AddReference(references, dimension.TextPosition); }
                catch { }
            }
            return references;
        }

        private static Point3d GetTextInsertionPoint(DBText text)
        {
            if (text == null) return Point3d.Origin;
            return text.Justify == AttachmentPoint.BaseLeft
                ? text.Position : text.AlignmentPoint;
        }

        private static void AddReference(List<Point3d> references, Point3d point)
        {
            foreach (Point3d existing in references)
                if (existing.DistanceTo(point) <= 1e-7) return;
            references.Add(point);
        }

        private static bool CanObserve(LineSnapshot line, LabelSnapshot label)
            => !label.Observed && QuickLineLabelMatching.CanObserve(label.Text,
                label.HasCompletionMarker, string.Equals(line.Handle,
                    label.AssociatedLineHandle, StringComparison.OrdinalIgnoreCase));

        // 只释放远离原线的同框副本。原线须恰有一张可信标，按文字位置判定，和创建顺序无关。
        private static Dictionary<ObjectId, LabelSnapshot> FindDisplacedCopies(
            List<LabelSnapshot> labels, Dictionary<string, LineSnapshot> lines, QuickLineScanOptions options)
        {
            var result = new Dictionary<ObjectId, LabelSnapshot>();
            if (options.FrameBoundaries == null || options.FrameBoundaries.Count == 0) return result;
            var links = labels.Where(l => l.Frame >= 0 && !string.IsNullOrEmpty(l.AssociatedLineHandle))
                .GroupBy(l => l.AssociatedLineHandle, StringComparer.OrdinalIgnoreCase);
            foreach (var group in links)
            {
                if (group.Count() < 2 || !lines.TryGetValue(group.Key, out var line) || line.Frame < 0)
                    continue;
                var local = group.Where(l => l.Frame == line.Frame).ToList();
                if (local.Count < 2) continue;
                var plausible = local.Where(l => Beside(line, l)
                    || TryScore(line, l, options.LabelSearchDistance, out _)).ToList();
                if (plausible.Count != 1 || !Beside(line, plausible[0])) continue;
                foreach (LabelSnapshot label in local)
                    if (label != plausible[0] && (label.SourceKind == "DBText" || label.SourceKind == "MText")
                        && options.ExcludedLabelIds?.Contains(label.Id) != true)
                        result[label.Id] = label;
            }
            return result;
        }

        private static void AssignRemainingLabels(
            IReadOnlyList<LineSnapshot> lines,
            IReadOnlyList<LabelSnapshot> labels,
            double configuredDistance,
            IDictionary<LineKey, LabelSnapshot> assignedLines,
            ISet<ObjectId> assignedLabels,
            ISet<LineKey> ambiguousLines, ISet<ObjectId> ambiguousLabels, bool requireBeside = false)
        {
            var availableLabels = labels.Where(label => !assignedLabels.Contains(label.Id)
                && !ambiguousLabels.Contains(label.Id)).ToList();
            if (availableLabels.Count == 0 || lines.Count == 0) return;
            var index = new LabelSpatialIndex(availableLabels);
            var candidates = new Dictionary<LineKey, List<LabelMatch>>();
            foreach (LineSnapshot line in lines)
            {
                if (ambiguousLines.Contains(line.Key)) continue;
                if (assignedLines.TryGetValue(line.Key, out LabelSnapshot primary)
                    && !CanObserve(line, primary)) continue;
                var list = new List<LabelMatch>();
                foreach (LabelSnapshot label in index.Near(line, configuredDistance))
                {
                    if (!QuickLineLabelMatching.SameFrame(line.Frame, label.Frame)
                        || (requireBeside && !Beside(line, label))
                        || (label.RestrictToHost && !string.Equals(line.Handle,
                            label.AssociatedLineHandle, StringComparison.OrdinalIgnoreCase))
                        || (primary != null && !IsMeasuredObservation(label))) continue;
                    if (TryScore(line, label, configuredDistance, out double score))
                        list.Add(new LabelMatch(line, label, score));
                }
                if (list.Count != 0) candidates.Add(line.Key, list);
            }

            // 双向都只有一个最优解才认领。先收下确定的配对，再看余下的竞争者。
            // 一轮没有进展意味着仍有平分，不能靠遍历顺序消解或转投较差候选。
            var resolved = new List<LineKey>();
            var owners = new Dictionary<ObjectId, QuickLineLabelChoice<LabelMatch>>();
            while (candidates.Count != 0)
            {
                owners.Clear();
                resolved.Clear();
                foreach (var list in candidates.Values)
                {
                    list.RemoveAll(item => assignedLabels.Contains(item.Label.Id));
                    foreach (LabelMatch match in list)
                    {
                        owners.TryGetValue(match.Label.Id, out var owner);
                        owner.Consider(match, match.Score);
                        owners[match.Label.Id] = owner;
                    }
                }
                PreferExclusiveAlternatives(candidates, owners, assignedLines);
                foreach (KeyValuePair<LineKey, List<LabelMatch>> candidate in candidates)
                {
                    if (candidate.Value.Count == 0 || TryAssignLine(candidate.Value,
                        owners, assignedLines, assignedLabels))
                        resolved.Add(candidate.Key);
                }
                if (resolved.Count == 0)
                {
                    foreach (var candidate in candidates)
                    {
                        ambiguousLines.Add(candidate.Key);
                        foreach (LabelMatch item in candidate.Value)
                            ambiguousLabels.Add(item.Label.Id);
                    }
                    break;
                }
                foreach (LineKey key in resolved) candidates.Remove(key);
            }
        }

        private static bool TryAssignLine(
            IReadOnlyList<LabelMatch> candidates,
            IDictionary<ObjectId, QuickLineLabelChoice<LabelMatch>> owners,
            IDictionary<LineKey, LabelSnapshot> assignedLines,
            ISet<ObjectId> assignedLabels)
        {
            var best = new QuickLineLabelChoice<LabelMatch>();
            foreach (LabelMatch match in candidates)
                best.Consider(match, match.Score);
            if (!best.Unique) return false;
            LabelMatch choice = best.Value;
            QuickLineLabelChoice<LabelMatch> owner = owners[choice.Label.Id];
            if (!owner.Unique || owner.Value != choice) return false;
            assignedLines[choice.Line.Key] = assignedLines.TryGetValue(choice.Line.Key,
                out LabelSnapshot primary) ? primary.WithObservation(choice.Label) : choice.Label;
            assignedLabels.Add(choice.Label.Id);
            return true;
        }

        // A 只有 X，B 可用 X 或 Y，Y 也只能归 B。若 B 对 X 只是略优，优先
        // 保住 A-X、B-Y。只处理封闭的两线两标，不沿着其它候选级联改配。
        private static void PreferExclusiveAlternatives(
            IDictionary<LineKey, List<LabelMatch>> candidates,
            IDictionary<ObjectId, QuickLineLabelChoice<LabelMatch>> owners,
            IDictionary<LineKey, LabelSnapshot> assignedLines)
        {
            foreach (var list in candidates.Values)
            {
                if (list.Count != 2 || list[0].Label.IsDimension
                    || assignedLines.ContainsKey(list[0].Line.Key)) continue;
                LabelMatch best = list[0].Score < list[1].Score ? list[0] : list[1];
                LabelMatch alternative = best == list[0] ? list[1] : list[0];
                var owner = owners[best.Label.Id];
                if (owner.Count != 2 || !owner.Unique || owner.Value != best
                    || owners[alternative.Label.Id].Count != 1) continue;
                LabelMatch competitor = owner.RunnerUp;
                if (candidates[competitor.Line.Key].Count != 1
                    || assignedLines.ContainsKey(competitor.Line.Key)
                    || !QuickLineLabelMatching.CanUseExclusiveAlternative(
                        best.Score, alternative.Score, competitor.Score)
                    || !Beside(competitor.Line, competitor.Label)
                    || !Beside(alternative.Line, alternative.Label)) continue;
                list.Remove(best);
                var soleOwner = new QuickLineLabelChoice<LabelMatch>();
                soleOwner.Consider(competitor, competitor.Score);
                owners[best.Label.Id] = soleOwner;
            }

        }

        private static bool Beside(LineSnapshot line, LabelSnapshot label)
            => QuickLineLabelPlacementPlanner.SitsBesideLine(
                label.InsertionPoint.X, label.InsertionPoint.Y, label.Height, label.Rotation,
                new QuickLinePoint(line.Start.X, line.Start.Y),
                new QuickLinePoint(line.End.X, line.End.Y));

        // This broad phase only rejects impossible pairs. TryScore and the
        // two-sided comparison remain the authority for label ownership.
        private sealed class LabelSpatialIndex
        {
            private readonly (Point3d Point, LabelSnapshot Label)[] _byX;
            private readonly (Point3d Point, LabelSnapshot Label)[] _byY;
            private readonly double _height;

            public LabelSpatialIndex(IReadOnlyList<LabelSnapshot> labels)
            {
                _height = labels.Max(label => label.Height);
                var points = new List<(Point3d Point, LabelSnapshot Label)>();
                foreach (LabelSnapshot label in labels)
                {
                    if (label.IsDimension && label.WitnessStart.HasValue
                        && label.WitnessEnd.HasValue)
                    {
                        Point3d start = label.WitnessStart.Value;
                        points.Add((start + (label.WitnessEnd.Value - start) * 0.5, label));
                    }
                    else
                        foreach (Point3d reference in label.References)
                            points.Add((reference, label));
                }
                _byX = points.OrderBy(item => item.Point.X).ToArray();
                _byY = points.OrderBy(item => item.Point.Y).ToArray();
            }

            public IEnumerable<LabelSnapshot> Near(LineSnapshot line, double distance)
            {
                double length = line.Start.DistanceTo(line.End);
                double textPad = Math.Max(_height * 2, 25)
                    + (distance > 0 ? distance : Math.Max(_height * 6, 50));
                double dimensionPad = Math.Max(Math.Max(1, length * 0.005),
                    distance > 0 ? distance : Math.Max(_height * 12, length * 0.25));
                double pad = Math.Max(textPad, dimensionPad) + 1e-6;
                double minX = Math.Min(line.Start.X, line.End.X) - pad;
                double maxX = Math.Max(line.Start.X, line.End.X) + pad;
                double minY = Math.Min(line.Start.Y, line.End.Y) - pad;
                double maxY = Math.Max(line.Start.Y, line.End.Y) + pad;
                int x0 = Bound(_byX, minX, true, false);
                int x1 = Bound(_byX, maxX, true, true);
                int y0 = Bound(_byY, minY, false, false);
                int y1 = Bound(_byY, maxY, false, true);
                bool useX = x1 - x0 <= y1 - y0;
                var source = useX ? _byX : _byY;
                var seen = new HashSet<ObjectId>();
                for (int i = useX ? x0 : y0; i < (useX ? x1 : y1); i++)
                {
                    var item = source[i];
                    if (item.Point.X >= minX && item.Point.X <= maxX
                        && item.Point.Y >= minY && item.Point.Y <= maxY
                        && seen.Add(item.Label.Id))
                        yield return item.Label;
                }
            }

            private static int Bound((Point3d Point, LabelSnapshot Label)[] source,
                double value, bool x, bool upper)
            {
                int low = 0, high = source.Length;
                while (low < high)
                {
                    int middle = low + (high - low) / 2;
                    double coordinate = x ? source[middle].Point.X : source[middle].Point.Y;
                    if (coordinate < value || (upper && coordinate == value))
                        low = middle + 1;
                    else high = middle;
                }
                return low;
            }
        }

        private static bool TryScore(LineSnapshot line, LabelSnapshot label,
            double configuredDistance, out double score)
        {
            score = double.PositiveInfinity;
            Vector3d direction = line.End - line.Start;
            double lengthSquared = direction.DotProduct(direction);
            if (lengthSquared < Epsilon) return false;

            if (label.IsDimension && label.WitnessStart.HasValue
                && label.WitnessEnd.HasValue)
            {
                Point3d first = label.WitnessStart.Value;
                Point3d second = label.WitnessEnd.Value;
                double endpointTolerance = Math.Max(1.0,
                    Math.Sqrt(lengthSquared) * 0.005);
                bool forward = line.Start.DistanceTo(first) <= endpointTolerance
                    && line.End.DistanceTo(second) <= endpointTolerance;
                bool reverse = line.Start.DistanceTo(second) <= endpointTolerance
                    && line.End.DistanceTo(first) <= endpointTolerance;
                if (forward || reverse)
                {
                    score = -10.0;
                    return true;
                }

                // Extension lines are commonly offset from the measured LINE.
                // Match their direction, midpoint projection and measurement,
                // but keep a tight tolerance so a nearby unrelated dimension
                // cannot replace a U1L value.
                Vector3d witnessDirection = second - first;
                double witnessLength = witnessDirection.Length;
                double lineLength = Math.Sqrt(lengthSquared);
                if (witnessLength <= Epsilon) return false;
                double parallel = Math.Abs(direction.GetNormal()
                    .DotProduct(witnessDirection.GetNormal()));
                double lengthTolerance = Math.Max(2.0, lineLength * 0.01);
                if (parallel >= Math.Cos(Math.PI / 180.0)
                    && Math.Abs(witnessLength - lineLength) <= lengthTolerance)
                {
                    Point3d lineMid = line.Start + direction * 0.5;
                    Point3d witnessMid = first + witnessDirection * 0.5;
                    double offsetLimit = configuredDistance > 0.0
                        ? configuredDistance
                        : Math.Max(label.Height * 12.0, lineLength * 0.25);
                    double offset = lineMid.DistanceTo(witnessMid);
                    if (offset <= offsetLimit)
                    {
                        score = -5.0 + offset / Math.Max(offsetLimit, Epsilon);
                        return true;
                    }
                }
                return false;
            }

            // U1L positions text at the segment midpoint.  A small along-axis
            // tolerance deals with text extents and old drawings, while the
            // perpendicular tolerance follows the configured offset/height.
            double alongLimit = Math.Max(Math.Sqrt(lengthSquared) * 0.45,
                Math.Max(label.Height * 2.0, 25.0));
            double perpendicularLimit = configuredDistance > 0.0
                ? configuredDistance
                : Math.Max(label.Height * 6.0, 50.0);
            foreach (Point3d reference in label.References)
            {
                Vector3d toLabel = line.Start.GetVectorTo(reference);
                double projection = toLabel.DotProduct(direction) / lengthSquared;
                double alongError = Math.Abs(projection - 0.5) * Math.Sqrt(lengthSquared);
                double perpendicular = reference.DistanceTo(
                    line.Start + direction * Math.Max(0.0, Math.Min(1.0, projection)));
                if (alongError > alongLimit || perpendicular > perpendicularLimit)
                    continue;

                double candidateScore = alongError / Math.Max(alongLimit, Epsilon)
                    + perpendicular / Math.Max(perpendicularLimit, Epsilon);
                // 锚点已在有效范围内时以它为准。字形外包框会随字体和数字位数
                // 改变，不能用它打破本来等距的两条平行线，只在锚点失效时兜底。
                if (reference.DistanceTo(label.InsertionPoint) <= 1e-7)
                {
                    score = candidateScore;
                    break;
                }
                if (candidateScore < score) score = candidateScore;
            }
            score += QuickLineLabelMatching.DirectionCost(
                Math.Atan2(direction.Y, direction.X), label.Rotation);
            return !double.IsPositiveInfinity(score);
        }

        /// <summary>单框直接判点。多框复用图框采集的网格索引，精确包含判定仍用原边界。</summary>
        private sealed class ScanFrameMap
        {
            private readonly IReadOnlyList<FrameRectangle> _frames;
            private readonly FrameRegionCollector.FrameBoundaryIndex _index;
            private readonly Dictionary<FrameRegionGroup, int> _ordinals;

            public ScanFrameMap(IReadOnlyList<FrameRectangle> frames)
            {
                _frames = frames;
                if (frames == null || frames.Count <= 8) return;
                _ordinals = new Dictionary<FrameRegionGroup, int>();
                for (int i = 0; i < frames.Count; i++)
                    if (frames[i] != null)
                        _ordinals.Add(new FrameRegionGroup { Boundary = frames[i] }, i);
                _index = new FrameRegionCollector.FrameBoundaryIndex(_ordinals.Keys.ToArray());
            }

            public bool HasBoundaries => _frames?.Count > 0;

            public int FrameAt(double x, double y)
            {
                if (_index == null) return QuickLineLabelMatching.FrameAt(_frames, x, y);
                int found = QuickLineLabelMatching.Outside;
                foreach (FrameRegionGroup group in _index.QueryPoint(x, y))
                {
                    if (!group.Boundary.Contains(x, y)) continue;
                    if (found != QuickLineLabelMatching.Outside)
                        return QuickLineLabelMatching.Overlap;
                    found = _ordinals[group];
                }
                return found;
            }
        }

        private sealed class LineSnapshot
        {
            public LineSnapshot(ObjectId id, Point3d start, Point3d end,
                int order, string layer, bool isPolyline, bool isBridgePolyline,
                IReadOnlyList<Point3d> points, bool isDimension = false,
                int partIndex = 0)
            {
                Id = id;
                Start = start;
                End = end;
                Order = order;
                Layer = layer ?? string.Empty;
                IsPolyline = isPolyline;
                IsBridgePolyline = isBridgePolyline;
                Points = points ?? Array.Empty<Point3d>();
                IsDimension = isDimension;
                PartIndex = Math.Max(0, partIndex);
                Handle = ReadHandle(id);
                Key = new LineKey(id, PartIndex);
            }

            public ObjectId Id { get; }
            /// <summary>多段线拆出的第几段（从 1 起）；0 = 整个实体就是一段。</summary>
            public int PartIndex { get; }
            /// <summary>扫描里认这段线的身份（实体 + 段序号）。</summary>
            public LineKey Key { get; }
            public Point3d Start { get; }
            public Point3d End { get; }
            public int Order { get; }
            public string Layer { get; }
            public bool IsPolyline { get; }
            public bool IsBridgePolyline { get; }
            public bool IsDimension { get; }
            public IReadOnlyList<Point3d> Points { get; }
            public string Handle { get; }
            public int Frame { get; set; } = QuickLineLabelMatching.Outside;
        }

        private sealed class LabelSnapshot
        {
            public LabelSnapshot(ObjectId id, string text, double millimetres,
                Point3d insertionPoint, IReadOnlyList<Point3d> references,
                double height, int order,
                string layer, string associatedLineHandle, bool hasCompletionMarker,
                double rotation, bool isDimension,
                Point3d? witnessStart, Point3d? witnessEnd, string sourceKind)
            {
                Id = id;
                Text = text ?? string.Empty;
                Millimetres = millimetres;
                InsertionPoint = insertionPoint;
                References = references ?? Array.Empty<Point3d>();
                Height = height;
                Order = order;
                Layer = layer ?? string.Empty;
                AssociatedLineHandle = associatedLineHandle ?? string.Empty;
                HasCompletionMarker = hasCompletionMarker;
                Rotation = rotation;
                IsDimension = isDimension;
                WitnessStart = witnessStart;
                WitnessEnd = witnessEnd;
                SourceKind = sourceKind ?? string.Empty;
            }

            public ObjectId Id { get; }
            public string Text { get; }
            public double Millimetres { get; }
            public Point3d InsertionPoint { get; }
            public IReadOnlyList<Point3d> References { get; }
            public double Height { get; }
            public int Order { get; }
            public string Layer { get; }
            public string AssociatedLineHandle { get; }
            public int Frame { get; set; } = QuickLineLabelMatching.Outside;
            public bool ForeignHost { get; set; }
            public bool RestrictToHost { get; set; }
            public bool Observed { get; private set; }
            public bool HasCompletionMarker { get; }
            public double Rotation { get; }
            public bool IsDimension { get; }
            public Point3d? WitnessStart { get; }
            public Point3d? WitnessEnd { get; }
            public string SourceKind { get; }

            public LabelSnapshot WithObservation(LabelSnapshot observation)
                => new LabelSnapshot(Id, Text, observation.Millimetres,
                    InsertionPoint, References, Height,
                    Order, Layer, AssociatedLineHandle, HasCompletionMarker,
                    Rotation, IsDimension, WitnessStart, WitnessEnd,
                    observation.SourceKind) { Observed = true };
        }

        private sealed class LabelMutation
        {
            private readonly Action _apply;

            public LabelMutation(Entity entity, Action apply)
            {
                Entity = entity ?? throw new ArgumentNullException(nameof(entity));
                _apply = apply ?? throw new ArgumentNullException(nameof(apply));
            }

            public Entity Entity { get; }
            public void Apply() => _apply();
        }

        private sealed class LabelMatch
        {
            public LabelMatch(LineSnapshot line, LabelSnapshot label, double score)
            {
                Line = line;
                Label = label;
                Score = score;
            }

            public LineSnapshot Line { get; }
            public LabelSnapshot Label { get; }
            public double Score { get; }
        }

        private static string ReadHandle(ObjectId id)
        {
            try { return id.Handle.ToString(); }
            catch { return string.Empty; }
        }
    }
}
