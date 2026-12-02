using System.Collections;
using System.Windows;
using System.Windows.Controls;

namespace UNCAD.UI.Controls
{
    /// <summary>统一列表搜索筛选工具栏（Templated ContentControl）。</summary>
    public class SearchToolbar : ContentControl
    {
        static SearchToolbar()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(SearchToolbar),
                new FrameworkPropertyMetadata(typeof(SearchToolbar)));
        }

        public static readonly RoutedEvent SearchChangedEvent = EventManager.RegisterRoutedEvent(
            nameof(SearchChanged), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(SearchToolbar));

        public event RoutedEventHandler SearchChanged
        {
            add => AddHandler(SearchChangedEvent, value);
            remove => RemoveHandler(SearchChangedEvent, value);
        }

        public static readonly DependencyProperty SearchTextProperty = DependencyProperty.Register(
            nameof(SearchText), typeof(string), typeof(SearchToolbar),
            new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                OnSearchTextChanged));

        public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
            nameof(Placeholder), typeof(string), typeof(SearchToolbar), new PropertyMetadata("输入关键词筛选…"));

        public static readonly DependencyProperty CountTextProperty = DependencyProperty.Register(
            nameof(CountText), typeof(string), typeof(SearchToolbar), new PropertyMetadata(""));

        public static readonly DependencyProperty LeftContentProperty = DependencyProperty.Register(
            nameof(LeftContent), typeof(object), typeof(SearchToolbar),
            new PropertyMetadata(null, OnLeftContentChanged));

        public string SearchText
        {
            get => (string)GetValue(SearchTextProperty);
            set => SetValue(SearchTextProperty, value);
        }

        public string Placeholder
        {
            get => (string)GetValue(PlaceholderProperty);
            set => SetValue(PlaceholderProperty, value);
        }

        public string CountText
        {
            get => (string)GetValue(CountTextProperty);
            set => SetValue(CountTextProperty, value);
        }

        public object LeftContent
        {
            get => GetValue(LeftContentProperty);
            set => SetValue(LeftContentProperty, value);
        }

        private static void OnSearchTextChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var bar = (SearchToolbar)d;
            bar.RaiseEvent(new RoutedEventArgs(SearchChangedEvent, bar));
        }

        private static void OnLeftContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var bar = (SearchToolbar)d;
            if (e.OldValue != null) bar.RemoveLogicalChild(e.OldValue);
            if (e.NewValue != null) bar.AddLogicalChild(e.NewValue);
        }

        protected override IEnumerator LogicalChildren
        {
            get
            {
                if (LeftContent != null) yield return LeftContent;
                var baseChildren = base.LogicalChildren;
                while (baseChildren != null && baseChildren.MoveNext())
                    yield return baseChildren.Current;
            }
        }
    }
}
