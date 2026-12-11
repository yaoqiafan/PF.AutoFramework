namespace PF.Core.Interfaces.Monitoring;

/// <summary>
/// 受监控资源：能报警、能被人工复位的<b>非硬件</b>对象（外部进程、服务、通讯链路……）。
/// <para>硬件设备走 <c>IHardwareDevice</c>；本接口补的是"不是设备、但出了问题也要报警、要随复位恢复"的那一类。</para>
/// <para>两种接入方式（同一个资源只能选一种，否则同一故障会报两条）：
/// <list type="bullet">
///   <item>挂在模组上：<c>BaseMechanism.RegisterResource</c>。报警随模组冒泡到工站（工站停下），工站复位时一并恢复。</item>
///   <item>全局登记：<see cref="IMonitoredResourceRegistry"/>。只报警、不停线，报警 Source 为 <see cref="ResourceId"/>，人工清除后调用 <see cref="ResetAsync"/>。</item>
/// </list></para>
/// </summary>
public interface IMonitoredResource
{
    /// <summary>全局唯一标识，全局登记时作为报警 Source。</summary>
    string ResourceId { get; }

    /// <summary>显示名称（报警信息、日志）。</summary>
    string DisplayName { get; }

    /// <summary>当前是否处于报警状态。</summary>
    bool HasAlarm { get; }

    /// <summary>当前状态文字（界面显示用，如"就绪""重新加载中"）。null = 界面只按 <see cref="HasAlarm"/> 显示"正常 / 报警"。</summary>
    string? StatusText => null;

    /// <summary>最近一次报警（报警消除后仍保留，供界面显示"最近一次"）；从未报警为 null。</summary>
    ResourceAlarmEventArgs? LastAlarm => null;

    /// <summary><see cref="LastAlarm"/> 发生的时间。</summary>
    DateTime? LastAlarmTime => null;

    /// <summary>资源发生故障时触发。</summary>
    event EventHandler<ResourceAlarmEventArgs> AlarmRaised;

    /// <summary>报警状态由 true 变为 false 时触发（自恢复或复位成功）。</summary>
    event EventHandler AlarmAutoCleared;

    /// <summary>
    /// 人工复位：把资源恢复到可用状态。
    /// <para><b>约定：没有报警时必须立即返回 true，不做任何动作</b>——工站复位会对它的全部资源调用本方法，
    /// 恢复代价高的资源（如重新加载视觉方案）若每次都执行，整机复位会被拖住。</para>
    /// <para>有报警时应等资源真正恢复后才返回；耗时必须小于主控的复位超时（<c>BaseMasterController.ResetTimeout</c>），
    /// 恢复慢的资源由使用它的项目调大该超时。</para>
    /// </summary>
    /// <returns>恢复成功返回 true。</returns>
    Task<bool> ResetAsync(CancellationToken token = default);
}

/// <summary>受监控资源报警事件参数。</summary>
public sealed class ResourceAlarmEventArgs : EventArgs
{
    /// <summary>报警码（须有 <c>[AlarmInfo]</c> 定义）。</summary>
    public required string ErrorCode { get; init; }

    /// <summary>运行时报警信息。</summary>
    public string? Message { get; init; }

    /// <summary>引发报警的异常。</summary>
    public Exception? Exception { get; init; }
}
