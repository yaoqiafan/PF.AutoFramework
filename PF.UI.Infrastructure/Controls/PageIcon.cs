using System.Windows;
using System.Windows.Controls;
using PF.UI.Controls;

namespace PF.UI.Infrastructure.Controls
{
    /// <summary>
    /// 页头图标：主题淡色圆角底 + 文字色图标，放在页面 / 设备标题左侧，全部页面用同一规格：
    /// <c>&lt;icon:PageIcon Kind="Lan" /&gt;</c>。只用于页头，按钮、提示条里的图标不要加底色。
    /// </summary>
    public class PageIcon : Border
    {
        private readonly PackIcon _icon;

        /// <summary>初始化页头图标</summary>
        public PageIcon()
        {
            Width = 44;
            Height = 44;
            CornerRadius = new CornerRadius(10);
            Margin = new Thickness(0, 0, 14, 0);
            VerticalAlignment = VerticalAlignment.Center;
            SetResourceReference(BackgroundProperty, "PrimaryTintBrush");

            _icon = new PackIcon
            {
                Width = 26,
                Height = 26,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            _icon.SetResourceReference(Control.ForegroundProperty, "PrimaryTextBrush");
            Child = _icon;
        }

        /// <summary>图标种类</summary>
        public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
            nameof(Kind), typeof(PackIconKind), typeof(PageIcon),
            new PropertyMetadata(default(PackIconKind), (d, e) => ((PageIcon)d)._icon.Kind = (PackIconKind)e.NewValue));

        /// <summary>图标种类</summary>
        public PackIconKind Kind
        {
            get => (PackIconKind)GetValue(KindProperty);
            set => SetValue(KindProperty, value);
        }
    }
}