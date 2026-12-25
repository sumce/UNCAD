using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using UNCAD.Infra;

namespace UNCAD.UI
{
    /// <summary>
    /// 单路径原生 WPF 品牌开屏（D-038）。保留点击/按键跳过和宿主窗口时序；
    /// 使用轻量制图线框代替粒子，避免 WebView2 换手造成的闪烁。
    /// </summary>
    public sealed class StartupSplashWindow : Window
    {
        internal const int AutoCloseMilliseconds = 2400;
        internal const int ReducedMotionMilliseconds = 900;
        private readonly bool _animate;
        private readonly int _closeMilliseconds;

        private readonly DispatcherTimer _timer =
            new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
        private readonly Stopwatch _clock = new Stopwatch();
        private readonly StartupSplashCanvas _canvas = new StartupSplashCanvas();
        private readonly System.Drawing.Rectangle _screenBounds;

        internal static bool SupportsHost(string processName, bool userInteractive)
            => userInteractive
                && !string.Equals(processName, "accoreconsole",
                    StringComparison.OrdinalIgnoreCase)
                && !string.Equals(processName, "accoreconsole.exe",
                    StringComparison.OrdinalIgnoreCase);

        /// <param name="screenBounds">要覆盖的屏幕区域（像素）；空矩形覆盖主屏。</param>
        public StartupSplashWindow(System.Drawing.Rectangle screenBounds)
            : this(screenBounds, SystemParameters.ClientAreaAnimation)
        {
        }

        internal StartupSplashWindow(System.Drawing.Rectangle screenBounds, bool animate)
        {
            _animate = animate;
            _closeMilliseconds = animate ? AutoCloseMilliseconds : ReducedMotionMilliseconds;
            if (!animate)
                _canvas.ElapsedMilliseconds = StartupSplashCanvas.FinalFrameMilliseconds;
            _screenBounds = screenBounds;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = WindowStartupLocation.Manual;
            Topmost = true;
            Background = StartupSplashCanvas.Paper;
            Title = "UNCAD";

            // 内容 Grid 显式带背景画刷：整窗任意位置都可命中测试，点击跳过
            // 不依赖落点（空背景 Grid 对鼠标透明）。
            var layout = new Grid { Background = StartupSplashCanvas.Paper };
            layout.Children.Add(_canvas);
            Content = layout;

            // 点击/按键跳过：单路径原生渲染，无浏览器层中转，直达 Close。
            MouseDown += (sender, args) => Close();
            PreviewKeyDown += (sender, args) => Close();
            ContentRendered += OnShown;
            _timer.Tick += OnTick;
            Closed += OnClosedStopTimer;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            // Bootstrap 传进来的是 WinForms 像素矩形；WPF 窗口用 DIP，
            // 除以当前显示器缩放后按像素精确覆盖同一区域。
            double scaleX = 1.0, scaleY = 1.0;
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget != null)
            {
                scaleX = source.CompositionTarget.TransformToDevice.M11;
                scaleY = source.CompositionTarget.TransformToDevice.M22;
            }
            System.Drawing.Rectangle bounds = _screenBounds.IsEmpty
                ? new System.Drawing.Rectangle(0, 0,
                    (int)Math.Round(SystemParameters.PrimaryScreenWidth * scaleX),
                    (int)Math.Round(SystemParameters.PrimaryScreenHeight * scaleY))
                : _screenBounds;
            Left = bounds.X / scaleX;
            Top = bounds.Y / scaleY;
            Width = bounds.Width / scaleX;
            Height = bounds.Height / scaleY;
        }

        private void OnShown(object sender, EventArgs args)
        {
            if (_clock.IsRunning) return;
            _clock.Restart();
            if (!_animate)
                _timer.Interval = TimeSpan.FromMilliseconds(_closeMilliseconds);
            _timer.Start();
        }

        private void OnTick(object sender, EventArgs args)
        {
            int elapsed = (int)_clock.ElapsedMilliseconds;
            if (elapsed >= _closeMilliseconds)
            {
                Close();
                return;
            }
            if (!_animate) return;
            int frame = Math.Min(elapsed, StartupSplashCanvas.FinalFrameMilliseconds);
            if (_canvas.ElapsedMilliseconds != frame)
            {
                _canvas.ElapsedMilliseconds = frame;
                _canvas.InvalidateVisual();
            }
            // 定格后不再逐帧绘制，只保留自动关闭计时。
            if (frame == StartupSplashCanvas.FinalFrameMilliseconds)
                _timer.Interval = TimeSpan.FromMilliseconds(_closeMilliseconds - elapsed);
        }

        private void OnClosedStopTimer(object sender, EventArgs args)
        {
            _timer.Stop();
            _timer.Tick -= OnTick;
            _clock.Stop();
        }
    }

    /// <summary>
    /// 以 CAD 图纸为视觉语言：基准线描绘、原品牌标志揭示、版本与标语淡入。
    /// 全部内容使用固定设计坐标，统一缩放，不依赖屏幕像素或逐帧随机数据。
    /// </summary>
    public sealed class StartupSplashCanvas : FrameworkElement
    {
        private const string LogoResourceName = "UNCAD.Assets.unsiao-mark.png";
        internal const string BrandMotto = "如切如磋，如琢如磨";
        internal const int FinalFrameMilliseconds = 1500;
        internal static readonly Brush Paper = FrozenBrush(248, 250, 252);
        private static readonly Brush Ink = FrozenBrush(21, 30, 43);
        private static readonly Brush Muted = FrozenBrush(78, 94, 113);
        private static readonly Pen Guide = FrozenPen(210, 220, 231, 1);
        private static readonly Pen Accent = FrozenPen(37, 99, 162, 1.5);
        private static readonly Typeface Brand = new Typeface(
            new FontFamily(UiTheme.BrandFontFamily), FontStyles.Normal,
            FontWeights.Bold, FontStretches.Normal);
        private static readonly Typeface Regular = new Typeface(
            new FontFamily(UiTheme.BrandFontFamily), FontStyles.Normal,
            FontWeights.Normal, FontStretches.Normal);
        private readonly BitmapFrame _logo = LoadLogo();

        public int ElapsedMilliseconds { get; set; }

        internal static double SceneScale(double width, double height)
            => Math.Max(0d, Math.Min(1.6d, Math.Min(width / 720d, height / 420d)));

        internal static double Progress(int elapsed, int start, int duration)
        {
            double t = Math.Max(0d, Math.Min(1d, (elapsed - start) / (double)duration));
            return t * t * (3d - 2d * t);
        }

        protected override void OnRender(DrawingContext graphics)
        {
            base.OnRender(graphics);
            double width = ActualWidth, height = ActualHeight;
            if (width <= 0 || height <= 0) return;
            graphics.DrawRectangle(Paper, null, new Rect(0, 0, width, height));
            double scale = SceneScale(width, height);
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            graphics.PushTransform(new TranslateTransform(
                (width - 720 * scale) / 2, (height - 420 * scale) / 2));
            graphics.PushTransform(new ScaleTransform(scale, scale));
            DrawDraftingFrame(graphics);
            DrawBrand(graphics, dpi);
            DrawProductCaption(graphics, dpi);
            DrawBrandMotto(graphics, dpi);
            DrawCenteredText(graphics, "点击或按任意键跳过", Regular, 12, Muted, 378, dpi);
            graphics.Pop();
            graphics.Pop();
        }

        private void DrawDraftingFrame(DrawingContext graphics)
        {
            double p = Progress(ElapsedMilliseconds, 0, 650);
            // 只绘制少量矢量线；角标和中轴保留为极淡的图纸辅助线。
            graphics.DrawLine(Guide, new Point(360, 68), new Point(360, 103));
            graphics.DrawLine(Guide, new Point(360, 241), new Point(360, 257));
            foreach (double x in new[] { 100d, 620d })
            {
                double direction = x < 360 ? 1 : -1;
                foreach (double y in new[] { 80d, 338d })
                {
                    double vertical = y < 210 ? 1 : -1;
                    graphics.DrawLine(Guide, new Point(x, y),
                        new Point(x + direction * 24 * p, y));
                    graphics.DrawLine(Guide, new Point(x, y),
                        new Point(x, y + vertical * 24 * p));
                }
            }
            graphics.DrawLine(Guide, new Point(180, 254), new Point(540, 254));
            graphics.DrawLine(Accent, new Point(360 - 180 * p, 254),
                new Point(360 + 180 * p, 254));
            graphics.DrawLine(Accent, new Point(360 - 5, 254), new Point(360 + 5, 254));
        }

        private void DrawBrand(DrawingContext graphics, double dpi)
        {
            var word = MakeText("UNSIAO", Brand, 42, Ink, dpi);
            double logoHeight = Math.Min(112, 170d * _logo.PixelHeight / _logo.PixelWidth);
            double logoWidth = logoHeight * _logo.PixelWidth / _logo.PixelHeight;
            const double gap = 24;
            double left = (720 - logoWidth - gap - word.Width) / 2;
            var logo = new Rect(left, 163 - logoHeight / 2, logoWidth, logoHeight);
            double reveal = Progress(ElapsedMilliseconds, 180, 700);
            if (reveal > 0)
            {
                graphics.PushClip(new RectangleGeometry(new Rect(
                    logo.Left, logo.Top, logo.Width * reveal, logo.Height)));
                graphics.DrawImage(_logo, logo);
                graphics.Pop();
            }
            if (reveal > 0 && reveal < 1)
            {
                double x = logo.Left + logo.Width * reveal;
                graphics.DrawLine(Accent, new Point(x, logo.Top - 7),
                    new Point(x, logo.Bottom + 7));
            }
            double wordOpacity = Progress(ElapsedMilliseconds, 470, 580);
            if (wordOpacity > 0)
            {
                graphics.PushOpacity(wordOpacity);
                graphics.DrawText(word, new Point(logo.Right + gap + 8 * (1 - wordOpacity),
                    163 - word.Height / 2));
                graphics.Pop();
            }
        }

        private void DrawProductCaption(DrawingContext graphics, double dpi)
        {
            graphics.PushOpacity(Progress(ElapsedMilliseconds, 780, 420));
            DrawCenteredText(graphics, ProductMetadata.BuildName + " · v" + ProductMetadata.DetailedVersionText,
                Regular, 20, Ink, 274, dpi);
            graphics.Pop();
        }

        private void DrawBrandMotto(DrawingContext graphics, double dpi)
        {
            graphics.PushOpacity(Progress(ElapsedMilliseconds, 1080, 420));
            DrawCenteredText(graphics, BrandMotto, Regular, 16, Muted, 306, dpi);
            graphics.Pop();
        }

        private static void DrawCenteredText(DrawingContext graphics, string value,
            Typeface typeface, double size, Brush brush, double top, double dpi)
        {
            var text = MakeText(value, typeface, size, brush, dpi);
            graphics.DrawText(text, new Point((720 - text.Width) / 2, top));
        }

        private static FormattedText MakeText(string text, Typeface font,
            double fontSize, Brush brush, double dpi)
            => new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, font, fontSize, brush, dpi);

        private static Brush FrozenBrush(byte red, byte green, byte blue)
        {
            var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
            brush.Freeze();
            return brush;
        }

        private static Pen FrozenPen(byte red, byte green, byte blue, double thickness)
        {
            var pen = new Pen(FrozenBrush(red, green, blue), thickness);
            pen.Freeze();
            return pen;
        }

        private static BitmapFrame LoadLogo()
        {
            Assembly assembly = typeof(StartupSplashCanvas).Assembly;
            using (Stream stream = assembly.GetManifestResourceStream(LogoResourceName))
            {
                if (stream == null)
                    throw new InvalidOperationException("启动动画品牌资源不存在: " + LogoResourceName);
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None,
                    BitmapCacheOption.OnLoad).Frames[0];
                frame.Freeze();
                return frame;
            }
        }
    }
}
