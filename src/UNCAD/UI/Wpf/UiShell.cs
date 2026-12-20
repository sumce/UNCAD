using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using Wpf.Ui.Appearance;
using Wpf.Ui.Markup;

namespace UNCAD.UI
{
    /// <summary>
    /// 插件内 WPF 窗体的统一主题入口（D-038）。
    ///
    /// AutoCAD 进程里的 <c>Application.Current</c> 属于 CAD 自己（Ribbon 就是
    /// WPF），WPF-UI 的主题/控件字典**只能按窗口合并**，绝不能进应用级资源，
    /// 否则等于改 CAD 的界面。所有 3.0 WPF 窗体必须在构造后调用本类。
    /// </summary>
    internal static class UiShell
    {
        /// <summary>窗口尺寸最多占工作区的比例（自适应：小屏/低分屏不被截断）。</summary>
        private const double WorkAreaCoverage = 0.92;

        /// <summary>按窗口实际可用尺寸选择紧凑版。尚未布局时使用已按工作区钳制的设计尺寸。</summary>
        internal static bool IsCompact(Window window)
        {
            double width = window.ActualWidth > 0 ? window.ActualWidth : window.Width;
            double height = window.ActualHeight > 0 ? window.ActualHeight : window.Height;
            return width < 1020 || height < 610;
        }

        /// <summary>窗口自愿启用紧凑布局。只在跨越尺寸阈值时切换，保留用户的分栏宽度和编辑状态。</summary>
        internal static void ObserveCompact(Window window, Action<bool> apply)
        {
            bool? last = null;
            void Update()
            {
                bool compact = IsCompact(window);
                if (last == compact) return;
                last = compact;
                if (window.Content is Controls.DialogFrame frame) frame.IsCompact = compact;
                apply(compact);
            }
            window.SizeChanged += (sender, args) => Update();
            Update();
        }

        private const string LightTokensUri = "/UNCAD;component/UI/Wpf/Themes/PrecisionLight.xaml";
        private const string DarkTokensUri = "/UNCAD;component/UI/Wpf/Themes/PrecisionDark.xaml";
        private const string BrandMarkResourceName = "UNCAD.Assets.unsiao-mark.png";
        private static readonly Lazy<ImageSource> CachedBrandMark = new Lazy<ImageSource>(DecodeBrandMark);

        /// <summary>加载内嵌 UNSIAO 几何标志（Assets/unsiao-mark.png），供各品牌窗体复用。</summary>
        internal static ImageSource LoadBrandMark() => CachedBrandMark.Value;

        private static ImageSource DecodeBrandMark()
        {
            try
            {
                Assembly asm = typeof(UiShell).Assembly;
                using (Stream stream = asm.GetManifestResourceStream(BrandMarkResourceName))
                {
                    if (stream == null) return null;
                    BitmapFrame frame = BitmapDecoder.Create(
                        stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                    if (frame.CanFreeze) frame.Freeze();
                    return frame;
                }
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>按窗口合并 Fluent 主题、控件样式与精密工程设计令牌；重复调用以
        /// 最新主题为准（换主题 = 移除旧 ThemesDictionary 与令牌字典再挂新的）。
        /// 合并后把窗口尺寸钳制到工作区内并居中。</summary>
        internal static void ApplyFluentTheme(Window window, ApplicationTheme theme)
        {
            if (window == null) throw new ArgumentNullException(nameof(window));
            var stale = window.Resources.MergedDictionaries
                .OfType<ThemesDictionary>().ToList();
            foreach (var dictionary in stale)
            {
                window.Resources.MergedDictionaries.Remove(dictionary);
            }
            var staleTokens = window.Resources.MergedDictionaries
                .Where(d => d.Source != null && (d.Source.OriginalString.Contains("PrecisionLight.xaml")
                    || d.Source.OriginalString.Contains("PrecisionDark.xaml")))
                .ToList();
            foreach (var dictionary in staleTokens)
            {
                window.Resources.MergedDictionaries.Remove(dictionary);
            }
            window.Resources.MergedDictionaries.Add(
                new ThemesDictionary { Theme = theme });
            if (!window.Resources.MergedDictionaries.OfType<ControlsDictionary>().Any())
            {
                window.Resources.MergedDictionaries.Add(new ControlsDictionary());
            }
            if (!window.Resources.MergedDictionaries.OfType<FluentKit>().Any())
            {
                window.Resources.MergedDictionaries.Add(new FluentKit());
            }
            window.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri(theme == ApplicationTheme.Dark ? DarkTokensUri : LightTokensUri,
                    UriKind.Relative)
            });
            AdaptWindowToWorkArea(window);
        }

        /// <summary>
        /// 生产入口：按 U1SET 保存的主题偏好解析（light 默认 / dark / system 跟随 Windows 应用模式），
        /// 再按窗口合并主题字典。所有生产窗体都走这个重载，保证主题一致（UX-001）。
        /// </summary>
        internal static void ApplyFluentTheme(Window window)
            => ApplyFluentTheme(window, UiThemePreference.ResolveConfigured());

        /// <summary>
        /// 自适应（2026-11-03）：窗口尺寸钳制到工作区 92%（下限 MinWidth/MinHeight），
        /// 未显式定位的窗口居中启动。显式设置过 Left/Top 的窗口（如记忆位置的窗）
        /// 不挪动；异常环境（无桌面会话）静默跳过。
        /// </summary>
        private static void AdaptWindowToWorkArea(Window window)
            => AdaptWindowToWorkArea(window, SystemParameters.WorkArea);

        /// <summary>
        /// 可测试的工作区适配核心（UX-011）：传入实际工作区（DIP，已扣除任务栏）。
        /// 生产环境由 <see cref="SystemParameters.WorkArea"/> 提供；测试用 1366×768 等
        /// 小屏工作区验证钳制与不截断，不依赖测试机当前分辨率。
        /// </summary>
        internal static void AdaptWindowToWorkArea(Window window, Rect workArea)
        {
            try
            {
                if (workArea.Width <= 0 || workArea.Height <= 0) return;
                double workMaxWidth = Math.Floor(workArea.Width * WorkAreaCoverage);
                double workMaxHeight = Math.Floor(workArea.Height * WorkAreaCoverage);
                // 小屏 / 高 DPI 缩放下先钳制 MinWidth/MinHeight，防止窗体超出工作区导致底部按钮被任务栏遮挡。
                if (!double.IsNaN(window.MinWidth) && window.MinWidth > workMaxWidth)
                    window.MinWidth = Math.Max(320, workMaxWidth);
                if (!double.IsNaN(window.MinHeight) && window.MinHeight > workMaxHeight)
                    window.MinHeight = Math.Max(240, workMaxHeight);
                double maxWidth = Math.Max(window.MinWidth, workMaxWidth);
                double maxHeight = Math.Max(window.MinHeight, workMaxHeight);
                // SizeToContent 交给内容定尺寸的边不要碰：显式赋 Width/Height 会把它
                // 打回 Manual，窗口从此不再随内容伸缩。
                bool sizesToWidth = window.SizeToContent == SizeToContent.Width
                    || window.SizeToContent == SizeToContent.WidthAndHeight;
                bool sizesToHeight = window.SizeToContent == SizeToContent.Height
                    || window.SizeToContent == SizeToContent.WidthAndHeight;
                if (!sizesToWidth && (double.IsNaN(window.Width) || window.Width > maxWidth))
                    window.Width = maxWidth;
                if (!sizesToHeight && (double.IsNaN(window.Height) || window.Height > maxHeight))
                    window.Height = maxHeight;
                if (window.WindowStartupLocation == WindowStartupLocation.Manual
                    && (double.IsNaN(window.Left) || double.IsNaN(window.Top)))
                {
                    window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
                }
            }
            catch (Exception)
            {
                // 无桌面/异常宿主下保持设计器尺寸即可，不做自适应。
            }
        }

        /// <summary>可编辑下拉框进入文字编辑时，焦点在模板内的输入框。让它沿用字段名称。</summary>
        internal static void NameEditablePart(ComboBox box)
        {
            box.Loaded += (_, __) =>
            {
                if (box.IsEditable && box.Template?.FindName("PART_EditableTextBox", box) is TextBox editor
                    && string.IsNullOrWhiteSpace(System.Windows.Automation.AutomationProperties.GetName(editor)))
                    System.Windows.Automation.AutomationProperties.SetName(editor,
                        System.Windows.Automation.AutomationProperties.GetName(box));
            };
        }

        /// <summary>
        /// 仅当左键双击真正落在属于该 DataGrid 的数据行内时，才把该行设为 SelectedItem 并返回 true；
        /// 点在列头（排序）、滚动条或空白区上的快速双击一律忽略，避免误确认默认高亮的首行。
        /// </summary>
        internal static bool TrySelectDoubleClickedRow(DataGrid grid, MouseButtonEventArgs e)
        {
            if (grid == null || e == null || e.ChangedButton != MouseButton.Left)
                return false;
            DataGridRow row = FindVisualAncestor<DataGridRow>(
                e.OriginalSource as DependencyObject);
            if (row == null || row.Item == null
                || row.Item == CollectionView.NewItemPlaceholder
                || ItemsControl.ItemsControlFromItemContainer(row) != grid)
            {
                return false;
            }
            if (!Equals(grid.SelectedItem, row.Item))
                grid.SelectedItem = row.Item;
            return Equals(grid.SelectedItem, row.Item);
        }

        /// <summary>
        /// 仅当左键点击真正落在 ListBoxItem 上时，才同步 SelectedItem 并返回 true，
        /// 防止点在滚动条或浮层空白边距时误触发当前默认首项的提交/跳转。
        /// </summary>
        internal static bool TrySelectClickedListBoxItem(ListBox listBox, MouseButtonEventArgs e)
        {
            if (listBox == null || e == null || e.ChangedButton != MouseButton.Left)
                return false;
            ListBoxItem container = FindVisualAncestor<ListBoxItem>(
                e.OriginalSource as DependencyObject);
            if (container == null
                || ItemsControl.ItemsControlFromItemContainer(container) != listBox)
            {
                return false;
            }
            object item = listBox.ItemContainerGenerator.ItemFromContainer(container);
            if (item == null || item == DependencyProperty.UnsetValue)
                item = container.Content;
            if (item == null) return false;
            if (!Equals(listBox.SelectedItem, item))
                listBox.SelectedItem = item;
            return Equals(listBox.SelectedItem, item);
        }

        internal static T FindVisualAncestor<T>(DependencyObject source)
            where T : DependencyObject
        {
            DependencyObject current = source;
            while (current != null)
            {
                if (current is T match) return match;
                current = current is Visual || current is Visual3D
                    ? VisualTreeHelper.GetParent(current)
                    : LogicalTreeHelper.GetParent(current);
            }
            return null;
        }
    }
}
