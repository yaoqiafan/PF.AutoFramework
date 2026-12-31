using PF.Core.Constants;
using PF.Core.Entities.Hardware;
using PF.Core.Enums.Hardware;
using PF.Core.Interfaces.Device.Hardware.IO.Analog;
using PF.Core.Models.Device.Hardware.IO.Analog;
using PF.Infrastructure.Hardware.IO.Analog;
using System.ComponentModel;
using System.Reflection;
using PF.Core.Events;
using PF.Core.Interfaces.Configuration;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Device.Hardware.Motor.Basic;
using PF.Core.Interfaces.Device.Mechanisms;
using PF.Core.Interfaces.Logging;
using PF.Core.Interfaces.Monitoring;
using PF.Infrastructure.Logging;
using PF.Infrastructure.Monitoring;

namespace PF.Infrastructure.Mechanisms
{
    /// <summary>
    /// 模组基类，封装硬件设备管理、报警聚合、运动控制等通用逻辑
    /// </summary>
    /// <remarks>
    /// 构造模组
    /// </remarks>
    public abstract class BaseMechanism(string name, IHardwareManagerService hardwareManagerService, IParamService paramService, ILogService logger) : IMechanism, IDisposable
    {
        /// <summary>日志记录器，没写分类的日志归入 Process 分类</summary>
        protected readonly ILogService _logger = logger.WithCategory(LogCategories.Process);

        /// <summary>
        /// 模组日志记录器，与 <see cref="_logger"/> 同为 Process 分类（名称沿用旧版，设备自身的日志才是 Hardware 分类）。
        /// </summary>
        protected CategoryLogger HardwareLogger =>
            _hardwareLogger ??= new CategoryLogger(_logger, LogCategories.Process);
        private CategoryLogger _hardwareLogger;
        private readonly List<IHardwareDevice> _internalHardwares = [];
        // 受监控资源（非硬件：外部进程、服务、通讯链路），与设备同等参与报警聚合、抑制、复位
        private readonly List<IMonitoredResource> _internalResources = [];
        // _internalHardwares / _internalResources 并发保护锁：注册发生在初始化线程，报警/清警回调来自设备健康监控线程
        private readonly object _hardwaresLock = new();
        /// <summary>获取硬件管理服务</summary>
        protected IHardwareManagerService HardwareManagerService { get; } = hardwareManagerService;

        /// <summary>获取参数服务</summary>
        protected IParamService ParamService { get; } = paramService;
        /// <summary>
        /// 模组名称
        /// </summary>
        public string MechanismName { get; } = name;
        /// <summary>
        /// 是否已初始化
        /// </summary>
        public bool IsInitialized { get; protected set; }
        /// <summary>
        /// 是否存在报警
        /// </summary>
        public bool HasAlarm { get; protected set; }

        /// <summary>
        /// 暂停感知委托：由工站层注入。当轴运动等待循环检测到轴停止但未到位时调用。
        /// 若工站处于暂停状态，此委托会挂起直到恢复后返回 true；非暂停时立即返回 false。
        /// </summary>
        /// <summary>
        /// 暂停感知委托
        /// </summary>
        public Func<CancellationToken, Task<bool>>? PauseCheckAsync { get; set; }

        // 实现接口事件
        /// <summary>
        /// 模组报警事件
        /// </summary>
        public event EventHandler<MechanismAlarmEventArgs> AlarmTriggered;
        /// <summary>
        /// 模组报警自动清除事件
        /// </summary>
        public event EventHandler AlarmAutoCleared;

        /// <summary>
        /// 拦截底层硬件 / 资源自恢复事件：当所有内部硬件和资源均清警后，清除模组报警并向上传递清警信号。
        /// </summary>
        private void OnHardwareAlarmAutoCleared(object sender, EventArgs e)
        {
            // 只有当模组确实处于报警状态，且所有内部硬件和资源均已恢复时，才触发模组级清警
            if (!HasAlarm) return;
            lock (_hardwaresLock)
            {
                if (_internalHardwares.Any(h => h.HasAlarm)) return;
                if (_internalResources.Any(r => r.HasAlarm)) return;
            }

            HasAlarm = false;
            _logger?.Info($"[模组 {MechanismName}] 所有内部硬件与资源已自恢复，清除模组报警状态。");
            AlarmAutoCleared?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// 拦截受监控资源报警，转换为模组报警抛出（与设备报警同一路径冒泡到工站）。
        /// </summary>
        private void OnResourceAlarmRaised(object? sender, ResourceAlarmEventArgs e)
        {
            var resource = sender as IMonitoredResource;
            HasAlarm = true;

            _logger?.Debug($"[模组 {MechanismName}] 资源 [{resource?.DisplayName}] 发生报警: {e.Message}"); // 资源自己已记 Error

            AlarmTriggered?.Invoke(this, new MechanismAlarmEventArgs
            {
                MechanismName = this.MechanismName,
                HardwareName = resource?.DisplayName ?? "未知资源",
                ErrorCode = e.ErrorCode,
                ErrorMessage = e.Message,
                InternalException = e.Exception
            });
        }

        private void OnResourceAlarmAutoCleared(object? sender, EventArgs e) => OnHardwareAlarmAutoCleared(sender!, e);

        /// <summary>
        /// 拦截底层硬件报警，转换为模组报警抛出
        /// </summary>
        private void OnHardwareAlarmTriggered(object sender, DeviceAlarmEventArgs e)
        {
            var device = sender as IHardwareDevice;
            HasAlarm = true;
            //IsInitialized = false;

            _logger?.Debug($"[模组 {MechanismName}] 内部硬件 [{device?.DeviceName}] 发生报警: {e.ErrorMessage}"); // 设备自己已记 Error

            // 触发标准 C# 事件，通知上层（如状态机或业务控制器）
            AlarmTriggered?.Invoke(this, new MechanismAlarmEventArgs
            {
                MechanismName = this.MechanismName,
                HardwareName = device?.DeviceName ?? "未知硬件",
                ErrorCode = e.ErrorCode,
                ErrorMessage = e.ErrorMessage,
                InternalException = e.InternalException
            });
        }

        /// <summary>
        /// 异步初始化模组
        /// </summary>
        public async Task<bool> InitializeAsync(CancellationToken token = default)
        {
            _logger?.Info($"[模组 {MechanismName}] 开始初始化...");
            HasAlarm = false;

            // 初始化前：抑制所有已注册硬件的健康监控，防止瞬态信号级联中断初始化。
            // 成功时保持抑制，由工站在回零等后续动作完成后调用 ResumeHealthMonitoring（StationBase 初始化结束时也会兜底恢复）
            SuppressHealthMonitoring();

            try
            {
                IsInitialized = await InternalInitializeAsync(token);

                // InternalInitializeAsync 可能注册新硬件，确保也被抑制
                SuppressHealthMonitoring();

                if (IsInitialized)
                {
                    _logger?.Success($"[模组 {MechanismName}] 初始化完成！");
                }
                else
                {
                    _logger?.Warn($"[模组 {MechanismName}] 初始化未成功完成。");
                    // 失败后不会再有回零等后续动作需要保护；不恢复的话这些设备之后掉线也不会报警
                    ResumeHealthMonitoring();
                }

                return IsInitialized;
            }
            catch (Exception ex)
            {
                HasAlarm = true;
                // 重初始化中途异常时必须清掉旧的已初始化标记，否则复位清警后 CheckReady 会放行半初始化的机构
                IsInitialized = false;
                _logger?.Error($"[模组 {MechanismName}] 初始化过程发生异常: {ex.Message}");
                ResumeHealthMonitoring();
                return false;
            }
        }

        /// <summary>
        /// 单独初始化（调试页手动初始化模组用）：初始化后立即恢复健康监控。
        /// <para>工站流程里应调用 <see cref="InitializeAsync"/>，回零完成后再恢复；
        /// 调试页没有后续流程，若也调用 InitializeAsync，这些设备的健康监控会一直处于抑制状态。</para>
        /// </summary>
        public async Task<bool> InitializeStandaloneAsync(CancellationToken token = default)
        {
            try { return await InitializeAsync(token).ConfigureAwait(false); }
            finally { ResumeHealthMonitoring(); }
        }

        private void SuppressHealthMonitoring()
        {
            foreach (var hw in SnapshotHardwares())
                SetSuppressed(hw, true);
            foreach (var res in SnapshotResources())
                SetSuppressed(res, true);
        }

        // 资源只有继承 MonitoredResourceBase 才支持抑制；自行实现接口的资源不受初始化期间抑制
        private void SetSuppressed(IMonitoredResource res, bool suppressed)
        {
            if (res is MonitoredResourceBase r) r.SetHealthMonitoringSuppressed(this, suppressed);
        }

        // 以本模组为持有者抑制，多个模组共用同一设备时互不干扰（见 BaseDevice.SetHealthMonitoringSuppressed）
        private void SetSuppressed(IHardwareDevice hw, bool suppressed)
        {
            if (hw is Hardware.BaseDevice device) device.SetHealthMonitoringSuppressed(this, suppressed);
            else hw.SuppressHealthMonitoring = suppressed;
        }

        /// <summary>
        /// 异步复位模组并清除报警
        /// </summary>
        public async Task<bool> ResetAsync(CancellationToken token = default)
        {
            _logger?.Info($"[模组 {MechanismName}] 正在复位清除报警...");

            bool allResetOk = true;
            foreach (var hw in SnapshotHardwares())
            {
                if (!await hw.ResetAsync(token))
                    allResetOk = false;
            }

            // 资源复位：无报警的资源立即返回（IMonitoredResource 约定），有报警的等恢复完成
            if (!await ResetResourcesAsync(token).ConfigureAwait(false))
                allResetOk = false;

            if (allResetOk)
                allResetOk = await InternalResetAsync(token);

            if (allResetOk)
            {
                HasAlarm = false;
                //IsInitialized = false; // 复位后需要重新初始化，不应标记为已初始化
            }
            return allResetOk;
        }

        /// <summary>
        /// 级联清除模组内所有硬件的报警标志（不执行回原点）。
        /// 由 BaseMasterController.OnHardwareResetRequested 在 AlarmService.ClearAlarm 后调用。
        /// </summary>
        public virtual async Task<bool> ResetHardwareAlarmAsync(CancellationToken token = default)
        {
            bool allOk = true;
            foreach (var hw in SnapshotHardwares())
            {
                if (!await hw.ResetHardwareAlarmAsync(token).ConfigureAwait(false))
                    allOk = false;
            }

            // 资源没有"只清标志"与"完整复位"之分，统一调 ResetAsync（无报警时为空操作）
            if (!await ResetResourcesAsync(token).ConfigureAwait(false))
                allOk = false;

            if (allOk)
            {
                HasAlarm = false;
                //IsInitialized = false; // 清警后需要重新初始化
            }
            return allOk;
        }

        /// <summary>
        /// 恢复所有内部硬件的健康监控（由工站在初始化完成、回零成功后调用）
        /// </summary>
        public void ResumeHealthMonitoring()
        {
            foreach (var hw in SnapshotHardwares())
                SetSuppressed(hw, false);
            foreach (var res in SnapshotResources())
                SetSuppressed(res, false);
        }

        private async Task<bool> ResetResourcesAsync(CancellationToken token)
        {
            bool allOk = true;
            foreach (var res in SnapshotResources())
            {
                try
                {
                    if (!await res.ResetAsync(token).ConfigureAwait(false))
                    {
                        allOk = false;
                        _logger?.Warn($"[模组 {MechanismName}] 资源 [{res.DisplayName}] 复位未成功。");
                    }
                }
                catch (Exception ex)
                {
                    allOk = false;
                    _logger?.Error($"[模组 {MechanismName}] 资源 [{res.DisplayName}] 复位异常: {ex.Message}");
                }
            }
            return allOk;
        }

        /// <summary>
        /// 紧急停止模组
        /// </summary>
        public async Task StopAsync()
        {
            _logger?.Warn($"[模组 {MechanismName}] 触发紧急停止！");
            await InternalStopAsync();
        }

        /// <summary>内部初始化异步操作</summary>
        protected abstract Task<bool> InternalInitializeAsync(CancellationToken token);
        /// <summary>内部停止异步操作</summary>
        protected abstract Task InternalStopAsync();
        /// <summary>内部复位异步操作</summary>
        protected virtual Task<bool> InternalResetAsync(CancellationToken token) => Task.FromResult(true);

        /// <summary>模组是否在安全位置（子类覆写，返回所有关键轴是否在待机点）</summary>
        public virtual bool IsInSafePosition => false;

        /// <summary>检查指定轴是否在目标点位，容差取轴参数“定位精度”，没填时为 0.5；轴为 null 时返回 true</summary>
        protected static bool IsAxisAtPoint(IAxis? axis, string pointName)
            => IsAxisAtPoint(axis, pointName, axis?.Param?.PositioningAccuracy is > 0 and var accuracy ? accuracy : 0.5);

        /// <summary>检查指定轴是否在目标点位（含容差），轴为 null 时返回 true</summary>
        protected static bool IsAxisAtPoint(IAxis? axis, string pointName, double tolerance = 0.5)
        {
            if (axis == null) return true;
            var pos = axis.CurrentPosition;
            if (pos == null) return false;
            var point = axis.PointTable.FirstOrDefault(p => p.Name == pointName);
            return point != null && Math.Abs(pos.Value - point.TargetPosition) <= tolerance;
        }

        /// <summary>检查机构是否就绪</summary>
        protected void CheckReady()
        {
            if (HasAlarm) throw new Exception($"模组 [{MechanismName}] 处于报警状态，禁止动作！");
            if (!IsInitialized) throw new Exception($"模组 [{MechanismName}] 未初始化，禁止动作！");
        }

        /// <summary>
        /// 在 InternalInitializeAsync 中延迟注册硬件设备（代理委托模式专用）。
        ///
        /// 用途：当子类通过 IHardwareManagerService 延迟解析设备（而非构造函数注入）时，
        ///   在解析到设备实例后调用本方法，将其纳入模组的：
        ///   · 报警事件聚合（AlarmTriggered 自动冒泡至模组）
        ///   · 批量复位列表（ResetAsync 遍历所有内部硬件）
        ///
        /// 重复注册保护：同一实例不会被重复添加。
        /// </summary>
        protected void RegisterHardwareDevice(IHardwareDevice device)
        {
            if (device == null) return;
            IHardwareDevice? stale = null;
            lock (_hardwaresLock)
            {
                if (_internalHardwares.Contains(device)) return;

                // 硬件热重载后同一 DeviceId 是新实例：替换掉旧实例。此前旧实例一直留在列表里，
                // 它残留的 HasAlarm 让模组永远无法自动清警，复位也会作用到已释放的设备上
                stale = _internalHardwares.FirstOrDefault(h => h.DeviceId == device.DeviceId);
                if (stale != null) _internalHardwares.Remove(stale);

                _internalHardwares.Add(device);
            }
            if (stale != null)
            {
                stale.AlarmTriggered -= OnHardwareAlarmTriggered;
                stale.HardwareAlarmAutoCleared -= OnHardwareAlarmAutoCleared;
                SetSuppressed(stale, false);
            }
            device.AlarmTriggered += OnHardwareAlarmTriggered;
            device.HardwareAlarmAutoCleared += OnHardwareAlarmAutoCleared;
        }

        /// <summary>
        /// 注册受监控资源（非硬件：外部进程、服务、通讯链路……），与 <see cref="RegisterHardwareDevice"/> 同等对待：
        /// <list type="bullet">
        ///   <item>资源报警冒泡为模组报警（工站进报警）；所有设备与资源都恢复后模组自动清警；</item>
        ///   <item><see cref="ResetAsync"/> / <see cref="ResetHardwareAlarmAsync"/> 时调资源的 <see cref="IMonitoredResource.ResetAsync"/>（无报警时为空操作）；</item>
        ///   <item>模组初始化期间抑制其健康检查（仅 <see cref="MonitoredResourceBase"/> 派生的资源），与设备一起恢复。</item>
        /// </list>
        /// <para>通常在 <see cref="InternalInitializeAsync"/> 中调用；同一实例重复注册无副作用，同 <see cref="IMonitoredResource.ResourceId"/> 的新实例替换旧实例。
        /// 已在 <see cref="IMonitoredResourceRegistry"/> 全局登记的资源不要再注册到模组，否则同一故障会报两条。</para>
        /// </summary>
        protected void RegisterResource(IMonitoredResource resource)
        {
            if (resource == null) return;
            IMonitoredResource? stale = null;
            lock (_hardwaresLock)
            {
                if (_internalResources.Contains(resource)) return;

                stale = _internalResources.FirstOrDefault(r => r.ResourceId == resource.ResourceId);
                if (stale != null) _internalResources.Remove(stale);

                _internalResources.Add(resource);
            }
            if (stale != null)
            {
                stale.AlarmRaised -= OnResourceAlarmRaised;
                stale.AlarmAutoCleared -= OnResourceAlarmAutoCleared;
                SetSuppressed(stale, false);
            }
            resource.AlarmRaised += OnResourceAlarmRaised;
            resource.AlarmAutoCleared += OnResourceAlarmAutoCleared;
        }

        /// <inheritdoc/>
        public IReadOnlyList<IHardwareDevice> RegisteredDevices => SnapshotHardwares();

        /// <inheritdoc/>
        public IReadOnlyList<IMonitoredResource> RegisteredResources => SnapshotResources();

        /// <summary>锁内复制内部硬件列表快照，供含 await 的遍历在锁外安全迭代。</summary>
        private List<IHardwareDevice> SnapshotHardwares()
        {
            lock (_hardwaresLock) { return [.. _internalHardwares]; }
        }

        /// <summary>锁内复制内部资源列表快照。</summary>
        private List<IMonitoredResource> SnapshotResources()
        {
            lock (_hardwaresLock) { return [.. _internalResources]; }
        }

        /// <summary>
        /// 释放模组资源
        /// </summary>
        public virtual void Dispose()
        {
            foreach (var hw in SnapshotHardwares())
            {
                if (hw == null) continue;
                hw.AlarmTriggered -= OnHardwareAlarmTriggered;
                hw.HardwareAlarmAutoCleared -= OnHardwareAlarmAutoCleared;
                // 不在此处 Dispose 硬件实例：硬件生命周期由 HardwareManagerService 统一管理，
                // 模组提前 Dispose 会导致共享该硬件的其他模组出现 ObjectDisposedException。
            }
            foreach (var res in SnapshotResources())
            {
                res.AlarmRaised -= OnResourceAlarmRaised;
                res.AlarmAutoCleared -= OnResourceAlarmAutoCleared;
                SetSuppressed(res, false);
                // 资源同样不由模组释放：生命周期归提供它的服务
            }
        }










        /// <summary>
        /// 等待轴运动完成，并确认真的走到目标位置。
        /// <para>板卡的“运动完成”只说明轴停了：伺服报警、碰限位、被别处停下也会停。因此停下后还要核对：
        /// 伺服报警一律失败；目标位置取 <paramref name="pose"/>，没传时取 <see cref="IAxis.CommandedPosition"/>，
        /// 偏差超过轴参数“定位精度”即失败，没填“定位精度”时按点表总行程的 1% 粗略核对（只为发现半路停下）。</para>
        /// <para>失败时停轴、上报模组报警并返回 false；外部取消时抛出 <see cref="OperationCanceledException"/>。仿真轴直接返回 true。</para>
        /// </summary>
        /// <param name="axis">目标轴</param>
        /// <param name="timeoutMs">超时毫秒数，默认 30 秒</param>
        /// <param name="pose">目标位置；为 null 时取轴最近一次定位指令的目标</param>
        /// <param name="token">取消令牌</param>
        public async Task<bool> WaitAxisMoveDoneAsync(IAxis axis, int timeoutMs = 30_000, double? pose = null, CancellationToken token = default)
            => await WaitAxisMoveCoreAsync(axis, timeoutMs, pose, token).ConfigureAwait(false) == AxisWaitResult.Done;

        private enum AxisWaitResult
        {
            Done,
            /// <summary>等待期间暂停过、现已恢复：需要重新发起运动</summary>
            Paused,
            /// <summary>报警、未到位或超时，已停轴并上报</summary>
            Failed,
        }

        private async Task<AxisWaitResult> WaitAxisMoveCoreAsync(IAxis axis, int timeoutMs, double? pose, CancellationToken token)
        {
            ArgumentNullException.ThrowIfNull(axis);

            // 模拟模式：MoveXxxAsync 内部已做 Task.Delay，直接视为完成
            if (axis is IHardwareDevice { IsSimulated: true })
                return AxisWaitResult.Done;

            var axisName = (axis as IHardwareDevice)?.DeviceName ?? "未知轴";

            using var timeoutCts = new CancellationTokenSource(timeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeoutCts.Token);

            (string Code, string Message) fault;
            try
            {
                while (true)
                {
                    await Task.Delay(50, linked.Token).ConfigureAwait(false);

                    var status = axis.AxisIOStatus;
                    if (status != null && (status.ALM || (status.MoveDone && !status.Moving)))
                    {
                        var notArrived = await FindArrivalFaultAsync(axis, pose, linked.Token).ConfigureAwait(false);
                        if (notArrived == null)
                        {
                            _logger?.Info($"[{MechanismName}] 轴 [{axisName}] 运动完成");
                            return AxisWaitResult.Done;
                        }
                        // 读到的是上一次运动残留的“完成”，轴这时才动起来（起步慢）：继续等
                        if (notArrived.Value.Code == StillMoving) continue;
                        // 软暂停（工站重写了 CreatePauseCheckDelegate）停下的轴也会报“运动完成”，先问是不是暂停；报警不算暂停
                        if (!status.ALM && PauseCheckAsync != null && await PauseCheckAsync(linked.Token).ConfigureAwait(false))
                            return AxisWaitResult.Paused;
                        fault = notArrived.Value;
                        break;
                    }

                    // 轴已停止但未到达目标（被工站暂停指令减速停止）
                    if (status != null && !status.ReadFailed && !status.MoveDone && !status.Moving && PauseCheckAsync != null)
                    {
                        bool wasPaused = await PauseCheckAsync(linked.Token).ConfigureAwait(false);
                        if (wasPaused)
                            return AxisWaitResult.Paused;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 优先判断是否是外部主动取消，是则继续往上抛
                if (token.IsCancellationRequested)
                {
                    _logger?.Info($"[{MechanismName}] 轴 [{axisName}] 等待被外部手动取消");
                    token.ThrowIfCancellationRequested();
                }
                if (!timeoutCts.IsCancellationRequested) return AxisWaitResult.Failed;
                fault = (AlarmCodes.Hardware.AxisMoveTimeout, $"等待轴运动完成超时（{timeoutMs} ms）");
            }

            // 停止 / 暂停与故障同时发生时按取消处理，不再报警
            token.ThrowIfCancellationRequested();

            // 先物理制动：超时的轴仍在运动中，必须立即停止，否则有撞机风险
            await axis.StopAsync(CancellationToken.None).ConfigureAwait(false);

            HasAlarm = true;
            _logger?.Error($"[{MechanismName}] 轴 [{axisName}] {fault.Message}");
            // 在 try/catch 之外触发：事件链会进入 StationBase.RaiseAlarm → Fire(Error) → 获取 _stateLock
            AlarmTriggered?.Invoke(this, new MechanismAlarmEventArgs
            {
                MechanismName = this.MechanismName,
                HardwareName = axisName,
                ErrorCode = fault.Code,
                ErrorMessage = $"轴 [{axisName}] {fault.Message}"
            });
            return AxisWaitResult.Failed;
        }

        /// <summary>
        /// 轴停下后确认是否真的走到目标位置，供自己轮询“运动完成”的模组使用（如边运动边看卡料信号）。
        /// 不停轴、不报警，由调用方处理；用 <see cref="WaitAxisMoveDoneAsync"/> 等待的已包含这项检查。仿真轴直接视为到位。
        /// </summary>
        /// <param name="axis">目标轴</param>
        /// <param name="target">目标位置；为 null 时取轴最近一次定位指令的目标</param>
        /// <param name="token">取消令牌</param>
        /// <returns>到位返回 null，否则返回未到位的原因</returns>
        protected async Task<string?> CheckAxisArrivedAsync(IAxis axis, double? target = null, CancellationToken token = default)
        {
            ArgumentNullException.ThrowIfNull(axis);
            if (axis is IHardwareDevice { IsSimulated: true }) return null;
            return (await FindArrivalFaultAsync(axis, target, token).ConfigureAwait(false))?.Message;
        }

        /// <summary><see cref="FindArrivalFaultAsync"/> 的内部标记（不是报警码）：复查结束时轴仍在运动或状态读不到</summary>
        private const string StillMoving = "";

        /// <summary>核对已停下的轴，到位返回 null。规则见 <see cref="WaitAxisMoveDoneAsync"/>。</summary>
        private static async Task<(string Code, string Message)?> FindArrivalFaultAsync(IAxis axis, double? target, CancellationToken token)
        {
            target ??= axis.CommandedPosition;
            double tolerance = GetArrivalTolerance(axis);

            (string Code, string Message) fault = default;
            for (int i = 0; i < 10; i++) // 刚停下时状态和位置可能还没刷新，最多复查约 300ms
            {
                var status = axis.AxisIOStatus;
                if (status is { ALM: true })
                    return (AlarmCodes.Hardware.ServoError, "伺服报警，未走到目标位置");

                // 轴又动起来了：还没停，位置不能拿来判断
                if (status is { MoveDone: false })
                {
                    fault = (StillMoving, status.ReadFailed ? "读取轴状态失败，无法确认是否到位" : "轴仍在运动，尚未到位");
                    await Task.Delay(30, token).ConfigureAwait(false);
                    continue;
                }

                bool onLimit = status != null && (status.PEL || status.MEL);
                string limitText = onLimit ? $"碰到限位（PEL={status!.PEL}, MEL={status.MEL}）" : string.Empty;

                if (target is not { } t || tolerance <= 0)
                {
                    // 没有目标或没有可用的允许偏差：只能看限位
                    if (!onLimit) return null;
                    fault = (AlarmCodes.Hardware.AxisLimitError, limitText);
                }
                else if (axis.CurrentPosition is not { } position)
                {
                    fault = (AlarmCodes.Hardware.AxisGetCurrentPositionFailed, "获取当前位置失败，无法确认是否到位");
                }
                else
                {
                    double error = Math.Abs(position - t);
                    if (error <= tolerance) return null;
                    fault = onLimit
                        ? (AlarmCodes.Hardware.AxisLimitError, $"{limitText}，停在 {position:F3}，目标 {t:F3}")
                        : (AlarmCodes.Hardware.AxisMoveInaccuratePositioning, $"未到位：停在 {position:F3}，目标 {t:F3}，偏差 {error:F3} 超过允许值 {tolerance:F3}");
                }

                await Task.Delay(30, token).ConfigureAwait(false);
            }
            return fault;
        }

        /// <summary>到位允许偏差：轴参数“定位精度”；没填时取点表总行程的 1%。返回 0 表示无法核对。</summary>
        private static double GetArrivalTolerance(IAxis axis)
        {
            double accuracy = axis.Param?.PositioningAccuracy ?? 0;
            if (accuracy > 0) return accuracy;

            var points = axis.PointTable;
            if (points == null || points.Count < 2) return 0;
            return (points.Max(p => p.TargetPosition) - points.Min(p => p.TargetPosition)) * 0.01;
        }



        /// <summary>
        /// 执行回原点并等待完成。
        /// <para>回零中伺服报警立即失败；限位不算失败（部分回零模式就是靠限位找原点）。失败时停轴、上报模组报警并返回 false；
        /// 回零指令被拒绝时直接返回 false，不停轴也不报警（原因见硬件日志）。</para>
        /// </summary>
        public  async Task<bool> WaitHomeDoneAsync(IAxis axis, int timeoutMs = 30_000, CancellationToken token = default)
        {
            if (axis == null) return false;

            // 模拟模式：保持直接视为完成
            if (axis is IHardwareDevice { IsSimulated: true })
                return true;
            var axisName = (axis as IHardwareDevice)?.DeviceName ?? "未知轴";

            using var timeoutCts = new CancellationTokenSource(timeoutMs);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, timeoutCts.Token);

            if (!await axis.HomeAsync(token).ConfigureAwait(false))
                return false;

            (string Code, string Message) fault;
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                bool started = false; // 见过“回零中 / 未完成”，之后的完成才属于本次
                while (true)
                {
                    await Task.Delay(10, linked.Token).ConfigureAwait(false);
                    var status = axis.AxisIOStatus;
                    if (status == null || status.ReadFailed) continue;

                    if (status.ALM)
                    {
                        fault = (AlarmCodes.Hardware.ServoError, "伺服报警，回零中断");
                        break;
                    }

                    if (status.Homing || !status.HomeDone)
                    {
                        started = true;
                        continue;
                    }

                    // 刚下发时可能读到上一次残留的“回零完成”；一直没见到变化时，500ms 后按完成处理
                    if (started || sw.ElapsedMilliseconds >= 500)
                    {
                        _logger?.Info($"[{MechanismName}] 轴 [{axisName}] 回原点完成");
                        return true;
                    }
                }
            }
            catch (OperationCanceledException)
            {
                // 优先判断是否是外部主动取消。如果是，将异常继续往上抛（对齐 WaitAxisMoveDoneAsync 的处理）。
                if (token.IsCancellationRequested)
                {
                    _logger?.Info($"[{MechanismName}] 轴 [{axisName}] 等待回零被外部手动取消");
                    token.ThrowIfCancellationRequested();
                }
                if (!timeoutCts.IsCancellationRequested) return false;
                fault = (AlarmCodes.Hardware.HomingTimeout, $"等待回零完成超时（{timeoutMs} ms）");
            }

            token.ThrowIfCancellationRequested();

            // 先物理制动：回零超时后轴可能仍在运动，必须立即停止，否则有撞机/超程风险
            await axis.StopAsync(CancellationToken.None).ConfigureAwait(false);

            HasAlarm = true;
            _logger?.Error($"[{MechanismName}] 轴 [{axisName}] {fault.Message}");
            AlarmTriggered?.Invoke(this, new MechanismAlarmEventArgs
            {
                MechanismName = this.MechanismName,
                HardwareName = axisName,
                ErrorCode = fault.Code,
                ErrorMessage = fault.Message
            });
            return false;
        }

        /// <summary>
        /// 绝对位置移动并等待完成（组合方法）。
        /// </summary>
        protected async Task<bool> MoveAbsAndWaitAsync(
            IAxis axis, double position, double velocity,
            double acc, double dec, double sTime,
            int timeoutMs = 30_000, CancellationToken token = default)
        {
            var axisName = (axis as IHardwareDevice)?.DeviceName ?? "未知轴";
            _logger?.Info($"[{MechanismName}] 轴 [{axisName}] 绝对移动 → {position:F2} μm @ {velocity} μm/s");

            if (!await axis.MoveAbsoluteAsync(position, velocity, acc, dec, sTime, token).ConfigureAwait(false))
                return false;

            return await WaitAxisMoveDoneAsync(axis, timeoutMs, position, token).ConfigureAwait(false);
        }

        /// <summary>
        /// 相对位置移动并等待完成（组合方法）。
        /// </summary>
        protected async Task<bool> MoveRelAndWaitAsync(
            IAxis axis, double distance, double velocity,
            double acc, double dec, double sTime,
            int timeoutMs = 30_000, CancellationToken token = default)
        {
            var axisName = (axis as IHardwareDevice)?.DeviceName ?? "未知轴";
            _logger?.Info($"[{MechanismName}] 轴 [{axisName}] 相对移动 {distance:+0.##;-0.##} μm @ {velocity} μm/s");

            if (!await axis.MoveRelativeAsync(distance, velocity, acc, dec, sTime, token).ConfigureAwait(false))
                return false;

            return await WaitAxisMoveDoneAsync(axis, timeoutMs, token: token).ConfigureAwait(false);
        }

        /// <summary>
        /// 按点表名称移动并等待完成（组合方法，速度/加速度从点表读取）。
        /// </summary>
        public  async Task<bool> MoveToPointAndWaitAsync(
            IAxis axis, string pointName,
            int timeoutMs = 30_000, CancellationToken token = default)
        {
            var axisName = (axis as IHardwareDevice)?.DeviceName ?? "未知轴";
            _logger?.Info($"[{MechanismName}] 轴 [{axisName}] 移动到点位 [{pointName}]");

            if (!await axis.MoveToPointAsync(pointName, token).ConfigureAwait(false))
                return false;

            return await WaitPointMoveAsync(axis, pointName, timeoutMs, token).ConfigureAwait(false);
        }

        /// <summary>
        /// 等待已下发的点位运动到位。暂停恢复后重新发起运动（可多次）；报警、未到位、超时已经停轴上报，不能再动，返回 false。
        /// </summary>
        private async Task<bool> WaitPointMoveAsync(IAxis axis, string pointName, int timeoutMs, CancellationToken token)
        {
            // 传入目标位置做到位核对
            double? target = axis.PointTable.FirstOrDefault(p => p.Name == pointName)?.TargetPosition;

            while (true)
            {
                var result = await WaitAxisMoveCoreAsync(axis, timeoutMs, target, token).ConfigureAwait(false);
                if (result != AxisWaitResult.Paused) return result == AxisWaitResult.Done;

                token.ThrowIfCancellationRequested();
                _logger?.Info($"[{MechanismName}] 轴 [{(axis as IHardwareDevice)?.DeviceName ?? "未知轴"}] 暂停恢复，重新移动到 [{pointName}]");
                if (!await axis.MoveToPointAsync(pointName, token).ConfigureAwait(false))
                    return false;
            }
        }

        /// <summary>
        /// 并发移动多个轴到各自指定点位，等待所有轴全部到位（Task.WhenAll 模式）。
        ///
        /// 用法示例：
        ///   await MoveMultiAxesToPointsAsync(new[]
        ///   {
        ///       (_xAxis, nameof(XPoints.PickAbove)),
        ///       (_yAxis, nameof(YPoints.PickAbove)),
        ///   }, token: token);
        ///
        /// 注意：所有轴同时启动运动，适用于轴间无机械干涉的场景。
        ///   若存在干涉风险，请分步调用 MoveToPointAndWaitAsync。
        /// 任一轴下发失败或未到位时，停下本次的所有轴并返回 false；外部取消（暂停、停止）时照常抛出，不额外停轴。
        /// </summary>
        /// <param name="moves">轴-点位对集合</param>
        /// <param name="timeoutMs">等待单轴到位的超时毫秒数，默认 30 秒</param>
        /// <param name="token">取消令牌</param>
        public async Task<bool>  MoveMultiAxesToPointsAsync(
            IEnumerable<(IAxis axis, string pointName)> moves,
            int timeoutMs = 30_000,
            CancellationToken token = default)
        {
            var moveList = moves.ToList();
            if (moveList.Count == 0) return true;

            // 1. 并发发出所有轴的运动指令
            var startTasks = moveList.Select(async m =>
            {
                var axisName = (m.axis as IHardwareDevice)?.DeviceName ?? "未知轴";
                _logger?.Info($"[{MechanismName}] 轴 [{axisName}] 移动到点位 [{m.pointName}]（多轴并发）");
                return await m.axis.MoveToPointAsync(m.pointName, token).ConfigureAwait(false);
            }).ToList();

            if (!await AllSucceededOrStopAsync(startTasks).ConfigureAwait(false))
            {
                _logger?.Error($"[{MechanismName}] 多轴并发移动：部分轴指令发送失败，已停止本次所有轴");
                return false;
            }

            // 2. 并发等待所有轴到位；一轴失败就不再等其余轴，立即停下
            using var group = CancellationTokenSource.CreateLinkedTokenSource(token);
            var waitTasks = moveList.Select(async m =>
            {
                bool ok = false;
                try
                {
                    ok = await WaitPointMoveAsync(m.axis, m.pointName, timeoutMs, group.Token).ConfigureAwait(false);
                    return ok;
                }
                finally
                {
                    if (!ok) group.Cancel();
                }
            }).ToList();

            if (!await AllSucceededOrStopAsync(waitTasks).ConfigureAwait(false))
            {
                _logger?.Error($"[{MechanismName}] 多轴并发移动：部分轴未到位（原因见上一条），已停止本次所有轴");
                return false;
            }

            _logger?.Info($"[{MechanismName}] 多轴并发移动完成（共 {moveList.Count} 轴）");
            return true;

            // 等全部任务结束；有轴失败或抛异常时停下所有轴。只有取消、没有失败时按取消抛出
            async Task<bool> AllSucceededOrStopAsync(List<Task<bool>> tasks)
            {
                try
                {
                    if ((await Task.WhenAll(tasks).ConfigureAwait(false)).All(r => r)) return true;
                }
                catch (Exception) when (tasks.Any(t => t.IsFaulted || (t.IsCompletedSuccessfully && !t.Result)))
                {
                    // 失败轴的报警会取消工站令牌，其余轴的等待随之取消：以失败为准，继续往下停轴
                }

                await Task.WhenAll(moveList.Select(async m =>
                {
                    try { await m.axis.StopAsync(CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception ex) { _logger?.Error($"[{MechanismName}] 停轴异常: {ex.Message}"); }
                })).ConfigureAwait(false);

                if (tasks.FirstOrDefault(t => t.IsFaulted) is { } faulted)
                    await faulted.ConfigureAwait(false); // 抛出原异常
                return false;
            }
        }

        /// <summary>
        /// 通用泛型方法：校验并补齐指定轴的点位
        /// </summary>
        /// <typeparam name="TEnum">点位枚举类型</typeparam>
        /// <param name="axis">目标轴实例</param>
        /// <summary>
        /// 校验并补齐指定轴的点位
        /// </summary>
        public static  void EnsurePointsExist<TEnum>(IAxis axis) where TEnum : struct, Enum
        {
            bool isModified = false;

            // 1. 将当前轴已有的点位名称提取成 HashSet，查询速度 O(1)
            // 假设你的 AxisPoint 实体类中包含了 Name 属性 (通常点表都会有名字)
            HashSet<string> existingPointNames = [.. axis.PointTable.Select(p => p.Name)];
            int index = 0;
            // 2. 遍历枚举中的所有定义
            foreach (TEnum enumValue in Enum.GetValues(typeof(TEnum)))
            {
                string expectedPointName = enumValue.ToString();

                // 3. 检查是否缺失
                if (!existingPointNames.Contains(expectedPointName))
                {

                    AxisPoint newPoint = new()
                    {
                        Name = expectedPointName,
                        SortOrder = index++,
                    };

                    // 4. 添加到内存点表
                    axis.AddOrUpdatePoint(newPoint);
                    isModified = true;
                }
            }

            // 5. 如果发生了任何新增，触发一次持久化保存
            if (isModified)
            {
                axis.SavePointTable();
            }
        }

        /// <summary>
        /// 确保模拟量设备的通道表包含两个业务枚举定义的全部通道（与 <see cref="EnsurePointsExist{TEnum}"/> 同一思路）。
        /// <para>缺失的 <c>(方向, 通道号)</c> 按默认值补一行：名称取 [Description]（无则取枚举名），
        /// 0~10V 对应 0~10、仿真模式为【等待直接通过】；已有的行一律不动。
        /// 有新增时写回 <c>HardwareConfig.ConnectionParameters["Channels"]</c> 并持久化，再热更新到设备。</para>
        /// <para>与点表不同，通道表存在 HardwareConfig 里，必须经 <see cref="HardwareManagerService"/> 保存，
        /// 因此是实例方法；在 <c>InternalInitializeAsync</c> 末尾调用。</para>
        /// </summary>
        /// <typeparam name="TIn">AI 枚举（int 值 = AI 通道号）</typeparam>
        /// <typeparam name="TOut">AO 枚举（int 值 = AO 通道号）</typeparam>
        protected async Task EnsureAnalogChannelsAsync<TIn, TOut>(IAnalogIOController device)
            where TIn : struct, Enum
            where TOut : struct, Enum
        {
            ArgumentNullException.ThrowIfNull(device);

            var rows = device.InputChannels.Concat(device.OutputChannels).ToList();
            var keys = rows.Select(r => (r.Direction, r.Channel)).ToHashSet();
            int added = 0;

            void AddMissing<TEnum>(AnalogDirection direction) where TEnum : struct, Enum
            {
                foreach (TEnum value in Enum.GetValues(typeof(TEnum)))
                {
                    int channel = Convert.ToInt32(value);
                    if (!keys.Add((direction, channel))) continue;

                    string name = typeof(TEnum).GetField(value.ToString())?
                        .GetCustomAttribute<DescriptionAttribute>()?.Description ?? value.ToString();
                    var row = new AnalogChannelConfig
                    {
                        Direction = direction,
                        Channel = channel,
                        Name = name,
                        SignalType = AnalogSignalType.Voltage0To10,
                        EngMin = 0,
                        EngMax = 10,
                        OutputMin = 0,
                        OutputMax = 10,
                        SimMode = AnalogSimMode.AlwaysPass,
                    };
                    row.ApplySignalTypeDefaults();
                    rows.Add(row);
                    added++;
                }
            }

            AddMissing<TIn>(AnalogDirection.Input);
            AddMissing<TOut>(AnalogDirection.Output);
            if (added == 0) return;

            var result = device.UpdateChannels(rows);
            if (!result.Success)
            {
                HardwareLogger.Error($"[{MechanismName}] 补全模拟量设备 [{device.DeviceName}] 通道表失败：{string.Join("；", result.Errors)}");
                return;
            }

            var config = HardwareManagerService.GetConfig(device.DeviceId);
            if (config == null)
            {
                HardwareLogger.Warn($"[{MechanismName}] 未找到模拟量设备 [{device.DeviceId}] 的硬件配置，补全的 {added} 个通道只在内存中生效");
                return;
            }

            config.ConnectionParameters[AnalogChannelJson.ChannelsKey] = AnalogChannelJson.Serialize(rows);
            await HardwareManagerService.SaveConfigAsync(config);
            HardwareLogger.Info($"[{MechanismName}] 已为模拟量设备 [{device.DeviceName}] 补全 {added} 个通道并保存");
        }
    }
}
