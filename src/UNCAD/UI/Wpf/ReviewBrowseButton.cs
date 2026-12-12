using System;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace UNCAD.UI
{
    /// <summary>只负责评审按钮与宿主回调的绑定，不访问 CAD 或业务模型。</summary>
    internal static class ReviewBrowseButton
    {
        internal static void Bind(Window window, ButtonBase button, Func<bool> browse)
        {
            if (window == null) throw new ArgumentNullException(nameof(window));
            if (button == null) throw new ArgumentNullException(nameof(button));
            if (browse == null) throw new ArgumentNullException(nameof(browse));

            button.Visibility = Visibility.Visible;
            bool browsing = false;
            button.Click += (sender, args) =>
            {
                if (browsing) return;
                browsing = true;
                try
                {
                    // false 表示原评审快照不再可安全提交；按原取消路径结束。
                    if (!browse()) window.Close();
                }
                finally
                {
                    browsing = false;
                }
            };
        }
    }
}
