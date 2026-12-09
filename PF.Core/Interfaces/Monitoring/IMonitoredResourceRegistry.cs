namespace PF.Core.Interfaces.Monitoring;

/// <summary>
/// 受监控资源全局登记表：给<b>不属于某个工站</b>、出了问题也不该停线的资源用（如 SECS/GEM 链路）。
/// <list type="bullet">
///   <item>资源报警 → <c>IAlarmService.TriggerAlarm(ResourceId, …)</c>；自恢复 → <c>ClearAlarmAutomatically(ResourceId)</c>。</item>
///   <item>人工清除该 Source 的报警 → 调用资源的 <see cref="IMonitoredResource.ResetAsync"/>（不再交给主控按工站路由）。</item>
/// </list>
/// <para>需要工站停下的资源不要登记在这里，改用 <c>BaseMechanism.RegisterResource</c>；两处都挂会重复报警。</para>
/// </summary>
public interface IMonitoredResourceRegistry
{
    /// <summary>登记资源。同一 <see cref="IMonitoredResource.ResourceId"/> 再次登记时替换旧实例。</summary>
    void Register(IMonitoredResource resource);

    /// <summary>取消登记（资源当前的报警按自动清除处理）。</summary>
    void Unregister(IMonitoredResource resource);

    /// <summary>当前登记的全部资源。</summary>
    IReadOnlyList<IMonitoredResource> Resources { get; }

    /// <summary>
    /// 处理人工清除报警发出的复位请求：<paramref name="source"/> 是登记过的资源时调用其复位并返回 true，
    /// 否则返回 false（调用方继续交给主控按工站路由）。复位在后台执行，本方法立即返回。
    /// </summary>
    bool TryHandleResetRequest(string source);
}
