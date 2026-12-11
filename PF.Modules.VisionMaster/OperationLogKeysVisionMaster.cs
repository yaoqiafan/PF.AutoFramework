using PF.Core.Attributes;
using System.ComponentModel;

// 目录字段用 DescriptionAttribute 自说明，不重复写 XML 注释。
#pragma warning disable CS1591

namespace PF.Modules.VisionMaster;

/// <summary>
/// PF.Modules.VisionMaster 界面的操作日志键目录。内层嵌套类名 = 页面名（挂在 View 根节点的 OperationLog.PageName 上），
/// const 字段 = Key，DescriptionAttribute = 默认描述；打了 [OperationLogCritical] 的默认记录。
/// </summary>
[OperationLogKeyCatalog]
public static class OperationLogKeysVisionMaster
{
    /// <summary>VisionMaster 调试页</summary>
    public static class VisionMasterDebugView
    {
        [Description("切换实例")]
        public const string Instance = nameof(Instance);
        [Description("启动实例"), OperationLogCritical]
        public const string Start = nameof(Start);
        [Description("重启实例"), OperationLogCritical]
        public const string Restart = nameof(Restart);
        [Description("打开实例配置")]
        public const string Settings = nameof(Settings);
        [Description("切换流程")]
        public const string Procedure = nameof(Procedure);
        [Description("刷新方案信息")]
        public const string RefreshSolution = nameof(RefreshSolution);
        [Description("打开图片")]
        public const string OpenImage = nameof(OpenImage);
        [Description("打开文件夹")]
        public const string OpenFolder = nameof(OpenFolder);
        [Description("上一张")]
        public const string Prev = nameof(Prev);
        [Description("下一张")]
        public const string Next = nameof(Next);
        [Description("执行")]
        public const string Run = nameof(Run);
        [Description("连续执行")]
        public const string RunContinuous = nameof(RunContinuous);
        [Description("停止连续执行")]
        public const string StopContinuous = nameof(StopContinuous);
    }

    /// <summary>VisionMaster 实例配置对话框</summary>
    public static class VisionMasterSettingsDialog
    {
        [Description("新增实例")]
        public const string Add = nameof(Add);
        [Description("删除实例")]
        public const string Remove = nameof(Remove);
        [Description("浏览方案文件")]
        public const string Browse = nameof(Browse);
        [Description("保存并应用"), OperationLogCritical]
        public const string Confirm = nameof(Confirm);
        [Description("取消")]
        public const string Cancel = nameof(Cancel);
    }
}
