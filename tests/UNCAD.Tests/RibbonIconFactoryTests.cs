using System.Linq;
using System.Windows.Media;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// 3.1.0.2 功能区图标统一单色（AutoCAD 原生风格浅灰 UiTheme.RibbonIcon）：
    /// 旧的“一命令一色”商务色方案（绿提交/红 PDF/橙拱桥/各档钢蓝）被用户
    /// 对照 AutoCAD 原生功能区截图否决（2026-11-15“我们的明显难看”）。
    /// 锁定：全部图标名返回同一颜色且等于 RibbonIcon 色标——任何按图标
    /// 分色的回归都会在这里被抓到。
    /// </summary>
    public sealed class RibbonIconFactoryTests
    {
        private static readonly string[] AllIconNames =
        {
            "fill", "submit", "dwg", "pdf", "layout", "merge", "settings",
            "data", "login", "about", "help", "conduit", "tray", "line3d",
            "line", "arch", "stat", "search", "excel", "tool"
        };

        [Fact]
        public void AllIcons_UseSingleUnifiedRibbonColor()
        {
            var expected = Color.FromRgb(0xD0, 0xD0, 0xCE);
            foreach (string icon in AllIconNames)
                Assert.Equal(expected, RibbonIconFactory.IconColor(icon));
        }

        [Theory]
        [InlineData(16)]
        [InlineData(32)]
        public void PrimaryToolsHaveDistinctFrozenImagesWithoutGenericFallback(int size)
        {
            var icons = RibbonCatalog.Panels.SelectMany(p => p.Items)
                .Select(i => RibbonIconFactory.Create(i.IconCommand, size)).ToArray();
            Assert.All(icons, image =>
            {
                Assert.NotNull(image);
                Assert.True(image.IsFrozen);
                Assert.NotSame(RibbonIconFactory.Create("tool", size), image);
                Assert.Equal(size, image.Width, 4);
                Assert.Equal(size, image.Height, 4);
            });
            Assert.Equal(icons.Length, icons.Distinct().Count());
        }

        [Fact]
        public void LightAndDarkBackgroundsUseSeparateSingleColorIconCaches()
        {
            ImageSource GetIcon(bool light) =>
                RibbonIconFactory.Create(Infra.CommandIds.Line, 32, light);
            Color[] Ink(ImageSource icon)
            {
                var image = Assert.IsType<DrawingImage>(icon);
                var group = Assert.IsType<DrawingGroup>(image.Drawing);
                return group.Children.OfType<GeometryDrawing>()
                    .Select(g => g.Pen?.Brush ?? g.Brush).OfType<SolidColorBrush>()
                    .Where(b => b.Color.A != 0).Select(b => b.Color).Distinct().ToArray();
            }
            var dark = GetIcon(false);
            var light = GetIcon(true);
            Assert.NotSame(dark, light);
            Assert.Same(dark, GetIcon(false));
            Assert.Same(light, GetIcon(true));
            Assert.Equal((byte)0xD0, Assert.Single(Ink(dark)).R);
            Assert.True(Assert.Single(Ink(light)).R < 128);
        }

        [Fact]
        public void IconSet_ParsesForBothRibbonSizes()
        {
            // 抽查管线：SVG 路径解析与 16/32 两个缓存尺寸都产出图像。
            Assert.NotNull(RibbonIconFactory.Create("fill", 32));
            Assert.NotNull(RibbonIconFactory.Create("submit", 16));
            Assert.NotNull(RibbonIconFactory.Create("tool", 32));
            foreach (string cmd in new[] { Infra.CommandIds.Trace, Infra.CommandIds.Diff, Infra.CommandIds.Check })
            {
                Assert.NotNull(RibbonIconFactory.Create(cmd, 16));
                Assert.NotSame(RibbonIconFactory.Create("tool", 32), RibbonIconFactory.Create(cmd, 32));
            }
            Assert.NotNull(RibbonIconFactory.Create(Infra.CommandIds.Work, 16));
            Assert.NotSame(RibbonIconFactory.Create("tool", 32), RibbonIconFactory.Create(Infra.CommandIds.Work, 32));
            Assert.NotNull(RibbonIconFactory.Create(Infra.CommandIds.Search, 16));
            Assert.NotSame(RibbonIconFactory.Create("tool", 32), RibbonIconFactory.Create(Infra.CommandIds.Search, 32));
        }
    }
}
