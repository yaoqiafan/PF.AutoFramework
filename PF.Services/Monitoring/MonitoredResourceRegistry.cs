using PF.Core.Constants;
using PF.Core.Interfaces.Alarm;
using PF.Core.Interfaces.Logging;
using PF.Core.Interfaces.Monitoring;
using PF.Core.Models;
using System.Collections.Concurrent;

namespace PF.Services.Monitoring;

/// <summary>
/// 受监控资源全局登记表（见 <see cref="IMonitoredResourceRegistry"/>）：资源报警直接进报警服务（Source = ResourceId），
/// 只报警、不停线；人工清除后在后台调用资源复位，复位失败则以原报警码重新报警。
/// <para>整机复位成功时主控会 <c>ClearAllActiveAlarms</c>，这条路径不发复位请求；登记表监听报警清除事件，
/// 资源的报警被清掉而资源仍处于报警状态时同样调用一次复位——否则资源自己还认为在报警、之后同码报警被去重，
/// 故障在报警列表里"消失"且不会再出现。</para>
/// </summary>
public sealed class MonitoredResourceRegistry : IMonitoredResourceRegistry
{
    private const string LogCategory = LogCategories.System;

    private readonly IAlarmService _alarmService;
    private readonly ILogService? _logger;
    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly object _registerLock = new();

    /// <summary>构造登记表。</summary>
    public MonitoredResourceRegistry(IAlarmService alarmService, ILogService? logger = null)
    {
        _alarmService = alarmService ?? throw new ArgumentNullException(nameof(alarmService));
        _logger = logger;
        _alarmService.AlarmCleared += OnAlarmServiceCleared;
    }

    /// <inheritdoc/>
    public IReadOnlyList<IMonitoredResource> Resources => _entries.Values.Select(e => e.Resource).ToList();

    /// <inheritdoc/>
    public void Register(IMonitoredResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);

        lock (_registerLock)
        {
            if (_entries.TryGetValue(resource.ResourceId, out var old))
            {
                if (ReferenceEquals(old.Resource, resource)) return;   // 同一实例重复登记：无副作用
                Detach(old);
                _logger?.Warn($"[资源监控] 资源 [{resource.ResourceId}] 重新登记，替换旧实例。", LogCategory);
            }

            var entry = new Entry(resource);
            entry.OnAlarm = (_, e) => OnAlarmRaised(entry, e);
            entry.OnCleared = (_, _) => OnAutoCleared(entry);
            _entries[resource.ResourceId] = entry;

            resource.AlarmRaised += entry.OnAlarm;
            resource.AlarmAutoCleared += entry.OnCleared;
        }
        _logger?.Info($"[资源监控] 已登记资源 [{resource.DisplayName}]（{resource.ResourceId}）。", LogCategory);
    }

    /// <inheritdoc/>
    public void Unregister(IMonitoredResource resource)
    {
        ArgumentNullException.ThrowIfNull(resource);
        lock (_registerLock)
        {
            if (!_entries.TryGetValue(resource.ResourceId, out var entry) || !ReferenceEquals(entry.Resource, resource)) return;
            _entries.TryRemove(resource.ResourceId, out _);
            Detach(entry);
        }
        _alarmService.ClearAlarmAutomatically(resource.ResourceId);
        _logger?.Info($"[资源监控] 已取消登记资源 [{resource.DisplayName}]。", LogCategory);
    }

    /// <inheritdoc/>
    public bool TryHandleResetRequest(string source)
    {
        if (string.IsNullOrWhiteSpace(source) || !_entries.TryGetValue(source, out var entry)) return false;

        StartReset(entry, "报警已人工清除");
        return true;
    }

    /// <summary>
    /// 报警服务里资源的报警被清除（含整机复位的 ClearAllActiveAlarms）：资源仍在报警时调用复位。
    /// 人工清除时随后还会收到复位请求，由 <see cref="StartReset"/> 的进行中标记保证只复位一次。
    /// </summary>
    private void OnAlarmServiceCleared(object? sender, AlarmRecord record)
    {
        if (record == null || string.IsNullOrWhiteSpace(record.Source)) return;
        if (!_entries.TryGetValue(record.Source, out var entry) || !entry.Resource.HasAlarm) return;
        StartReset(entry, "报警已清除而资源仍在报警");
    }

    private void StartReset(Entry entry, string reason)
    {
        if (Interlocked.CompareExchange(ref entry.Resetting, 1, 0) != 0) return;   // 已在复位，不重复

        _logger?.Info($"[资源监控] {reason}，复位资源 [{entry.Resource.DisplayName}]。", LogCategory);
        _ = Task.Run(async () =>
        {
            try
            {
                bool ok;
                try
                {
                    ok = await entry.Resource.ResetAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger?.Error($"[资源监控] 资源 [{entry.Resource.DisplayName}] 复位异常：{ex.Message}", LogCategory, ex);
                    ok = false;
                }

                if (ok || !entry.Resource.HasAlarm) return;

                // 报警记录已被清除，但资源没恢复：以原报警码重新报警，避免故障"消失"
                var last = entry.LastAlarm;
                if (last == null) return;
                _logger?.Warn($"[资源监控] 资源 [{entry.Resource.DisplayName}] 复位未成功，重新报警。", LogCategory);
                _alarmService.TriggerAlarm(entry.Resource.ResourceId, last.ErrorCode, $"复位未成功：{last.Message}");
            }
            finally
            {
                Interlocked.Exchange(ref entry.Resetting, 0);
            }
        });
    }

    private void OnAlarmRaised(Entry entry, ResourceAlarmEventArgs e)
    {
        entry.LastAlarm = e;
        _alarmService.TriggerAlarm(entry.Resource.ResourceId, e.ErrorCode, e.Message);
    }

    private void OnAutoCleared(Entry entry)
    {
        _alarmService.ClearAlarmAutomatically(entry.Resource.ResourceId);
    }

    private static void Detach(Entry entry)
    {
        if (entry.OnAlarm != null) entry.Resource.AlarmRaised -= entry.OnAlarm;
        if (entry.OnCleared != null) entry.Resource.AlarmAutoCleared -= entry.OnCleared;
    }

    private sealed class Entry(IMonitoredResource resource)
    {
        public IMonitoredResource Resource { get; } = resource;
        public EventHandler<ResourceAlarmEventArgs>? OnAlarm { get; set; }
        public EventHandler? OnCleared { get; set; }
        public volatile ResourceAlarmEventArgs? LastAlarm;
        /// <summary>1 = 复位进行中（人工清除时清除事件与复位请求各来一次，只复位一次）。</summary>
        public int Resetting;
    }
}
