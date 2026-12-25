using System;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using UNCAD.UI;

namespace UNCAD.Tests
{
    /// <summary>在测试 STA 展示离屏评审窗口，等待 WPF 完成布局后读取真实控件。</summary>
    internal static class ReviewUiTest
    {
        internal static void Run(Action test) => FillOrbitPreviewWindowTests.WpfStaRunner.Run(test);

        internal static void Show(Window window, double scale = 0)
        {
            if (scale > 0)
                UiShell.AdaptWindowToWorkArea(window, new Rect(0, 0, 1366 / scale, 728 / scale));
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -4000;
            window.Top = -3000;
            window.Show();
            Settle(window);
        }

        internal static void Settle(Window window)
        {
            window.UpdateLayout();
            window.Dispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
            window.UpdateLayout();
        }

        internal static void Capture(Window window, string name, string variable = "UNCAD_XWORK_SHOTS")
        {
            string dir = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrWhiteSpace(dir)) return;
            Directory.CreateDirectory(dir);
            Settle(window);
            var image = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth),
                (int)Math.Ceiling(window.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            image.Render(window);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = File.Create(Path.Combine(dir, name + ".png"))) encoder.Save(stream);
        }

        internal static void Click(ButtonBase button)
            => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
    }
}
