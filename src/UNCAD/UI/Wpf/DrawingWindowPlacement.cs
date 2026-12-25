using System;
using System.Windows;

namespace UNCAD.UI
{
    internal static class DrawingWindowPlacement
    {
        // 贴近绘图区右侧打开，允许用户自由移动。小屏幕沿用 UiShell 的工作区限制。
        internal static void Place(this Window window, double left, double top, double width, double height)
        {
            if (width < window.Width + 12 || height < window.MinHeight) return;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = left + width - window.Width - 12;
            window.Height = Math.Max(window.MinHeight, Math.Min(window.Height, height - 24));
            window.Top = top + Math.Max(0, (height - window.Height) / 2);
        }

        internal static double UncoveredCenter(this Window window, double left, double width)
        {
            if (width <= 0 || double.IsNaN(window.Left) || window.WindowState == WindowState.Minimized) return 0.5;
            double start = Math.Max(0, (window.Left - left) / width);
            double end = Math.Min(1, (window.Left + window.ActualWidth - left) / width);
            if (start >= end) return 0.5;
            return start >= 1 - end ? start / 2 : end + (1 - end) / 2;
        }
    }
}
