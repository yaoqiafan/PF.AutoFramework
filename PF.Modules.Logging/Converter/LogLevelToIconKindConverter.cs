using PF.Core.Enums;
using PF.UI.Controls;
using System;
using System.Globalization;
using System.Windows.Data;

namespace PF.Modules.Logging.Converter
{
    /// <summary>日志级别 → 图标种类（空值 = 全部）</summary>
    public class LogLevelToIconKindConverter : IValueConverter
    {
        /// <summary>LogLevel → PackIconKind</summary>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
        {
            LogLevel.Debug   => PackIconKind.Bug,
            LogLevel.Info    => PackIconKind.InformationOutline,
            LogLevel.Success => PackIconKind.CheckCircleOutline,
            LogLevel.Warn    => PackIconKind.AlertOutline,
            LogLevel.Error   => PackIconKind.CloseCircleOutline,
            LogLevel.Fatal   => PackIconKind.SkullOutline,
            _                => PackIconKind.FormatListBulleted
        };

        /// <summary>不支持反向转换</summary>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}