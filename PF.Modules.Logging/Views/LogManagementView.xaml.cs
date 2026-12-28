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

namespace PF.Modules.Logging.Views
{
    [ModuleNavigation(NavigationConstants.Views.LogManagementView, "日志查询",
       GroupName = "历史表单", GroupOrder = 4, Order = 1,
       GroupIcon = "/PF.UI.Infrastructure;component/Images/MenuGroup/7.png", // 父节点 PNG 图标
       Icon = "History")]
   
    public partial class LogManagementView : UserControl
    {
        /// <summary>初始化日志管理视图</summary>
        public LogManagementView()
        {
            // 必须在 InitializeComponent 之前监听：ViewModel 是在它里面自动绑定的
            DataContextChanged += (_, e) =>
            {
                if (e.OldValue is ViewModels.LogManagementViewModel old) old.ScrollRequested -= OnScrollRequested;
                if (e.NewValue is ViewModels.LogManagementViewModel vm) vm.ScrollRequested += OnScrollRequested;
            };
            InitializeComponent();
            // 刚进页面或正在读取时表格还没显示，等它显示出来再滚动
            LogDataGrid.IsVisibleChanged += (_, _) => ScrollToPending();
            LogDataGrid.SizeChanged += (_, _) => ScrollToPending();
        }

        private object _pendingScroll;

        private void OnScrollRequested(PF.Core.Entities.Logging.LogEntry entry)
        {
            _pendingScroll = entry;
            ScrollToPending();
        }

        private void ScrollToPending()
        {
            if (_pendingScroll == null) return;
            Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ContextIdle, () =>
            {
                if (_pendingScroll == null || !LogDataGrid.IsVisible || LogDataGrid.ActualHeight <= 0) return;
                var item = _pendingScroll;
                _pendingScroll = null;
                int index = LogDataGrid.Items.IndexOf(item);
                if (index < 0) return;

                // 先滚到后面几条再滚回来，让目标上下都留出几条，而不是贴着边
                LogDataGrid.ScrollIntoView(LogDataGrid.Items[System.Math.Min(index + 5, LogDataGrid.Items.Count - 1)]);
                LogDataGrid.UpdateLayout();
                LogDataGrid.ScrollIntoView(item);
            });
        }
    }
}
