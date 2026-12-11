using PF.Core.Interfaces.Monitoring;
using PF.Core.Interfaces.Vision;
using PF.Vision.VisionMaster.Models;

namespace PF.Vision.VisionMaster;

/// <summary>方案实例状态。</summary>
public enum VisionMasterInstanceState
{
    /// <summary>未启动。</summary>
    Stopped = 0,

    /// <summary>正在启动 worker / 加载方案（含后台自动重启）。</summary>
    Starting = 1,

    /// <summary>就绪：worker 在、方案已加载（仿真实例恒为就绪）。</summary>
    Ready = 2,

    /// <summary>启动或加载失败、worker 退出后重启失败，等待人工复位。</summary>
    Faulted = 3,
}

/// <summary>
/// 一个 VisionMaster 方案实例（一个方案 = 一个 worker 进程）。
/// <para>只关心"执行、拿结果"的业务代码可以只面向 <see cref="IVisionService"/>；用到它的模组在 <c>InternalInitializeAsync</c> 里：</para>
/// <code>
/// _vision = _visionMasterManager.Get("主方案");
/// RegisterResource(_vision);                       // 出故障时本工站进报警；人工复位时自动恢复
/// if (!await _vision.EnsureStartedAsync(token)) return false;
/// </code>
/// <para><see cref="IMonitoredResource.ResetAsync"/>（人工复位）：没有报警立即返回；有报警时按报警原因恢复，
/// 需要重启 worker 的会<b>等方案重新加载完成</b>才返回，主控 ResetTimeout 要按方案加载时间调大。</para>
/// </summary>
public interface IVisionMasterService : IVisionService, IMonitoredResource
{
    /// <summary>实例名。</summary>
    string Name { get; }

    /// <summary>方案文件完整路径。</summary>
    string SolutionPath { get; }

    /// <summary>是否仿真。</summary>
    bool IsSimulated { get; }

    /// <summary>当前状态。</summary>
    VisionMasterInstanceState State { get; }

    /// <summary>就绪：worker 在、方案已加载（仿真时恒为 true）。</summary>
    bool IsReady { get; }

    /// <summary>已加载方案的概况（未加载时为 null；仿真时为空方案）。</summary>
    SolutionInfo? Solution { get; }

    /// <summary>worker 版本信息（未连接时为 null）。</summary>
    VisionMasterWorkerInfo? WorkerInfo { get; }

    /// <summary>状态变化（任意线程触发）。</summary>
    event EventHandler<VisionMasterInstanceState>? StateChanged;

    /// <summary>方案加载进度 0~100（任意线程触发）。</summary>
    event EventHandler<int>? LoadProgressChanged;

    /// <summary>
    /// 确保 worker 已启动、方案已加载。<b>幂等</b>：已就绪立即返回 true；正在启动（预加载）就等它；否则启动并加载。
    /// 失败返回 false 并报警。<paramref name="token"/> 只取消本次等待，不中断后台的启动。
    /// </summary>
    Task<bool> EnsureStartedAsync(CancellationToken token = default);

    /// <summary>无条件重启 worker 并重新加载方案（VisionMaster 页面的"重启实例"用；工程师在 VisionMaster 软件里改完方案后要点它）。</summary>
    Task<bool> RestartAsync(CancellationToken token = default);

    /// <summary>执行一个流程（与 <see cref="IVisionService.ExecuteAsync"/> 相同，返回具体类型）。</summary>
    Task<VisionMasterResult> RunAsync(VisionMasterRequest request, CancellationToken token = default);

    /// <summary>重新读取方案概况（流程、图像源及其取图方式）。</summary>
    Task<SolutionInfo> DescribeSolutionAsync(CancellationToken token = default);

    /// <summary>列出流程内全部模块的显示名。</summary>
    Task<IReadOnlyList<string>> ListModulesAsync(string procedureName, CancellationToken token = default);

    /// <summary>列出模块的全部输出（名字 + 类型名）。</summary>
    Task<IReadOnlyList<VisionIoInfo>> ListOutputsAsync(string procedureName, string moduleName, CancellationToken token = default);
}

/// <summary>
/// VisionMaster 管理服务（DI 单例）：按配置创建方案实例，跟随程序生命周期（退出时让 worker 按规矩关闭）。
/// <para>整机只能运行一个 worker：配置里最多一个非仿真实例，多出的会被拒绝（写 Error 日志，<see cref="Get"/> 时报出原因）。</para>
/// </summary>
public interface IVisionMasterManager
{
    /// <summary>全部已创建的实例。</summary>
    IReadOnlyList<IVisionMasterService> Instances { get; }

    /// <summary>按实例名取实例；找不到抛 <see cref="KeyNotFoundException"/>，提示去 VisionMaster 配置文件里配置。</summary>
    IVisionMasterService Get(string name);

    /// <summary>按实例名取实例，找不到返回 false。</summary>
    bool TryGet(string name, out IVisionMasterService instance);

    /// <summary>配置文件路径。</summary>
    string SettingsFilePath { get; }

    /// <summary>实例列表变化（<see cref="ApplySettingsAsync"/> 新增 / 删除 / 重启实例后）时触发，可能在后台线程。</summary>
    event EventHandler? InstancesChanged;

    /// <summary>读取配置文件当前内容（界面编辑用；含启动时被拒绝的实例）。</summary>
    Settings.VisionMasterSettings LoadSettings();

    /// <summary>
    /// 保存并立即应用新配置：新增的创建、删除的关闭、字段有变化的同名实例就地重启（实例对象不变，模组手里的引用继续有效）、没变化的不动。
    /// 校验不通过（名称为空 / 重复、非仿真实例多于一个、非仿真没填方案路径）时返回失败，配置文件不写、实例不动。
    /// <para>不判机台状态：调用方（VisionMaster 页）只在整机未运行、无例程占用时调用。改名 = 删旧建新，按旧名取过实例的模组要重新初始化。</para>
    /// </summary>
    Task<VisionMasterApplyResult> ApplySettingsAsync(Settings.VisionMasterSettings settings, CancellationToken token = default);

    /// <summary>关闭全部实例（先让 worker 释放 VisionMaster 方案再退出）。程序退出时会自动调用。</summary>
    Task ShutdownAsync();
}
