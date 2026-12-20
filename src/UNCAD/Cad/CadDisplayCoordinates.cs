using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Geometry;

namespace UNCAD.Cad
{
    /// <summary>当前视图的显示坐标。DCS 原点是视图目标点，CenterPoint 已是 DCS 坐标。</summary>
    internal static class CadDisplayCoordinates
    {
        internal static Matrix3d WorldToDisplay(ViewTableRecord view)
        {
            Vector3d viewDirection = view.ViewDirection;
            Point3d target = view.Target;
            double viewTwist = view.ViewTwist;
            Matrix3d displayToWorld = Matrix3d.PlaneToWorld(viewDirection);
            displayToWorld = Matrix3d.Displacement(target - Point3d.Origin)
                * displayToWorld;
            displayToWorld = Matrix3d.Rotation(-viewTwist, viewDirection, target)
                * displayToWorld;
            return displayToWorld.Inverse();
        }

        internal static FrameRectangle PlotWindow(CadContext ctx, FrameRegionGroup region, bool isModel)
        {
            FrameRectangle frame = region.Boundary;
            if (!isModel) return frame;

            using (ViewTableRecord view = ctx.Ed.GetCurrentView())
            {
                Matrix3d transform = WorldToDisplay(view);
                // 视图扭转后，两个对角点不一定覆盖另外两角。
                Point3d Corner(double x, double y)
                    => new Point3d(x, y, region.Elevation).TransformBy(transform);

                Point3d first = Corner(frame.MinX, frame.MinY);
                var bounds = new Extents3d(first, first);
                bounds.AddPoint(Corner(frame.MinX, frame.MaxY));
                bounds.AddPoint(Corner(frame.MaxX, frame.MinY));
                bounds.AddPoint(Corner(frame.MaxX, frame.MaxY));
                return new FrameRectangle(frame.Key, bounds.MinPoint.X, bounds.MinPoint.Y,
                    bounds.MaxPoint.X, bounds.MaxPoint.Y);
            }
        }
    }
}
