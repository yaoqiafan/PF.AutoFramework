using PF.Core.Attributes;
using PF.Core.Constants;
using System.Windows.Controls;

namespace PF.Modules.Debug.Views
{
    /// <summary>资源与例程：受监控资源总览 + 例程运行观察（只观察、可中止例程）。</summary>
    [ModuleNavigation(NavigationConstants.Views.ResourceRoutineDebugView, "资源与例程", GroupName = "系统调试", Icon = "MonitorDashboard", Order = 4)]
    public partial class ResourceRoutineDebugView : UserControl
    {
        /// <summary>构造。</summary>
        public ResourceRoutineDebugView()
        {
            InitializeComponent();
        }
    }
}
