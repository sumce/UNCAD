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
        /// <summary>只读保留源实体。弧是开洞证据，不是单独的电缆和统计来源。</summary>
        private sealed class ManualHopScan
        {
            private static readonly Autodesk.AutoCAD.Runtime.RXClass ArcClass =
                Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(Arc));
            private readonly Dictionary<string, ObjectId> _ids =
                new Dictionary<string, ObjectId>(StringComparer.OrdinalIgnoreCase);
            private readonly List<ManualHopPiece> _pieces = new List<ManualHopPiece>();
            private readonly List<Run> _runs = new List<Run>();
            private readonly HashSet<LineKey> _members = new HashSet<LineKey>();
            private bool _recognize;

            private sealed class Run
            {
                public ManualHopPath Path;
                public LineSnapshot Axis;
                public LineSnapshot[] Members;
                public ObjectId[] Physical;
            }

            internal static bool IsArc(ObjectId id)
            {
                try { return id.ObjectClass == ArcClass; }
                catch { return false; }
            }

            internal void ReadArc(Arc arc)
            {
                try
                {
                    if (Math.Abs(arc.Normal.Z) < 0.999999) return;
                    Add(arc.ObjectId, new[] { arc.StartPoint, arc.EndPoint },
                        new[] { arc.TotalAngle });
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { /* 受损弧不提供开洞证据。 */ }
            }

            internal void Add(ObjectId id, IReadOnlyList<Point3d> vertices, double[] sweeps)
            {
                double level = vertices[0].Z;
                if (vertices.Any(point => double.IsNaN(point.X) || double.IsInfinity(point.X)
                    || double.IsNaN(point.Y) || double.IsInfinity(point.Y)
                    || double.IsNaN(point.Z) || double.IsInfinity(point.Z)
                    || Math.Abs(point.Z - level) > 1e-4)) return;
                string handle = ReadHandle(id);
                if (handle.Length == 0) return;
                var piece = ManualHopPiece.Create(handle, vertices.Select(point =>
                    new QuickLinePoint(point.X, point.Y)).ToArray(), sweeps, level);
                if (piece == null) return;
                _pieces.Add(piece);
                _ids[handle] = id;
            }

            internal void Find(List<LineSnapshot> lines, ScanFrameMap frames, QuickLineScanOptions options)
            {
                _recognize = options.RecognizeManualHops && !options.ProtectManualHops;
                if (!_pieces.Any(piece => piece.Openings.Count > 0)) return;
                var byId = lines.Where(item => item.PartIndex == 0 && _ids.ContainsKey(item.Handle))
                    .ToDictionary(item => item.Handle, StringComparer.OrdinalIgnoreCase);
                foreach (var bucket in _pieces.GroupBy(piece =>
                    frames.FrameAt(piece.Axis.Midpoint.X, piece.Axis.Midpoint.Y)))
                {
                    if (!bucket.Any(piece => piece.Openings.Count > 0)
                        || bucket.Key == QuickLineLabelMatching.Overlap
                        || (frames.HasBoundaries && bucket.Key == QuickLineLabelMatching.Outside
                            && !options.KeepUnframedSegments)) continue;
                    var pieces = bucket.Where(piece =>
                        frames.FrameAt(piece.Axis.Start.X, piece.Axis.Start.Y) == bucket.Key
                        && frames.FrameAt(piece.Axis.End.X, piece.Axis.End.Y) == bucket.Key).ToList();
                    foreach (ManualHopPath path in ManualHopPlanner.Find(pieces))
                    {
                        var members = path.Pieces.Where(byId.ContainsKey).Select(id => byId[id]).ToArray();
                        if (members.Length == 0 || !byId.ContainsKey(path.Pieces[0])
                            || !byId.ContainsKey(path.Pieces[path.Pieces.Count - 1])) continue;
                        LineSnapshot first = members[0];
                        var start = new Point3d(path.Start.X, path.Start.Y, first.Start.Z);
                        var end = new Point3d(path.End.X, path.End.Y, first.Start.Z);
                        var axis = new LineSnapshot(first.Id, start, end, first.Order,
                            first.Layer, true, true, new[] { start, end }) { Frame = bucket.Key };
                        var run = new Run
                        {
                            Path = path, Axis = axis, Members = members,
                            Physical = path.Pieces.Select(id => _ids[id]).ToArray()
                        };
                        foreach (LineSnapshot item in members) _members.Add(item.Key);
                        _runs.Add(run);
                    }
                }
            }

            internal bool Contains(LineKey key) => _members.Contains(key);

            internal bool HasAxis(Point3d start, Point3d end, double tolerance)
                => _recognize && _runs.Any(run => SameEndpoints(run.Axis, start, end, tolerance));

            // 标可能放在弧正上方，与两边的短直段都无法单独配对。只在整条线路
            // 有唯一候选时，用全长弦参与原来的双向竞争，不能先抢走交叉线的标。
            internal List<LineSnapshot> ForLabels(List<LineSnapshot> lines,
                List<LabelSnapshot> labels, IDictionary<LineKey, LabelSnapshot> assigned,
                ISet<ObjectId> used, ISet<LineKey> ambiguous, ISet<ObjectId> unresolved,
                double distance)
            {
                if (!_recognize || labels.Count == 0 || !_runs.Any(run => run.Members.Length > 1))
                    return lines;
                var index = new LabelSpatialIndex(labels);
                return Replace(lines, run =>
                {
                    if (run.Members.Any(part => assigned.ContainsKey(part.Key)
                        || ambiguous.Contains(part.Key))) return false;
                    var candidates = index.Near(run.Axis, distance).Where(label =>
                        !used.Contains(label.Id) && !unresolved.Contains(label.Id)
                        && !label.RestrictToHost && label.Frame == run.Axis.Frame
                        && TryScore(run.Axis, label, distance, out _)).Take(2).ToArray();
                    if (candidates.Length != 1) return false;
                    return !run.Members.Any(member => index.Near(member, distance).Any(label =>
                        label.Id != candidates[0].Id && !used.Contains(label.Id)
                        && !label.RestrictToHost && label.Frame == member.Frame
                        && TryScore(member, label, distance, out _)));
                });
            }

            internal List<LineSnapshot> ForDimensions(List<LineSnapshot> lines,
                List<LabelSnapshot> dimensions, double tolerance,
                IDictionary<LineKey, LabelSnapshot> assigned)
                => !_recognize || dimensions.Count == 0 ? lines : Replace(lines, run =>
                    !run.Members.Any(part => assigned.ContainsKey(part.Key))
                    && dimensions.Any(dimension => dimension.WitnessStart.HasValue
                        && dimension.WitnessEnd.HasValue && SameEndpoints(run.Axis,
                            dimension.WitnessStart.Value, dimension.WitnessEnd.Value, tolerance)));

            private List<LineSnapshot> Replace(List<LineSnapshot> lines, Func<Run, bool> accept)
            {
                var replacements = new Dictionary<LineKey, LineSnapshot>();
                foreach (Run run in _runs)
                {
                    if (run.Members.Length < 2 || !accept(run)) continue;
                    foreach (LineSnapshot part in run.Members)
                        replacements[part.Key] = part.Key.Equals(run.Axis.Key) ? run.Axis : null;
                }
                return replacements.Count == 0 ? lines : lines.Select(item =>
                    replacements.TryGetValue(item.Key, out var replacement) ? replacement : item)
                    .Where(item => item != null).ToList();
            }

            internal void Apply(List<QuickLineCadSegment> segments, QuickLineScanOptions options)
            {
                if (_runs.Count > 0)
                {
                    var positions = new Dictionary<ObjectId, int>();
                    for (int i = 0; i < segments.Count; i++)
                        if (segments[i].PartIndex == 0) positions[segments[i].LineId] = i;
                    foreach (Run run in _runs)
                    {
                        if (!run.Members.All(member => positions.ContainsKey(member.Id))) continue;
                        var parts = run.Members.Select(part => segments[positions[part.Id]]).ToArray();
                        foreach (QuickLineCadSegment item in parts)
                        {
                            item.IsManualHop = true;
                            item.IsCompleteManualHop = run.Physical.Length == 1;
                            item.ManualHopSpans = run.Path.Openings;
                        }
                        // Xauto 只需要保护标记。无标、多标、归属冲突一律保留原段，
                        // 不能把几何洞径、弧长或另一标的值加到现有电缆长度上。
                        if (!_recognize || parts.Length < 2 || parts.Any(part =>
                            part.HasAmbiguousLabel || part.RestoredLabelIds.Count != 0)
                            || parts.Count(part => part.HasMillimetreLabel) != 1) continue;
                        QuickLineCadSegment owner = parts.First(part => part.HasMillimetreLabel);
                        var merged = new QuickLineCadSegment(owner.LineId, run.Axis.Start, run.Axis.End,
                            owner.LabelId, owner.LabelText, owner.LabelMillimetres,
                            owner.HasCompletionMarker, owner.LabelKind, true, true)
                        {
                            IsManualHop = true, IsCompleteManualHop = true,
                            IsGeometricLabel = owner.IsGeometricLabel,
                            PhysicalIds = run.Physical, ManualHopSpans = run.Path.Openings
                        };
                        foreach (var part in parts) segments[positions[part.LineId]] = null;
                        segments[positions[owner.LineId]] = merged;
                    }
                }
                segments.RemoveAll(item => item == null
                    || (!options.IncludeUnlabelled && !item.HasMillimetreLabel));
            }
        }
    }
}
