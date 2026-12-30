using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Cad.QuickLine;

namespace UNCAD.Cad
{
    /// <summary>
    /// D-050（2026-11-09）连续趟几何装配（Cad 侧）：
    /// ① 源曲线 → 有序顶点链（弧段按距离自适应采样后共线简化，直线只剩拐点）；
    /// ② 与 U1U 共用毫米标匹配，按源实体及折线段序号归集；
    /// ③ 趟长度推算——成员线有 U1L 标签用标签值，没有用几何长度兜底，
    ///    合计四舍五入到 10mm（统计契约 TextParser 要求桥架长度结尾为 0），
    ///    用户生成后仍可手改（桥架通常比电缆略长，推算只是初值）。
    /// </summary>
    internal static class ParallelRunGeometry
    {
        /// <summary>长度推算的取整步长（统计解析要求 `数字0mm`）。</summary>
        internal const double LengthRoundingMm = 10.0;

        /// <summary>
        /// 提取源曲线的顶点链与几何长度。Line 只取两端点；多段线/二维多段线
        /// 保留各段端点，弧段再按距离细分。失败或退化返回 false。
        /// </summary>
        internal static bool TryExtractChain(Transaction transaction, ObjectId curveId,
            out List<QuickLinePoint> vertices, out double lengthMm)
        {
            vertices = null;
            lengthMm = 0;
            Curve curve;
            try
            {
                curve = transaction.GetObject(curveId, OpenMode.ForRead, true) as Curve;
            }
            catch { return false; }
            if (curve == null) return false;
            try
            {
                if (curve is Line line)
                {
                    lengthMm = line.Length;
                    if (lengthMm <= 0) return false;
                    vertices = new List<QuickLinePoint>
                    {
                        ToPlanar(line.StartPoint), ToPlanar(line.EndPoint)
                    };
                    return true;
                }
                double start = curve.StartParam, end = curve.EndParam;
                double previous = curve.GetDistanceAtParameter(start);
                lengthMm = curve.GetDistanceAtParameter(end) - previous;
                if (lengthMm <= 0 || double.IsNaN(lengthMm) || double.IsInfinity(lengthMm))
                    return false;
                double step = Math.Max(25.0, Math.Min(400.0, lengthMm / 64.0));
                var sampled = new List<QuickLinePoint> { ToPlanar(curve.StartPoint) };
                // 整条曲线等距取样会跨过非整步长的拐点，甚至把短腿直接削掉。
                // 二维多段线的整数参数对应原始顶点，逐段取端点，直线段无需细分。
                for (double p = start; p < end; p += 1.0)
                {
                    double next = Math.Min(p + 1.0, end);
                    double distance = curve.GetDistanceAtParameter(next);
                    if (distance <= previous) continue;
                    if (!(curve is Polyline polyline)
                        || polyline.GetSegmentType((int)p) == SegmentType.Arc)
                    {
                        double parts = Math.Max(2, Math.Ceiling((distance - previous) / step));
                        for (int i = 1; i < parts; i++)
                            sampled.Add(ToPlanar(curve.GetPointAtDist(
                                previous + (distance - previous) * (i / parts))));
                    }
                    sampled.Add(ToPlanar(curve.GetPointAtParameter(next)));
                    previous = distance;
                }
                if (sampled.Count < 2) return false;
                vertices = SimplifyCollinear(sampled, 0.2 * Math.PI / 180.0);
                return vertices.Count >= 2;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>所有趟共用一次局部扫描。无关联手绘标和复制后失联的标注均按几何判定。</summary>
        internal static Dictionary<string, double> CollectU1LMillimetresByLineHandle(
            CadContext ctx, IReadOnlyList<ParallelRunMember> members)
        {
            var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            if (members == null || members.Count == 0) return result;
            var handles = new HashSet<string>(members.Select(m => m.Handle), StringComparer.OrdinalIgnoreCase);
            var vertices = members.SelectMany(m => m.Vertices).ToArray();
            if (vertices.Length == 0) return result;
            var bounds = new FrameRectangle("", vertices.Min(p => p.X), vertices.Min(p => p.Y),
                vertices.Max(p => p.X), vertices.Max(p => p.Y));
            // 筛选窗口只限制读取范围，实际归属仍用真实图框。不要只传选中线，
            // 否则旁边未选线的标注会失去自己的宿主，被错误分给选中的线。
            var scan = QuickLineCadService.ScanDetailed(ctx, new QuickLineScanOptions
            {
                SearchBounds = new[] { bounds },
                FrameBoundaries = FrameRegionCollector.RouteBoundaries(ctx),
                KeepUnframedSegments = true,
                SplitBentPolylines = true,
                SplitMultiLabelLines = Infra.Settings.GetBool(Infra.ConfigKeys.FillSplitMultiLabelLines, true),
                ProtectManualHops = true,
                IncludeUnlabelled = false
            });

            var lengths = new Dictionary<string, ParallelRunLength>(StringComparer.OrdinalIgnoreCase);
            var dbTextClass = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(DBText));
            var mTextClass = Autodesk.AutoCAD.Runtime.RXObject.GetClass(typeof(MText));
            foreach (var segment in scan.Segments)
            {
                string handle = segment.LineId.Handle.ToString();
                if (!handles.Contains(handle) || !segment.HasMillimetreLabel || segment.IsDimension) continue;
                // 尺寸观察值不能盖过文字原值，块内属性也不是 U1Q 的独立毫米标。
                var labelClass = segment.LabelId.ObjectClass;
                if (labelClass != dbTextClass && labelClass != mTextClass) continue;
                if (!lengths.TryGetValue(handle, out var length))
                    lengths.Add(handle, length = new ParallelRunLength());
                length.Observe(segment.PartIndex, segment.Length, segment.LabelText,
                    segment.HasAmbiguousLabel);
            }
            foreach (var member in members)
                if (lengths.TryGetValue(member.Handle, out var length)
                    && length.TryResolve(member.LengthMm, out double millimetres))
                    result[member.Handle] = millimetres;
            return result;
        }

        /// <summary>趟长度推算：U1L 标签优先、成员几何长度兜底，合计取整到 10。</summary>
        internal static double EstimateRunLengthMm(ParallelRun run,
            Dictionary<string, double> u1LMillimetres)
        {
            if (run == null) return LengthRoundingMm;
            double total = 0;
            foreach (ParallelRunMember member in run.Members)
            {
                if (u1LMillimetres != null
                    && u1LMillimetres.TryGetValue(member.Handle, out double labelled)
                    && labelled > 0)
                    total += labelled;
                else
                    total += member.LengthMm;
            }
            double rounded = Math.Round(total / LengthRoundingMm) * LengthRoundingMm;
            return Math.Max(LengthRoundingMm, rounded);
        }

        /// <summary>沿顶点链走指定距离，返回该点与所在段的方向（单位向量）。</summary>
        internal static void PointAndDirectionAtDistance(
            IReadOnlyList<QuickLinePoint> vertices, double distance,
            out QuickLinePoint point, out QuickLinePoint direction)
        {
            if (vertices == null || vertices.Count < 2)
            {
                point = new QuickLinePoint(0, 0);
                direction = new QuickLinePoint(1, 0);
                return;
            }
            double remaining = Math.Max(0, distance);
            for (int i = 0; i < vertices.Count - 1; i++)
            {
                double segmentLength = vertices[i].DistanceTo(vertices[i + 1]);
                if (segmentLength < 1e-12) continue;
                if (i == vertices.Count - 2 || remaining <= segmentLength)
                {
                    double t = Math.Max(0, Math.Min(1, remaining / segmentLength));
                    point = new QuickLinePoint(
                        vertices[i].X + (vertices[i + 1].X - vertices[i].X) * t,
                        vertices[i].Y + (vertices[i + 1].Y - vertices[i].Y) * t);
                    direction = new QuickLinePoint(
                        (vertices[i + 1].X - vertices[i].X) / segmentLength,
                        (vertices[i + 1].Y - vertices[i].Y) / segmentLength);
                    return;
                }
                remaining -= segmentLength;
            }
            point = vertices[vertices.Count - 1];
            QuickLinePoint last = vertices[vertices.Count - 2];
            QuickLinePoint end = vertices[vertices.Count - 1];
            double length = last.DistanceTo(end);
            direction = length < 1e-12
                ? new QuickLinePoint(1, 0)
                : new QuickLinePoint((end.X - last.X) / length, (end.Y - last.Y) / length);
        }

        /// <summary>顶点链总长（按段求和）。</summary>
        internal static double ChainLengthMm(IReadOnlyList<QuickLinePoint> vertices)
        {
            double total = 0;
            for (int i = 0; vertices != null && i < vertices.Count - 1; i++)
                total += vertices[i].DistanceTo(vertices[i + 1]);
            return total;
        }

        private static List<QuickLinePoint> SimplifyCollinear(
            List<QuickLinePoint> points, double turnToleranceRadians)
        {
            var result = new List<QuickLinePoint> { points[0] };
            for (int i = 1; i < points.Count - 1; i++)
            {
                QuickLinePoint lastKept = result[result.Count - 1];
                QuickLinePoint next = points[i + 1];
                double incomingX = points[i].X - lastKept.X;
                double incomingY = points[i].Y - lastKept.Y;
                double outgoingX = next.X - points[i].X;
                double outgoingY = next.Y - points[i].Y;
                double cross = incomingX * outgoingY - incomingY * outgoingX;
                double incoming = Math.Sqrt(incomingX * incomingX + incomingY * incomingY);
                double outgoing = Math.Sqrt(outgoingX * outgoingX + outgoingY * outgoingY);
                if (incoming < 1e-12 || outgoing < 1e-12) continue;
                double turn = Math.Abs(Math.Atan2(cross,
                    incomingX * outgoingX + incomingY * outgoingY));
                if (turn >= turnToleranceRadians) result.Add(points[i]);
            }
            result.Add(points[points.Count - 1]);
            return result;
        }

        private static QuickLinePoint ToPlanar(Point3d point)
            => new QuickLinePoint(point.X, point.Y);
    }
}
