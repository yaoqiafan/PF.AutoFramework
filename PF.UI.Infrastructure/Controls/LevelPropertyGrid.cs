using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using PF.Core.Attributes;
using PF.Core.Enums;
using PF.UI.Controls;

namespace PF.UI.Infrastructure.Controls
{
    /// <summary>
    /// 按用户等级筛选的属性面板：标了 <see cref="RequiredLevelAttribute"/> 且高于 <see cref="ViewLevel"/> 的属性不显示，
    /// 搜索和排序也找不到。等级变化时立即重新筛选。外观与 PropertyGrid 相同。
    /// </summary>
    public class LevelPropertyGrid : PropertyGrid
    {
        private ItemsControl? _items;

        /// <summary>初始化，沿用 PropertyGrid 的样式</summary>
        public LevelPropertyGrid() => SetResourceReference(StyleProperty, typeof(PropertyGrid));

        /// <summary>ViewLevel 依赖属性</summary>
        public static readonly DependencyProperty ViewLevelProperty = DependencyProperty.Register(
            nameof(ViewLevel), typeof(UserLevel), typeof(LevelPropertyGrid),
            new PropertyMetadata(UserLevel.Null, (d, _) => ((LevelPropertyGrid)d).ApplyFilter()));

        /// <summary>当前用户等级；没绑定时按最低等级处理，受限的属性都不显示</summary>
        public UserLevel ViewLevel
        {
            get => (UserLevel)GetValue(ViewLevelProperty);
            set => SetValue(ViewLevelProperty, value);
        }

        /// <inheritdoc/>
        public override void OnApplyTemplate()
        {
            base.OnApplyTemplate();
            _items = GetTemplateChild("PART_ItemsControl") as ItemsControl;
            ApplyFilter();
        }

        /// <inheritdoc/>
        protected override void OnSelectedObjectChanged(object oldValue, object newValue)
        {
            base.OnSelectedObjectChanged(oldValue, newValue);
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            if (_items?.ItemsSource is not ICollectionView view || SelectedObject is not { } target) return;

            var type = target.GetType();
            var level = ViewLevel;
            view.Filter = o => o is not PropertyItem item || IsVisibleFor(type.GetProperty(item.PropertyName), level);
        }

        private static bool IsVisibleFor(PropertyInfo? property, UserLevel level)
        {
            if (property == null) return true;
            if (property.GetCustomAttribute<BrowsableAttribute>() is { Browsable: false }) return false;
            return property.GetCustomAttribute<RequiredLevelAttribute>() is not { } required || level >= required.Level;
        }
    }
}
