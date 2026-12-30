using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Xml;
using UNCAD.Infra;

namespace UNCAD.UI
{
    internal static class RibbonIconFactory
    {
        private static readonly ConcurrentDictionary<string, ImageSource> Cache =
            new ConcurrentDictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static ImageSource Create(string command, int pixelSize, bool lightBackground = false)
        {
            string icon = IconName(command);
            string cacheKey = icon + ":" + pixelSize + (lightBackground ? ":light" : ":dark");
            if (Cache.TryGetValue(cacheKey, out ImageSource cached)) return cached;
            try
            {
                Assembly assembly = Assembly.GetExecutingAssembly();
                string resource = "UNCAD.Assets.Icons." + icon + ".svg";
                using (Stream stream = assembly.GetManifestResourceStream(resource))
                {
                    if (stream == null) throw new InvalidDataException("找不到图标资源 " + resource);
                    var document = new XmlDocument();
                    document.Load(stream);
                    var drawings = new DrawingGroup
                    {
                        Transform = new ScaleTransform(pixelSize / 24.0, pixelSize / 24.0),
                        ClipGeometry = new RectangleGeometry(new Rect(0, 0, 24, 24))
                    };
                    // 固定图标画布，避免 WPF 按路径的实际边界放大窄图案。
                    drawings.Children.Add(new GeometryDrawing(Brushes.Transparent, null, drawings.ClipGeometry));
                    var brush = new SolidColorBrush(lightBackground ? ToWpf(UiTheme.TextSecondary) : IconColor(icon));
                    var pen = new Pen(brush, pixelSize >= 32 ? 1.4 : 1.8)
                    {
                        StartLineCap = PenLineCap.Round,
                        EndLineCap = PenLineCap.Round,
                        LineJoin = PenLineJoin.Round
                    };
                    foreach (XmlNode node in document.GetElementsByTagName("path"))
                    {
                        string data = node.Attributes?["d"]?.Value;
                        if (string.IsNullOrWhiteSpace(data)) continue;
                        bool solid = node.Attributes?["fill"]?.Value == "currentColor";
                        drawings.Children.Add(new GeometryDrawing(solid ? brush : null,
                            solid ? null : pen, Geometry.Parse(data)));
                    }
                    drawings.Freeze();
                    var image = new DrawingImage(drawings);
                    image.Freeze();
                    return Cache.GetOrAdd(cacheKey, image);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Ribbon SVG icon failed: " + ex.Message);
                return null;
            }
        }

        // 每个主入口都有独立图形，仅同一菜单下的规格和别名共用图标。
        private static readonly Dictionary<string, string> Icons = new Dictionary<string, string>(
            StringComparer.OrdinalIgnoreCase)
        {
            [CommandIds.Fill] = "fill",
            [CommandIds.FillUpdate] = "update",
            [CommandIds.Submit] = "submit",
            [CommandIds.DwgExport] = "dwg",
            [CommandIds.DwgExportShort] = "dwg",
            [CommandIds.PdfExport] = "pdf",
            [CommandIds.BatchPlot] = "print",
            [CommandIds.XLayout] = "layout",
            [CommandIds.Merge] = "merge",
            [CommandIds.Conduit] = "conduit",
            [CommandIds.Conduit20] = "conduit",
            [CommandIds.Conduit25] = "conduit",
            [CommandIds.Conduit38] = "conduit",
            [CommandIds.Conduit51] = "conduit",
            [CommandIds.Tray100] = "tray",
            [CommandIds.Tray200] = "tray",
            [CommandIds.Tray400] = "tray",
            [CommandIds.Line] = "line",
            [CommandIds.LineQuick] = "measure",
            [CommandIds.LineLabelAlign] = "align",
            [CommandIds.Line3dBatchPreview] = "line3d",
            [CommandIds.DimensionText] = "dimension-text",
            [CommandIds.Arch] = "arch",
            [CommandIds.Hose] = "hose",
            [CommandIds.XAuto] = "optimize",
            [CommandIds.Trace] = "trace",
            [CommandIds.Diff] = "diff",
            [CommandIds.Check] = "check",
            [CommandIds.Work] = "work",
            [CommandIds.Search] = "search",
            [CommandIds.AiRebuild] = "ai-route",
            [CommandIds.LegacyStatistics] = "sum",
            [CommandIds.Statistics] = "stat",
            [CommandIds.Settings] = "settings",
            [CommandIds.DataRefresh] = "data",
            [CommandIds.ClientLogin] = "login",
            [CommandIds.About] = "about",
            [CommandIds.Help] = "help"
        };

        private static string IconName(string command)
            => command != null && Icons.TryGetValue(command, out string icon) ? icon : "tool";

        // 所有命令共用一种前景色，靠轮廓、节点和标题区分。
        internal static Color IconColor(string icon)
        {
            _ = icon;
            return ToWpf(UiTheme.RibbonIcon);
        }

        private static Color ToWpf(System.Drawing.Color token)
            => Color.FromRgb(token.R, token.G, token.B);
    }
}
