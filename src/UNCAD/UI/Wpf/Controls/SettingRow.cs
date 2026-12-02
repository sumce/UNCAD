using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace UNCAD.UI.Controls
{
    /// <summary>工程设置行组件（Templated ContentControl）：左栏标题/徽章/说明 + 右栏控件内容。</summary>
    public class SettingRow : ContentControl
    {
        static SettingRow()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(SettingRow),
                new FrameworkPropertyMetadata(typeof(SettingRow)));
        }

        public SettingRow()
        {
            var titleBlock = new TextBlock
            {
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            titleBlock.SetResourceReference(TextBlock.ForegroundProperty, "UncadTextPrimaryBrush");
            TitleElement = titleBlock;
            AddLogicalChild(titleBlock);
        }

        public TextBlock TitleElement { get; }

        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title), typeof(string), typeof(SettingRow),
            new PropertyMetadata("", OnTitleChanged));

        public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
            nameof(Description), typeof(string), typeof(SettingRow), new PropertyMetadata(""));

        public static readonly DependencyProperty BadgeTextProperty = DependencyProperty.Register(
            nameof(BadgeText), typeof(string), typeof(SettingRow), new PropertyMetadata(""));

        public static readonly DependencyProperty KeywordsProperty = DependencyProperty.Register(
            nameof(Keywords), typeof(string), typeof(SettingRow), new PropertyMetadata(""));

        public static readonly DependencyProperty ControlMinWidthProperty = DependencyProperty.Register(
            nameof(ControlMinWidth), typeof(double), typeof(SettingRow), new PropertyMetadata(0.0));

        public static readonly DependencyProperty ShowDividerProperty = DependencyProperty.Register(
            nameof(ShowDivider), typeof(bool), typeof(SettingRow), new PropertyMetadata(true));

        public static readonly DependencyProperty HighlightKindProperty = DependencyProperty.Register(
            nameof(HighlightKind), typeof(string), typeof(SettingRow), new PropertyMetadata(""));

        public string Title
        {
            get => (string)GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        private static void OnTitleChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((SettingRow)d).TitleElement.Text = e.NewValue as string ?? "";
        }

        protected override IEnumerator LogicalChildren
        {
            get
            {
                yield return TitleElement;
                var baseChildren = base.LogicalChildren;
                while (baseChildren != null && baseChildren.MoveNext())
                    yield return baseChildren.Current;
            }
        }

        public string Description
        {
            get => (string)GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

        public string BadgeText
        {
            get => (string)GetValue(BadgeTextProperty);
            set => SetValue(BadgeTextProperty, value);
        }

        /// <summary>供全局设置搜索匹配的附加关键词。</summary>
        public string Keywords
        {
            get => (string)GetValue(KeywordsProperty);
            set => SetValue(KeywordsProperty, value);
        }

        public double ControlMinWidth
        {
            get => (double)GetValue(ControlMinWidthProperty);
            set => SetValue(ControlMinWidthProperty, value);
        }

        public bool ShowDivider
        {
            get => (bool)GetValue(ShowDividerProperty);
            set => SetValue(ShowDividerProperty, value);
        }

        /// <summary>"" = 常态，"search" = 搜索定位高亮，"error" = 校验错误高亮。</summary>
        public string HighlightKind
        {
            get => (string)GetValue(HighlightKindProperty);
            set => SetValue(HighlightKindProperty, value);
        }
    }
}
