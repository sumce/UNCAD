using System;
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

        internal static void Click(ButtonBase button)
            => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
    }
}
