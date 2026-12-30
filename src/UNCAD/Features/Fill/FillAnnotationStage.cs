using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using UNCAD.Cad;
using UNCAD.Cad.Frame;
using UNCAD.Cad.QuickLine;

namespace UNCAD.Features.Fill
{
    internal static class FillAnnotationStage
    {
        // U1F 和单框、批量 U1U 共用确认后的写事务。按比例断线独立于可选的标注避让。
        internal static string Apply(CadContext ctx, Transaction tr,
            IEnumerable<(FillSelection Selection, FillRouteInspection Inspection)> plans,
            bool avoid)
        {
            var scopes = new List<XAutoScopeDescriptor>();
            var handled = new HashSet<ObjectId>();
            int split = 0, count = 0, skipped = 0;
            foreach (var plan in plans)
            {
                var selection = plan.Selection;
                var region = selection?.Region;
                if (selection == null || plan.Inspection == null) continue;
                var segments = plan.Inspection.Segments;
                if (segments.Any(s => s.ProportionalPartCount > 1))
                {
                    var expanded = segments.Where(s => s.ProportionalPartCount == 0).ToList();
                    var hosts = new HashSet<string>(plan.Inspection.ParallelOutputs
                        .SelectMany(p => p.HostHandles), StringComparer.OrdinalIgnoreCase);
                    var selected = region?.Boundary == null
                        ? new HashSet<ObjectId>(selection.SourceIds) : null;
                    foreach (var group in segments.Where(s => s.ProportionalPartCount > 1)
                        .GroupBy(s => s.LineId))
                    {
                        if (!handled.Add(group.Key)) continue;
                        // 已有桥架或线管按原句柄跟随时，保留整线和整趟关联，只读展开各段。
                        var actual = hosts.Contains(group.Key.Handle.ToString())
                            || selected != null && group.Any(s => !selected.Contains(s.LabelId))
                            ? null : QuickLineCadService.SplitMultiLabelLine(ctx, tr,
                                group.OrderBy(s => s.PartIndex).ToArray(), region?.Boundary);
                        if (actual == null) { skipped++; continue; }
                        expanded.AddRange(actual);
                        split++;
                        count += actual.Length;
                    }
                    segments = expanded;
                }
                if (!avoid || region?.Boundary == null) continue;
                scopes.Add(new XAutoScopeDescriptor
                {
                    Name = region.Handle,
                    TargetBoundary = region.Boundary,
                    SearchBoundary = region.Boundary,
                    Segments = segments,
                    ScopedBlockCandidateIds = selection.UpstreamInfoBlockIds
                        .Concat(selection.UpstreamAxisBlockIds).Concat(selection.DownstreamAxisBlockIds)
                        .Distinct().ToList()
                });
            }
            var results = new List<string>();
            if (split > 0) results.Add("一线多标已将 " + split + " 根直线按比例拆为 " + count + " 段");
            if (skipped > 0) results.Add("一线多标有 " + skipped + " 根受保护或已变化，保留原线和标注");
            if (avoid) results.Add(scopes.Count == 0 ? "没有可安全避让的图框。"
                : RouteAnnotationCorrection.Apply(ctx, tr, scopes));
            return string.Join("。", results);
        }
    }
}
