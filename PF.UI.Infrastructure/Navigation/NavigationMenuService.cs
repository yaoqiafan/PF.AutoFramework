using PF.Core.Attributes;
using PF.Core.Interfaces.Configuration;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;

namespace PF.UI.Infrastructure.Navigation
{
    /// <summary>
    /// INavigationMenuService 服务
    /// </summary>
    public class NavigationMenuService : INavigationMenuService
    {
        /// <summary>
        /// 初始化实例
        /// </summary>
        public ObservableCollection<NavigationItem> MenuItems { get; } = new ObservableCollection<NavigationItem>();

        /// <summary>
        /// 注册Assembly
        /// </summary>
        public void RegisterAssembly(Assembly assembly)
        {
            Type[] types;
            try { types = assembly.GetTypes(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.Where(t => t != null).ToArray(); }

            var viewTypes = types.Where(t => t.IsDefined(typeof(ModuleNavigationAttribute), false));

            foreach (var type in viewTypes)
            {
                var attributes = type.GetCustomAttributes<ModuleNavigationAttribute>();

                foreach (var attr in attributes)
                {
                    var groupName = string.IsNullOrEmpty(attr.GroupName) ? "默认分组" : attr.GroupName;

                    var group = MenuItems.FirstOrDefault(m => m.Title == groupName);
                    if (group == null)
                    {
                        group = new NavigationItem
                        {
                            Title = groupName,
                            Order = attr.GroupOrder,
                            Icon = NormalizeIcon(attr.GroupIcon)
                        };
                        MenuItems.Add(group);
                    }
                    else
                    {
                        if (attr.GroupOrder < group.Order)
                            group.Order = attr.GroupOrder;

                        if (string.IsNullOrEmpty(group.Icon) && !string.IsNullOrEmpty(attr.GroupIcon))
                            group.Icon = NormalizeIcon(attr.GroupIcon);
                    }

                    group.Children.Add(new NavigationItem
                    {
                        Title = attr.Title,
                        ViewName = attr.ViewName,
                        Icon = NormalizeIcon(attr.Icon),
                        NavigationParameter = attr.NavigationParameter,
                        Order = attr.Order 
                    });
                }
            }

            SortMenu();
        }

        private const string LegacyMenuIconPrefix = "/PF.UI.Resources;component/Images/PNG/";
        private const string MenuIconPrefix = "/PF.UI.Infrastructure;component/Images/MenuGroup/";

        /// <summary>
        /// 转换旧的菜单图标地址：PF.UI.Resources 3.0.0 起不再自带 1.png～11.png，图片移到本程序集。
        /// 业务项目里写的旧地址在这里换成新地址，不用改代码（图片不存在时主窗口加载图标会抛异常）。
        /// </summary>
        private static string NormalizeIcon(string icon)
        {
            if (string.IsNullOrEmpty(icon)) return icon;

            var index = icon.IndexOf(LegacyMenuIconPrefix, StringComparison.OrdinalIgnoreCase);
            if (index < 0) return icon;

            var fileName = icon.Substring(index + LegacyMenuIconPrefix.Length);
            return int.TryParse(System.IO.Path.GetFileNameWithoutExtension(fileName), out var number) && number is >= 1 and <= 11
                ? MenuIconPrefix + fileName
                : icon;
        }

        private void SortMenu()
        {
            var sortedGroups = MenuItems.OrderBy(m => m.Order).ToList();
            MenuItems.Clear();
            foreach (var group in sortedGroups)
            {
                if (group.Children.Any())
                {
                    var sortedChildren = group.Children.OrderBy(c => c.Order).ToList();
                    group.Children.Clear();
                    foreach (var child in sortedChildren) group.Children.Add(child);
                }
                MenuItems.Add(group);
            }
        }
    }
}