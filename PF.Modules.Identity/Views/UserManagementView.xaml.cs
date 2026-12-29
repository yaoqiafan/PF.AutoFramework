using PF.Core.Attributes;
using PF.Core.Constants;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;

namespace PF.Modules.Identity.Views
{
    [ModuleNavigation(NavigationConstants.Views.UserManagementView, "权限管理",
        GroupName = "权限管控", Order = 2,
        Icon = "AccountCogOutline",
        GroupIcon = "/PF.UI.Infrastructure;component/Images/MenuGroup/3.png",
        NavigationParameter = "UserLoginParam")]
    public partial class UserManagementView : UserControl
    {
        /// <summary>初始化用户管理视图</summary>
        public UserManagementView()
        {
            InitializeComponent();
        }
    }


    /// <summary>绑定代理，用于在 DataTemplate 中传递 DataContext</summary>
    public class BindingProxy : Freezable
    {
        /// <summary>创建实例核心</summary>
        protected override Freezable CreateInstanceCore()
        {
            return new BindingProxy();
        }

        /// <summary>获取或设置绑定的数据对象</summary>
        public object Data
        {
            get { return (object)GetValue(DataProperty); }
            set { SetValue(DataProperty, value); }
        }

        /// <summary>数据依赖属性</summary>
        public static readonly DependencyProperty DataProperty =
            DependencyProperty.Register("Data", typeof(object), typeof(BindingProxy), new UIPropertyMetadata(null));
    }
}
