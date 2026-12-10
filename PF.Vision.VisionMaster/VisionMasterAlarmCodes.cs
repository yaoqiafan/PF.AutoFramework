using PF.Core.Attributes;
using PF.Core.Enums;

namespace PF.Vision.VisionMaster;

/// <summary>
/// VisionMaster 方案实例的报警码（VM_*，编号 492xx）。
/// <para>实例要被模组 <c>RegisterResource</c> 或在 <c>IMonitoredResourceRegistry</c> 全局登记，报警才会进报警列表；两处都没挂时只写日志。</para>
/// <para>报警码字符串与编号发布后不改名、不复用。</para>
/// </summary>
public static class VisionMasterAlarmCodes
{
    /// <summary>worker 启动失败 / 连接超时</summary>
    [AlarmInfo("视觉异常", "VisionMaster worker 启动失败", "VisionMaster worker start failed", AlarmSeverity.Error,
        "1. 查看报警详情与日志 D:\\PF_Logs\\Vision\\VisionMasterWorker\\ 中的原因;\n" +
        "2. 确认本机已安装 VisionMaster 运行时并完成授权，VisionMasterServer 服务在运行;\n" +
        "3. 检查本机是否有其他 VisionMaster 二次开发程序在运行（整机只能有一个程序使用 VisionMaster SDK）;\n" +
        "4. 确认程序目录下 VisionWorker\\PF.VisionMaster.Worker.exe 存在;\n" +
        "5. 排除后点击【复位】;",
        49201, "VisionMaster worker start failed")]
    public const string WorkerStartFailed = "VM_WORKER_001";

    /// <summary>方案加载失败</summary>
    [AlarmInfo("视觉异常", "VisionMaster 方案加载失败", "VisionMaster solution load failed", AlarmSeverity.Error,
        "1. 查看报警详情：方案路径、密码、加载失败的模块;\n" +
        "2. 模块加载失败多为授权不含该模块类别，检查加密狗 / 授权型号;\n" +
        "3. 加载超时：按方案实际加载时间调大实例的加载超时;\n" +
        "4. 排除后点击【复位】;",
        49202, "VisionMaster solution load failed")]
    public const string SolutionLoadFailed = "VM_LOAD_001";

    /// <summary>worker 意外退出（后台会自动重启并重新加载方案，成功后自动消警）</summary>
    [AlarmInfo("视觉异常", "VisionMaster worker 意外退出", "VisionMaster worker exited", AlarmSeverity.Error,
        "1. 程序正在后台自动重启 worker 并重新加载方案，成功后报警自动消失;\n" +
        "2. 长时间不消失时查看日志 D:\\PF_Logs\\Vision\\VisionMasterWorker\\ 中的退出原因;\n" +
        "3. 点击【复位】会等待重新加载完成;",
        49203, "VisionMaster worker exited")]
    public const string WorkerExited = "VM_WORKER_002";

    /// <summary>worker 与主程序协议版本不一致</summary>
    [AlarmInfo("视觉异常", "VisionMaster worker 与主程序版本不一致", "VisionMaster worker version mismatch", AlarmSeverity.Error,
        "1. 程序目录下 VisionWorker\\ 的文件与主程序不是同一次发布;\n" +
        "2. 重新部署程序（VisionWorker 目录随主程序一起更新）;\n" +
        "3. 部署后点击【复位】;",
        49204, "VisionMaster worker version mismatch", ClearLevel = PF.Core.Enums.UserLevel.Engineer)]
    public const string ProtocolMismatch = "VM_WORKER_003";

    /// <summary>相机归属冲突：同一台相机既被框架设备使用，又被 VisionMaster 方案使用</summary>
    [AlarmInfo("视觉异常", "相机归属冲突：框架与 VisionMaster 使用了同一台相机", "Camera used by both PF and VisionMaster", AlarmSeverity.Error,
        "1. 查看报警详情中的相机序列号;\n" +
        "2. 一台相机只能由框架或 VisionMaster 中的一方打开：删除其中一方的配置（硬件配置或 VisionMaster 方案 / 实例配置）;\n" +
        "3. 改好后点击【复位】;",
        49205, "Camera used by PF and VisionMaster", ClearLevel = PF.Core.Enums.UserLevel.Engineer)]
    public const string CameraOwnershipConflict = "VM_CAM_001";

    /// <summary>管道断开（worker 进程还在）</summary>
    [AlarmInfo("视觉异常", "与 VisionMaster worker 的通讯断开", "VisionMaster worker pipe broken", AlarmSeverity.Error,
        "1. 程序正在后台自动重启 worker 并重新加载方案，成功后报警自动消失;\n" +
        "2. 长时间不消失时查看日志;\n" +
        "3. 点击【复位】会等待重新加载完成;",
        49206, "VisionMaster worker pipe broken")]
    public const string PipeBroken = "VM_WORKER_004";

    /// <summary>执行超时（worker 卡住，已在后台重启）</summary>
    [AlarmInfo("视觉异常", "VisionMaster 执行超时", "VisionMaster run timeout", AlarmSeverity.Error,
        "1. 本次检测失败，程序已在后台重启 worker 并重新加载方案;\n" +
        "2. VisionMaster 自己取图时，执行超时要大于「相机软触发超时 + 算法耗时」;\n" +
        "3. 点击【复位】会等待重新加载完成后再继续;",
        49207, "VisionMaster run timeout")]
    public const string ExecutionTimeout = "VM_RUN_001";

    /// <summary>相机取图失败（VisionMaster 自己取图时）</summary>
    [AlarmInfo("视觉异常", "VisionMaster 相机取图失败", "VisionMaster image acquire failed", AlarmSeverity.Error,
        "1. 检查相机供电、网线、IP 设置;\n" +
        "2. 检查相机触发方式与曝光，软触发超时是否足够;\n" +
        "3. 下一次取图成功后报警自动消失;点击【复位】只清除报警，相机由 VisionMaster 自己重连;",
        49208, "VisionMaster image acquire failed")]
    public const string ImageAcquireFailed = "VM_CAM_002";

    /// <summary>相机离线（VisionMaster 方案使用的全局相机）</summary>
    [AlarmInfo("视觉异常", "VisionMaster 相机离线", "VisionMaster camera offline", AlarmSeverity.Error,
        "1. 查看报警详情中的相机序列号;\n" +
        "2. 检查相机供电、网线、IP 设置;\n" +
        "3. 相机重新上线后报警自动消失;",
        49209, "VisionMaster camera offline")]
    public const string CameraOffline = "VM_CAM_003";

    /// <summary>加密狗 / 授权异常</summary>
    [AlarmInfo("视觉异常", "VisionMaster 加密狗或授权异常", "VisionMaster dongle/license error", AlarmSeverity.Error,
        "1. 检查加密狗是否插好、授权是否过期;\n" +
        "2. 状态恢复正常后报警自动消失;",
        49210, "VisionMaster dongle/license error")]
    public const string DongleAbnormal = "VM_LIC_001";

    /// <summary>VisionMaster 服务或代理进程崩溃</summary>
    [AlarmInfo("视觉异常", "VisionMaster 服务或代理进程崩溃", "VisionMaster server/proxy crashed", AlarmSeverity.Error,
        "1. 确认 VisionMasterServer 服务在运行（必要时重启该服务）;\n" +
        "2. 点击【复位】会重启 worker 并重新加载方案;",
        49211, "VisionMaster server/proxy crashed")]
    public const string ServiceCrashed = "VM_SVC_001";
}
