using PF.Infrastructure.Logging;
using PF.Core.Constants;
using PF.Core.Interfaces.Logging;
using PF.Core.Interfaces.Monitoring;

namespace PF.Infrastructure.Monitoring;

/// <summary>
/// 受监控资源基类（可选使用）：报警状态、自动消警防抖、健康检查循环、按持有者抑制、复位模板。
/// <para>语义与 <see cref="Hardware.BaseDevice"/> 对齐，避免两套规则：
/// <list type="bullet">
///   <item>抑制只拦<b>轮询检查</b>（<see cref="CheckHealthAsync"/>）；事件型故障（进程退出、连接断开事件里直接 <see cref="RaiseAlarm"/>）在抑制期间照常上报。</item>
///   <item>连接类故障用 <see cref="UpdateAutoClearableHealth"/>（带防抖）报警与自动消警；锁存型故障只报警、由复位清除。</item>
///   <item><see cref="HasAlarm"/> 由 true 变 false 时（自恢复或复位成功）触发 <see cref="AlarmAutoCleared"/>，与设备的 HardwareAlarmAutoCleared 一致。</item>
/// </list></para>
/// <para>健康检查循环不会自动启动：资源就绪后由子类调用 <see cref="StartHealthMonitor"/>，进入启动中 / 重新加载中时重写
/// <see cref="IsHealthCheckActive"/> 返回 false 或调用 <see cref="StopHealthMonitorAsync"/>，避免把"正在启动"误报成故障。
/// 仿真时一般不需要启动检查。</para>
/// </summary>
public abstract class MonitoredResourceBase : IMonitoredResource, IDisposable
{
    /// <summary>日志服务</summary>
    protected readonly ILogService? _logger;

    private readonly object _alarmLock = new();
    private bool _hasAlarm;
    private string? _activeAlarmCode;
    private int _autoClearStreak;

    private readonly HashSet<object> _suppressOwners = new(ReferenceEqualityComparer.Instance);
    private volatile bool _suppressed;

    private readonly SemaphoreSlim _resetLock = new(1, 1);

    private readonly object _monitorLock = new();
    private CancellationTokenSource? _monitorCts;
    private Task? _monitorTask;
    private bool _disposed;

    /// <summary>构造受监控资源。</summary>
    /// <param name="resourceId">全局唯一标识（全局登记时作为报警 Source）</param>
    /// <param name="displayName">显示名称</param>
    /// <param name="logger">日志服务</param>
    protected MonitoredResourceBase(string resourceId, string displayName, ILogService? logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        ResourceId = resourceId;
        DisplayName = string.IsNullOrWhiteSpace(displayName) ? resourceId : displayName;
        _logger = logger.WithFallbackCategory(LogCategories.System); // 子类可传入已带分类的日志服务（如视觉）
    }

    /// <inheritdoc/>
    public string ResourceId { get; }

    /// <inheritdoc/>
    public string DisplayName { get; }

    /// <inheritdoc/>
    public bool HasAlarm { get { lock (_alarmLock) return _hasAlarm; } }

    /// <summary>当前报警码（无报警时为 null）。</summary>
    public string? ActiveAlarmCode { get { lock (_alarmLock) return _activeAlarmCode; } }

    private ResourceAlarmEventArgs? _lastAlarm;
    private DateTime? _lastAlarmTime;

    /// <inheritdoc/>
    public ResourceAlarmEventArgs? LastAlarm { get { lock (_alarmLock) return _lastAlarm; } }

    /// <inheritdoc/>
    public DateTime? LastAlarmTime { get { lock (_alarmLock) return _lastAlarmTime; } }

    /// <inheritdoc/>
    /// <remarks>子类重写给出更细的状态（如"启动中""就绪"）；默认 null，界面按 <see cref="HasAlarm"/> 显示。</remarks>
    public virtual string? StatusText => null;

    /// <inheritdoc/>
    public event EventHandler<ResourceAlarmEventArgs>? AlarmRaised;

    /// <inheritdoc/>
    public event EventHandler? AlarmAutoCleared;

    /// <summary>健康检查间隔，默认 1 秒。</summary>
    protected virtual TimeSpan HealthCheckInterval => TimeSpan.FromSeconds(1);

    /// <summary>自动消警防抖阈值：连续多少次检查正常才撤销状态型报警，默认 3 次。</summary>
    protected int AutoClearHealthyThreshold { get; set; } = 3;

    /// <summary>
    /// 本轮是否执行健康检查。资源处于启动中、重新加载中等非就绪状态时返回 false，默认 true。
    /// </summary>
    protected virtual bool IsHealthCheckActive => true;

    /// <summary>健康监控当前是否被抑制（任一持有者在抑制）。</summary>
    public bool IsHealthMonitoringSuppressed => _suppressed;

    #region 报警

    /// <summary>
    /// 上报故障。已处于报警且报警码相同时只记日志、不重复触发事件（健康检查循环会反复检测到同一故障）。
    /// </summary>
    protected void RaiseAlarm(string errorCode, string? message, Exception? exception = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        bool duplicate;
        lock (_alarmLock)
        {
            duplicate = _hasAlarm && _activeAlarmCode == errorCode;
            _hasAlarm = true;
            _activeAlarmCode = errorCode;
            _autoClearStreak = 0;
        }

        if (duplicate)
        {
            _logger?.Debug($"[资源 {DisplayName}] 报警 [{errorCode}] 仍存在：{message}");
            return;
        }

        _logger?.Error($"[资源 {DisplayName}] 报警 [{errorCode}]：{message}", exception: exception);
        var args = new ResourceAlarmEventArgs { ErrorCode = errorCode, Message = message, Exception = exception };
        lock (_alarmLock)
        {
            _lastAlarm = args;
            _lastAlarmTime = DateTime.Now;
        }
        try
        {
            AlarmRaised?.Invoke(this, args);
        }
        catch (Exception ex)
        {
            _logger?.Error($"[资源 {DisplayName}] AlarmRaised 订阅者异常：{ex.Message}");
        }
    }

    /// <summary>
    /// 资源已自行恢复，撤销报警（与 <see cref="RaiseAlarm"/> 对称）。没有报警时什么都不做。
    /// </summary>
    protected void ClearAlarmAutomatically()
    {
        if (!TryClearAlarmState()) return;
        _logger?.Info($"[资源 {DisplayName}] 已恢复，自动撤销报警。");
        RaiseAlarmAutoCleared();
    }

    /// <summary>
    /// 连接 / 可用性类状态型故障的统一判定 + 防抖自动消警（与 <c>BaseDevice.UpdateAutoClearableHealth</c> 同义）：
    /// <paramref name="faulted"/>=true 时报警；已报警时连续 <see cref="AutoClearHealthyThreshold"/> 次正常后自动撤销。
    /// 只用于会自行恢复的故障；锁存型故障请只调 <see cref="RaiseAlarm"/>、由复位清除。
    /// </summary>
    protected void UpdateAutoClearableHealth(bool faulted, string errorCode, string? message)
    {
        if (faulted)
        {
            RaiseAlarm(errorCode, message);
            return;
        }

        bool clear = false;
        lock (_alarmLock)
        {
            if (!_hasAlarm) { _autoClearStreak = 0; return; }
            if (++_autoClearStreak >= AutoClearHealthyThreshold)
            {
                _autoClearStreak = 0;
                clear = true;
            }
        }
        if (clear) ClearAlarmAutomatically();
    }

    private bool TryClearAlarmState()
    {
        lock (_alarmLock)
        {
            if (!_hasAlarm) return false;
            _hasAlarm = false;
            _activeAlarmCode = null;
            _autoClearStreak = 0;
            return true;
        }
    }

    private void RaiseAlarmAutoCleared()
    {
        try { AlarmAutoCleared?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { _logger?.Error($"[资源 {DisplayName}] AlarmAutoCleared 订阅者异常：{ex.Message}"); }
    }

    #endregion

    #region 复位

    /// <inheritdoc/>
    /// <remarks>
    /// 没有报警时立即返回 true；有报警时调用 <see cref="InternalResetAsync"/>，成功后撤销报警。
    /// 并发调用排队执行（多个模组共用同一资源时，第二个调用看到已无报警直接返回）。
    /// </remarks>
    public async Task<bool> ResetAsync(CancellationToken token = default)
    {
        if (!HasAlarm) return true;

        try { await _resetLock.WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) { return false; }

        try
        {
            if (!HasAlarm) return true;

            _logger?.Info($"[资源 {DisplayName}] 正在复位...");
            bool ok;
            try
            {
                ok = await InternalResetAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                _logger?.Warn($"[资源 {DisplayName}] 复位被取消（可能超过主控复位超时）。");
                return false;
            }
            catch (Exception ex)
            {
                _logger?.Error($"[资源 {DisplayName}] 复位失败：{ex.Message}", exception: ex);
                return false;
            }

            if (!ok)
            {
                _logger?.Warn($"[资源 {DisplayName}] 复位未成功。");
                return false;
            }

            if (TryClearAlarmState())
            {
                _logger?.Info($"[资源 {DisplayName}] 复位成功，报警已清除。");
                RaiseAlarmAutoCleared();
            }
            return true;
        }
        finally
        {
            _resetLock.Release();
        }
    }

    /// <summary>
    /// 子类实现：有报警时的恢复动作。等资源真正恢复后返回 true；抛异常或返回 false 视为复位失败、保留报警。
    /// </summary>
    protected abstract Task<bool> InternalResetAsync(CancellationToken token);

    #endregion

    #region 健康检查

    /// <summary>
    /// 以 <paramref name="owner"/> 身份抑制 / 解除抑制轮询检查（与 <c>BaseDevice.SetHealthMonitoringSuppressed</c> 同义）。
    /// 所有持有者都解除后才恢复。模组初始化期间由 <c>BaseMechanism</c> 自动调用。
    /// </summary>
    public void SetHealthMonitoringSuppressed(object owner, bool suppressed)
    {
        ArgumentNullException.ThrowIfNull(owner);
        lock (_suppressOwners)
        {
            if (suppressed) _suppressOwners.Add(owner);
            else _suppressOwners.Remove(owner);
            _suppressed = _suppressOwners.Count > 0;
        }
    }

    /// <summary>
    /// 子类重写：检查资源状态，发现故障调用 <see cref="RaiseAlarm"/> / <see cref="UpdateAutoClearableHealth"/>。
    /// 只在 <see cref="IsHealthCheckActive"/> 为 true 且未被抑制时调用。抛出的异常按 <see cref="AlarmCodes.Resource.HealthCheckError"/> 报警。
    /// </summary>
    protected virtual Task CheckHealthAsync(CancellationToken token) => Task.CompletedTask;

    /// <summary>启动健康检查循环（已在运行时不重复启动）。资源就绪后调用。</summary>
    protected void StartHealthMonitor()
    {
        lock (_monitorLock)
        {
            if (_disposed || _monitorTask is { IsCompleted: false }) return;
            _monitorCts?.Dispose();
            _monitorCts = new CancellationTokenSource();
            var token = _monitorCts.Token;
            _monitorTask = Task.Run(() => HealthMonitorLoopAsync(token));
        }
    }

    /// <summary>停止健康检查循环并等待其结束。</summary>
    protected async Task StopHealthMonitorAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_monitorLock)
        {
            cts = _monitorCts;
            task = _monitorTask;
            _monitorCts = null;
            _monitorTask = null;
        }
        if (cts == null) return;

        cts.Cancel();
        try { if (task != null) await task.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
        finally { cts.Dispose(); }
    }

    private async Task HealthMonitorLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(HealthCheckInterval, token).ConfigureAwait(false);
                if (_suppressed || !IsHealthCheckActive) continue;
                await CheckHealthAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                if (!HasAlarm)
                    RaiseAlarm(AlarmCodes.Resource.HealthCheckError, $"资源 [{DisplayName}] 健康检查异常：{ex.Message}", ex);
            }
        }
    }

    #endregion

    /// <summary>释放资源：停止健康检查循环。子类重写时须调用基类。</summary>
    protected virtual void Dispose(bool disposing)
    {
        if (!disposing) return;
        CancellationTokenSource? cts;
        lock (_monitorLock)
        {
            if (_disposed) return;
            _disposed = true;
            cts = _monitorCts;
            _monitorCts = null;
            _monitorTask = null;
        }
        // 不等待循环结束（Dispose 可能在 UI 线程调用）；循环在下一次 Delay 处退出
        try { cts?.Cancel(); } catch (ObjectDisposedException) { }
        cts?.Dispose();
        _resetLock.Dispose();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }
}
