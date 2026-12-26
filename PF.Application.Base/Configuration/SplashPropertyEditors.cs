using PF.UI.Controls;
using PF.UI.Resources;
using PF.UI.Shared.Data;
using System.Windows;
using System.Windows.Controls.Primitives;

namespace PF.Application.Base.Configuration
{
    /// <summary>启动屏窗口样式的下拉编辑器：显示中文说明，存的仍是 <see cref="SplashWindowMode"/>。</summary>
    public class SplashWindowModePropertyEditor : PropertyEditorBase
    {
        private static readonly KeyValuePair<SplashWindowMode, string>[] Options =
        [
            new(SplashWindowMode.Auto, "自动（按系统版本选择）"),
            new(SplashWindowMode.Translucent, "半透明磨砂（Win10 工控机不建议）"),
            new(SplashWindowMode.Wallpaper, "壁纸底色（仿 Mica）"),
            new(SplashWindowMode.MaterialCard, "圆角卡片"),
            new(SplashWindowMode.SystemSolid, "纯色背景（最省资源）"),
        ];

        /// <inheritdoc/>
        public override FrameworkElement CreateElement(PropertyItem propertyItem) => new System.Windows.Controls.ComboBox
        {
            IsEnabled = !propertyItem.IsReadOnly,
            ItemsSource = Options,
            SelectedValuePath = "Key",
            DisplayMemberPath = "Value"
        };

        /// <inheritdoc/>
        public override DependencyProperty GetDependencyProperty() => Selector.SelectedValueProperty;
    }

    /// <summary>界面风格的下拉编辑器：显示中文名，存的仍是 <see cref="UIStyle"/>。</summary>
    public class UIStylePropertyEditor : PropertyEditorBase
    {
        private static readonly KeyValuePair<UIStyle, string>[] Options =
        [
            new(UIStyle.Emboss, "微浮雕"),
            new(UIStyle.Flat, "扁平"),
        ];

        /// <inheritdoc/>
        public override FrameworkElement CreateElement(PropertyItem propertyItem) => new System.Windows.Controls.ComboBox
        {
            IsEnabled = !propertyItem.IsReadOnly,
            ItemsSource = Options,
            SelectedValuePath = "Key",
            DisplayMemberPath = "Value"
        };

        /// <inheritdoc/>
        public override DependencyProperty GetDependencyProperty() => Selector.SelectedValueProperty;
    }

    /// <summary>品牌主色的下拉编辑器：列出预设颜色，存的是 <c>#RRGGBB</c>；user.config 里手填的其他颜色也会列出来。</summary>
    public class AccentColorPropertyEditor : PropertyEditorBase
    {
        private static readonly KeyValuePair<string, string>[] Presets =
        [
            new(string.Empty, "默认（绿）"),
            new("#1D6FD8", "蓝"),
            new("#4F5BD5", "靛蓝"),
            new("#7A4FC9", "紫"),
            new("#0E8BA8", "青"),
            new("#D9660A", "橙"),
            new("#4A5563", "石墨"),
        ];

        /// <inheritdoc/>
        public override FrameworkElement CreateElement(PropertyItem propertyItem)
        {
            var options = Presets.ToList();
            if (propertyItem.Value is CommonSettings { AccentColor: { Length: > 0 } current } && options.All(o => o.Key != current))
                options.Add(new(current, $"自定义（{current}）"));

            return new System.Windows.Controls.ComboBox
            {
                IsEnabled = !propertyItem.IsReadOnly,
                ItemsSource = options,
                SelectedValuePath = "Key",
                DisplayMemberPath = "Value"
            };
        }

        /// <inheritdoc/>
        public override DependencyProperty GetDependencyProperty() => Selector.SelectedValueProperty;
    }

    /// <summary>界面密度的下拉编辑器：显示中文名，存的仍是 <see cref="UIDensity"/>。</summary>
    public class UIDensityPropertyEditor : PropertyEditorBase
    {
        private static readonly KeyValuePair<UIDensity, string>[] Options =
        [
            new(UIDensity.Compact, "紧凑"),
            new(UIDensity.Standard, "标准"),
            new(UIDensity.Touch, "触摸（控件放大，适合触摸屏）"),
        ];

        /// <inheritdoc/>
        public override FrameworkElement CreateElement(PropertyItem propertyItem) => new System.Windows.Controls.ComboBox
        {
            IsEnabled = !propertyItem.IsReadOnly,
            ItemsSource = Options,
            SelectedValuePath = "Key",
            DisplayMemberPath = "Value"
        };

        /// <inheritdoc/>
        public override DependencyProperty GetDependencyProperty() => Selector.SelectedValueProperty;
    }

    /// <summary>0～1 的比例值编辑器，每次增减 0.1。</summary>
    public class RatioPropertyEditor : PropertyEditorBase
    {
        /// <inheritdoc/>
        public override FrameworkElement CreateElement(PropertyItem propertyItem) => new NumericUpDown
        {
            IsReadOnly = propertyItem.IsReadOnly,
            Minimum = 0,
            Maximum = 1,
            Increment = 0.1,
            DecimalPlaces = 2
        };

        /// <inheritdoc/>
        public override DependencyProperty GetDependencyProperty() => NumericUpDown.ValueProperty;
    }
}
