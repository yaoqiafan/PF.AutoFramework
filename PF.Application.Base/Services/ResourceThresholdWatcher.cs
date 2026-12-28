using PF.Application.Base.Configuration;
using PF.Core.Constants;
using PF.Core.Interfaces.Alarm;
using PF.Core.Interfaces.Logging;
using PF.Core.Models;
using PF.UI.Infrastructure.PrismBase;

namespace PF.Application.Base.Services
{
    /// <summary>
    /// 判断 CPU / 内存占用是否持续超限：超限和恢复各发布一次 <see cref="ResourceThresholdEvent"/> 并写日志，
    /// 公共参数里打开报警开关时同时产生 / 自动清除报警。不停机。
    /// <para>每次采样都重新读公共参数，修改后立即生效。</para>
    /// </summary>
    internal sealed class ResourceThresholdWatcher
    {
        private const string AlarmSource = "系统资源";
        private const double RecoverMargin = 5;     // 比阈值低这么多才算恢复，避免在阈值附近反复触发

        private readonly CommonSettings _settings;
        private readonly IEventAggregator _eventAggregator;
        private readonly IAlarmService _alarmService;
        private readonly ILogService? _logService;
        private readonly State _cpu = new("CPU", AlarmCodes.SystemResource.CpuExceeded);
        private readonly State _memory = new("内存", AlarmCodes.SystemResource.MemoryExceeded);

        public ResourceThresholdWatcher(
            CommonSettings settings, IEventAggregator eventAggregator, IAlarmService alarmService, ILogService? logService)
        {
            _settings = settings;
            _eventAggregator = eventAggregator;
            _alarmService = alarmService;
            _logService = logService;
        }

        /// <summary>处理一次采样。</summary>
        /// <param name="kind">哪一项资源。</param>
        /// <param name="percent">整机占用率。</param>
        /// <param name="ownUsage">本程序自己的占用。</param>
        /// <param name="elapsedSeconds">距上一次采样的秒数。</param>
        public void Check(SystemResourceKind kind, double percent, string ownUsage, double elapsedSeconds)
        {
            try
            {
                var state = kind == SystemResourceKind.Cpu ? _cpu : _memory;
                double threshold = Math.Clamp(
                    kind == SystemResourceKind.Cpu ? _settings.CpuThreshold : _settings.MemoryThreshold, 1, 100);
                bool enabled = _settings.EnableResourceThreshold;
                percent = Math.Round(percent);      // 与界面显示的数字一致

                if (!state.IsExceeded)
                {
                    state.OverSeconds = enabled && percent >= threshold ? state.OverSeconds + elapsedSeconds : 0;
                    if (state.OverSeconds > 0 && state.OverSeconds >= _settings.ResourceThresholdSeconds)
                        SetExceeded(state, kind, true, percent, threshold, ownUsage);
                }
                // 关掉开关也按恢复处理，否则订阅方会一直停在超限状态
                else if (!enabled || percent <= Math.Max(0, threshold - RecoverMargin))
                {
                    SetExceeded(state, kind, false, percent, threshold, ownUsage);
                }

                UpdateAlarm(state);
            }
            catch (Exception ex)
            {
                _logService?.Error($"[资源监控] 超限处理异常：{ex.Message}", "System", ex);
            }
        }

        private void SetExceeded(
            State state, SystemResourceKind kind, bool exceeded, double percent, double threshold, string ownUsage)
        {
            state.IsExceeded = exceeded;
            state.OverSeconds = 0;
            state.Message = $"整机{state.Name}占用 {percent:F0}%，阈值 {threshold:F0}%，本程序占用 {ownUsage}";

            if (exceeded) _logService?.Warn($"[资源监控] {state.Name}占用持续超限：{state.Message}", "System");
            else _logService?.Info($"[资源监控] {state.Name}占用已恢复：{state.Message}", "System");

            try
            {
                _eventAggregator.GetEvent<ResourceThresholdEvent>()
                    .Publish(new ResourceThresholdInfo(kind, exceeded, percent, threshold, ownUsage, DateTime.Now));
            }
            catch (Exception ex)
            {
                // 订阅方抛异常不能影响后面的报警
                _logService?.Error($"[资源监控] 超限事件的订阅方处理异常：{ex.Message}", "System", ex);
            }
        }

        /// <summary>让报警与超限状态、报警开关一致；超限期间才打开开关也会补报。</summary>
        private void UpdateAlarm(State state)
        {
            bool needAlarm = state.IsExceeded && _settings.EnableResourceAlarm;
            if (needAlarm == state.IsAlarmed) return;

            if (needAlarm) _alarmService.TriggerAlarm(AlarmSource, state.AlarmCode, state.Message);
            else _alarmService.ClearAlarmAutomatically(AlarmSource, state.AlarmCode);
            state.IsAlarmed = needAlarm;
        }

        private sealed class State(string name, string alarmCode)
        {
            public string Name { get; } = name;
            public string AlarmCode { get; } = alarmCode;
            public double OverSeconds { get; set; }
            public bool IsExceeded { get; set; }
            public bool IsAlarmed { get; set; }
            public string Message { get; set; } = string.Empty;
        }
    }
}
