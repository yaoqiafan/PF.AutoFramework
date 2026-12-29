using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace PF.Modules.Identity.Converter
{
    /// <summary>比例（0～1）→ 横向缩放，用于授权比例条</summary>
    [ValueConversion(typeof(double), typeof(Transform))]
    public class RatioToScaleConverter : IValueConverter
    {
        /// <summary>比例 → ScaleTransform</summary>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var scale = new ScaleTransform(value is double ratio ? ratio : 0, 1);
            scale.Freeze();
            return scale;
        }

        /// <summary>不支持反向转换</summary>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
