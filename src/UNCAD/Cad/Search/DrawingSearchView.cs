using System;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;

namespace UNCAD.Cad.Search
{
    /// <summary>只保存首次定位前的视图数值，不跨命令保留原生视图对象或事务。</summary>
    internal sealed class DrawingSearchView
    {
        private readonly ObjectId _space;
        private readonly ObjectId _viewport;
        private readonly Point2d _center;
        private readonly Point3d _target;
        private readonly Vector3d _direction;
        private readonly double _height, _width, _twist;

        private DrawingSearchView(CadContext ctx, ViewTableRecord view)
        {
            _space = ctx.CurrentSpaceId;
            _viewport = ctx.Ed.CurrentViewportObjectId;
            _center = view.CenterPoint;
            _target = view.Target;
            _direction = view.ViewDirection;
            _height = view.Height;
            _width = view.Width;
            _twist = view.ViewTwist;
        }

        internal static DrawingSearchView Capture(CadContext ctx)
        {
            using (var view = ctx.Ed.GetCurrentView())
                return view != null && !view.PerspectiveEnabled && view.Height > 0 && view.Width > 0
                    ? new DrawingSearchView(ctx, view) : null;
        }

        internal bool IsCurrent(CadContext ctx)
            => ctx.CurrentSpaceId == _space && ctx.Ed.CurrentViewportObjectId == _viewport;

        internal void Restore(CadContext ctx)
        {
            if (!IsCurrent(ctx)) throw new InvalidOperationException("请回到原空间和视口再返回原视图。");
            using (var view = ctx.Ed.GetCurrentView())
            {
                view.Target = _target;
                view.ViewDirection = _direction;
                view.ViewTwist = _twist;
                view.CenterPoint = _center;
                view.Width = _width;
                view.Height = _height;
                ctx.Ed.SetCurrentView(view);
            }
        }

        internal static DrawingSearchView Zoom(CadContext ctx, Extents3d bounds,
            double horizontalCenter = 0.5, double padding = 3, bool showCorners = true)
        {
            using (var view = ctx.Ed.GetCurrentView())
            {
                if (view.PerspectiveEnabled || view.Height <= 0 || view.Width <= 0)
                    throw new InvalidOperationException("请在平行投影视图中定位。");

                var previous = new DrawingSearchView(ctx, view);
                Matrix3d wcsToDcs = CadDisplayCoordinates.WorldToDisplay(view);
                bounds.TransformBy(wcsToDcs);
                Point3d min = bounds.MinPoint, max = bounds.MaxPoint;
                double aspect = view.Width / view.Height;
                // 把目标放在未被搜索窗遮挡的区域内，保留周围的图纸上下文。
                double x = Math.Max(0.2, Math.Min(0.8, horizontalCenter));
                double available = 2 * Math.Min(x, 1 - x);
                double height = Math.Max((max.X - min.X) / (aspect * available), max.Y - min.Y) * padding;
                if (height > 1e-6 && !double.IsInfinity(height))
                {
                    view.Height = height;
                    view.Width = height * aspect;
                }
                view.CenterPoint = new Point2d((max.X + min.X) * 0.5 + (0.5 - x) * view.Width,
                    (max.Y + min.Y) * 0.5);
                ctx.Ed.SetCurrentView(view);
                if (showCorners) DrawCorners(ctx.Ed, min, max, view.Height, wcsToDcs);
                return previous;
            }
        }

        // 四角仅用 CAD 的临时屏幕线，重绘即消失。不能写入辅助实体、切换图层或覆盖用户选区。
        private static void DrawCorners(Editor editor, Point3d min, Point3d max, double height, Matrix3d transform)
        {
            try
            {
                var inverse = transform.Inverse();
                double gap = height * 0.018;
                double z = (min.Z + max.Z) / 2;
                for (int x = -1; x <= 1; x += 2)
                for (int y = -1; y <= 1; y += 2)
                {
                    var corner = new Point3d((x < 0 ? min.X : max.X) + gap * x,
                        (y < 0 ? min.Y : max.Y) + gap * y, z);
                    Point3d world = corner.TransformBy(inverse);
                    var horizontal = corner - Vector3d.XAxis * (gap * x);
                    var vertical = corner - Vector3d.YAxis * (gap * y);
                    editor.DrawVector(world, horizontal.TransformBy(inverse), 30, false);
                    editor.DrawVector(world, vertical.TransformBy(inverse), 30, false);
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception) { /* 无临时图形通道时仍能完成视图定位。 */ }
        }
    }
}
