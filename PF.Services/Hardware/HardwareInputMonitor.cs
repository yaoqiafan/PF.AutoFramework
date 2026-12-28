using PF.Core.Enums;
using PF.Infrastructure.Logging;
using PF.Core.Constants;
using PF.Core.Events;
using PF.Core.Interfaces.Alarm;
using PF.Core.Interfaces.Configuration;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Device.Hardware.IO.Basic;
using PF.Core.Interfaces.Logging;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace PF.Services.Hardware
{
    /// <summary>
    /// IHardwareInputMonitor 监控器
    /// </summary>
    /// <remarks>
    /// 安全门门锁：锁输出统一按 <c>上锁许可 &amp;&amp; IsEnabled &amp;&amp; !实际屏蔽</c> 计算，
    /// 上锁许可由主控按机台状态驱动（<see cref="SetLockPermit"/>），工站只通过 <see cref="SetSafetyDoorEnabled"/>
    /// 开"允许开门"的窗口。Safety 组的开门触发同样受上锁许可约束，未持有许可时开门不报警。
    /// 未持有许可时调试页可申请门锁手动接管（<see cref="TrySetLockManualOverride"/>），期间监控不写出、不对账锁输出；
    /// 取得许可或预上锁时强制收回。
    /// <para>
    /// 屏蔽：实际屏蔽 = 屏蔽参数（MuteParamKey）|| 所绑屏蔽输入源（安全钥匙等，IPanelIoConfig.SafetyBypassInputs）生效。
    /// 屏蔽输入源在 Safety 线程中每周期读一次：进入屏蔽须稳定 DebounceMs，退出屏蔽立即生效；
    /// 读取失败 / 板卡不可用 / 仿真 IO 按未屏蔽处理。状态变化立即生效（运行中同样），并重新布防 / 重写锁输出。
    /// </para>
    /// </remarks>
    public class HardwareInputMonitor : IHardwareInputMonitor
    {
        private readonly IPanelIoConfig _config;
        private readonly HardwareInputEventBus _eventBus;
        private readonly IHardwareManagerService _hardwareManager;
        private readonly IParamService _paramService;
        private readonly ILogService _logger;
        private readonly IAlarmService _alarmService;

        // volatile：热重载时由 DeviceRemoved/DeviceAdded 事件线程写入，扫描线程读取
        private volatile IIOController? _ioCard;

        private readonly List<InputScanState> _standardInputs;
        private readonly List<InputScanState> _safetyInputs;
        // 屏蔽输入源（安全钥匙等）：仅由 Safety 扫描线程更新生效状态
        private readonly List<BypassScanState> _bypassInputs = new();

        // 屏蔽输入源生效状态取值
        private const int BypassUnknown = -1;
        private const int BypassOff = 0;
        private const int BypassOn = 1;

        // --- Standard 组独立线程控制 ---
        private CancellationTokenSource _standardCts;
        private Task _standardTask;

        // --- Safety 组独立线程控制 ---
        private CancellationTokenSource _safetyCts;
        private Task _safetyTask;

        // 连续读取失败自警计数器 + 阈值
        private int _consecutiveSafetyReadFails;
        private int _consecutiveStandardReadFails;
        private const int MonitorFailThreshold = 5;

        // --- 门锁 ---
        // 上锁许可与锁输出写入统一在 _lockSync 内完成，保证"许可/启用/屏蔽 → 输出"的计算不被并发撕裂
        private readonly object _lockSync = new();
        private volatile bool _lockPermit;
        // 预上锁：主控切换状态前"先锁后验"用，只给锁输出上电、不打开开门检测
        private volatile bool _preLock;
        // 门锁手动接管：调试页手动操作锁输出期间，监控不写出也不对账（只在无上锁许可、无预上锁时允许）
        private volatile bool _lockManualOverride;
        private bool _lockWriteFailed;
        // 锁定监控型门未配置稳定时间时的默认值
        private const int DefaultLockSettleMs = 500;
        private long _lastLockReconcileTicks;
        private const int LockReconcileIntervalMs = 500;

        /// <summary>
        /// HardwareInputMonitor 监控器
        /// </summary>
        public HardwareInputMonitor(
            IPanelIoConfig config,
            HardwareInputEventBus eventBus,
            IHardwareManagerService hardwareManager,
            IParamService paramService,
            ILogService logger,
            IAlarmService alarmService)
        {
            _config = config;
            _eventBus = eventBus;
            _hardwareManager = hardwareManager;
            _paramService = paramService;
            _logger = logger.WithCategory(LogCategories.Hardware);
            _alarmService = alarmService;

            _standardInputs = _config.MonitoredInputs
                .Where(c => c.ScanGroup == InputScanGroup.Standard)
                .Select(c => new InputScanState(c))
                .ToList();

            _safetyInputs = _config.MonitoredInputs
                .Where(c => c.ScanGroup == InputScanGroup.Safety)
                .Select(c => new InputScanState(c))
                .ToList();

            BuildBypassInputs();

            _paramService.ParamChanged += OnParamChanged;

            // 热重载（ReloadAllAsync / 切换模拟模式）会 Dispose 并重建设备实例：
            // 若不跟随刷新 _ioCard，扫描线程将永远持有旧实例（IsConnected=false），
            // 安全门/面板按钮检测静默失效且无任何报警
            _hardwareManager.DeviceRemoved += OnDeviceRemoved;
            _hardwareManager.DeviceAdded += OnDeviceAdded;

            // 构造时立即加载一次屏蔽状态，使 IsMuted 在 StartSafetyMonitoring 之前就已就绪
            _ = LoadSafetyMuteStatesAsync();
        }

        /// <summary>
        /// 解析屏蔽输入源配置并把安全门绑定上去。配置错误只记 Error 并按"不绑定"处理：
        /// 屏蔽是放松保护的方向，配错时宁可不屏蔽。
        /// </summary>
        private void BuildBypassInputs()
        {
            var safetyPorts = _safetyInputs.Select(s => s.Config.Port).ToHashSet();
            foreach (var cfg in _config.SafetyBypassInputs ?? Enumerable.Empty<SafetyBypassInputConfig>())
            {
                if (string.IsNullOrWhiteSpace(cfg.Name))
                {
                    _logger.Error($"【硬件输入监控】屏蔽输入源（DI{cfg.Port}）未填写名称，已忽略。");
                    continue;
                }
                if (_bypassInputs.Any(b => b.Config.Name == cfg.Name))
                {
                    _logger.Error($"【硬件输入监控】屏蔽输入源名称 [{cfg.Name}] 重复，后一条（DI{cfg.Port}）已忽略。");
                    continue;
                }
                if (safetyPorts.Contains(cfg.Port))
                {
                    _logger.Error($"【硬件输入监控】屏蔽输入源 [{cfg.Name}] 的端口 DI{cfg.Port} 与安全门信号点重复，已忽略，绑定它的门按未屏蔽处理。");
                    continue;
                }
                if (!cfg.ActiveWhenOn)
                    _logger.Warn($"【硬件输入监控】屏蔽输入源 [{cfg.Name}]（DI{cfg.Port}）为常闭生效：断线即等于屏蔽，绑定的安全门会失去保护，建议改为常开生效。");
                _bypassInputs.Add(new BypassScanState(cfg));
            }

            foreach (var input in _config.MonitoredInputs)
            {
                var name = input.BypassInputName;
                if (string.IsNullOrWhiteSpace(name)) continue;

                if (input.ScanGroup != InputScanGroup.Safety)
                {
                    _logger.Warn($"【硬件输入监控】输入 [{input.Name}] 不是 Safety 组，屏蔽输入源 [{name}] 绑定已忽略。");
                    continue;
                }
                var bypass = _bypassInputs.FirstOrDefault(b => b.Config.Name == name);
                if (bypass == null)
                {
                    _logger.Error($"【硬件输入监控】安全门 [{input.Name}] 绑定的屏蔽输入源 [{name}] 不存在或配置无效，该门按未屏蔽处理。");
                    continue;
                }
                var state = _safetyInputs.First(s => ReferenceEquals(s.Config, input));
                state.Bypass = bypass;
                bypass.Doors.Add(state);
            }

            foreach (var b in _bypassInputs.Where(b => b.Doors.Count == 0))
                _logger.Warn($"【硬件输入监控】屏蔽输入源 [{b.Config.Name}] 未被任何安全门绑定。");
        }

        private void OnDeviceRemoved(object? sender, string deviceId)
        {
            if (deviceId != _config.IoDeviceId) return;
            _ioCard = null;
            _logger.Warn($"【硬件输入监控】IO 板卡 '{deviceId}' 已被移除（热重载），扫描暂停，等待设备重新注册...");
        }

        private void OnDeviceAdded(object? sender, IHardwareDevice device)
        {
            if (device.DeviceId != _config.IoDeviceId || device is not IIOController ioCard) return;
            _ioCard = ioCard;
            _logger.Info($"【硬件输入监控】IO 板卡 '{device.DeviceId}' 已重新注册，扫描自动恢复。");
            // 新板卡实例的输出处于复位态，按当前期望重写一遍门锁输出
            ApplyAllLocks();
        }

        /// <summary>
        /// 确保 IO 板卡已正确获取
        /// </summary>
        private bool TryInitializeIoCard()
        {
            if (_ioCard != null) return true;

            var device = _hardwareManager.GetDevice(_config.IoDeviceId);
            if (device is not IIOController ioCard)
            {
                _logger.Error($"【硬件输入监控】未找到 DeviceId='{_config.IoDeviceId}' 的 IO 板卡！");
                return false;
            }

            _ioCard = ioCard;
            return true;
        }

        // ==========================================
        // Standard (普通按键) 控制
        // ==========================================

        /// <summary>
        /// StartStandardMonitoring 监控器
        /// </summary>
        public void StartStandardMonitoring(CancellationToken externalToken = default)
        {
            if (_standardCts != null && !_standardCts.IsCancellationRequested)
            {
                _logger.Info("【硬件输入监控】Standard 扫描线程已经在运行中。");
                return;
            }

            if (!TryInitializeIoCard()) return;

            _standardCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            var token = _standardCts.Token;

            _standardTask = Task.Run(() => StandardMonitorLoopAsync(token), token);
            _logger.Info($"【硬件输入监控】Standard 组已启动（{_standardInputs.Count} 个）。");
        }

        /// <summary>
        /// StopStandardMonitoring 监控器
        /// </summary>
        public void StopStandardMonitoring()
        {
            if (_standardCts == null || _standardCts.IsCancellationRequested) return;

            _logger.Info("【硬件输入监控】正在停止 Standard 扫描线程...");
            _standardCts.Cancel();

            try
            {
                if (_standardTask != null)
                    Task.WaitAll(new[] { _standardTask }, TimeSpan.FromSeconds(2));
            }
            catch (Exception ex) { /* 忽略 Task 取消或超时异常 */ }
            finally
            {
                _standardCts.Dispose();
                _standardCts = null;
                _standardTask = null;
            }
        }

        // ==========================================
        // Safety (安全装置) 控制
        // ==========================================

        /// <inheritdoc/>
        public bool IsSafetyMonitoringRunning =>
            _safetyCts != null && !_safetyCts.IsCancellationRequested &&
            _safetyTask is { IsCompleted: false };

        /// <summary>
        /// StartSafetyMonitoring 监控器
        /// </summary>
        public void StartSafetyMonitoring(CancellationToken externalToken = default)
        {
            if (_safetyCts != null && !_safetyCts.IsCancellationRequested)
            {
                _logger.Info("【硬件输入监控】Safety 扫描线程已经在运行中。");
                return;
            }

            if (!TryInitializeIoCard())
            {
                // 配了安全装置却拿不到 IO 板卡：安全门检测整体失效，必须报警而非只写日志
                if (_safetyInputs.Count > 0)
                    _alarmService?.TriggerAlarm("HardwareInputMonitor", AlarmCodes.Safety.MonitorFailure,
                        $"未找到 IO 板卡 '{_config.IoDeviceId}'，Safety 监控无法启动，安全门检测已失效");
                return;
            }

            // 重置 LastValue 为静止态（NC=true 常闭导通，NO=false 常开断开），防止启动瞬间误触发
            foreach (var state in _safetyInputs)
                state.LastValue = !state.Config.NormallyOpen;

            _safetyCts = CancellationTokenSource.CreateLinkedTokenSource(externalToken);
            var token = _safetyCts.Token;

            _safetyTask = Task.Run(() => SafetyMonitorLoopAsync(token), token);
            _logger.Info($"【硬件输入监控】Safety 组已启动（{_safetyInputs.Count} 个）。");
        }

        /// <summary>
        /// StopSafetyMonitoring 监控器
        /// </summary>
        public void StopSafetyMonitoring()
        {
            if (_safetyCts == null || _safetyCts.IsCancellationRequested) return;

            _logger.Info("【硬件输入监控】正在停止 Safety 扫描线程...");
            _safetyCts.Cancel();

            try
            {
                if (_safetyTask != null)
                    Task.WaitAll(new[] { _safetyTask }, TimeSpan.FromSeconds(2));
            }
            catch (Exception ex) { /* 忽略 Task 取消或超时异常 */ }
            finally
            {
                _safetyCts.Dispose();
                _safetyCts = null;
                _safetyTask = null;
            }

            // 重置所有安全门触发标志，防止跨生命周期状态泄漏
            foreach (var state in _safetyInputs)
                state.WasTriggeredWhileEnabled = false;

            // 扫描线程停止后无人检测开门，门锁不能继续保持
            SetLockPermit(false);
        }

        // ==========================================
        // 全局控制 & 扫描循环
        // ==========================================

        /// <summary>
        /// 停止All
        /// </summary>
        public void StopAll()
        {
            StopSafetyMonitoring();
            StopStandardMonitoring();
            _logger.Info("【硬件输入监控】所有扫描线程已停止。");
        }

        /// <summary>
        /// 释放资源
        /// </summary>
        public void Dispose()
        {
            _hardwareManager.DeviceRemoved -= OnDeviceRemoved;
            _hardwareManager.DeviceAdded -= OnDeviceAdded;
            _paramService.ParamChanged -= OnParamChanged;
            StopAll();
            // 退出兜底：扫描线程可能从未启动（StopSafetyMonitoring 提前返回），仍须解锁；
            // 手动接管中锁输出可能被调试页留在上锁态，退出接管时按期望（解锁）写回
            TrySetLockManualOverride(false);
            SetLockPermit(false);
        }

        private async Task StandardMonitorLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                // 局部快照：_ioCard 可能被热重载事件线程置 null，两次读取之间不做快照会 NRE
                var io = _ioCard;
                if (io == null || !io.IsConnected)
                {
                    // 板卡缺失/断开同样计入失败：否则断线期间面板检测静默失效且无自警
                    CountReadFailure(ref _consecutiveStandardReadFails, "Standard 监控 IO 板卡不可用", "操作面板检测可能已失效");
                    await Task.Delay(500, token).ConfigureAwait(false);
                    continue;
                }

                try
                {
                    bool allReadsOk = true;
                    foreach (var state in _standardInputs)
                        allReadsOk &= await ProcessSingleInputAsync(io, state, token).ConfigureAwait(false);

                    if (allReadsOk)
                    {
                        // 本周期读取成功：重置失败计数，若此前已达阈值则自动清除自警
                        int prev = Interlocked.Exchange(ref _consecutiveStandardReadFails, 0);
                        if (prev >= MonitorFailThreshold)
                            _alarmService?.ClearAlarmAutomatically("HardwareInputMonitor", AlarmCodes.Safety.MonitorFailure);
                    }
                    else
                    {
                        // 底层 ReadInput 出错时返回 null 而非抛异常，读取失败必须在此计数，
                        // 否则监控失效自警永远不会触发
                        CountReadFailure(ref _consecutiveStandardReadFails, "Standard 监控 IO 连续读取失败", "操作面板检测可能已失效");
                    }

                    await Task.Delay(30, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _logger.Error($"【硬件输入监控/Standard】扫描异常：{ex.Message}");
                    CountReadFailure(ref _consecutiveStandardReadFails, "Standard 监控 IO 连续读取失败", "操作面板检测可能已失效");
                    await Task.Delay(1000, token).ConfigureAwait(false);
                }
            }
        }

        private async Task SafetyMonitorLoopAsync(CancellationToken token)
        {
            // 启动时从参数服务同步一次屏蔽状态
            await LoadSafetyMuteStatesAsync().ConfigureAwait(false);

            while (!token.IsCancellationRequested)
            {
                // 局部快照：_ioCard 可能被热重载事件线程置 null，两次读取之间不做快照会 NRE
                var io = _ioCard;
                if (io == null || !io.IsConnected)
                {
                    // 板卡缺失/断开同样计入失败：否则断线期间安全门检测静默失效且无自警
                    if (_safetyInputs.Count > 0)
                        CountReadFailure(ref _consecutiveSafetyReadFails, "Safety 监控 IO 板卡不可用", "安全门检测可能已失效");
                    // 读不到屏蔽输入源 = 按未屏蔽处理
                    SetAllBypassUnknown();
                    await Task.Delay(500, token).ConfigureAwait(false);
                    continue;
                }

                // 仿真 IO 的 ReadInput 恒为 false：常闭门会被当成"一直开着"，扫描只会制造误报，直接跳过
                if (io.IsSimulated)
                {
                    SetAllBypassUnknown();
                    await Task.Delay(500, token).ConfigureAwait(false);
                    continue;
                }

                try
                {
                    // 先更新屏蔽输入源，本周期的门判定按最新屏蔽状态进行
                    bool allReadsOk = ScanBypassInputs(io);
                    foreach (var state in _safetyInputs)
                        allReadsOk &= await ProcessSingleInputAsync(io, state, token).ConfigureAwait(false);

                    if (allReadsOk)
                    {
                        // 本周期读取成功：重置失败计数，若此前已达阈值则自动清除自警
                        int prev = Interlocked.Exchange(ref _consecutiveSafetyReadFails, 0);
                        if (prev >= MonitorFailThreshold)
                            _alarmService?.ClearAlarmAutomatically("HardwareInputMonitor", AlarmCodes.Safety.MonitorFailure);
                    }
                    else
                    {
                        // 底层 ReadInput 出错时返回 null 而非抛异常，读取失败必须在此计数，
                        // 否则监控失效自警永远不会触发
                        CountReadFailure(ref _consecutiveSafetyReadFails, "Safety 监控 IO 连续读取失败", "安全门检测可能已失效");
                    }

                    ReconcileLocksIfDue();

                    await Task.Delay(10, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { break; }
                catch (Exception ex)
                {
                    _logger.Error($"【硬件输入监控/Safety】扫描异常：{ex.Message}");
                    CountReadFailure(ref _consecutiveSafetyReadFails, "Safety 监控 IO 连续读取失败", "安全门检测可能已失效");
                    await Task.Delay(1000, token).ConfigureAwait(false);
                }
            }
        }

        private void CountReadFailure(ref int counter, string what, string consequence)
        {
            int fails = Interlocked.Increment(ref counter);
            if (fails == MonitorFailThreshold)
                _alarmService?.TriggerAlarm("HardwareInputMonitor", AlarmCodes.Safety.MonitorFailure,
                    $"{what}（连续 {fails} 次），{consequence}");
        }

        /// <summary>
        /// 从参数服务加载各安全门的屏蔽状态并写入 IsMuted。
        /// </summary>
        private async Task LoadSafetyMuteStatesAsync()
        {
            foreach (var state in _safetyInputs)
            {
                if (state.Config.MuteParamKey == null) continue;
                try
                {
                    bool muted = await _paramService.GetParamAsync<bool>(state.Config.MuteParamKey, false)
                        .ConfigureAwait(false);
                    state.ParamMuted = muted;
                    SyncConfigMuted(state);
                    // 屏蔽状态跨重启保持：此前只记一条 Info，现场不易察觉安全门检测处于关闭状态
                    if (muted)
                        _logger.Warn($"【硬件输入监控】安全门 [{state.Config.Name}] 处于屏蔽状态（调试模式），开门检测与门锁均不生效，调试完成后请解除屏蔽。");
                }
                catch (Exception ex)
                {
                    _logger.Warn($"【硬件输入监控】读取 [{state.Config.Name}] 屏蔽参数失败：{ex.Message}");
                }
            }
            ApplyAllLocks();
        }

        private void OnParamChanged(object? sender, ParamChangedEventArgs e)
        {
            if (e.NewValue is not bool b) return;
            foreach (var state in _safetyInputs)
            {
                if (state.Config.MuteParamKey != e.ParamName) continue;
                bool wasMuted = IsBypassed(state);
                state.ParamMuted = b;
                SyncConfigMuted(state);
                // 取消屏蔽 = 重新纳入检测：门若此时开着必须立即触发，而不是等下一次开关门。
                // 屏蔽输入源仍生效时实际屏蔽未变，不重新布防
                if (wasMuted && !IsBypassed(state)) state.RearmRequested = true;
                ApplyLock(state);
            }
        }

        // ==========================================
        // 屏蔽输入源（安全钥匙等）
        // ==========================================

        /// <summary>实际屏蔽：屏蔽参数 || 所绑屏蔽输入源生效。</summary>
        private static bool IsBypassed(InputScanState state) =>
            state.ParamMuted || (state.Bypass != null && Volatile.Read(ref state.Bypass.Effective) == BypassOn);

        private static SafetyDoorMuteSource MuteSourceOf(InputScanState state)
        {
            var src = SafetyDoorMuteSource.None;
            if (state.ParamMuted) src |= SafetyDoorMuteSource.Param;
            if (state.Bypass != null && Volatile.Read(ref state.Bypass.Effective) == BypassOn) src |= SafetyDoorMuteSource.Bypass;
            return src;
        }

        /// <summary>把实际屏蔽值同步回配置对象，供直接读 IHardwareInputConfig.IsMuted 的旧代码使用。</summary>
        private static void SyncConfigMuted(InputScanState state) => state.Config.IsMuted = IsBypassed(state);

        /// <summary>
        /// 读取全部屏蔽输入源并更新生效状态。只在 Safety 扫描线程调用。
        /// </summary>
        /// <returns>false = 有屏蔽输入源读取失败（计入 Safety 连续读取失败）。</returns>
        private bool ScanBypassInputs(IIOController io)
        {
            bool allOk = true;
            long now = Environment.TickCount64;
            foreach (var b in _bypassInputs)
            {
                bool? raw = io.ReadInput(b.Config.Port);
                b.LastSignal = raw;

                int target;
                if (raw == null)
                {
                    allOk = false;
                    b.PendingSince = 0;
                    target = BypassUnknown;
                }
                else if (raw.Value != b.Config.ActiveWhenOn)
                {
                    // 退出屏蔽（恢复检测）不防抖，立即生效
                    b.PendingSince = 0;
                    target = BypassOff;
                }
                else
                {
                    int current = Volatile.Read(ref b.Effective);
                    if (current == BypassOn)
                        target = BypassOn;
                    else
                    {
                        // 进入屏蔽须稳定 DebounceMs，未稳定前保持原状态
                        if (b.PendingSince == 0) b.PendingSince = now;
                        target = now - b.PendingSince >= Math.Max(0, b.Config.DebounceMs) ? BypassOn : current;
                    }
                }
                SetBypassEffective(b, target);
            }
            return allOk;
        }

        private void SetAllBypassUnknown()
        {
            foreach (var b in _bypassInputs)
            {
                b.LastSignal = null;
                b.PendingSince = 0;
                SetBypassEffective(b, BypassUnknown);
            }
        }

        /// <summary>更新屏蔽输入源生效状态；屏蔽与否发生变化时同步所绑门的屏蔽、重新布防并重写锁输出。</summary>
        private void SetBypassEffective(BypassScanState b, int value)
        {
            int old = Interlocked.Exchange(ref b.Effective, value);
            if (old == value) return;

            bool wasOn = old == BypassOn;
            bool isOn = value == BypassOn;
            if (wasOn == isOn)
            {
                // 未屏蔽 ↔ 未知：实际屏蔽不变，只记录读取状态变化
                if (value == BypassUnknown && b.Doors.Count > 0)
                    _logger.Warn($"【硬件输入监控】屏蔽输入源 [{b.Config.Name}]（DI{b.Config.Port}）信号无法读取，按未屏蔽处理。");
                return;
            }

            foreach (var door in b.Doors)
            {
                SyncConfigMuted(door);
                // 解除屏蔽 = 重新纳入检测：门若此时开着必须立即触发（屏蔽参数仍生效时实际屏蔽未变，不重新布防）
                if (!isOn && !door.ParamMuted) door.RearmRequested = true;
            }
            ApplyAllLocks();

            if (b.Doors.Count == 0) return;
            var doors = string.Join("、", b.Doors.Select(d => d.Config.Name));
            var mode = b.Config.ActiveWhenOn ? "常开生效" : "常闭生效";
            var machine = _lockPermit ? "，机台处于上锁状态，立即生效" : string.Empty;
            if (isOn)
                _logger.Warn($"【硬件输入监控】屏蔽输入源 [{b.Config.Name}]（DI{b.Config.Port} {mode}）生效：安全门 [{doors}] 不上锁、不检测开门{machine}。");
            else
                _logger.Warn($"【硬件输入监控】屏蔽输入源 [{b.Config.Name}]（DI{b.Config.Port} {mode}）解除：安全门 [{doors}] 恢复检测{machine}。");
        }

        /// <inheritdoc/>
        public IReadOnlyList<SafetyBypassState> GetSafetyBypassStates()
        {
            var result = new List<SafetyBypassState>(_bypassInputs.Count);
            foreach (var b in _bypassInputs)
            {
                int effective = Volatile.Read(ref b.Effective);
                result.Add(new SafetyBypassState(
                    name: b.Config.Name,
                    deviceId: _config.IoDeviceId,
                    port: b.Config.Port,
                    activeWhenOn: b.Config.ActiveWhenOn,
                    signalValue: b.LastSignal,
                    isBypassing: effective == BypassUnknown ? null : effective == BypassOn,
                    doorNames: b.Doors.Select(d => d.Config.Name).ToList()));
            }
            return result;
        }

        /// <inheritdoc/>
        public void SetSafetyDoorEnabled(string name, bool enabled)
        {
            var state = _safetyInputs.FirstOrDefault(s => s.Config.Name == name);
            if (state == null)
            {
                _logger.Warn($"【硬件输入监控】未找到安全门 [{name}]，无法设置启用状态。");
                return;
            }
            bool wasEnabled = state.IsEnabled;
            state.IsEnabled = enabled;
            // 停用期间 LastValue 照常跟随门的实际状态；重新启用时若门仍开着，不重新布防就没有边沿、永远不触发
            if (enabled && !wasEnabled) state.RearmRequested = true;
            ApplyLock(state);
            _logger.Info($"【硬件输入监控】安全门 [{name}] 已{(enabled ? "启用" : "停用")}。");
        }

        /// <inheritdoc/>
        public void ResetAllSafetyDoorsEnabled()
        {
            foreach (var state in _safetyInputs)
            {
                if (!state.IsEnabled) state.RearmRequested = true;
                state.IsEnabled = true;
            }
            ApplyAllLocks();
        }

        /// <inheritdoc/>
        public IReadOnlyList<SafetyDoorState> GetSafetyDoorSnapshot()
        {
            var io = _ioCard;
            var result = new List<SafetyDoorState>(_safetyInputs.Count);
            foreach (var state in _safetyInputs)
            {
                bool? signal = io?.ReadInput(state.Config.Port);
                // 锁定监控型门未上锁/未稳定时信号不代表门状态，报"未知"而不是"开"
                bool? isActive = signal.HasValue && IsSignalValid(state)
                    ? signal.Value == state.Config.NormallyOpen
                    : null;

                var muteSource = MuteSourceOf(state);
                result.Add(new SafetyDoorState(
                    name: state.Config.Name,
                    isEnabled: state.IsEnabled,
                    isMuted: muteSource != SafetyDoorMuteSource.None,
                    signalValue: signal,
                    isActive: isActive,
                    isLocked: ReadLockState(io, state),
                    muteSource: muteSource,
                    bypassInputName: state.Bypass?.Config.Name));
            }
            return result;
        }

        // ==========================================
        // 门锁
        // ==========================================

        /// <inheritdoc/>
        public bool IsLockPermitted => _lockPermit;

        /// <inheritdoc/>
        public void SetLockPermit(bool permit)
        {
            lock (_lockSync)
            {
                if (permit == _lockPermit) return;
                if (permit)
                {
                    // 上锁必须由监控接管：调试页的手动接管在此强制结束，下面 ApplyAllLocksCore 按期望重写锁输出
                    ExitLockManualOverrideCore("主控取得上锁许可");
                    // 取得许可 = 开门检测从无到有，门若仍开着必须立即触发
                    foreach (var state in _safetyInputs)
                        state.RearmRequested = true;
                }
                _lockPermit = permit;
                ApplyAllLocksCore();
            }
            _logger.Info($"【硬件输入监控】安全门上锁许可：{(permit ? "上锁" : "解锁")}。");

            // 上锁的前提是有人在检测开门；老项目可能在 Uninitialized 时停过扫描线程
            if (permit && !IsSafetyMonitoringRunning)
                StartSafetyMonitoring();
        }

        /// <inheritdoc/>
        public IReadOnlyList<string> GetOpenArmedDoors()
        {
            var io = _ioCard;
            var result = new List<string>();
            // 仿真 IO 读不到真实门状态（ReadInput 恒为 false），不据此拦截启动
            if (io is { IsSimulated: true }) return result;

            foreach (var state in _safetyInputs)
            {
                if (!state.IsEnabled || IsBypassed(state)) continue;

                if (io == null || !io.IsConnected)
                {
                    result.Add($"{state.Config.Name}(IO板卡不可用)");
                    continue;
                }

                // 锁定监控型门未上锁/未稳定时信号恒为"开"，不能据此判断门状态，一律视为未确认
                if (!IsSignalValid(state))
                {
                    result.Add($"{state.Config.Name}(门锁未吸合确认)");
                    continue;
                }

                bool? signal = io.ReadInput(state.Config.Port);
                if (signal == null)
                    result.Add($"{state.Config.Name}(信号读取失败)");
                else if (signal.Value == state.Config.NormallyOpen)
                    result.Add(state.Config.Name);
            }
            return result;
        }

        /// <inheritdoc/>
        public async Task<IReadOnlyList<string>> PreLockAndVerifyAsync(CancellationToken token = default)
        {
            lock (_lockSync)
            {
                ExitLockManualOverrideCore("主控预上锁");
                _preLock = true;
                ApplyAllLocksCore();
            }

            var io = _ioCard;
            // 仿真 IO 读不到真实门状态，不等待也不拦截（GetOpenArmedDoors 同样放行）
            if (io is not { IsSimulated: true })
            {
                // 只等"已启用、未屏蔽、锁定监控型"门里最慢的那一扇；已稳定的（如暂停后延迟解锁尚未完成）不再重复等
                long wait = _safetyInputs
                    .Where(s => s.IsEnabled && !IsBypassed(s))
                    .Select(RemainingSettleMs)
                    .Where(ms => ms > 0)
                    .DefaultIfEmpty(0)
                    .Max();
                if (wait > 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(wait), token).ConfigureAwait(false);
            }

            var notClosed = GetOpenArmedDoors();
            if (notClosed.Count == 0)
            {
                _alarmService?.ClearAlarmAutomatically("HardwareInputMonitor", AlarmCodes.Safety.DoorNotClosed);
                // 锁定监控型门报警后一解锁信号就恒为"开"，永远等不到恢复沿，报警要在这里补发恢复事件清掉
                foreach (var state in _safetyInputs.Where(s => s.WasTriggeredWhileEnabled && IsLockMonitored(s)))
                    PublishRestore(state);
            }
            return notClosed;
        }

        /// <inheritdoc/>
        public void ReleasePreLock()
        {
            lock (_lockSync)
            {
                if (!_preLock) return;
                _preLock = false;
                ApplyAllLocksCore();
            }
        }

        /// <inheritdoc/>
        public IReadOnlyList<DoorLockOutput> GetDoorLockOutputs() =>
            _safetyInputs.Where(HasLock)
                .SelectMany(s => s.Config.LockOutputPorts!.Select(p => new DoorLockOutput(_config.IoDeviceId, p, s.Config.Name)))
                .ToList();

        /// <inheritdoc/>
        public bool IsLockManualOverride => _lockManualOverride;

        /// <inheritdoc/>
        public bool TrySetLockManualOverride(bool enable)
        {
            lock (_lockSync)
            {
                if (enable == _lockManualOverride) return true;

                if (!enable)
                {
                    ExitLockManualOverrideCore("调试页退出");
                    ApplyAllLocksCore();
                    return true;
                }

                // 机台处于上锁状态（初始化/运行）或正在先锁后验：门锁必须由监控驱动，不允许手动
                if (_lockPermit || _preLock)
                {
                    _logger.Warn("【硬件输入监控】机台处于上锁状态，拒绝门锁手动接管。");
                    return false;
                }
                if (!_safetyInputs.Any(HasLock)) return false;

                _lockManualOverride = true;
            }
            _logger.Warn("【硬件输入监控】门锁进入手动接管：监控暂停写出与对账门锁输出，初始化/启动时自动收回。");
            return true;
        }

        /// <summary>结束手动接管（不写输出，由调用方随后按期望重写）。须在 _lockSync 内调用。</summary>
        private void ExitLockManualOverrideCore(string reason)
        {
            if (!_lockManualOverride) return;
            _lockManualOverride = false;
            _logger.Info($"【硬件输入监控】门锁退出手动接管（{reason}），按当前期望重写门锁输出。");
        }

        /// <inheritdoc/>
        public async Task<bool> ArmSafetyDoorAsync(string name, CancellationToken token = default)
        {
            var state = _safetyInputs.FirstOrDefault(s => s.Config.Name == name);
            if (state == null)
            {
                _logger.Warn($"【硬件输入监控】未找到安全门 [{name}]，无法上锁确认。");
                return true;
            }

            // 机台不在上锁状态：没有"锁住才能动"的前提，只恢复启用，由下一次进入上锁状态时统一先锁后验
            if (!_lockPermit)
            {
                SetSafetyDoorEnabled(name, true);
                return true;
            }

            // 已屏蔽的门不上锁也不检测（与 GetOpenArmedDoors / PreLockAndVerifyAsync 口径一致），只恢复启用直接放行。
            // 不能往下走：锁定监控型门没上锁，信号永远不可信，会被误判为"信号读取失败"，工站卡在原步序反复重试
            if (IsBypassed(state))
            {
                SetSafetyDoorEnabled(name, true);
                _logger.Info($"【硬件输入监控】安全门 [{name}] 已屏蔽（{MuteSourceText(state)}），跳过上锁确认。");
                return true;
            }

            // 确认期间扫描线程跳过该门，避免锁吸合过程中误报、也避免与本流程抢着判定
            state.Verifying = true;
            try
            {
                SetSafetyDoorEnabled(name, true);

                var io = _ioCard;
                if (io is { IsSimulated: true }) return true;

                long wait = RemainingSettleMs(state);
                if (wait > 0)
                    await Task.Delay(TimeSpan.FromMilliseconds(wait), token).ConfigureAwait(false);

                bool ioReady = io != null && io.IsConnected;
                bool signalValid = IsSignalValid(state);
                bool? signal = ioReady && signalValid ? io!.ReadInput(state.Config.Port) : null;
                bool closed = signal.HasValue && signal.Value != state.Config.NormallyOpen;

                if (closed)
                {
                    state.LastValue = signal!.Value;
                    _alarmService?.ClearAlarmAutomatically("HardwareInputMonitor", AlarmCodes.Safety.DoorNotClosed);
                    if (state.WasTriggeredWhileEnabled) PublishRestore(state);
                    _logger.Info($"【硬件输入监控】安全门 [{name}] 已上锁并确认关闭。");
                    return true;
                }

                // 没关好：重新停用（= 解锁，窗口重新打开），由工站停在原步序重新等待，不连带暂停整机
                state.IsEnabled = false;
                ApplyLock(state);
                var reason = !ioReady ? "IO板卡不可用"
                           : !signalValid ? "门锁未上锁（锁输出写入失败？）"
                           : signal.HasValue ? "未关闭或门锁未吸合"
                           : "信号读取失败";
                _logger.Warn($"【硬件输入监控】安全门 [{name}] {reason}，已重新解锁，等待关门后重试。");
                _alarmService?.TriggerAlarm("HardwareInputMonitor", AlarmCodes.Safety.DoorNotClosed, $"{name}：{reason}");
                return false;
            }
            finally
            {
                state.Verifying = false;
            }
        }

        private void PublishRestore(InputScanState state)
        {
            state.WasTriggeredWhileEnabled = false;
            _logger.Info($"【硬件输入】{state.Config.Name} 确认关闭 → 类型：{state.Config.InputType}");
            _eventBus.PublishRestoreEvent(state.Config.InputType);
        }

        private static bool HasLock(InputScanState state) =>
            state.Config.LockOutputPorts is { Count: > 0 };

        /// <summary>该门此刻应处于上锁态。</summary>
        private bool ShouldLock(InputScanState state) =>
            (_lockPermit || _preLock) && state.IsEnabled && !IsBypassed(state);

        private static string MuteSourceText(InputScanState state) => MuteSourceOf(state) switch
        {
            SafetyDoorMuteSource.Param => "参数",
            SafetyDoorMuteSource.Bypass => state.Bypass!.Config.Name,
            SafetyDoorMuteSource.Param | SafetyDoorMuteSource.Bypass => $"参数+{state.Bypass!.Config.Name}",
            _ => "未屏蔽"
        };

        /// <summary>锁定监控型门：信号只在上锁后有效。未配门锁输出时退化为普通门。</summary>
        private static bool IsLockMonitored(InputScanState state) =>
            state.Config.SignalValidOnlyWhenLocked && HasLock(state);

        private static int SettleMs(InputScanState state) =>
            state.Config.LockSettleMs > 0 ? state.Config.LockSettleMs : DefaultLockSettleMs;

        /// <summary>
        /// 距离信号可信还要等多久（毫秒）：普通门恒为 0；锁定监控型门未上锁时为 -1（不可能变为可信）。
        /// </summary>
        private static long RemainingSettleMs(InputScanState state)
        {
            if (!IsLockMonitored(state)) return 0;
            long engagedAt = Interlocked.Read(ref state.LockEngagedAt);
            if (engagedAt == 0) return -1;
            return Math.Max(0, SettleMs(state) - (Environment.TickCount64 - engagedAt));
        }

        /// <summary>该门的信号此刻是否可信（普通门恒可信；锁定监控型门须已上锁且稳定）。</summary>
        private static bool IsSignalValid(InputScanState state) => RemainingSettleMs(state) == 0;

        private void ApplyAllLocks()
        {
            lock (_lockSync) ApplyAllLocksCore();
        }

        private void ApplyLock(InputScanState state)
        {
            lock (_lockSync)
            {
                ApplyLockCore(_ioCard, state, out bool ok);
                UpdateLockWriteAlarm(ok);
            }
        }

        private void ApplyAllLocksCore()
        {
            var io = _ioCard;
            bool allOk = true;
            foreach (var state in _safetyInputs)
            {
                ApplyLockCore(io, state, out bool ok);
                allOk &= ok;
            }
            UpdateLockWriteAlarm(allOk);
        }

        /// <summary>按当前期望写出该门全部锁输出。须在 _lockSync 内调用。</summary>
        private void ApplyLockCore(IIOController? io, InputScanState state, out bool ok)
        {
            ok = true;
            if (!HasLock(state)) return;

            bool want = ShouldLock(state);

            // 手动接管：输出由调试页决定，监控不写。接管只在无许可时存在，此时期望恒为解锁、信号不作数
            if (_lockManualOverride)
            {
                Interlocked.Exchange(ref state.LockEngagedAt, 0);
                return;
            }

            // 板卡不可用时无从写出，由 OnDeviceAdded / 周期对账在恢复后补写，此处不计为写失败
            if (io == null || !io.IsConnected)
            {
                if (!want) Interlocked.Exchange(ref state.LockEngagedAt, 0);
                return;
            }

            bool level = want == state.Config.LockOutputActiveHigh;
            foreach (var port in state.Config.LockOutputPorts!)
            {
                if (io.WriteOutput(port, level)) continue;
                ok = false;
                _logger.Error($"【硬件输入监控】安全门 [{state.Config.Name}] 门锁输出 {port} 写入失败（目标电平 {level}）。");
            }

            // 记录上锁时刻（仅在由解锁变为上锁时记，重复写出不刷新），锁定监控型门据此计算稳定时间
            if (!want)
                Interlocked.Exchange(ref state.LockEngagedAt, 0);
            else if (ok)
                Interlocked.CompareExchange(ref state.LockEngagedAt, Environment.TickCount64, 0);
        }

        /// <summary>写失败首次触发报警，恢复后自动清除。须在 _lockSync 内调用。</summary>
        private void UpdateLockWriteAlarm(bool ok)
        {
            if (!ok && !_lockWriteFailed)
            {
                _lockWriteFailed = true;
                _alarmService?.TriggerAlarm("HardwareInputMonitor", AlarmCodes.Safety.DoorLockFailure, null);
            }
            else if (ok && _lockWriteFailed)
            {
                _lockWriteFailed = false;
                _alarmService?.ClearAlarmAutomatically("HardwareInputMonitor", AlarmCodes.Safety.DoorLockFailure);
            }
        }

        /// <summary>
        /// 周期对账：回读锁输出与期望不一致就重写（防 IO 模块掉电复位、被调试页手动改写等）。
        /// </summary>
        private void ReconcileLocksIfDue()
        {
            long now = Environment.TickCount64;
            if (now - _lastLockReconcileTicks < LockReconcileIntervalMs) return;
            _lastLockReconcileTicks = now;

            lock (_lockSync)
            {
                var io = _ioCard;
                // 仿真 IO 的 ReadOutput 恒为 false，无法对账；手动接管期间输出由调试页决定，不对账
                if (io == null || !io.IsConnected || io.IsSimulated || _lockManualOverride) return;

                bool allOk = true;
                foreach (var state in _safetyInputs)
                {
                    if (!HasLock(state)) continue;
                    bool level = ShouldLock(state) == state.Config.LockOutputActiveHigh;
                    if (state.Config.LockOutputPorts!.All(p => io.ReadOutput(p) == level)) continue;

                    _logger.Warn($"【硬件输入监控】安全门 [{state.Config.Name}] 门锁输出与期望不一致，重新写出。");
                    ApplyLockCore(io, state, out bool ok);
                    allOk &= ok;
                }
                UpdateLockWriteAlarm(allOk);
            }
        }

        private static bool? ReadLockState(IIOController? io, InputScanState state)
        {
            if (!HasLock(state) || io == null) return null;
            bool locked = true;
            foreach (var port in state.Config.LockOutputPorts!)
            {
                bool? value = io.ReadOutput(port);
                if (value == null) return null;
                locked &= value.Value == state.Config.LockOutputActiveHigh;
            }
            return locked;
        }

        /// <summary>
        /// 处理单个输入点：同时支持常闭（NC）和常开（NO）接线方式。
        /// <para>NC（NormallyOpen=false）：静止态信号=true，触发沿=下降沿（true→false）。</para>
        /// <para>NO（NormallyOpen=true） ：静止态信号=false，触发沿=上升沿（false→true）。</para>
        /// 触发条件统一为：上一次未处于激活态 且 本次进入激活态。
        /// 激活态定义：当前值 == NormallyOpen（NC激活=false，NO激活=true）。
        /// Safety 组额外要求持有上锁许可（机台处于上锁状态）。
        /// </summary>
        /// <returns>true = 本次 IO 读取正常；false = 底层读取失败（ReadInput 返回 null），由调用方计入连续失败自警计数。</returns>
        private async Task<bool> ProcessSingleInputAsync(IIOController io, InputScanState state, CancellationToken token)
        {
            // 确认进行中 / 锁定监控型门信号尚不可信（未上锁或未稳定）：本轮不判定，
            // 等信号可信后按重新布防处理——门若开着能立即触发，门关着则无副作用
            if (state.Config.ScanGroup == InputScanGroup.Safety && (state.Verifying || !IsSignalValid(state)))
            {
                state.RearmRequested = true;
                return true;
            }

            bool? raw = io.ReadInput(state.Config.Port);
            if (raw == null) return false;

            bool current = raw.Value;
            bool no = state.Config.NormallyOpen;
            bool isSafety = state.Config.ScanGroup == InputScanGroup.Safety;

            // 重新布防：视上一次为静止态，使"启用/取得许可时门已开着"也能产生触发沿
            bool rearm = state.RearmRequested;
            if (rearm) state.RearmRequested = false;

            // 上一次是否处于激活态（激活 = 信号值等于 NormallyOpen）
            bool wasActive = !rearm && (state.LastValue == no);
            // 当前是否处于激活态
            bool isActive  = (current == no);

            bool muted = isSafety ? IsBypassed(state) : state.Config.IsMuted;
            bool armed = state.IsEnabled && !muted && (!isSafety || _lockPermit);

            if (armed && !wasActive && isActive)
            {
                if (state.Config.DebounceMs > 0)
                {
                    await Task.Delay(state.Config.DebounceMs, token).ConfigureAwait(false);

                    bool? confirmed = io.ReadInput(state.Config.Port);
                    if (confirmed == null)
                    {
                        state.LastValue = current;
                        return false;
                    }
                    // 防抖后若已不再处于激活态，丢弃本次触发
                    if (confirmed.Value != no)
                    {
                        state.LastValue = current;
                        return true;
                    }
                }

                _logger.Log(isSafety || state.Config.InputType == HardwareInputType.EStop ? LogLevel.Warn : LogLevel.Info, $"【硬件输入】{state.Config.Name} 触发 → 类型：{state.Config.InputType}");
                state.WasTriggeredWhileEnabled = true;
                _eventBus.PublishInputEvent(state.Config.InputType);
            }
            else if (isSafety
                     && !muted
                     && state.WasTriggeredWhileEnabled
                     && (state.LastValue == no) && !isActive)
            {
                _logger.Info($"【硬件输入】{state.Config.Name} 恢复 → 类型：{state.Config.InputType}");
                state.WasTriggeredWhileEnabled = false;
                _eventBus.PublishRestoreEvent(state.Config.InputType);
            }

            state.LastValue = current;
            return true;
        }

        private class InputScanState
        {
            public IHardwareInputConfig Config { get; }
            public bool LastValue { get; set; }
            public volatile bool IsEnabled = true;
            // 仅当 IsEnabled=true 时发生的触发才允许后续恢复事件，防止禁用期间开关门产生误恢复
            public bool WasTriggeredWhileEnabled { get; set; }
            // 由启用/取得许可/取消屏蔽的线程置位，扫描线程消费；用标志而非直接改 LastValue，
            // 避免与扫描线程同时写 LastValue 时被其覆盖而丢失触发沿
            public volatile bool RearmRequested;
            // 锁输出最近一次由解锁变为上锁的时刻（Environment.TickCount64），0 = 当前未上锁。
            // 锁定监控型门据此判断信号是否已稳定可信
            public long LockEngagedAt;
            // ArmSafetyDoorAsync 确认进行中：扫描线程跳过该门，由确认流程自己判定
            public volatile bool Verifying;
            // 屏蔽参数（MuteParamKey）当前值；与屏蔽输入源分开存，实际屏蔽见 IsBypassed
            public volatile bool ParamMuted;
            // 绑定的屏蔽输入源，构造时确定，之后只读
            public BypassScanState? Bypass;

            public InputScanState(IHardwareInputConfig config)
            {
                Config = config;
                // 初始化为静止态：NC 静止=true，NO 静止=false
                LastValue = !config.NormallyOpen;
                // 沿用配置对象上的初值：未配 MuteParamKey 的门即以此为最终值，配了的由 LoadSafetyMuteStatesAsync 覆盖
                ParamMuted = config.IsMuted;
            }
        }

        private sealed class BypassScanState
        {
            public SafetyBypassInputConfig Config { get; }
            public List<InputScanState> Doors { get; } = new();
            // BypassUnknown / BypassOff / BypassOn；只由 Safety 扫描线程写，其他线程 Volatile 读
            public int Effective = BypassUnknown;
            // 开始满足屏蔽条件的时刻（Environment.TickCount64），0 = 未在等待防抖。仅扫描线程访问
            public long PendingSince;
            // 最近一次原始信号：-1 = 读取失败/未读，0 = OFF，1 = ON
            private int _lastSignal = -1;

            public bool? LastSignal
            {
                get { int v = Volatile.Read(ref _lastSignal); return v < 0 ? null : v == 1; }
                set => Volatile.Write(ref _lastSignal, value == null ? -1 : value.Value ? 1 : 0);
            }

            public BypassScanState(SafetyBypassInputConfig config) => Config = config;
        }
    }
}
