using System.Windows;
using System.Windows.Controls;

namespace UNCAD.UI.Controls
{
    /// <summary>
    /// UNCAD 统一工程窗体骨架（Templated ContentControl）：
    /// TitleBar + 带命令徽章的 Header + 主工作区（Content）+ 固定 Footer 操作条。
    /// 作为 ContentControl 实现，不创建独立 XAML NameScope，宿主窗口内控件 x:Name 直接归属宿主。
    /// </summary>
    public class DialogFrame : ContentControl
    {
        static DialogFrame()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(DialogFrame),
                new FrameworkPropertyMetadata(typeof(DialogFrame)));
        }

        public static readonly DependencyProperty TitleBarTitleProperty = DependencyProperty.Register(
            nameof(TitleBarTitle), typeof(string), typeof(DialogFrame), new PropertyMetadata(""));

        public static readonly DependencyProperty CommandTagProperty = DependencyProperty.Register(
            nameof(CommandTag), typeof(string), typeof(DialogFrame), new PropertyMetadata(""));

        public static readonly DependencyProperty HeadingProperty = DependencyProperty.Register(
            nameof(Heading), typeof(string), typeof(DialogFrame), new PropertyMetadata(""));

        public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
            nameof(Subtitle), typeof(string), typeof(DialogFrame), new PropertyMetadata(""));

        public static readonly DependencyProperty HeaderSubContentProperty = DependencyProperty.Register(
            nameof(HeaderSubContent), typeof(object), typeof(DialogFrame), new PropertyMetadata(null));

        public static readonly DependencyProperty HeaderExtraProperty = DependencyProperty.Register(
            nameof(HeaderExtra), typeof(object), typeof(DialogFrame), new PropertyMetadata(null));

        public static readonly DependencyProperty BodyMarginProperty = DependencyProperty.Register(
            nameof(BodyMargin), typeof(Thickness), typeof(DialogFrame),
            new PropertyMetadata(new Thickness(24, 14, 24, 12)));

        public static readonly DependencyProperty FooterBannerProperty = DependencyProperty.Register(
            nameof(FooterBanner), typeof(object), typeof(DialogFrame), new PropertyMetadata(null));

        public static readonly DependencyProperty FooterLeftProperty = DependencyProperty.Register(
            nameof(FooterLeft), typeof(object), typeof(DialogFrame), new PropertyMetadata(null));

        public static readonly DependencyProperty FooterActionsProperty = DependencyProperty.Register(
            nameof(FooterActions), typeof(object), typeof(DialogFrame), new PropertyMetadata(null));

        public static readonly DependencyProperty ShowMaximizeProperty = DependencyProperty.Register(
            nameof(ShowMaximize), typeof(bool), typeof(DialogFrame), new PropertyMetadata(true));

        public static readonly DependencyProperty ShowMinimizeProperty = DependencyProperty.Register(
            nameof(ShowMinimize), typeof(bool), typeof(DialogFrame), new PropertyMetadata(true));

        public static readonly DependencyProperty ShowFooterProperty = DependencyProperty.Register(
            nameof(ShowFooter), typeof(bool), typeof(DialogFrame), new PropertyMetadata(true));

        /// <summary>只压缩已适配窗口的装饰间距，正文、告警和操作区仍由各窗口管理。</summary>
        public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(
            nameof(IsCompact), typeof(bool), typeof(DialogFrame), new PropertyMetadata(false));

        public bool IsCompact
        {
            get => (bool)GetValue(IsCompactProperty);
            set => SetValue(IsCompactProperty, value);
        }

        public string TitleBarTitle
        {
            get => (string)GetValue(TitleBarTitleProperty);
            set => SetValue(TitleBarTitleProperty, value);
        }

        public string CommandTag
        {
            get => (string)GetValue(CommandTagProperty);
            set => SetValue(CommandTagProperty, value);
        }

        public string Heading
        {
            get => (string)GetValue(HeadingProperty);
            set => SetValue(HeadingProperty, value);
        }

        public string Subtitle
        {
            get => (string)GetValue(SubtitleProperty);
            set => SetValue(SubtitleProperty, value);
        }

        public object HeaderSubContent
        {
            get => GetValue(HeaderSubContentProperty);
            set => SetValue(HeaderSubContentProperty, value);
        }

        public object HeaderExtra
        {
            get => GetValue(HeaderExtraProperty);
            set => SetValue(HeaderExtraProperty, value);
        }

        public Thickness BodyMargin
        {
            get => (Thickness)GetValue(BodyMarginProperty);
            set => SetValue(BodyMarginProperty, value);
        }

        public object FooterBanner
        {
            get => GetValue(FooterBannerProperty);
            set => SetValue(FooterBannerProperty, value);
        }

        public object FooterLeft
        {
            get => GetValue(FooterLeftProperty);
            set => SetValue(FooterLeftProperty, value);
        }

        public object FooterActions
        {
            get => GetValue(FooterActionsProperty);
            set => SetValue(FooterActionsProperty, value);
        }

        public bool ShowMaximize
        {
            get => (bool)GetValue(ShowMaximizeProperty);
            set => SetValue(ShowMaximizeProperty, value);
        }

        public bool ShowMinimize
        {
            get => (bool)GetValue(ShowMinimizeProperty);
            set => SetValue(ShowMinimizeProperty, value);
        }

        public bool ShowFooter
        {
            get => (bool)GetValue(ShowFooterProperty);
            set => SetValue(ShowFooterProperty, value);
        }
    }
}
