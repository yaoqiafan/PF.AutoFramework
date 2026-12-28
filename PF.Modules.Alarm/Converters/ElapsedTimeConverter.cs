using System;
using System.Globalization;
using System.Windows.Data;

namespace PF.Modules.Alarm.Converters
{
    /// <summary>把"触发时间 + 当前时间"转成"已持续 X"，只显示最大的两级单位</summary>
    public sealed class ElapsedTimeConverter : IMultiValueConverter
    {
        /// <inheritdoc/>
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length < 2 || values[0] is not DateTime start || values[1] is not DateTime now) return string.Empty;

            var t = now > start ? now - start : TimeSpan.Zero;
            var text = t.TotalDays >= 1 ? $"{(int)t.TotalDays} 天 {t.Hours} 小时"
                : t.TotalHours >= 1 ? $"{t.Hours} 小时 {t.Minutes} 分"
                : t.TotalMinutes >= 1 ? $"{t.Minutes} 分 {t.Seconds} 秒"
                : $"{t.Seconds} 秒";
            return $"已持续 {text}";
        }

        /// <inheritdoc/>
        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}