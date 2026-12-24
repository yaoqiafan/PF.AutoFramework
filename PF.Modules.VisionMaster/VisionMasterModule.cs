using PF.Core.Constants;
using PF.Core.Enums;
using PF.Modules.VisionMaster.ViewModels;
using PF.Modules.VisionMaster.Views;
using PF.UI.Infrastructure.Navigation;
using PF.UI.Infrastructure.Operation;
using Prism.Ioc;
using Prism.Modularity;
using System.Reflection;

namespace PF.Modules.VisionMaster;

/// <summary>
/// VisionMaster 调试 Prism 模块（可选）。用到 VisionMaster 的项目在 Shell 里：
/// <c>containerRegistry.AddVisionMaster(...)</c> 注册管理服务，并在 <c>ConfigureModuleCatalog</c> 里 <c>AddModule&lt;VisionMasterModule&gt;()</c>。
/// </summary>
public class VisionMasterModule : IModule
{
    /// <summary>注册页面与对话框。</summary>
    public void RegisterTypes(IContainerRegistry containerRegistry)
    {
        containerRegistry.RegisterForNavigation<VisionMasterDebugView, VisionMasterDebugViewModel>(
            VisionMasterNavigationConstants.Views.VisionMasterDebugView);
        containerRegistry.RegisterDialog<VisionMasterSettingsDialog, VisionMasterSettingsDialogViewModel>(
            VisionMasterNavigationConstants.Dialogs.VisionMasterSettingsDialog);
    }

    /// <summary>注册菜单、操作日志键与页面权限。</summary>
    public void OnInitialized(IContainerProvider containerProvider)
    {
        var navMenuService = containerProvider.Resolve<INavigationMenuService>();
        navMenuService.RegisterAssembly(Assembly.GetExecutingAssembly());
        OperationLogKeyRegistry.RegisterAssembly(Assembly.GetExecutingAssembly());

        // 会改配置、会重启 worker：仅超级用户可用。运行中锁定的登记保留，业务项目自行放宽等级时仍然生效
        DefaultPermissions.RegisterViews(UserLevel.SuperUser, VisionMasterNavigationConstants.Views.VisionMasterDebugView);
        DefaultPermissions.RegisterProtectedViews(VisionMasterNavigationConstants.Views.VisionMasterDebugView);
    }
}
