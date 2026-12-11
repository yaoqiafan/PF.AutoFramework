namespace PF.Modules.VisionMaster;

/// <summary>VisionMaster 调试模块的导航与对话框键。</summary>
public static class VisionMasterNavigationConstants
{
    /// <summary>视图导航键。</summary>
    public static class Views
    {
        /// <summary>VisionMaster 调试页（侧边栏「系统调试」）。</summary>
        public const string VisionMasterDebugView = nameof(VisionMasterDebugView);
    }

    /// <summary>对话框键（IDialogService）。</summary>
    public static class Dialogs
    {
        /// <summary>
        /// 实例配置编辑。DialogParameters：<c>"Settings"</c>（<c>VisionMasterSettings</c>，编辑副本）。
        /// 确认时带回 <c>"Settings"</c>（编辑后的配置），结果为 OK；由调用方调 <c>ApplySettingsAsync</c>。
        /// </summary>
        public const string VisionMasterSettingsDialog = nameof(VisionMasterSettingsDialog);
    }
}
