using System;
using System.Collections.Generic;
using System.Linq;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;

namespace UNCAD.Core.RouteAi
{
    internal sealed class AiRouteSketch
    {
        internal sealed class Stroke
        {
            internal QuickLinePoint A, B;
            internal string Text;
            internal AiRoutePlan.Run Run;
            internal double Side;
        }

        internal static IReadOnlyList<Stroke> Build(AiRoutePlan plan, double imageSide)
        {
            if (plan?.Model == null) throw new InvalidOperationException("请先修正并核对路线。");
            if (imageSide <= 0 || double.IsNaN(imageSide) || double.IsInfinity(imageSide)) throw new ArgumentOutOfRangeException(nameof(imageSide));
            // Keep schematic proportions. Millimetre labels supply actual lengths to the 3D model only.
            double scale = imageSide / 1000;
            var strokes = new List<Stroke>();
            var points = new List<QuickLinePoint> { new QuickLinePoint(0,0) };
            for (int i = 0; i < plan.Cables.Count; i++)
            {
                var cable = plan.Cables[i];
                double angle = cable.Horizontal ? 0 : cable.Axis == QuickLineSpatialAxis.Z ? Math.PI / 2 :
                    cable.Axis == QuickLineSpatialAxis.X ? Math.PI / 6 : 5 * Math.PI / 6;
                double length = cable.Sign * cable.Start.DistanceTo(cable.End) * scale;
                var a = points[i];
                var b = new QuickLinePoint(a.X + Math.Cos(angle) * length, a.Y + Math.Sin(angle) * length);
                strokes.Add(new Stroke { A = a, B = b, Text = cable.Length + "mm", Side = -1 });
                points.Add(b);
            }
            foreach (var run in plan.Runs)
            {
                var vertices = points.GetRange(run.First, run.Last - run.First + 2);
                var rails = new List<Stroke>();
                void Add(IReadOnlyList<QuickLinePoint> offset)
                {
                    for (int i = 1; i < offset.Count; i++)
                        if (offset[i-1].DistanceTo(offset[i]) > 1e-7)
                            rails.Add(new Stroke { A = offset[i-1], B = offset[i], Run = run, Side = 1 });
                }
                if (OffsetPolylineBuilder.TryBuild(vertices, 6 * scale, true, out var line)) Add(line);
                else
                    for (int i = 1; i < vertices.Count; i++)
                    {
                        if (!OffsetPolylineBuilder.TryBuild(new[] { vertices[i-1], vertices[i] }, 6 * scale, true, out var part))
                            throw new InvalidOperationException("无法绘制连续偏移线，请核对路线拐点。");
                        Add(part);
                    }
                if (rails.Count == 0) throw new InvalidOperationException("偏移线为空，请核对路线。");
                rails.OrderByDescending(s => s.A.DistanceTo(s.B)).First().Text = run.Annotation;
                strokes.AddRange(rails);
            }
            return strokes;
        }
    }
}
