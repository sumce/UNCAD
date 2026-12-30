using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Dwg;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Core.Text;

namespace UNCAD.Features.Fill
{
    /// <summary>一趟桥架/线管标注（识别阶段的数据，进预览模型前再折算）。</summary>
    internal sealed class FillAnnotationRun
    {
        public RouteAnnotationTextKind Kind { get; set; }
        /// <summary>标注首行（型号/规格）。</summary>
        public string Label { get; set; } = "";
        /// <summary>整趟长度（mm）；标注里读不出为空。</summary>
        public double? LengthMillimetres { get; set; }
        public double? TrayWidthMillimetres { get; set; }
        /// <summary>这一趟盖住的电缆线段句柄（去重）。</summary>
        public List<string> HostHandles { get; } = new List<string>();
        /// <summary>元数据 / 红线就近 / 文字就近。</summary>
        public string RecoveredBy { get; set; } = "";
    }

    /// <summary>
    /// D-058/D-059：图框内的线路识别——给 U1U 的 3D 预览和问题清单供数，U1F/U1U
    /// 的连通性报告共用。识别口径（用户定义）：
    ///  - 电缆线段一定带毫米标；没有毫米标的线段、没有归属线段的毫米标都点名；
    ///  - 桥架/线管是「旁边跟着的红线 + 标注文字」：带归属元数据的按元数据精确
    ///    归属；对不上时把红线（一根或多根相连的多段线，可能被缩短）拆成小段，
    ///    每小段找旁边最近、平行、带毫米标的电缆；实在找不到照样报警。标注上的
    ///    长度是整趟的总长，不是每段各这么长；
    ///  - 上游/下游轴位块缺一不可，缺了报警；
    ///  - 路线两端按连接块就近判定：离上游块最近的末端是上游端，离设备块最近的
    ///    是设备端。
    /// 全部只读，不改图纸、不进任何统计。
    /// </summary>
    internal static class FillRouteRecognitionStage
    {
        private const int HandlesShownPerIssue = 6;
        private const string ByMetadata = "元数据";
        private const string ByRedLine = "红线就近";

        /// <summary>
        /// 体检之后做线路识别：整趟清单（元数据 → 红线就近 → 文字就近）、认出
        /// 标注线、列出没有毫米标的线段 / 没有归属的毫米标 / 缺失的轴位块和其它问题。
        /// </summary>
        internal static void Recognize(FillRouteInspection inspection,
            List<QuickLineCadSegment> inScope,
            List<ParallelAnnotationOwnershipEntry> frameOutputs,
            FrameRectangle boundary,
            List<ParallelAnnotationOwnershipEntry> allOutputs,
            IReadOnlyList<RouteAnnotationTextEntity> annotationTexts,
            IReadOnlyList<QuickLineUnboundLabel> unboundLabels,
            Transaction readTransaction,
            FillSelection selection)
        {
            if (inspection == null) return;
            inScope = inScope ?? new List<QuickLineCadSegment>();
            List<QuickLineCadSegment> labelled = inScope
                .Where(item => item != null && item.HasMillimetreLabel).ToList();
            List<QuickLineCadSegment> unlabelled = inScope
                .Where(item => item != null && !item.HasMillimetreLabel
                    && !item.HasAmbiguousLabel).ToList();

            // ① 元数据直接归属上的整趟（通道已由 BuildChannels 建好，这里只登清单）。
            var keysByHandle = labelled.SelectMany(item => item.PhysicalIds,
                    (item, id) => new { Handle = id.Handle.ToString(), item.Key })
                .ToLookup(item => item.Handle, item => item.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var group in (frameOutputs ?? new List<ParallelAnnotationOwnershipEntry>())
                .Where(entry => entry != null && IsTrayOrConduit(entry.Kind))
                .GroupBy(Signature, StringComparer.OrdinalIgnoreCase))
                RegisterRun(inspection, group.ToList(), keysByHandle, readTransaction);

            // ② 被复制后失效的来源与手工旧图共用只读恢复，不回写关联。
            RecoverAnnotations(inspection, labelled, unlabelled, frameOutputs,
                allOutputs, boundary, annotationTexts, readTransaction);

            // 紧贴带通道电缆线段的平行线＝桥架/线管自己的标注线，不是漏标的电缆线。
            HashSet<string> offsetLines = RouteAnnotationLineClassifier.FindOffsetLines(
                unlabelled.Select(ToCoreSegment),
                labelled.Where(item => inspection.Channels.ContainsKey(
                    item.Key)).Select(ToCoreSegment));
            var knownAnnotationLines = new HashSet<string>(
                inspection.AnnotationLineHandles, StringComparer.OrdinalIgnoreCase);
            foreach (QuickLineCadSegment line in unlabelled)
            {
                string handle = line.Key;
                if (knownAnnotationLines.Contains(handle)) continue;
                if (offsetLines.Contains(handle) && knownAnnotationLines.Add(handle))
                    inspection.AnnotationLineHandles.Add(handle);
                else
                    inspection.UnlabelledSegmentHandles.Add(handle);
            }

            inspection.RouteIssues.AddRange(BuildUnboundLabelIssues(unboundLabels));
            inspection.RouteIssues.AddRange(BuildAxisBlockIssues(selection));
        }

        /// <summary>命令行输出识别结果与问题（U1U 单框）。</summary>
        internal static void WriteReport(CadContext ctx, string command,
            FillRouteInspection inspection)
        {
            if (inspection == null) return;
            if (inspection.PreviewFailure != null)
            {
                ctx.Write("\n[" + command + "] " + inspection.PreviewFailure
                    + "（不影响写入）。");
                return;
            }
            if (inspection.Location != null)
            {
                var location = inspection.Location;
                ctx.Write("\n[" + command + "] 上游定位：" + location.Caption + " · " + location.Details
                    + (location.Warning.Length > 0 && location.Warning != location.Details
                        ? " · " + location.Warning : ""));
            }
            if (inspection.Preview == null)
            {
                ctx.Write("\n[" + command + "] 线路识别：图框内没有匹配到带毫米标的电缆线段，无法重建三维路线。");
            }
            else
            {
                ctx.Write("\n[" + command + "] 线路识别：" + inspection.RecognitionText + "。");
            }
            foreach (string issue in inspection.RouteIssues)
                ctx.Write("\n[" + command + "] 线路问题：" + issue);
        }

        /// <summary>
        /// 识别摘要一句话（Web 3D 详情与命令行共用）：桥架/线管按「趟」计，
        /// 长度是各趟标注上的整趟总长之和。
        /// </summary>
        internal static string BuildSummary(FillRouteInspection inspection,
            int sceneSegmentCount, string directionSource,
            QuickLineOrbitPreviewHose hose)
        {
            string summary = "识别 " + sceneSegmentCount + " 段带毫米标线段";
            if (inspection.Connectivity != null && inspection.Connectivity.GapJoins.Count > 0)
                summary += "（容错接上 " + inspection.Connectivity.GapJoins.Count + " 处断口）";
            summary += " · " + DescribeRuns(inspection.AnnotationRuns,
                RouteAnnotationTextKind.Tray, "桥架");
            summary += " · " + DescribeRuns(inspection.AnnotationRuns,
                RouteAnnotationTextKind.Conduit, "线管");
            if (hose != null)
                summary += " · 软管 " + PreviewFloorPlan.Meters(hose.LengthMillimetres) + "m";
            else
                summary += " · 软管 —";
            if (!string.IsNullOrEmpty(inspection.FloorSummary))
                summary += " · " + inspection.FloorSummary;
            return summary + " · " + directionSource;
        }

        /// <summary>「桥架 2 趟 共 45m」「线管 1 趟 共 9.6m（1 趟未标长度）」。</summary>
        internal static string DescribeRuns(IEnumerable<FillAnnotationRun> runs,
            RouteAnnotationTextKind kind, string name)
        {
            List<FillAnnotationRun> mine = runs
                .Where(run => run.Kind == kind).ToList();
            if (mine.Count == 0) return name + " 0 趟";
            List<double> lengths = mine.Where(run => run.LengthMillimetres.HasValue)
                .Select(run => run.LengthMillimetres.Value).ToList();
            string text = name + " " + mine.Count + " 趟";
            if (lengths.Count > 0)
                text += " 共 " + PreviewFloorPlan.Meters(lengths.Sum()) + "m";
            if (lengths.Count < mine.Count)
                text += "（" + (mine.Count - lengths.Count) + " 趟未标长度）";
            return text;
        }

        internal static List<QuickLineOrbitPreviewAnnotationRun> ToPreviewRuns(
            FillRouteInspection inspection)
            => inspection.AnnotationRuns.Select(run => new QuickLineOrbitPreviewAnnotationRun(
                run.Kind, run.Label, run.LengthMillimetres, run.TrayWidthMillimetres,
                run.HostHandles, run.RecoveredBy)).ToList();

        /// <summary>
        /// 场景建好之后才能知道的两类问题：方向不是等测轴、进不了 3D 的线段，
        /// 以及上下游两端未能确认的原因。
        /// </summary>
        internal static void AddSceneIssues(FillRouteInspection inspection,
            List<QuickLineCadSegment> labelled, QuickLineIsometricScene scene,
            QuickLineRouteDirection direction)
        {
            var sceneIds = new HashSet<string>(scene.Segments.Select(item => item.Id),
                StringComparer.OrdinalIgnoreCase);
            List<string> skipped = labelled.Select(item => item.Key)
                .Where(handle => !sceneIds.Contains(handle)).ToList();
            if (skipped.Count > 0)
                inspection.RouteIssues.Add(skipped.Count
                    + " 段带毫米标的线段方向不是等测轴方向，未进 3D："
                    + JoinHandles(skipped) + "——请把线段画成 30°/90°/150°（或正交）方向");
            if (!direction.IsResolved)
            {
                string reason = direction.Diagnostics.Count == 0
                    ? "路线末端不是两个" : string.Join("；", direction.Diagnostics);
                inspection.RouteIssues.Add("上下游两端未确认：" + reason);
            }
        }

        /// <summary>
        /// 路线两端：离上游块最近的末端是上游端，离设备块最近的末端是设备端
        /// （Core QuickLineRouteDirectionPlanner.ResolveFromAnchors）；两个块都
        /// 定位不到时 Core 才使用预览轴位推断。上游端优先用上游轴位块、
        /// 设备端优先用下游轴位块（没有才退回信息块/设备块）。
        /// </summary>
        internal static QuickLineRouteDirection ResolveDirection(
            QuickLineIsometricScene scene, QuickLineGraph graph,
            List<QuickLineCadSegment> labelled, Transaction transaction,
            FillSelection selection, string upstreamAxis, string downstreamAxis, out string source,
            PlantAxisLayout axisLayout = null, UpstreamLocation location = null)
        {
            var segmentById = new Dictionary<string, QuickLineIsometricSegment>(
                StringComparer.OrdinalIgnoreCase);
            foreach (QuickLineIsometricSegment segment in scene.Segments)
                if (!segmentById.ContainsKey(segment.Id)) segmentById[segment.Id] = segment;
            var terminals = new List<QuickLineRouteEndpointCandidate>();
            var allEndpoints = new List<QuickLineRouteEndpointCandidate>();
            foreach (QuickLineCadSegment line in labelled)
            {
                string handle = line.Key;
                if (!segmentById.TryGetValue(handle, out QuickLineIsometricSegment segment))
                    continue;
                var start = new QuickLineRouteEndpointCandidate(segment.Id,
                    segment.StartNodeId,
                    new QuickLinePoint(line.StartPoint.X, line.StartPoint.Y));
                var end = new QuickLineRouteEndpointCandidate(segment.Id,
                    segment.EndNodeId,
                    new QuickLinePoint(line.EndPoint.X, line.EndPoint.Y));
                allEndpoints.Add(start);
                allEndpoints.Add(end);
                if (graph.GetConnections(segment.Id, QuickLineEndpoint.Start).Count == 0)
                    terminals.Add(start);
                if (graph.GetConnections(segment.Id, QuickLineEndpoint.End).Count == 0)
                    terminals.Add(end);
            }
            List<QuickLinePoint> upstream = ReadBlockPoints(transaction,
                selection?.UpstreamAxisBlockIds, selection?.UpstreamInfoBlockIds);
            List<QuickLinePoint> device = ReadBlockPoints(transaction,
                selection?.DownstreamAxisBlockIds, selection?.DeviceBlockIds);
            QuickLineRouteDirection direction = QuickLineRouteDirectionPlanner
                .ResolveFromAnchors(scene, terminals, allEndpoints, upstream, device,
                    upstreamAxis, downstreamAxis, layout: axisLayout, location: location);
            source = DescribeDirectionSource(direction.IsResolved,
                upstream.Count > 0, device.Count > 0, location?.CanAnchor == true);
            return direction;
        }

        /// <summary>
        /// 图框里的软管：长度先取 Ruanguan 软管块属性（与统计同源）；图框里
        /// 没有 Ruanguan 块时取 U1B 软管标注——一条标注是一趟，长度是整趟的，
        /// 多条标注相加。
        /// </summary>
        internal static QuickLineOrbitPreviewHose ReadHose(Transaction transaction,
            FillSelection selection,
            List<ParallelAnnotationOwnershipEntry> frameOutputs)
        {
            try
            {
                double[] lengths = FillSelectionCollector.ReadRuanguanLengthMillimeters(
                    transaction, selection?.RuanguanBlockIds);
                if (lengths.Length > 0)
                {
                    double total = lengths.Sum();
                    if (total > 0 && !double.IsInfinity(total))
                        return new QuickLineOrbitPreviewHose(total,
                            ReadHoseDiameter(transaction, selection?.RuanguanBlockIds),
                            "Ruanguan 块", false);
                }
            }
            catch
            {
                // 块内长度不一致等错误由 U1U 主流程照常报告；预览里软管按未知处理。
            }
            double sum = 0;
            int count = 0;
            string source = "";
            foreach (ParallelAnnotationOwnershipEntry entry in frameOutputs
                ?? new List<ParallelAnnotationOwnershipEntry>())
            {
                if (!string.Equals(entry?.Kind, UncadLayerStandard.HoseAnnotationKind,
                        StringComparison.OrdinalIgnoreCase)) continue;
                string text = FillRouteInspectionStage.TryReadOutputText(transaction,
                    entry.EntityId);
                if (text == null || text.IndexOf("软管", StringComparison.Ordinal) < 0
                    || !RuanguanLengthParser.TryParseMillimetres(text, out double millimetres))
                    continue;
                sum += millimetres;
                count++;
                if (source.Length == 0) source = text.Trim();
            }
            if (count == 0) return null;
            RuanguanLengthParser.TryParseDiameterMillimetres(source, out double diameter);
            return new QuickLineOrbitPreviewHose(sum, diameter,
                count == 1 ? source : source + " 等 " + count + " 处", true);
        }

        // ---- 整趟清单 ---------------------------------------------------------------

        private static bool IsTrayOrConduit(string kind)
            => string.Equals(kind, UncadLayerStandard.TrayAnnotationKind,
                   StringComparison.OrdinalIgnoreCase)
                || string.Equals(kind, UncadLayerStandard.ConduitAnnotationKind,
                   StringComparison.OrdinalIgnoreCase);

        /// <summary>同一趟输出的签名：种类 + 宿主句柄集（SOURCE/RUN）。</summary>
        internal static string Signature(ParallelAnnotationOwnershipEntry entry)
        {
            if (entry == null) return string.Empty;
            // 残缺的 RUN 不能用仅剩的一部分宿主认领同框里的另一趟。
            string group = entry.InvalidRun || entry.HostHandles.Count == 0
                ? "#" + (entry.EntityId.IsNull ? "" : Handle(entry))
                : string.Join("|", entry.HostHandles.OrderBy(handle => handle,
                    StringComparer.OrdinalIgnoreCase));
            return (entry.Kind ?? "").ToUpperInvariant() + "|" + group;
        }

        private static RouteAnnotationTextKind KindOf(string kind)
            => string.Equals(kind, UncadLayerStandard.TrayAnnotationKind,
                StringComparison.OrdinalIgnoreCase)
                ? RouteAnnotationTextKind.Tray : RouteAnnotationTextKind.Conduit;

        private static string Handle(ParallelAnnotationOwnershipEntry entry)
            => entry.EntityId.Handle.ToString();

        private static string OutputText(Transaction transaction,
            ParallelAnnotationOwnershipEntry entry)
            => FillRouteInspectionStage.TryReadOutputText(transaction, entry.EntityId);

        /// <summary>仅登记本框已验证的元数据，通道已由 BuildChannels 建好。</summary>
        private static void RegisterRun(FillRouteInspection inspection,
            List<ParallelAnnotationOwnershipEntry> entries,
            ILookup<string, string> keysByHandle, Transaction transaction)
        {
            var labels = entries.Select(entry => OutputText(transaction, entry))
                .Where(text => !string.IsNullOrWhiteSpace(text)).ToList();
            if (labels.Any(RouteAnnotationTextPlanner.IsSharedAnnotation)) return;
            var run = new FillAnnotationRun
            {
                Kind = KindOf(entries[0].Kind),
                RecoveredBy = ByMetadata
            };
            string labelText = labels.FirstOrDefault();
            if (labelText != null)
            {
                run.Label = FirstLine(labelText);
                run.LengthMillimetres = RouteAnnotationTextPlanner
                    .ParseLengthMillimetres(labelText);
                if (run.Kind == RouteAnnotationTextKind.Tray
                    && RouteAnnotationTextPlanner.TryParseTrayWidthMillimetres(
                        labelText, out double parsed))
                    run.TrayWidthMillimetres = parsed;
            }
            // 宿主句柄 → 本框里的线段键。带拐角的多段线拆成了几段、共用一个句柄：
            // 元数据指向这个句柄时，拆出的每一段都是这一趟的宿主。
            IEnumerable<string> hosts = entries[0].HostHandles.SelectMany(handle => keysByHandle[handle]);
            run.HostHandles.AddRange(hosts.Distinct(StringComparer.OrdinalIgnoreCase));
            if (run.HostHandles.Count == 0) return;
            inspection.AnnotationRuns.Add(run);
        }

        private static void ApplyChannel(FillRouteInspection inspection, FillAnnotationRun run)
        {
            foreach (string host in run.HostHandles)
            {
                inspection.Channels.TryGetValue(host,
                    out QuickLineOrbitPreviewChannel existing);
                if (run.Kind == RouteAnnotationTextKind.Tray)
                {
                    inspection.Channels[host] = new QuickLineOrbitPreviewChannel(
                        Math.Max(run.TrayWidthMillimetres
                            ?? FillRouteInspectionStage.DefaultTrayWidthMillimetres,
                            existing?.TrayWidthMillimetres ?? 0.0),
                        !run.TrayWidthMillimetres.HasValue
                            && !(existing?.TrayWidthMillimetres.HasValue ?? false),
                        existing?.HasConduit ?? false);
                }
                else
                {
                    inspection.Channels[host] = new QuickLineOrbitPreviewChannel(
                        existing?.TrayWidthMillimetres,
                        existing?.TrayWidthAssumedDefault ?? false, true);
                }
            }
        }

        // ---- ② 失效归属与手工旧图 ------------------------------------------------------

        private static void RecoverAnnotations(FillRouteInspection inspection,
            List<QuickLineCadSegment> labelled, List<QuickLineCadSegment> unlabelled,
            List<ParallelAnnotationOwnershipEntry> frameOutputs,
            List<ParallelAnnotationOwnershipEntry> allOutputs, FrameRectangle boundary,
            IReadOnlyList<RouteAnnotationTextEntity> annotationTexts, Transaction transaction)
        {
            if (boundary == null) return;
            var attributed = new HashSet<string>((frameOutputs
                ?? new List<ParallelAnnotationOwnershipEntry>()).Where(e => e != null).Select(Handle),
                StringComparer.OrdinalIgnoreCase);
            var texts = new Dictionary<string, RouteAnnotationTextStamp>(StringComparer.OrdinalIgnoreCase);
            foreach (var entity in annotationTexts ?? Array.Empty<RouteAnnotationTextEntity>())
            {
                var stamp = entity?.Stamp;
                if (stamp == null || (!InBoundary(boundary, stamp.Anchor)
                    && !InBoundary(boundary, stamp.Center))) continue;
                if (stamp.Kind == RouteAnnotationTextKind.Tray
                    && RouteAnnotationTextPlanner.HasUnseparatedTraySpec(stamp.Text))
                {
                    string note = "桥架标注「" + FirstLine(stamp.Text) + "」(#" + stamp.EntityId
                        + ") 未区分规格和长度，请在两者之间加空格。未计入电缆长度。";
                    inspection.RouteIssues.Add(note);
                    inspection.AnnotationIssues[stamp.EntityId] = ("桥架长度待确认", note);
                }
                if (!attributed.Contains(stamp.EntityId)) texts[stamp.EntityId] = stamp;
            }

            var lines = new List<QuickLineSegment>();
            var kinds = new Dictionary<string, RouteAnnotationTextKind>(StringComparer.OrdinalIgnoreCase);
            var staleGroups = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            // 复制图框常保留原 SOURCE/RUN。先按本框位置筛选，再看旧签名，
            // 否则同一个来源在原框与复制框中的两份输出会被错误地并成一趟。
            if (transaction != null)
            {
                foreach (var entry in allOutputs ?? new List<ParallelAnnotationOwnershipEntry>())
                {
                    if (entry == null || entry.EntityId.IsNull || !IsTrayOrConduit(entry.Kind)) continue;
                    string id = Handle(entry);
                    if (attributed.Contains(id)) continue;
                    var points = RouteAnnotationTextReader.ReadCurvePoints(transaction, entry.EntityId);
                    if (points != null)
                    {
                        if (points.Count < 2 || !points.All(point => InBoundary(boundary, point))) continue;
                        foreach (var segment in CurvePieces(id, points))
                        {
                            lines.Add(segment);
                            staleGroups[segment.Id] = Signature(entry);
                            kinds[segment.Id] = KindOf(entry.Kind);
                        }
                        continue;
                    }
                    if (!texts.TryGetValue(id, out var stamp))
                    {
                        Point3d? anchor = RouteAnnotationTextReader.TryReadTextAnchor(transaction, entry.EntityId);
                        if (!anchor.HasValue || !boundary.Contains(anchor.Value.X, anchor.Value.Y)) continue;
                        string text = OutputText(transaction, entry);
                        if (string.IsNullOrWhiteSpace(text)) continue;
                        stamp = new RouteAnnotationTextStamp(id, text,
                            new QuickLinePoint(anchor.Value.X, anchor.Value.Y), null, true, KindOf(entry.Kind));
                        texts.Add(id, stamp);
                    }
                    if (stamp.Kind != KindOf(entry.Kind))
                    {
                        texts.Remove(id);
                        string note = "标注「" + FirstLine(stamp.Text)
                            + "」与原桥架/线管类型冲突，请核对 #" + id;
                        inspection.RouteIssues.Add(note);
                        inspection.AnnotationIssues[id] = ("标注类型冲突", note);
                        continue;
                    }
                    staleGroups[id] = Signature(entry);
                }
            }
            if (texts.Count == 0) return;
            foreach (QuickLineCadSegment item in unlabelled)
            {
                if (item.IsDimension || staleGroups.ContainsKey(item.Key)) continue;
                lines.Add(ToCoreSegment(item));
                // 仅排除明显属于另一类的偏移线。图层不能独立证明归属，也不写回。
                if (transaction == null || item.LineId.IsNull) continue;
                try
                {
                    var entity = transaction.GetObject(item.LineId, OpenMode.ForRead) as Entity;
                    if (string.Equals(entity?.Layer, UncadLayerStandard.TrayLayerName,
                        StringComparison.OrdinalIgnoreCase)) kinds[item.Key] = RouteAnnotationTextKind.Tray;
                    if (string.Equals(entity?.Layer, UncadLayerStandard.ConduitLayerName,
                        StringComparison.OrdinalIgnoreCase)) kinds[item.Key] = RouteAnnotationTextKind.Conduit;
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { }
            }
            var owned = new HashSet<string>(inspection.Channels.Keys, StringComparer.OrdinalIgnoreCase);
            var recovered = RouteAnnotationPreviewRecovery.Resolve(texts.Values, lines,
                labelled.Select(ToCoreSegment).ToList(), owned, kinds, staleGroups);
            var usedLines = new HashSet<string>(inspection.AnnotationLineHandles,
                StringComparer.OrdinalIgnoreCase);
            foreach (var match in recovered)
            {
                var stamp = match.Text;
                if (match.Ambiguous)
                {
                    string note = RunName(stamp.Kind) + "标注「" + FirstLine(stamp.Text)
                        + "」(#" + stamp.EntityId + ") 归属不明确，请核对相邻偏移线和电缆。";
                    inspection.RouteIssues.Add(note);
                    inspection.AnnotationIssues[stamp.EntityId] = ("标注归属不明确", note);
                    continue;
                }
                if (match.Hosts.Count == 0)
                {
                    NoteOrphan(inspection, stamp.Text);
                    inspection.AnnotationIssues[stamp.EntityId] = ("标注缺少宿主",
                        RunName(stamp.Kind) + "标注「" + FirstLine(stamp.Text) + "」没有找到对应线路。");
                    continue;
                }
                var run = new FillAnnotationRun
                {
                    Kind = stamp.Kind,
                    Label = FirstLine(stamp.Text),
                    RecoveredBy = match.TextBinding == null ? ByRedLine : "文字就近",
                    LengthMillimetres = RouteAnnotationTextPlanner.ParseLengthMillimetres(stamp.Text)
                };
                if (run.Kind == RouteAnnotationTextKind.Tray
                    && RouteAnnotationTextPlanner.TryParseTrayWidthMillimetres(stamp.Text, out double width))
                    run.TrayWidthMillimetres = width;
                run.HostHandles.AddRange(match.Hosts);
                ApplyChannel(inspection, run);
                inspection.AnnotationRuns.Add(run);
                if (match.TextBinding != null)
                {
                    inspection.TextBoundAnnotations.Add(match.TextBinding);
                    continue;
                }
                // 文字、偏移线和电缆已唯一匹配。保留整趟的 RecoveredBy 依据，无需再次核对。
                foreach (QuickLineSegment line in match.Lines)
                    if (usedLines.Add(line.Id)) inspection.AnnotationLineHandles.Add(line.Id);
            }
        }

        private static IEnumerable<QuickLineSegment> CurvePieces(string id,
            IReadOnlyList<QuickLinePoint> points)
        {
            for (int i = 1; i < points.Count; i++)
                if (points[i - 1].DistanceTo(points[i]) > 1e-6)
                    yield return new QuickLineSegment(points.Count == 2 ? id : id + "/" + i,
                        points[i - 1], points[i]);
        }

        private static void NoteOrphan(FillRouteInspection inspection, string text)
        {
            string label = FirstLine(text);
            if (inspection.OrphanAnnotations.Contains(label)) return;
            inspection.OrphanAnnotations.Add(label);
        }

        private static bool InBoundary(FrameRectangle boundary, QuickLinePoint point)
            => boundary != null && boundary.Contains(point.X, point.Y);

        // ---- 问题清单 ---------------------------------------------------------------

        /// <summary>图纸层面就能判定的问题（不需要 3D 场景），逐条成句。</summary>
        internal static List<string> BuildDrawingIssues(FillRouteInspection inspection)
        {
            var issues = new List<string>();
            if (inspection.UnlabelledSegmentHandles.Count > 0)
                issues.Add(inspection.UnlabelledSegmentHandles.Count
                    + " 段线段没有毫米标（是电缆线请用 U1LX 补标；不是电缆线请忽略）："
                    + JoinHandles(inspection.UnlabelledSegmentHandles));
            IReadOnlyList<QuickLineGapJoin> gaps = inspection.Connectivity?.GapJoins;
            if (gaps != null && gaps.Count > 0)
                issues.Add("断口容差接上 " + gaps.Count + " 处（看着连着、放大有缝）："
                    + string.Join("、", gaps.Take(HandlesShownPerIssue).Select(join =>
                        join.SegmentId + "–" + join.ConnectedSegmentId + " 间隙 "
                        + Math.Round(join.Gap)))
                    + (gaps.Count > HandlesShownPerIssue ? " 等" : string.Empty));
            foreach (RouteAnnotationTextBinding binding in inspection.TextBoundAnnotations)
                issues.Add(RunName(binding.Kind) + "标注「" + FirstLine(binding.Text)
                    + (binding.StaleSource ? "」原关联失效，仅在预览中按文字就近匹配到线段 "
                        : "」没有归属元数据，已就近绑定到线段 ")
                    + binding.SegmentId + "（只算这一段）");
            foreach (string text in inspection.OrphanAnnotations)
                issues.Add("桥架/线管标注「" + text
                    + "」找不到宿主线段（旁边没有红线，或红线旁边没有带毫米标的电缆线），未显示");
            return issues;
        }

        /// <summary>D-059：没有归属线段的毫米标点名（设备预留标记不算）。</summary>
        internal static List<string> BuildUnboundLabelIssues(
            IReadOnlyList<QuickLineUnboundLabel> unboundLabels)
        {
            var issues = new List<string>();
            var listed = new List<string>();
            var ambiguous = new List<string>();
            foreach (QuickLineUnboundLabel label in unboundLabels
                ?? Array.Empty<QuickLineUnboundLabel>())
            {
                if (!IsReportableUnbound(label)) continue;
                (label.IsAmbiguous ? ambiguous : listed)
                    .Add("「" + label.Text.Trim() + "」(" + label.Handle + ")");
            }
            if (ambiguous.Count > 0)
                issues.Add(ambiguous.Count + " 个毫米标归属不明确，请核对文字与线段的位置："
                    + string.Join("、", ambiguous.Take(HandlesShownPerIssue))
                    + (ambiguous.Count > HandlesShownPerIssue ? " 等 " + ambiguous.Count + " 个" : ""));
            if (listed.Count == 0) return issues;
            issues.Add(listed.Count + " 个毫米标没有归属线段（每个毫米标必须归属一条线段；"
                + "请检查是否漏画线段，或把毫米标挪回它的线段旁）："
                + string.Join("、", listed.Take(HandlesShownPerIssue))
                + (listed.Count > HandlesShownPerIssue ? " 等 " + listed.Count + " 个" : ""));
            return issues;
        }

        /// <summary>
        /// 这个没有归属的毫米标要不要点名：设备预留标记（D-043：横排、整数结尾 0
        /// 的毫米文字，且没有悬空关联）不是电缆毫米标，不报。
        /// </summary>
        internal static bool IsReportableUnbound(QuickLineUnboundLabel label)
            => label != null && (label.IsAmbiguous || label.AssociationDangling
                || !DeviceReserveMarker.IsHorizontal(label.Rotation)
                || !DeviceReserveMarker.TryParseMillimeters(label.Text, out _));

        /// <summary>D-059：上游/下游轴位块缺一不可。</summary>
        internal static List<string> BuildAxisBlockIssues(FillSelection selection)
        {
            var issues = new List<string>();
            if (selection == null) return issues;
            if ((selection.UpstreamAxisBlockIds?.Length ?? 0) == 0)
                issues.Add("图框缺少上游轴位块（上游/下游轴位块缺一不可），请补上后再 U1F/U1U");
            if ((selection.DownstreamAxisBlockIds?.Length ?? 0) == 0)
                issues.Add("图框缺少下游轴位块（上游/下游轴位块缺一不可），请补上后再 U1F/U1U");
            return issues;
        }

        private static string RunName(RouteAnnotationTextKind kind)
            => kind == RouteAnnotationTextKind.Tray ? "桥架" : "线管";

        private static string DescribeDirectionSource(bool resolved,
            bool hasUpstreamBlock, bool hasDeviceBlock, bool located)
        {
            if (!resolved) return "上下游两端未确认";
            if (hasUpstreamBlock && hasDeviceBlock)
                return "上游端/设备端＝离上游块/设备块最近的路线末端";
            if (hasUpstreamBlock) return "上游端＝离上游块最近的末端，设备端＝另一末端";
            if (hasDeviceBlock) return "设备端＝离设备块最近的末端，上游端＝另一末端";
            if (located) return "上下游两端按上游定位和设备轴位推断（图框没有可定位的连接块）";
            return "上下游两端按工作簿轴位推断（图框没有可定位的连接块）";
        }

        private static List<QuickLinePoint> ReadBlockPoints(Transaction transaction,
            IEnumerable<ObjectId> primary, IEnumerable<ObjectId> fallback)
        {
            var points = new List<QuickLinePoint>();
            if (transaction == null) return points;
            foreach (ObjectId id in (primary ?? Enumerable.Empty<ObjectId>())
                .Concat(fallback ?? Enumerable.Empty<ObjectId>()).Distinct())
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
                    points.Add(new QuickLinePoint(block.Position.X, block.Position.Y));
                }
                catch
                {
                    // 坏掉的代理块不影响其余锚点。
                }
            }
            return points;
        }

        private static double? ReadHoseDiameter(Transaction transaction,
            IEnumerable<ObjectId> blockIds)
        {
            if (transaction == null) return null;
            foreach (ObjectId id in blockIds ?? Enumerable.Empty<ObjectId>())
            {
                BlockReference block;
                try
                {
                    block = transaction.GetObject(id, OpenMode.ForRead, true)
                        as BlockReference;
                    if (block == null || block.IsErased) continue;
                    foreach (ObjectId attributeId in block.AttributeCollection)
                    {
                        if (!(transaction.GetObject(attributeId, OpenMode.ForRead, true)
                            is AttributeReference attribute) || attribute.IsErased) continue;
                        if (RuanguanLengthParser.TryParseDiameterMillimetres(
                            attribute.TextString, out double diameter))
                            return diameter;
                    }
                }
                catch
                {
                    // 读不到口径时软管只报长度。
                }
            }
            return null;
        }

        internal static QuickLineSegment ToCoreSegment(QuickLineCadSegment item)
            => new QuickLineSegment(item.Key,
                new QuickLinePoint(item.StartPoint.X, item.StartPoint.Y),
                new QuickLinePoint(item.EndPoint.X, item.EndPoint.Y));

        private static string FirstLine(string text)
        {
            List<string> lines = TextParser.SplitMTextLines(text ?? string.Empty);
            return lines.Count > 0 ? RouteAnnotationTextPlanner.DisplayText(lines[0]) : string.Empty;
        }

        private static string JoinHandles(IEnumerable<string> handles)
        {
            List<string> list = handles.ToList();
            string shown = string.Join("、", list.Take(HandlesShownPerIssue));
            return list.Count > HandlesShownPerIssue
                ? shown + " 等 " + list.Count + " 段" : shown;
        }
    }
}
