using PF.Core.Attributes;
using System.Windows.Controls;

namespace PF.Modules.VisionMaster.Views;

/// <summary>VisionMaster 调试页（工程师及以上；运行 / 初始化 / 复位期间对非超级用户锁定，权限在 VisionMasterModule 中注册）。</summary>
[ModuleNavigation(VisionMasterNavigationConstants.Views.VisionMasterDebugView, "VisionMaster 调试", GroupName = "系统调试", Icon = "EyeOutline", Order = 7)]
public partial class VisionMasterDebugView : UserControl
{
    /// <summary>构造。</summary>
    public VisionMasterDebugView()
    {
        InitializeComponent();
    }
}
