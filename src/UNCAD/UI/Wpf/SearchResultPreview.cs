using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using UNCAD.Core.Search;

namespace UNCAD.UI
{
    /// <summary>虚拟列表只为可见行生成预览，长文字从命中处前十个字符开始。复制仍使用完整原值。</summary>
    internal sealed class SearchResultPreview : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (!(value is SearchHit hit) || hit.Item == null) return DependencyProperty.UnsetValue;
            var item = hit.Item;
            string text = item.Display;
            int first = Math.Max(0, hit.Start - 10);
            if (first > 0 && char.IsLowSurrogate(text[first])) first--;
            int end = hit.Start + hit.Length;
            string source = item.Field == SearchField.Layer ? item.Source : "图层 " + item.Layer + "   ·   " + item.Source;
            return new
            {
                Label = Label(item.Field),
                Prefix = (first > 0 ? "…" : "") + text.Substring(first, hit.Start - first),
                Match = text.Substring(hit.Start, hit.Length),
                Suffix = text.Substring(end, Math.Min(100, text.Length - end)),
                Detail = source,
                Id = "#" + item.Handle,
                Description = Label(item.Field) + "  " + text + Environment.NewLine + source + "  #" + item.Handle
            };
        }

        internal static string Label(SearchField field) => field switch
        {
            SearchField.Text => "文字",
            SearchField.Attribute => "块属性",
            SearchField.Cell => "表格",
            SearchField.Annotation => "标注",
            SearchField.Block => "块名",
            SearchField.Layer => "图层",
            _ => "全部类型"
        };

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
