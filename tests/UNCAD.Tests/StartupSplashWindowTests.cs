using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UNCAD.Infra;
using UNCAD.UI;
using Xunit;

namespace UNCAD.Tests
{
    /// <summary>
    /// 验证原生开屏的宿主、生命周期、离屏首帧和通电过程。真实窗口不激活且置于屏幕外。
    /// </summary>
    [Collection("WpfUiSerial")]
    public sealed class StartupSplashWindowTests
    {
        [Theory]
        [InlineData("acad", true, true)]
        [InlineData("acad", false, false)]
        [InlineData("accoreconsole", true, false)]
        [InlineData("AcCoreConsole.exe", true, false)]
        public void StartupUi_IsLimitedToInteractiveFullAutoCad(
            string processName, bool userInteractive, bool expected)
        {
            Assert.Equal(expected,
                StartupSplashWindow.SupportsHost(processName, userInteractive));
        }

        [Fact]
        public void Splash_UsesSingleNativeAnimationAtRequestedScreenBounds()
        {
            ReviewUiTest.Run(() =>
            {
                var bounds = new Rectangle(-20000, -18000, 800, 600);
                var window = new StartupSplashWindow(bounds) { ShowActivated = false };
                window.Show();
                ReviewUiTest.Settle(window);

                Assert.Equal(WindowStyle.None, window.WindowStyle);
                Assert.Equal(ResizeMode.NoResize, window.ResizeMode);
                Assert.True(window.Topmost);
                Assert.False(window.ShowInTaskbar);

                // 覆盖区域按设备像素对齐（WPF 用 DIP，换算回像素核对）。
                var source = PresentationSource.FromVisual(window);
                double scaleX = source?.CompositionTarget?.TransformToDevice.M11 ?? 1d;
                double scaleY = source?.CompositionTarget?.TransformToDevice.M22 ?? 1d;
                Assert.True(Math.Abs(window.Left * scaleX - bounds.X) <= 1,
                    "左缘未按像素对齐");
                Assert.True(Math.Abs(window.Top * scaleY - bounds.Y) <= 1,
                    "上缘未按像素对齐");
                Assert.True(Math.Abs(window.Width * scaleX - bounds.Width) <= 1,
                    "宽度未按像素对齐");
                Assert.True(Math.Abs(window.Height * scaleY - bounds.Height) <= 1,
                    "高度未按像素对齐");

                // 3.1.0.1 单路径：原生动画是唯一渲染路径，不再挂 WebView2
                // 控件（双路径换手 = 每次启动的可见闪烁与点击跳过失效）。
                Assert.Empty(FindAll<Microsoft.Web.WebView2.Wpf.WebView2>(window));
                StartupSplashCanvas canvas = Assert.Single(
                    FindAll<StartupSplashCanvas>(window));
                Assert.NotNull(canvas);

                // 内容 Grid 带背景画刷：整窗任意位置可命中，点击跳过不依赖落点。
                var grid = Assert.IsType<Grid>(window.Content);
                Assert.NotNull(grid.Background);

                // 缩短模态占用时间；最终画面仍有停留时间。
                Assert.Equal(2400, StartupSplashWindow.AutoCloseMilliseconds);
                Assert.Equal(900, StartupSplashWindow.ReducedMotionMilliseconds);
                Assert.True(StartupSplashCanvas.FinalFrameMilliseconds <
                    StartupSplashWindow.AutoCloseMilliseconds);
                window.Close();
            });
        }

        [Fact]
        public void Splash_ClickOrKey_SkipsImmediately()
        {
            ReviewUiTest.Run(() =>
            {
                // 鼠标点击 → 立即关闭（无浏览器层中转）。
                var byMouse = OffscreenWindow(true);
                bool mouseClosed = false;
                byMouse.Closed += (s, e) => mouseClosed = true;
                byMouse.Show();
                // 首帧投递前也必须可以关闭。
                byMouse.RaiseEvent(new MouseButtonEventArgs(
                    Mouse.PrimaryDevice, 0, MouseButton.Left)
                { RoutedEvent = UIElement.MouseDownEvent });
                Assert.True(mouseClosed, "点击应立即关闭启动动画");

                // 任意按键 → 立即关闭。
                var byKey = OffscreenWindow(false);
                bool keyClosed = false;
                byKey.Closed += (s, e) => keyClosed = true;
                byKey.Show();
                ReviewUiTest.Settle(byKey);
                byKey.RaiseEvent(new KeyEventArgs(
                    Keyboard.PrimaryDevice,
                    PresentationSource.FromVisual(byKey), 0, Key.Space)
                { RoutedEvent = UIElement.PreviewKeyDownEvent });
                Assert.True(keyClosed, "按键应立即关闭启动动画");
            });
        }

        [Theory]
        [InlineData(3840, 2160, false, 3)]
        [InlineData(1920, 1080, false, 1.5)]
        [InlineData(360, 210, false, 0.28125)]
        [InlineData(210, 840, true, 0.328125)]
        [InlineData(940, 940, true, 1)]
        [InlineData(0, 420, true, 0)]
        public void Splash_SceneFitsAvailableBounds(double width, double height, bool stacked, double expected)
        {
            double scale = StartupSplashCanvas.SceneScale(width, height);
            Assert.Equal(stacked, StartupSplashCanvas.Stacked(width, height));
            Assert.Equal(expected, scale, 8);
            Assert.True((stacked ? 640 : 1280) * scale <= width + 0.001);
            Assert.True((stacked ? 940 : 720) * scale <= height + 0.001);
        }

        [Fact]
        public void Splash_TimelineClampsAndSettlesBeforeClose()
        {
            Assert.Equal(0d, StartupSplashCanvas.Progress(0, 180, 700));
            Assert.Equal(0.5d, StartupSplashCanvas.Progress(530, 180, 700), 8);
            Assert.Equal(1d, StartupSplashCanvas.Progress(880, 180, 700));
            Assert.Equal(1d, StartupSplashCanvas.Progress(5000, 180, 700));
            Assert.InRange(StartupSplashCanvas.FinalFrameMilliseconds, 1200, 1800);
        }

        [Fact]
        public void Splash_TraceStaysInItsLaneThroughoutTheSecondHalfOfTheBend()
        {
            // 超过 90° 后若误取大圆弧，线头在槽内，已绘制的弧线却会绕出槽外。
            const double radius = 106;
            for (int i = 51; i <= 75; i++)
            {
                var route = StartupSplashCanvas.Route(radius, i / 100d, out _, out _);
                Assert.InRange(route.Bounds.Bottom, radius - .1, radius + .1);
                Assert.InRange(route.Bounds.Left, -radius - .1, -radius + .1);
            }
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void Splash_AutoClosesAndStopsAtFinalFrame(bool animate)
        {
            ReviewUiTest.Run(() =>
            {
                var window = OffscreenWindow(animate);
                var canvas = Assert.Single(FindAll<StartupSplashCanvas>(window.Content as DependencyObject));
                if (!animate)
                    Assert.Equal(StartupSplashCanvas.FinalFrameMilliseconds, canvas.ElapsedMilliseconds);
                var frame = new DispatcherFrame();
                bool closed = false;
                window.Closed += (s, e) => { closed = true; frame.Continue = false; };
                var timeout = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
                timeout.Tick += (s, e) => frame.Continue = false;
                try
                {
                    window.Show();
                    timeout.Start();
                    Dispatcher.PushFrame(frame);
                    Assert.True(closed, "启动动画应自动关闭");
                    Assert.Equal(StartupSplashCanvas.FinalFrameMilliseconds, canvas.ElapsedMilliseconds);
                }
                finally
                {
                    timeout.Stop();
                    if (!closed) window.Close();
                }
            });
        }

        [Fact]
        public void Splash_ShowsBrandMottoAndVersionCaption()
        {
            ReviewUiTest.Run(() =>
            {
                var window = OffscreenWindow(false);
                try
                {
                    var canvas = Assert.Single(FindAll<StartupSplashCanvas>(window.Content as DependencyObject));
                    string name = AutomationProperties.GetName(canvas);
                    Assert.Contains(ProductMetadata.BuildName + " · v" + ProductMetadata.DetailedVersionText, name);
                    Assert.Contains("如切如磋，如琢如磨", name);
                    // 简化动效的首帧必须与普通模式的定格画面完全一致。
                    var last = new StartupSplashCanvas { ElapsedMilliseconds = int.MaxValue };
                    Assert.Equal(Pixels(last, 640, 360, 1), Pixels(canvas, 640, 360, 1));
                    string labels = RenderedText(canvas);
                    Assert.Contains(ProductMetadata.ProductName, labels);
                    Assert.Contains("v" + ProductMetadata.DetailedVersionText, labels);
                    Assert.Contains("UNSIAO", labels);
                    // 字形回退会将细空格转为普通空格，检查标语时忽略字距。
                    Assert.Contains("如切如磋，如琢如磨", string.Concat(labels.Where(c => !char.IsWhiteSpace(c))));
                    Assert.Contains("点击或按任意键跳过", labels);
                }
                finally { window.Close(); }
            });
        }

        [Theory]
        [InlineData(1280, 720, 1, false)]
        [InlineData(960, 540, 1.5, false)]
        [InlineData(360, 210, 1, false)]
        [InlineData(390, 850, 1.25, true)]
        [InlineData(210, 840, 1, true)]
        public void Splash_FirstFrameContainsWordmarkAndTracksLightUp(
            int width, int height, double dpi, bool stacked)
        {
            ReviewUiTest.Run(() =>
            {
                var canvas = new StartupSplashCanvas();
                VisualTreeHelper.SetRootDpi(canvas, new DpiScale(dpi, dpi));
                int LitArea(int ms)
                {
                    canvas.ElapsedMilliseconds = ms;
                    int[] pixels = Pixels(canvas, width, height, dpi);
                    int title = 0, traces = 0;
                    for (int i = 0; i < pixels.Length; i++)
                    {
                        int r = pixels[i] >> 16 & 255, g = pixels[i] >> 8 & 255, b = pixels[i] & 255;
                        int x = i % width, y = i / width;
                        bool inTitle = stacked ? y > height * .55 && y < height * .88 :
                            x < width * .48 && y > height * .3 && y < height * .65;
                        if (inTitle && r > 210 && g > 210 && b > 210) title++;
                        if ((stacked ? y < height * .55 : x > width / 2) &&
                            r < 165 && g > 130 && b > 155) traces++;
                    }
                    // 同时容忍各系统字体和像素取整的细微差异。
                    Assert.True(title > width * height * .002, "首帧及全程应有可读的 UNCAD 大字");
                    return traces;
                }

                int start = LitArea(0), middle = LitArea(600), last = LitArea(StartupSplashCanvas.FinalFrameMilliseconds);
                Assert.True(start < middle && middle < last, $"通电面积应渐增：{start}, {middle}, {last}");
            });
        }

        private static int[] Pixels(StartupSplashCanvas canvas, int width, int height, double dpi)
        {
            var size = new System.Windows.Size(width / dpi, height / dpi);
            canvas.Measure(size);
            canvas.Arrange(new Rect(size));
            canvas.UpdateLayout();
            var image = new RenderTargetBitmap(width, height, 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
            image.Render(canvas);
            var pixels = new int[width * height];
            image.CopyPixels(pixels, width * sizeof(int), 0);
            return pixels;
        }

        // 从实际图层读出文字，避免仅无障碍名称正确而画面漏字。
        private static string RenderedText(Visual visual)
        {
            string Text(Drawing item)
            {
                if (item is GlyphRunDrawing glyph) return string.Concat(glyph.GlyphRun.Characters);
                if (item is DrawingGroup group) return string.Concat(group.Children.Select(Text));
                return "";
            }

            string result = Text(VisualTreeHelper.GetDrawing(visual));
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(visual); i++)
                result += RenderedText((Visual)VisualTreeHelper.GetChild(visual, i));
            return result;
        }

        [Fact]
        public void Splash_HasNoWebTakeoverSwitch_Anymore()
        {
            // 锁死移除：WebView2 换手机制（环境创建/导航/接管期限/回退）不得
            // 回流——它就是 2026-11-15 报告的"每次启动闪烁一下 + 卡屏"根因。
            string source = File.ReadAllText(RepoFile(
                "src", "UNCAD", "UI", "Wpf", "StartupSplashWindow.cs"));
            Assert.DoesNotContain("CoreWebView2", source);
            Assert.DoesNotContain("EnsureCoreWebView2Async", source);
            Assert.DoesNotContain("WebTakeover", source);
            Assert.DoesNotContain("UseNativeFallback", source);
            Assert.DoesNotContain("StartupSplash.html", source);
        }

        private static string RepoFile(params string[] parts)
        {
            string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
                "..", "..", "..", "..", ".."));
            return Path.Combine(new[] { root }.Concat(parts).ToArray());
        }

        private static List<T> FindAll<T>(DependencyObject root) where T : class
        {
            var result = new List<T>();
            Visit(root, result);
            return result;
        }

        private static void Visit<T>(DependencyObject node, List<T> result) where T : class
        {
            if (node == null) return;
            if (node is T match) result.Add(match);
            int children = VisualTreeHelper.GetChildrenCount(node);
            for (int i = 0; i < children; i++)
                Visit(VisualTreeHelper.GetChild(node, i), result);
        }

        private static StartupSplashWindow OffscreenWindow(bool animate)
            => new StartupSplashWindow(new Rectangle(-20000, -18000, 400, 300), animate)
            {
                ShowActivated = false
            };
    }
}
