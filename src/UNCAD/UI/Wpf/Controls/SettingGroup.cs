using System.Collections;
using System.Windows;
using Wpf.Ui.Controls;

namespace UNCAD.UI.Controls
{
    /// <summary>设置分组卡片组件（继承 Wpf.Ui Card，保留逻辑树 Card/Action 查找契约）。</summary>
    public class SettingGroup : Card
    {
        static SettingGroup()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(SettingGroup),
                new FrameworkPropertyMetadata(typeof(SettingGroup)));
        }

        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title), typeof(string), typeof(SettingGroup), new PropertyMetadata(""));

        public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
            nameof(Subtitle), typeof(string), typeof(SettingGroup), new PropertyMetadata(""));

        public static readonly DependencyProperty SymbolProperty = DependencyProperty.Register(
            nameof(Symbol), typeof(SymbolRegular), typeof(SettingGroup),
            new PropertyMetadata(SymbolRegular.Settings24));

        public static readonly DependencyProperty CardStyleProperty = DependencyProperty.Register(
            nameof(CardStyle), typeof(Style), typeof(SettingGroup), new PropertyMetadata(null));

        public static readonly DependencyProperty HeaderActionsProperty = DependencyProperty.Register(
            nameof(HeaderActions), typeof(object), typeof(SettingGroup),
            new PropertyMetadata(null, OnHeaderActionsChanged));

        public string Title
        {
            get => (string)GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        public string Subtitle
        {
            get => (string)GetValue(SubtitleProperty);
            set => SetValue(SubtitleProperty, value);
        }

        public SymbolRegular Symbol
        {
            get => (SymbolRegular)GetValue(SymbolProperty);
            set => SetValue(SymbolProperty, value);
        }

        public Style CardStyle
        {
            get => (Style)GetValue(CardStyleProperty);
            set => SetValue(CardStyleProperty, value);
        }

        public object HeaderActions
        {
            get => GetValue(HeaderActionsProperty);
            set => SetValue(HeaderActionsProperty, value);
        }

        private static void OnHeaderActionsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var group = (SettingGroup)d;
            if (e.OldValue != null)
                group.RemoveLogicalChild(e.OldValue);
            if (e.NewValue != null)
                group.AddLogicalChild(e.NewValue);
        }

        protected override IEnumerator LogicalChildren
        {
            get
            {
                var baseChildren = base.LogicalChildren;
                while (baseChildren != null && baseChildren.MoveNext())
                    yield return baseChildren.Current;
                if (HeaderActions != null)
                    yield return HeaderActions;
            }
        }
    }
}
