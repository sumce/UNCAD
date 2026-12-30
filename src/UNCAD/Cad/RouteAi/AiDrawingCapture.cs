using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using UNCAD.Core.Geometry;
using UNCAD.Core.QuickLine;
using UNCAD.Core.RouteAi;
using Curve = Autodesk.AutoCAD.DatabaseServices.Curve;
using CadLine = Autodesk.AutoCAD.DatabaseServices.Line;
using CadPolyline = Autodesk.AutoCAD.DatabaseServices.Polyline;
using GdiColor = System.Drawing.Color;

namespace UNCAD.Cad.RouteAi
{
    /// <summary>Rasterizes visible drafting entities in memory. Never captures AutoCAD windows or plots a sheet.</summary>
    internal sealed class AiDrawingCapture
    {
        internal const int Pixels = 3072;
        internal byte[] Png { get; private set; }
        internal FrameRectangle Frame { get; private set; }
        internal FrameRectangle Area { get; private set; }
        internal string Handle { get; private set; }
        internal int Skipped { get; private set; }
        internal int Primitives { get; private set; }
        internal double Side => Math.Max(Area.Width, Area.Height);

        internal static AiDrawingCapture Read(Database db, ObjectId id)
        {
            using var tr = db.TransactionManager.StartTransaction();
            var block = tr.GetObject(id, OpenMode.ForRead) as BlockReference;
            if (block == null || !FrameRegionCollector.IsSupportedFrame(tr, block))
                throw new InvalidOperationException("请选择 UNCAD 图框边线。");
            var frame = FrameRegionCollector.ReadBoundary(tr, block);
            if (frame == null) throw new InvalidOperationException("未找到图框外边界，未生成图片。");
            var area = FindArea(tr, block, frame);
            if (area == null) throw new InvalidOperationException("无法唯一确定左侧绘图区域。为避免包含清单或图签，已停止截图。");
            var capture = new AiDrawingCapture { Frame = frame, Area = area, Handle = block.Handle.ToString() };
            capture.Render(tr, block);
            tr.Commit();
            return capture;
        }

        private static FrameRectangle FindArea(Transaction tr, BlockReference block, FrameRectangle frame)
        {
            foreach (var id in FrameRegionCollector.DefinitionIds(block))
            {
                var edges = new List<FrameRectangle>();
                var definition = (BlockTableRecord)tr.GetObject(id, OpenMode.ForRead);
                var matrix = block.BlockTransform;
                void Edge(Point3d p, Point3d q)
                {
                    p = p.TransformBy(matrix);
                    q = q.TransformBy(matrix);
                    edges.Add(new FrameRectangle("", p.X, p.Y, q.X, q.Y));
                }
                foreach (ObjectId entityId in definition)
                {
                    var entity = tr.GetObject(entityId, OpenMode.ForRead);
                    if (entity is CadLine line) Edge(line.StartPoint, line.EndPoint);
                    if (entity is CadPolyline pl)
                    {
                        int count = pl.NumberOfVertices;
                        for (int i = 0; i < count - (pl.Closed ? 0 : 1); i++)
                            if (pl.GetBulgeAt(i) == 0) Edge(pl.GetPoint3dAt(i), pl.GetPoint3dAt((i+1) % count));
                    }
                }
                var result = AiDrawingArea.Find(frame, edges);
                if (result != null) return result;
            }
            return null;
        }

        private void Render(Transaction tr, BlockReference frame)
        {
            using var bitmap = new Bitmap(Pixels, Pixels, PixelFormat.Format24bppRgb);
            using var surface = Graphics.FromImage(bitmap);
            surface.Clear(GdiColor.FromArgb(24, 34, 46));
            surface.SmoothingMode = SmoothingMode.AntiAlias;
            surface.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            double scale = Pixels / Side;
            double cx = Area.MinX + Area.Width / 2, cy = Area.MinY + Area.Height / 2;
            PointF Pixel(Point3d point) => new PointF((float)((point.X - cx) * scale + Pixels / 2d),
                (float)((cy - point.Y) * scale + Pixels / 2d));
            var corner = Pixel(new Point3d(Area.MinX, Area.MaxY, 0));
            // Clip before drawing. The unused band in a nearly square cell always remains blank.
            surface.SetClip(new RectangleF(corner.X, corner.Y, (float)(Area.Width * scale), (float)(Area.Height * scale)));
            var space = (BlockTableRecord)tr.GetObject(frame.OwnerId, OpenMode.ForRead);
            var layers = new Dictionary<ObjectId, LayerTableRecord>();
            int budget = 50000;
            foreach (ObjectId id in space)
            {
                if (id == frame.ObjectId || id.IsErased) continue;
                if (tr.GetObject(id, OpenMode.ForRead) is Entity e) Paint(e, Matrix3d.Identity, 7, 0);
            }
            if (Primitives == 0) throw new InvalidOperationException("绘图区内没有可见的线条或文字，未生成图片。");
            using var stream = new MemoryStream();
            bitmap.Save(stream, ImageFormat.Png);
            Png = stream.ToArray();

            void Paint(Entity e, Matrix3d transform, int parentColor, int depth)
            {
                if (e is Table || e is Viewport || !e.Visible || e is AttributeDefinition definition && !definition.Constant
                    || e is AttributeReference attribute && attribute.Invisible) return;
                if (depth > 10) { Skipped++; return; }
                try
                {
                    var bounds = e.GeometricExtents;
                    bounds.TransformBy(transform);
                    if (!Area.Intersects(bounds.MinPoint.X, bounds.MinPoint.Y, bounds.MaxPoint.X, bounds.MaxPoint.Y))
                        return;
                    if (--budget < 0) throw new InvalidOperationException("绘图区对象过多，已停止生成图片。");
                    int aci = e.ColorIndex;
                    if (!e.LayerId.IsNull)
                    {
                        if (!layers.TryGetValue(e.LayerId, out var layer))
                            layers[e.LayerId] = layer = (LayerTableRecord)tr.GetObject(e.LayerId, OpenMode.ForRead);
                        if (layer.IsFrozen || layer.IsOff) return;
                        if (aci == 256) aci = layer.Color.ColorIndex;
                    }
                    if (aci == 0) aci = parentColor;
                    if (e is BlockReference nested)
                    {
                        var block = (BlockTableRecord)tr.GetObject(nested.BlockTableRecord, OpenMode.ForRead);
                        if (block.IsFromExternalReference || block.IsFromOverlayReference ||
                            FrameRegionCollector.IsSupportedFrame(tr, nested)) return;
                        foreach (ObjectId child in block)
                            if (tr.GetObject(child, OpenMode.ForRead) is Entity part)
                                Paint(part, transform * nested.BlockTransform, aci, depth+1);
                        foreach (ObjectId attributeId in nested.AttributeCollection)
                            if (tr.GetObject(attributeId, OpenMode.ForRead) is AttributeReference value)
                                Paint(value, transform, aci, depth+1);
                        return;
                    }
                    GdiColor color = Ink(aci);
                    if (e is AttributeReference note && note.IsMTextAttribute)
                    {
                        using var mt = note.MTextAttribute;
                        Text(mt.Text, mt.TextHeight, mt.Rotation, bounds, transform, color);
                        return;
                    }
                    if (e is DBText text)
                    {
                        Text(text.TextString, text.Height, text.Rotation, bounds, transform, color);
                        return;
                    }
                    if (e is MText multi)
                    {
                        Text(multi.Text, multi.TextHeight, multi.Rotation, bounds, transform, color);
                        return;
                    }
                    if (e is Curve curve && !(curve is Xline) && !(curve is Ray))
                    {
                        using var pen = new Pen(color, 1.95f) { LineJoin = LineJoin.Round };
                        var points = Vertices(curve).Select(p => Pixel(p.TransformBy(transform))).ToArray();
                        if (points.Length > 1)
                        {
                            surface.DrawLines(pen, points);
                            Primitives++;
                        }
                        return;
                    }
                    if (e is Dimension || e is Leader || e is MLeader)
                    {
                        using var parts = new DBObjectCollection();
                        try
                        {
                            e.Explode(parts);
                            foreach (DBObject part in parts)
                                if (part is Entity sub) Paint(sub, transform, aci, depth+1);
                        }
                        finally { foreach (DBObject part in parts) part.Dispose(); }
                        return;
                    }
                    Skipped++;
                }
                catch (Autodesk.AutoCAD.Runtime.Exception) { if (depth > 0) Skipped++; }
                catch (ArgumentException) { Skipped++; }
            }

            void Text(string value, double height, double rotation, Extents3d bounds, Matrix3d transform, GdiColor color)
            {
                var center = bounds.MinPoint + (bounds.MaxPoint - bounds.MinPoint) * .5;
                if (!Area.Contains(center.X, center.Y) || string.IsNullOrWhiteSpace(value)) return;
                value = RouteAnnotationTextPlanner.DisplayText(value);
                var x = new Vector3d(Math.Cos(rotation), Math.Sin(rotation), 0).TransformBy(transform);
                var y = new Vector3d(-Math.Sin(rotation), Math.Cos(rotation), 0).TransformBy(transform);
                float em = (float)Math.Min(400, Math.Max(5, height * y.Length * scale * 1.28));
                using var font = new System.Drawing.Font("Microsoft YaHei UI", em, FontStyle.Regular, GraphicsUnit.Pixel);
                using var brush = new SolidBrush(color);
                using var format = new StringFormat(StringFormat.GenericTypographic)
                    { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
                var pixel = Pixel(center);
                var state = surface.Save();
                try
                {
                    surface.TranslateTransform(pixel.X, pixel.Y);
                    surface.RotateTransform((float)(-Math.Atan2(x.Y, x.X) * 180 / Math.PI));
                    var actual = surface.MeasureString(value, font, PointF.Empty, format);
                    double angle = Math.Atan2(x.Y, x.X);
                    double dx = (bounds.MaxPoint.X - bounds.MinPoint.X) * scale;
                    double dy = (bounds.MaxPoint.Y - bounds.MinPoint.Y) * scale;
                    double allowed = Math.Abs(Math.Cos(angle)) >= Math.Abs(Math.Sin(angle))
                        ? dx / Math.Abs(Math.Cos(angle)) : dy / Math.Abs(Math.Sin(angle));
                    if (allowed > 0 && actual.Width > allowed)
                        surface.ScaleTransform((float)(allowed / actual.Width), 1f);
                    surface.DrawString(value, font, brush, 0, 0, format);
                    Primitives++;
                }
                finally { surface.Restore(state); }
            }
        }

        private static IEnumerable<Point3d> Vertices(Curve curve)
        {
            if (curve is CadLine line) return new[] { line.StartPoint, line.EndPoint };
            if (curve is CadPolyline pl)
            {
                if (pl.NumberOfVertices > 10000) throw new ArgumentException();
                var points = new List<Point3d>();
                int n = pl.NumberOfVertices;
                for (int i = 0; i < n; i++)
                {
                    points.Add(pl.GetPoint3dAt(i));
                    if ((pl.Closed || i+1 < n) && pl.GetBulgeAt(i) != 0)
                        for (int j = 1; j < 16; j++) points.Add(pl.GetPointAtParameter(i + j / 16d));
                }
                if (pl.Closed && n > 0) points.Add(points[0]);
                return points;
            }
            double start = curve.StartParam, step = (curve.EndParam - start) / 96;
            return Enumerable.Range(0, 97).Select(i => curve.GetPointAtParameter(start + step * i));
        }

        private static GdiColor Ink(int index)
        {
            switch (index)
            {
                case 1: return GdiColor.FromArgb(255, 76, 72);
                case 2: return GdiColor.FromArgb(255, 221, 87);
                case 3: return GdiColor.FromArgb(78, 246, 108);
                case 4: return GdiColor.FromArgb(80, 223, 250);
                case 5: return GdiColor.FromArgb(105, 153, 255);
                case 6: return GdiColor.FromArgb(252, 81, 240);
                default: return GdiColor.FromArgb(242, 246, 252);
            }
        }
    }
}
