using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.Runtime;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Cad.QuickLine;
using UNCAD.Core.Fill;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Core.Text;
using UNCAD.Features.Fill;

namespace UNCAD.CadIntegration
{
    /// <summary>
    /// 现场法医探针（只读）：列出图纸里 D-043 设备预留横排毫米标所在的图框，
    /// 并对每个候选图框走一遍 U1U 的选集口径（FrameRegionCollector.Collect →
    /// EntityIds → DeviceReserveMarkerReader），报出每个标记是进了候选还是被
    /// 哪一道门淘汰。同时按 Xauto 的扫描口径（FrameBoundaries）复算一次
    /// “每段线段的毫米标是谁”，检查设备预留标有没有被当成某条线段的毫米标。
    /// 报告写到 %TEMP%\uncad-reserve-probe.txt（可用 UNCAD_RESERVE_PROBE_OUT
    /// 覆盖）；UNCAD_RESERVE_PROBE_FRAME 只报指定图框句柄。
    /// 命令永远写 PASS（只读诊断，不是门禁）。
    /// </summary>
    public sealed class ReserveProbeCommand
    {
        private const string CommandName = "UNCAD_RESERVE_PROBE";
        private static readonly List<string> Report = new List<string>();

        [CommandMethod(CommandName)]
        public void Run()
        {
            string verdict = "PASS";
            try { RunCore(); }
            catch (System.Exception ex)
            {
                Report.Add("异常: " + ex);
                verdict = "FAIL " + ex.Message;
            }
            string path = Environment.GetEnvironmentVariable("UNCAD_RESERVE_PROBE_OUT");
            if (string.IsNullOrWhiteSpace(path))
                path = Path.Combine(Path.GetTempPath(), "uncad-reserve-probe.txt");
            try
            {
                File.WriteAllText(path, verdict + Environment.NewLine
                    + string.Join(Environment.NewLine, Report), new UTF8Encoding(false));
            }
            catch { }
            Application.DocumentManager.MdiActiveDocument?.Editor?.WriteMessage(
                "\n" + CommandName + " " + verdict + " -> " + path);
        }

        private static void RunCore()
        {
            Document document = Application.DocumentManager.MdiActiveDocument;
            var ctx = new CadContext(document);
            Report.Clear();
            Report.Add("=== UNCAD_RESERVE_PROBE 图纸: " + document.Name + " ===");

            var frames = new List<(ObjectId Id, string Handle, string Block, double MinX,
                double MinY, double MaxX, double MaxY)>();
            var markers = new List<(ObjectId Id, string Handle, string Text, double X,
                double Y, double Rotation, string Layer, string Association, string Live)>();
            using (Transaction tr = ctx.Db.TransactionManager.StartTransaction())
            {
                var space = (BlockTableRecord)tr.GetObject(ctx.Db.CurrentSpaceId,
                    OpenMode.ForRead);
                foreach (ObjectId id in space)
                {
                    DBObject obj;
                    try { obj = tr.GetObject(id, OpenMode.ForRead, false); }
                    catch { continue; }
                    if (obj is BlockReference block && !(block is Table))
                    {
                        string name = "";
                        try
                        {
                            var definition = (BlockTableRecord)tr.GetObject(
                                block.DynamicBlockTableRecord, OpenMode.ForRead);
                            name = definition?.Name ?? "";
                        }
                        catch { }
                        if (name.IndexOf("FRAME", StringComparison.OrdinalIgnoreCase) < 0)
                            continue;
                        try
                        {
                            Extents3d ext = block.GeometricExtents;
                            frames.Add((id, block.Handle.ToString(), name,
                                ext.MinPoint.X, ext.MinPoint.Y,
                                ext.MaxPoint.X, ext.MaxPoint.Y));
                        }
                        catch { }
                        continue;
                    }
                    string text;
                    double rotation;
                    if (obj is DBText dbText)
                    {
                        text = dbText.TextString ?? "";
                        rotation = dbText.Rotation;
                    }
                    else if (obj is MText mText)
                    {
                        text = TextParser.CleanMText(mText.Contents ?? "");
                        rotation = mText.Rotation;
                    }
                    else continue;
                    if (!DeviceReserveMarker.IsHorizontal(rotation)) continue;
                    if (!DeviceReserveMarker.TryParseMillimeters(text.Trim(), out _)) continue;
                    string association = "";
                    string live = "?";
                    try
                    {
                        association = QuickLineMetadataStore.ReadAssociatedLineHandle(
                            (Entity)obj);
                        if (string.IsNullOrWhiteSpace(association))
                        {
                            live = "无关联";
                        }
                        else
                        {
                            long parsed;
                            if (!long.TryParse(association.Trim(),
                                    System.Globalization.NumberStyles.HexNumber,
                                    System.Globalization.CultureInfo.InvariantCulture,
                                    out parsed) || parsed <= 0)
                                live = "悬空";
                            else
                            {
                                ObjectId lineId = obj.Database.GetObjectId(false,
                                    new Handle(parsed), 0);
                                DBObject line = null;
                                if (!lineId.IsNull && lineId.IsValid)
                                {
                                    try
                                    {
                                        line = tr.GetObject(lineId, OpenMode.ForRead, true);
                                    }
                                    catch { }
                                }
                                live = line != null && !line.IsErased
                                    && (line is Line || line is Polyline)
                                    ? "活线" : "悬空";
                            }
                        }
                    }
                    catch { live = "读失败"; }
                    var marker = (Entity)obj;
                    Point3d position;
                    try { position = marker.GeometricExtents.MinPoint; }
                    catch { position = Point3d.Origin; }
                    markers.Add((id, marker.Handle.ToString(), text.Trim(),
                        position.X, position.Y, rotation, marker.Layer ?? "",
                        association, live));
                }
                tr.Commit();
            }

            Report.Add("图框数=" + frames.Count + "，横排毫米标数=" + markers.Count);
            int withAssociation = markers.Count(marker =>
                !string.IsNullOrWhiteSpace(marker.Association));
            Report.Add("其中带 U1LX 关联文字=" + withAssociation);

            string targetFrame = Environment.GetEnvironmentVariable(
                "UNCAD_RESERVE_PROBE_FRAME");
            if (string.Equals(Environment.GetEnvironmentVariable(
                    "UNCAD_RESERVE_PROBE_GLOBAL"), "1", StringComparison.Ordinal))
            {
                RunGlobalScan(ctx, frames, markers);
                return;
            }
            int framesWithMarkers = 0;
            foreach (var frame in frames)
            {
                if (!string.IsNullOrWhiteSpace(targetFrame)
                    && !string.Equals(frame.Handle, targetFrame,
                        StringComparison.OrdinalIgnoreCase))
                    continue;
                var inside = markers.Where(marker =>
                    marker.X >= frame.MinX && marker.X <= frame.MaxX
                    && marker.Y >= frame.MinY && marker.Y <= frame.MaxY).ToList();
                if (inside.Count == 0) continue;
                framesWithMarkers++;
                Report.Add("FRAME=" + frame.Handle + "|BLK=" + frame.Block
                    + "|M=" + inside.Count + "|BOX="
                    + frame.MinX.ToString("0", CultureInfo.InvariantCulture) + ","
                    + frame.MinY.ToString("0", CultureInfo.InvariantCulture) + ","
                    + frame.MaxX.ToString("0", CultureInfo.InvariantCulture) + ","
                    + frame.MaxY.ToString("0", CultureInfo.InvariantCulture));

                FrameRegionCollection regions = FrameRegionCollector.Collect(
                    ctx, new[] { frame.Id });
                HashSet<ObjectId> regionTextIds = null;
                if (regions.Groups.Count == 1)
                {
                    var all = new HashSet<ObjectId>(regions.Groups[0].EntityIds);
                    regionTextIds = new HashSet<ObjectId>(inside.Select(item => item.Id)
                        .Where(id => all.Contains(id)));
                }
                DeviceReserveMarkerReader.Result hits = regionTextIds == null
                    ? new DeviceReserveMarkerReader.Result()
                    : DeviceReserveMarkerReader.CollectInSelection(ctx,
                        regionTextIds.ToArray());
                Report.Add("  U1U候选=" + hits.Hits.Count + "，框内标记="
                    + (regionTextIds?.Count ?? 0) + "（Collect 区域实体总数="
                    + (regions.Groups.Count == 1
                        ? regions.Groups[0].EntityIds.Count : 0) + "）");
                foreach (var marker in inside)
                {
                    string tail = "关联=" + (marker.Association.Length == 0
                        ? "无" : marker.Association) + "/" + marker.Live;
                    if (regionTextIds != null && !regionTextIds.Contains(marker.Id))
                        tail += "，不在选集 TextIds";
                    Report.Add("  MARK=" + marker.Handle + "|T=" + marker.Text
                        + "|L=" + marker.Layer + "|" + tail);
                }

                // Xauto 口径的扫描：预留标有没有被当成某条线段的毫米标？
                if (regions.Groups.Count == 1 && regions.Groups[0].Boundary != null)
                {
                    QuickLineScanResult scan = QuickLineCadService.ScanDetailed(ctx,
                        new QuickLineScanOptions
                        {
                            IncludeUnlabelled = true,
                            FrameBoundaries = new[] { regions.Groups[0].Boundary }
                        });
                    Report.Add("  Xauto扫描: 线段=" + scan.Segments.Count
                        + "，无归属毫米标=" + scan.UnboundLabels.Count);
                    foreach (QuickLineCadSegment segment in scan.Segments)
                    {
                        bool isMarker = inside.Any(item => item.Id == segment.LabelId);
                        Report.Add("  SEG=" + segment.Key + "|标="
                            + (segment.HasMillimetreLabel
                                ? segment.LabelText + "(" + segment.LabelId.Handle + ")"
                                : "无")
                            + (isMarker ? "|!!!该段毫米标就是预留标" : ""));
                    }
                    var crossingSegments = scan.Segments.Select(segment =>
                        new RouteCrossingSegment(segment.Key,
                            new QuickLinePoint(segment.StartPoint.X, segment.StartPoint.Y),
                            new QuickLinePoint(segment.EndPoint.X, segment.EndPoint.Y),
                            null, QuickLineProjectionMode.Isometric)).ToList();
                    RouteCrossingPlan crossing = RouteCrossingPlanner.Plan(
                        crossingSegments, 300.0);
                    Report.Add("  当前几何交叉: 拱桥=" + crossing.HopCount
                        + "，跳过=" + crossing.Skipped.Count);
                    foreach (string skipped in crossing.Skipped.Take(10))
                        Report.Add("  SKIP=" + skipped);
                }
            }
            Report.Add("含标记图框数=" + framesWithMarkers);
        }

        /// <summary>
        /// 全局模式：一次扫描覆盖所有图框，回答"哪些设备预留标被 Xauto 的
        /// 扫描当成了某条线段的毫米标"以及"这些线段有没有交叉（可能开洞）"。
        /// </summary>
        private static void RunGlobalScan(CadContext ctx,
            List<(ObjectId Id, string Handle, string Block, double MinX, double MinY,
                double MaxX, double MaxY)> frames,
            List<(ObjectId Id, string Handle, string Text, double X, double Y,
                double Rotation, string Layer, string Association, string Live)> markers)
        {
            var boundaries = frames.Select(frame => new FrameRectangle(frame.Handle,
                frame.MinX, frame.MinY, frame.MaxX, frame.MaxY)).ToList();
            QuickLineScanResult scan = QuickLineCadService.ScanDetailed(ctx,
                new QuickLineScanOptions
                {
                    IncludeUnlabelled = true,
                    FrameBoundaries = boundaries
                });
            var markerById = markers.ToDictionary(marker => marker.Id, marker => marker);
            var risky = new List<QuickLineCadSegment>();
            int assignedMarkers = 0;
            foreach (QuickLineCadSegment segment in scan.Segments)
            {
                if (segment.LabelId.IsNull) continue;
                if (!markerById.TryGetValue(segment.LabelId,
                        out var marker)) continue;
                assignedMarkers++;
                risky.Add(segment);
                Report.Add("GLOBAL_SEG=" + segment.Key + " MARKER="
                    + marker.Handle + "|" + marker.Text + "|L=" + marker.Layer
                    + "|关联=" + marker.Association + "/" + marker.Live);
            }
            Report.Add("GLOBAL: 线段=" + scan.Segments.Count
                + "，被当成毫米标的预留标=" + assignedMarkers);
            var crossingSegments = scan.Segments.Select(segment =>
                new RouteCrossingSegment(segment.Key,
                    new QuickLinePoint(segment.StartPoint.X, segment.StartPoint.Y),
                    new QuickLinePoint(segment.EndPoint.X, segment.EndPoint.Y),
                    null, QuickLineProjectionMode.Isometric)).ToList();
            RouteCrossingPlan plan = RouteCrossingPlanner.Plan(crossingSegments, 300.0);
            Report.Add("GLOBAL 交叉(缺深度): 拱桥=" + plan.HopCount
                + "，跳过=" + plan.Skipped.Count);
            var riskyIds = new HashSet<string>(risky.Select(segment => segment.Key),
                StringComparer.OrdinalIgnoreCase);
            int riskyCrossings = 0;
            foreach (string skipped in plan.Skipped)
                foreach (string id in riskyIds)
                    if (skipped.IndexOf(id, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        riskyCrossings++;
                        Report.Add("RISKY_CROSS: " + skipped);
                        break;
                    }
            Report.Add("GLOBAL: 预留标所在线段参与交叉=" + riskyCrossings);
        }
    }
}
