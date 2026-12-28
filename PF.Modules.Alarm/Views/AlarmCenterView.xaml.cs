using PF.Core.Attributes;
using PF.Modules.Alarm.ViewModels;
using System.ComponentModel;
using System.Windows.Controls;

namespace PF.Modules.Alarm.Views
{
    /// <summary>
    /// 报警中心视图。
    /// [ModuleNavigation] 特性使其自动挂载到左侧导航菜单的"系统监控"分组。
    /// </summary>
    [ModuleNavigation(
        NavigationConstantsAlarm.AlarmCenterView,
        "异常中心",
        groupName: "系统监控",
        GroupOrder = 80,
        Order = 10,
        Icon = "Pulse",
        GroupIcon = "/PF.UI.Infrastructure;component/Images/MenuGroup/1.png")]
    public partial class AlarmCenterView : UserControl
    {
        /// <summary>初始化报警中心视图</summary>
        public AlarmCenterView()
        {
            InitializeComponent();
        }

        /// <summary>表格只绑定了当前页，默认排序只会排这一页；改为由 ViewModel 对全部结果排序</summary>
        private void OnHistorySorting(object sender, DataGridSortingEventArgs e)
        {
            e.Handled = true;
            if (DataContext is not AlarmCenterViewModel vm) return;

            var direction = e.Column.SortDirection == ListSortDirection.Ascending
                ? ListSortDirection.Descending
                : ListSortDirection.Ascending;
            foreach (var column in ((DataGrid)sender).Columns) column.SortDirection = null;
            e.Column.SortDirection = direction;
            vm.SortHistory(e.Column.SortMemberPath, direction);
        }
    }
}
