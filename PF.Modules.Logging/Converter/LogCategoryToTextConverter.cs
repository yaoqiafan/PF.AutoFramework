using PF.Core.Constants;
using System;
using System.Globalization;
using System.Windows.Data;

namespace PF.Modules.Logging.Converter
{
    /// <summary>日志分类 → 界面显示名</summary>
    public class LogCategoryToTextConverter : IValueConverter
    {
        /// <summary>分类名 → 中文名；项目自定义的分类显示原名</summary>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => LogCategories.GetDisplayName(value as string);

        /// <summary>不支持反向转换</summary>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
