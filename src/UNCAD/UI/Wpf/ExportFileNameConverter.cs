using System;
using System.Globalization;
using System.IO;
using System.Windows.Data;

namespace UNCAD.UI
{
    /// <summary>小屏先看文件名，悬停、搜索、复制与目录定位仍用完整路径。</summary>
    public sealed class ExportFileNameConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => Path.GetFileName(value as string ?? "");

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => Binding.DoNothing;
    }
}
