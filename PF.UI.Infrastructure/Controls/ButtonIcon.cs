using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using PF.UI.Controls;

namespace PF.UI.Infrastructure.Controls
{
    /// <summary>
    /// 给按钮类控件加矢量图标的附加属性：<c>icon:ButtonIcon.Kind="Play" Content="启动"</c>。
    /// 图标颜色跟随按钮文字（含悬停、禁用），大小按按钮字号换算。只要图标时写 <c>Content=""</c>（不能省略：库的按钮模板会隐藏 null 内容）。
    /// 通过 <see cref="ContentControl.ContentTemplate"/> 实现，已自定义内容模板的控件不要再用。
    /// </summary>
    public static class ButtonIcon
    {
        private static readonly Lazy<DataTemplate> _template = new(() =>
            (DataTemplate)new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/PF.UI.Infrastructure;component/Styles/ButtonIcon.xaml")
            }["ButtonIcon.ContentTemplate"]);

        /// <summary>图标种类；null 表示不显示图标</summary>
        public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached(
            "Kind", typeof(PackIconKind?), typeof(ButtonIcon), new PropertyMetadata(null, OnKindChanged));

        /// <summary>设置图标种类</summary>
        public static void SetKind(DependencyObject element, PackIconKind? value) => element.SetValue(KindProperty, value);

        /// <summary>获取图标种类</summary>
        public static PackIconKind? GetKind(DependencyObject element) => (PackIconKind?)element.GetValue(KindProperty);

        private static void OnKindChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not ButtonBase control) return;
            if (e.NewValue != null) control.ContentTemplate = _template.Value;
            else control.ClearValue(ContentControl.ContentTemplateProperty);
        }
    }

    /// <summary>按钮字号 → 图标边长（图标自带留白，比文字略大才显得一样高）</summary>
    public sealed class ButtonIconSizeConverter : IValueConverter
    {
        /// <summary>字号换算为图标边长</summary>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value is double size ? Math.Round(size * 1.25) : 16d;

        /// <summary>不支持反向转换</summary>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}