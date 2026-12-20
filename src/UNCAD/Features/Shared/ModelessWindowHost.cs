using System.Windows;

namespace UNCAD.Features.Shared
{
    /// <summary>AutoCAD 拥有非模态窗口；不使用 ShowDialog 或嵌套 DispatcherFrame。</summary>
    internal static class ModelessWindowHost
    {
        internal static void Show(Window window)
        {
            Autodesk.AutoCAD.ApplicationServices.Application.ShowModelessWindow(window);
        }
    }
}
