using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;

namespace UNCAD.UI.Controls
{
    /// <summary>统一空状态引导面板（Templated Control）。</summary>
    public class EmptyStatePanel : Control
    {
        static EmptyStatePanel()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(EmptyStatePanel),
                new FrameworkPropertyMetadata(typeof(EmptyStatePanel)));
        }

        public static readonly DependencyProperty SymbolProperty = DependencyProperty.Register(
            nameof(Symbol), typeof(SymbolRegular), typeof(EmptyStatePanel),
            new PropertyMetadata(SymbolRegular.DocumentSearch24));

        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title), typeof(string), typeof(EmptyStatePanel), new PropertyMetadata(""));

        public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
            nameof(Description), typeof(string), typeof(EmptyStatePanel), new PropertyMetadata(""));

        public SymbolRegular Symbol
        {
            get => (SymbolRegular)GetValue(SymbolProperty);
            set => SetValue(SymbolProperty, value);
        }

        public string Title
        {
            get => (string)GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        public string Description
        {
            get => (string)GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }
    }
}
