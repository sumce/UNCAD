using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.QuickLine;

namespace UNCAD.Cad.QuickLine
{
    public static partial class QuickLineCadService
    {
        // 先以原始整线相互竞争，再一次认领整组。否则原有的中点匹配会先消耗其中一个标，
        // 或把对称摆放的两个标判为平分。开洞、折线等仍参加竞争，但不能作为断线对象。
        private static Dictionary<LineKey, QuickLineCadSegment[]> FindMultiLabelLines(
            List<LineSnapshot> lines, List<LabelSnapshot> labels, ScanFrameMap frames,
            ManualHopScan manual, QuickLineScanOptions options,
            Dictionary<LineKey, LabelSnapshot> assigned, HashSet<ObjectId> used,
            HashSet<LineKey> ambiguousLines, HashSet<ObjectId> ambiguousLabels)
        {
            var groups = new Dictionary<LineKey, QuickLineCadSegment[]>();
            var standalone = labels.Where(l => !used.Contains(l.Id) && !ambiguousLabels.Contains(l.Id)
                && !l.RestrictToHost && IsSplitText(l)).ToArray();
            if (standalone.Length == 0) return groups;
            var index = new LabelSpatialIndex(standalone);
            var candidates = new Dictionary<LineSnapshot, List<(LabelSnapshot Label, ProportionalLabelPlanner.Mark Mark)>>();
            var owners = new Dictionary<ObjectId, LineKey>();
            var disputed = new HashSet<ObjectId>();

            foreach (LineSnapshot line in lines)
            {
                if (line.IsDimension || line.Frame == QuickLineLabelMatching.Overlap
                    || frames.HasBoundaries && line.Frame < 0) continue;
                Vector3d vector = line.End - line.Start;
                double length = vector.Length;
                if (length <= 1 || Math.Abs(vector.Z) > 1e-6) continue;
                Vector3d axis = vector / length;
                double angle = Math.Atan2(axis.Y, axis.X);

                bool Project(LabelSnapshot label, out ProportionalLabelPlanner.Mark mark)
                {
                    mark = default;
                    if (!QuickLineLabelMatching.SameFrame(line.Frame, label.Frame)) return false;
                    Point3d center = label.References[0];
                    Vector3d delta = center - line.Start;
                    return Math.Abs(delta.Z) <= 1e-4 && (!frames.HasBoundaries
                        || frames.FrameAt(center.X, center.Y) == line.Frame)
                        && ProportionalLabelPlanner.TryProject(delta.DotProduct(axis),
                            delta.X * axis.Y - delta.Y * axis.X, length, angle, label.Rotation,
                            label.Height, label.Millimetres, out mark);
                }

                var marks = new List<(LabelSnapshot Label, ProportionalLabelPlanner.Mark Mark)>();
                foreach (LabelSnapshot label in index.Near(line, options.LabelSearchDistance))
                {
                    if (!Project(label, out var mark)) continue;
                    if (owners.ContainsKey(label.Id)) disputed.Add(label.Id);
                    else owners.Add(label.Id, line.Key);
                    marks.Add((label, mark));
                }
                if (marks.Count == 0 || line.PartIndex != 0 || line.IsPolyline || line.IsBridgePolyline
                    || manual?.Contains(line.Key) == true || ambiguousLines.Contains(line.Key)
                    || line.Id.ObjectClass != LineClass || frames.HasBoundaries
                    && (frames.FrameAt(line.Start.X, line.Start.Y) != line.Frame
                        || frames.FrameAt(line.End.X, line.End.Y) != line.Frame)) continue;
                if (assigned.TryGetValue(line.Key, out var primary))
                {
                    // 已确认的 U1L 标留在自己的线上。原有占位标与手写实测值仍走观察值规则。
                    if (!IsSplitText(primary) || !Project(primary, out var mark)
                        || CanObserve(line, primary) && marks.Any(m => IsMeasuredObservation(m.Label)))
                        continue;
                    marks.Add((primary, mark));
                }
                if (marks.Count >= 2) candidates.Add(line, marks);
            }

            foreach (var pair in candidates)
            {
                var line = pair.Key;
                var marks = pair.Value;
                if (marks.Any(m => disputed.Contains(m.Label.Id))) continue;
                var vector = line.End - line.Start;
                var plan = ProportionalLabelPlanner.Plan(vector.Length,
                    marks.Select(m => m.Mark).ToArray(), options.EndpointTolerance);
                if (plan.Length == 0) continue;
                var parts = new QuickLineCadSegment[plan.Length];
                Point3d start = line.Start;
                for (int i = 0; i < plan.Length; ++i)
                {
                    LabelSnapshot label = marks[plan[i].Index].Label;
                    Point3d end = i == plan.Length - 1 ? line.End : line.Start + vector * plan[i].EndFraction;
                    parts[i] = new QuickLineCadSegment(line.Id, start, end, label.Id, label.Text,
                        label.Millimetres, label.HasCompletionMarker, label.SourceKind, partIndex: i + 1)
                    {
                        IsGeometricLabel = !string.Equals(line.Handle, label.AssociatedLineHandle,
                            StringComparison.OrdinalIgnoreCase),
                        ProportionalPartCount = plan.Length,
                        OriginalLabelCenter = label.References[0]
                    };
                    used.Add(label.Id);
                    start = end;
                }
                groups.Add(line.Key, parts);
            }
            return groups;
        }

        private static bool IsSplitText(LabelSnapshot label)
            => (label.SourceKind == "DBText" || label.SourceKind == "MText")
                && label.References.Count > 0 && QuickLineMillimeterText.TryParseCad(label.Text, out _);
    }
}
