using PF.Core.Enums;
using PF.UI.Controls;
using System;
using System.Globalization;
using System.Windows.Data;

namespace PF.Modules.Identity.Converter
{
    /// <summary>UserLevel → 头像图标种类</summary>
    public class UserLevelToIconKindConverter : IValueConverter
    {
        /// <summary>UserLevel → PackIconKind</summary>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value switch
        {
            UserLevel.Engineer      => PackIconKind.AccountWrench,
            UserLevel.Administrator => PackIconKind.ShieldAccount,
            UserLevel.SuperUser     => PackIconKind.Crown,
            _                       => PackIconKind.Account
        };

        /// <summary>不支持反向转换</summary>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}