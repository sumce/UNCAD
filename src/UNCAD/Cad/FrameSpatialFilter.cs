using System.Collections.Generic;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Geometry;

namespace UNCAD.Cad
{
    /// <summary>
    /// CAD 实体空间初筛：只读实体内存里的轻量坐标/顶点字段判断是否可能落在图框
    /// 安全外扩区内，避免在图外大量实体上触发 XData、块属性遍历或 GeometricExtents。
    /// </summary>
    internal sealed class FrameSpatialFilter
    {
        public const double DefaultMargin = FrameSpatialBounds.DefaultMargin;

        private readonly FrameSpatialBounds _bounds;

        private FrameSpatialFilter(FrameSpatialBounds bounds)
        {
            _bounds = bounds;
        }

        public static FrameSpatialFilter Create(IReadOnlyList<FrameRectangle> boundaries,
            double margin = DefaultMargin)
        {
            FrameSpatialBounds bounds = FrameSpatialBounds.Create(boundaries, margin);
            return bounds == null ? null : new FrameSpatialFilter(bounds);
        }

        public bool MayOverlap(Entity entity)
        {
            if (entity == null) return false;
            try
            {
                if (entity is Line line)
                {
                    Point3d start = line.StartPoint;
                    Point3d end = line.EndPoint;
                    return _bounds.Intersects(start.X, start.Y, end.X, end.Y);
                }
                if (entity is Polyline polyline)
                {
                    int count = polyline.NumberOfVertices;
                    if (count <= 0) return false;
                    Point2d p0 = polyline.GetPoint2dAt(0);
                    double minX = p0.X, maxX = p0.X, minY = p0.Y, maxY = p0.Y;
                    for (int i = 1; i < count; i++)
                    {
                        Point2d p = polyline.GetPoint2dAt(i);
                        if (p.X < minX) minX = p.X;
                        if (p.X > maxX) maxX = p.X;
                        if (p.Y < minY) minY = p.Y;
                        if (p.Y > maxY) maxY = p.Y;
                    }
                    return _bounds.Intersects(minX, minY, maxX, maxY);
                }
                if (entity is DBText dbText)
                {
                    Point3d pos = dbText.Position;
                    if (_bounds.ContainsPoint(pos.X, pos.Y)) return true;
                    if (dbText.HorizontalMode != TextHorizontalMode.TextLeft
                        || dbText.VerticalMode != TextVerticalMode.TextBase)
                    {
                        Point3d align = dbText.AlignmentPoint;
                        if (_bounds.ContainsPoint(align.X, align.Y)) return true;
                    }
                    return false;
                }
                if (entity is MText mText)
                {
                    Point3d location = mText.Location;
                    return _bounds.ContainsPoint(location.X, location.Y);
                }
                if (entity is Dimension dimension)
                {
                    Point3d textPos = dimension.TextPosition;
                    if (_bounds.ContainsPoint(textPos.X, textPos.Y)) return true;
                    // 尺寸文字可被拖到图框外，线性尺寸仍按两条尺寸界线的原点匹配。
                    if (dimension is AlignedDimension aligned)
                        return WitnessesOverlap(aligned.XLine1Point, aligned.XLine2Point);
                    if (dimension is RotatedDimension rotated)
                        return WitnessesOverlap(rotated.XLine1Point, rotated.XLine2Point);
                    return false;
                }
                if (entity is BlockReference block)
                {
                    Point3d pos = block.Position;
                    return _bounds.ContainsPoint(pos.X, pos.Y);
                }
                if (entity is Leader leader)
                {
                    int count = leader.NumVertices;
                    if (count <= 0) return false;
                    Point3d v0 = leader.VertexAt(0);
                    double minX = v0.X, maxX = v0.X, minY = v0.Y, maxY = v0.Y;
                    for (int i = 1; i < count; i++)
                    {
                        Point3d v = leader.VertexAt(i);
                        if (v.X < minX) minX = v.X;
                        if (v.X > maxX) maxX = v.X;
                        if (v.Y < minY) minY = v.Y;
                        if (v.Y > maxY) maxY = v.Y;
                    }
                    return _bounds.Intersects(minX, minY, maxX, maxY);
                }
                if (entity is Spline spline)
                {
                    if (spline.Closed) return false;
                    Point3d start = spline.StartPoint;
                    Point3d end = spline.EndPoint;
                    return _bounds.Intersects(start.X, start.Y, end.X, end.Y);
                }
                return true;
            }
            catch
            {
                return true;
            }
        }

        private bool WitnessesOverlap(Point3d first, Point3d second)
            => _bounds.Intersects(first.X, first.Y, second.X, second.Y);
    }
}
