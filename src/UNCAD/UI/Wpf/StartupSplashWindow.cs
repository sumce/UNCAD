using System;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using UNCAD.Infra;

namespace UNCAD.UI
{
    /// <summary>
    /// 原生 WPF 开屏（D-038）。接管整屏点击和按键，定格后只等自动关闭。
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
            Title = ProductMetadata.ProductName;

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
            _canvas.ElapsedMilliseconds = frame;
            // 定格后不再逐帧绘制，只保留自动关闭计时。
            if (frame == StartupSplashCanvas.FinalFrameMilliseconds)
                _timer.Interval = TimeSpan.FromMilliseconds(_closeMilliseconds - elapsed);
        }

        private void OnClosedStopTimer(object sender, EventArgs args)
        {
            // 快速跳过可能先于投递中的 ContentRendered，不能在关闭后重启计时。
            ContentRendered -= OnShown;
            _timer.Stop();
            _timer.Tick -= OnTick;
            _clock.Stop();
        }
    }

    /// <summary>
    /// 静态图纸和品牌信息由 WPF 保留，计时器只重画三道 U 形母线的通电过程。
    /// 所有坐标为设计单位，横屏左右排版，窄屏上下排版。
    /// </summary>
    public sealed class StartupSplashCanvas : FrameworkElement
    {
        internal const string BrandMotto = "如切如磋，如琢如磨";
        private const int FirstTrace = -92; // 首帧外侧导线已通电，低帧率下也不从空场起步。
        private const int Stagger = 130;
        private const int TraceDuration = 1180;
        private const int Afterglow = 280;
        internal const int FinalFrameMilliseconds = FirstTrace + 2 * Stagger + TraceDuration + Afterglow;

        private const int Navy = 0x071222;
        internal static readonly Brush Paper = Paint(Navy);
        private static readonly Brush White = Paint(0xF3FBFF);
        private static readonly Brush Silver = Paint(0xABC3D7);
        private static readonly Brush Mint = Paint(0x6AFBE2);
        private static readonly Brush Light = Bloom(0x67FFF1, 165);
        private static readonly Pen Pulse = Stroke(0xF3FFFF, 2.5);
        private static readonly Pen Wire = Stroke(0x478A9D, 1);
        private static readonly Pen Axis = Stroke(0x2B536A, 1);
        private static readonly Pen Tick = Stroke(0x568DA5, 1.2);
        private static readonly Typeface Brand = new Typeface(
            new FontFamily("Bahnschrift, " + UiTheme.BrandFontFamily), FontStyles.Normal,
            FontWeights.Bold, FontStretches.Normal);
        private static readonly Typeface Mono = new Typeface("Consolas");
        private static readonly Typeface Regular = new Typeface("Microsoft YaHei UI, Segoe UI");

        // 标语和走线相距较远。分开更新，避免两者的包围框让整张图纸重绘。
        private readonly DrawingVisual _current = new DrawingVisual();
        private readonly DrawingVisual _motto = new DrawingVisual();
        private MatrixTransform _project;
        private int _elapsed;

        public StartupSplashCanvas()
        {
            ClipToBounds = true;
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            AddVisualChild(_current);
            AddVisualChild(_motto);
            AutomationProperties.SetName(this,
                ProductMetadata.BuildName + " · v" + ProductMetadata.DetailedVersionText + "  " + BrandMotto);
        }

        protected override int VisualChildrenCount => 2;

        protected override Visual GetVisualChild(int index)
            => index switch
            {
                0 => _current,
                1 => _motto,
                _ => throw new ArgumentOutOfRangeException(nameof(index))
            };

        public int ElapsedMilliseconds
        {
            get => _elapsed;
            set
            {
                int frame = Math.Max(0, Math.Min(value, FinalFrameMilliseconds));
                if (_elapsed == frame) return;
                _elapsed = frame;
                if (_project != null) DrawCurrent();
            }
        }

        internal static bool Stacked(double width, double height) => width < height * 1.15;

        internal static double SceneScale(double width, double height)
            => Math.Max(0, Stacked(width, height)
                ? Math.Min(width / 640, height / 940)
                : Math.Min(width / 1280, height / 720));

        internal static double Progress(int elapsed, int start, int duration)
        {
            double t = Math.Max(0d, Math.Min(1d, (elapsed - start) / (double)duration));
            return t * t * (3d - 2d * t);
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            // 静态字形按 PixelsPerDip 生成，只在切换 DPI 或尺寸时重新排版。
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double width = ActualWidth, height = ActualHeight;
            if (width <= 0 || height <= 0) return;
            double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
            double scale = SceneScale(width, height);
            bool stacked = Stacked(width, height);

            double cx = width / 2 + (stacked ? 0 : 266) * scale;
            double cy = height / 2 + (stacked ? -156 : 15) * scale;
            dc.DrawRectangle(new RadialGradientBrush(Rgb(0x103C52), Rgb(Navy))
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = new Point(cx, cy), GradientOrigin = new Point(cx, cy),
                RadiusX = 670 * scale, RadiusY = 620 * scale
            }, null, new Rect(0, 0, width, height));
            _project = new MatrixTransform(scale, -.3 * scale, -.28 * scale, scale, cx, cy);
            _project.Freeze();
            dc.PushTransform(_project);
            DrawDraft(dc, dpi);
            DrawTray(dc);
            dc.Pop();

            DrawBrand(dc, width / 2 - (stacked ? 210 : 496) * scale,
                height / 2 + (stacked ? 286 : 0) * scale, scale, dpi);
            DrawSignature(dc, width, height, scale, dpi);
            DrawCurrent();
        }

        private void DrawBrand(DrawingContext dc, double x, double y, double scale, double dpi)
        {
            var origin = new MatrixTransform(scale, 0, 0, scale, x, y);
            dc.PushTransform(origin);
            string version = "v" + ProductMetadata.DetailedVersionText;
            if (ProductMetadata.IsDevelopment)
                version = ProductMetadata.BuildName + "  " + version;
            dc.DrawLine(Stroke(0x67EFD7, 2), new Point(2, -98), new Point(45, -98));
            // 小屏保留可读字号，上限限制在字标宽度内，测试版还要为日期留空。
            double versionSize = ProductMetadata.IsDevelopment ? 18 : Math.Min(36, Math.Max(19, 12 / scale));
            Text(dc, version, Mono, versionSize, Mint, 60, -98, dpi);
            Text(dc, ProductMetadata.ProductName, Brand, 126, White, -8, -3, dpi, 5);
            dc.Pop();
            _motto.Transform = origin;
            using (DrawingContext words = _motto.RenderOpen())
                Text(words, string.Join("\u2009", BrandMotto.ToCharArray()), Regular,
                    Math.Min(38, Math.Max(22, 13 / scale)), Silver, 1, 87, dpi);
        }

        private static void DrawSignature(DrawingContext dc, double width, double height, double scale, double dpi)
        {
            double unit = Math.Min(Math.Max(.8, scale), Math.Min(width / 240, height / 315));
            double margin = Math.Min(60 * unit, Math.Min(width, height) * .08);
            dc.PushTransform(new MatrixTransform(unit, 0, 0, unit, margin, margin));
            ImageSource mark = UiShell.LoadBrandMark();
            if (mark != null)
            {
                dc.PushOpacityMask(new ImageBrush(mark));
                dc.DrawRectangle(White, null, new Rect(0, -14, 34, 34 * mark.Height / mark.Width));
                dc.Pop();
            }
            Text(dc, "UNSIAO", Brand, 20, White, 45, 0, dpi, 2);
            dc.Pop();
            dc.PushTransform(new MatrixTransform(unit, 0, 0, unit, width - margin, height - Math.Min(margin, scale * 50)));
            Text(dc, "点击或按任意键跳过", Regular, 15, Silver, -135, 0, dpi);
            dc.Pop();
        }

        private static void DrawDraft(DrawingContext dc, double dpi)
        {
            var grid = new RadialGradientBrush(Rgb(0x34657A), Rgb(0x34657A, 0))
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = new Point(), GradientOrigin = new Point(),
                RadiusX = 424, RadiusY = 408
            };
            var fine = new Pen(grid, .75);
            for (int i = -400; i <= 400; i += 50)
            {
                dc.DrawLine(fine, new Point(-440, i), new Point(440, i));
                dc.DrawLine(fine, new Point(i, -440), new Point(i, 440));
            }
            dc.DrawEllipse(null, Axis, new Point(), 188, 188);
            dc.DrawLine(Axis, new Point(-235, 0), new Point(230, 0));
            dc.DrawLine(Axis, new Point(0, -260), new Point(0, 260));
            dc.DrawLine(Tick, new Point(-10, 0), new Point(10, 0));
            dc.DrawLine(Tick, new Point(0, -10), new Point(0, 10));
            for (int angle = 0; angle <= 180; angle += 3)
            {
                double a = angle * Math.PI / 180;
                var v = new Vector(Math.Cos(a), Math.Sin(a));
                dc.DrawLine(angle % 15 == 0 ? Tick : Axis, (Point)(v * 188),
                    (Point)(v * (angle % 15 == 0 ? 199 : 193)));
            }
            foreach (int x in new[] { -150, 150 })
            {
                dc.DrawLine(Axis, new Point(x, -210), new Point(x, 255));
                dc.DrawLine(Tick, new Point(x - 6, 246), new Point(x + 6, 234));
            }
            dc.DrawLine(Tick, new Point(-168, 240), new Point(-24, 240));
            dc.DrawLine(Tick, new Point(24, 240), new Point(168, 240));
            Text(dc, "300", Mono, 17, Silver, -14, 240, dpi);
        }

        private const int Stem = 182;
        private const int MidRadius = 106;
        private const int Pitch = 31;
        private static readonly Pen[] Lanes =
        {
            Ribbon(0x2453CC, 0x00AFFE, 0x72EEFF),
            Ribbon(0x00AFD8, 0x06DBCE, 0x82FFCB),
            Ribbon(0x18DFBE, 0xA3FFD7, 0xE7FFF5)
        };

        private static Pen Ribbon(int bottom, int middle, int top, double width = 26)
        {
            var brush = new LinearGradientBrush(Rgb(bottom), Rgb(top),
                new Point(-115, 135), new Point(110, -182)) { MappingMode = BrushMappingMode.Absolute };
            brush.GradientStops.Add(new GradientStop(Rgb(middle), .39));
            brush.GradientStops.Add(new GradientStop(Rgb(top), .57));
            brush.GradientStops.Add(new GradientStop(Rgb(middle), .69));
            var pen = new Pen(brush, width);
            pen.Freeze();
            return pen;
        }

        private static void DrawTray(DrawingContext dc)
        {
            // 背面、侧边和夹层都沿同一条半圆路径平移，不在每帧重建。
            var spine = Route(MidRadius, 1, out _, out _);
            var side = new LinearGradientBrush(Rgb(0x0A2039), Rgb(0x193350), 75);
            side.GradientStops.Add(new GradientStop(Rgb(0x126576), .58));
            side.GradientStops.Add(new GradientStop(Rgb(0x0A2039), .87));
            var edge = new Pen(Wire.Brush, 92);
            var body = new Pen(side, 90);
            for (int i = 4; i >= 0; i--)
            {
                dc.PushTransform(new TranslateTransform(-12 * i, -10 * i));
                dc.DrawGeometry(null, edge, spine);
                dc.DrawGeometry(null, i == 0 ? Stroke(0x091827, 90) : body, spine);
                dc.Pop();
            }
            // 点亮的色带比底槽略宽，完整盖住底槽的抗锯齿边缘。
            var channel = Ribbon(0x0D2943, 0x12516A, 0x236378, 21);
            for (int i = 0; i < Lanes.Length; i++)
            {
                int radius = MidRadius + (1 - i) * Pitch;
                var route = Route(radius, 1, out _, out _);
                dc.DrawGeometry(null, new Pen(Lanes[i].Brush, 23), route);
                dc.DrawGeometry(null, channel, route);
                DrawPort(dc, -radius);
                DrawPort(dc, radius);
            }
        }

        private static void DrawPort(DrawingContext dc, int x)
        {
            dc.PushTransform(new MatrixTransform(1, 0, 1.2, 1, x, -Stem));
            var top = new LinearGradientBrush(Rgb(0x8BBFCD), Rgb(0x184066), 90);
            top.GradientStops.Add(new GradientStop(Rgb(0x25647C), .3));
            top.GradientStops.Add(new GradientStop(Rgb(0x50A0AB), .95));
            dc.DrawRectangle(top, Wire, new Rect(-14, -40, 28, 40));
            dc.DrawRectangle(Paint(0x0B283F), null, new Rect(-12, -28, 24, 3));
            dc.DrawRectangle(Paint(0x0B283F), null, new Rect(-12, -21, 24, 3));
            dc.DrawRectangle(Paint(0xB2EAEB), null, new Rect(-14, -3, 28, 3));
            dc.Pop();
        }

        private void DrawCurrent()
        {
            using (DrawingContext dc = _current.RenderOpen())
            {
                dc.PushTransform(_project);
                for (int i = 0; i < Lanes.Length; i++)
                {
                    int start = FirstTrace + i * Stagger;
                    double p = Progress(_elapsed, start, TraceDuration);
                    if (p <= 0) continue;
                    var path = Route(MidRadius + (1 - i) * Pitch, p, out Point end, out Vector normal);
                    dc.DrawGeometry(null, Lanes[i], path);
                    double intensity = Progress(_elapsed, start, 110)
                        - Progress(_elapsed, start + TraceDuration, Afterglow);
                    if (intensity == 0) continue;
                    if (intensity < 1) dc.PushOpacity(intensity);
                    dc.DrawEllipse(Light, null, end, 54, 54);
                    dc.DrawLine(Pulse, end - normal, end + normal);
                    if (intensity < 1) dc.Pop();
                }
                dc.Pop();
            }
            double fade = Progress(_elapsed, 540, 700);
            _motto.Opacity = fade;
            _motto.Offset = new Vector(0, 12 * (1 - fade) * _project.Matrix.M11);
        }

        // 以展开长度推进，入弯与出弯保持相同线速度。弯段最多 180°，始终取小圆弧。
        internal static StreamGeometry Route(double r, double progress, out Point end, out Vector normal)
        {
            double distance = progress * (2 * Stem + Math.PI * r);
            double angle = Math.Max(0, Math.Min(Math.PI, (distance - Stem) / r));
            normal = new Vector(Math.Cos(angle), -Math.Sin(angle)) * 13;
            var path = new StreamGeometry();
            using (StreamGeometryContext pen = path.Open())
            {
                pen.BeginFigure(new Point(-r, -Stem), false, false);
                end = new Point(-r, Math.Min(0, distance - Stem));
                pen.LineTo(end, true, false);
                if (distance > Stem)
                {
                    end = new Point(-r * Math.Cos(angle), r * Math.Sin(angle));
                    pen.ArcTo(end, new Size(r, r), 0, false, SweepDirection.Counterclockwise, true, true);
                }
                if (distance > Stem + Math.PI * r)
                {
                    end = new Point(r, Stem + Math.PI * r - distance);
                    pen.LineTo(end, true, false);
                }
            }
            path.Freeze();
            return path;
        }

        private static void Text(DrawingContext dc, string value, Typeface typeface, double size,
            Brush color, double x, double y, double dpi, double tracking = 0)
        {
            double Draw(string part)
            {
                var text = new FormattedText(part, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    typeface, size, color, dpi);
                dc.DrawText(text, new Point(x, y - text.Height / 2));
                return text.Width;
            }
            if (tracking == 0) Draw(value);
            else foreach (char letter in value) x += Draw(letter.ToString()) + tracking;
        }

        private static Color Rgb(int value, byte alpha = 255)
            => Color.FromArgb(alpha, (byte)(value >> 16), (byte)(value >> 8), (byte)value);

        private static Brush Paint(int color)
        {
            var paint = new SolidColorBrush(Rgb(color));
            paint.Freeze();
            return paint;
        }

        private static Brush Bloom(int color, byte alpha)
        {
            var brush = new RadialGradientBrush(Rgb(color, alpha), Rgb(color, 0));
            brush.Freeze();
            return brush;
        }

        private static Pen Stroke(int color, double thickness)
        {
            var pen = new Pen(Paint(color), thickness);
            pen.Freeze();
            return pen;
        }
    }
}
