using PF.Core.Constants;
using PF.Core.Enums;
using PF.Core.Events;
using PF.Core.Interfaces.Alarm;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Device.Hardware.Motor.Basic;
using PF.Core.Interfaces.Logging;
using PF.Core.Interfaces.Station;
using PF.Core.Interfaces.Sync;
using PF.Core.Models;
using PF.Infrastructure.Logging;
using Stateless;
using System.Collections.Concurrent;

namespace PF.Infrastructure.Station
{
    /// <summary>
    /// 全局主控调度器基类（Infrastructure 层）。
    ///
    /// <para>
    /// 【职责概述】
    /// 负责统筹协调整条产线上所有子工站（<see cref="IStation"/>）的生命周期、状态流转与运行模式切换，
    /// 是产线级状态机与子工站状态机之间的桥接层。
    /// </para>
    ///
    /// <para>
    /// 【状态生命周期 (State Lifecycle)】
    /// <code>
    ///   Uninitialized ──(Initialize)──→ Initializing ──(InitializeDone)──────────→ Idle
    ///                                                  └──────(Error)─────────────→ InitAlarm
    ///   Idle          ──(Start)───────→ Running
    ///                 ──(Initialize)──→ Initializing  （Idle 下支持重新初始化）
    ///   Running       ──(Pause)───────→ Paused
    ///                 ──(Stop)────────→ Uninitialized
    ///                 ──(Error)───────→ RunAlarm
    ///   Paused        ──(Resume)──────→ Running
    ///                 ──(Stop)────────→ Uninitialized
    ///   InitAlarm     ──(Reset)───────→ Resetting ──(ResetDoneUninitialized)──→ Uninitialized
    ///   RunAlarm      ──(Reset)───────→ Resetting ──(ResetDone)──────────────→ Idle
    ///                                              └──(Error)─────────────────→ InitAlarm / RunAlarm
    /// </code>
    /// </para>
    ///
    /// <para>
    /// 【并发安全设计】
    /// <list type="bullet">
    ///   <item>状态变迁互斥：<c>_machineLock</c>（SemaphoreSlim(1,1)）保护所有 Fire / FireAsync 调用。</item>
    ///   <item>硬件按钮防抖：<c>_hardwareOpGate</c>（SemaphoreSlim(1,1)，非阻塞 WaitAsync(0)）
    ///         防止 Start/Reset 按钮抖动或快速重复触发产生并发调用。</item>
    ///   <item>报警去重：<c>_reportedAlarmKeys</c>（ConcurrentDictionary）在同一报警周期内对相同
    ///         "工站+错误码+硬件名"组合去重，避免日志和 AlarmService 被淹没。</item>
    ///   <item>停止意图标志：<c>_subStationStopsAreIntentional</c> 在 Stop/Pause 期间置位，
    ///         抑制 OnSubStationStateChanged 守卫因预期的 Uninitialized 跳转触发误报。
    ///         标志在 FireAsync(Stop) 完成之后才归零，消除状态机跳转前的误报窗口。</item>
    ///   <item>双重释放防护：<c>_disposed</c>（int）通过 Interlocked.CompareExchange 原子 check-and-set。</item>
    /// </list>
    /// </para>
    ///
    /// <para>
    /// 【继承扩展点】
    /// <list type="bullet">
    ///   <item><see cref="OnHardwareInputReceived"/>：重写以处理自定义硬件输入类型（默认处理 Start/Pause/Reset）。</item>
    ///   <item><see cref="OnAfterResetSuccess"/>：全线复位成功后的回调，可在此清理业务状态或发送通知。</item>
    ///   <item><see cref="OnHardwareResetRequested"/>：处理来自硬件层的单工站局部复位请求，可重写以添加自定义路由逻辑。</item>
    /// </list>
    /// </para>
    /// </summary>
    public abstract partial class BaseMasterController : IMasterController
    {
        #region Fields & Properties

        /// <summary>获取全局主控当前所处的生命周期状态，由 Stateless 状态机维护。</summary>
        public MachineState CurrentState => _globalMachine.State;

        /// <summary>获取当前全局运行模式（Normal / DryRun 等），由 <see cref="SetMode"/> 在 Idle 下统一切换。</summary>
        public OperationMode CurrentMode { get; private set; } = OperationMode.Normal;

        /// <summary>
        /// 全局主控状态变迁时触发，携带新目标状态。
        /// 在独立 Task.Run 线程中异步派发，订阅者不得在回调中同步调用 Fire。
        /// </summary>
        public event EventHandler<MachineState>? MasterStateChanged;

        /// <summary>
        /// 任一子工站触发真实报警（非级联码）时，在主控层向上汇聚后触发。
        /// 同一报警周期内对相同"工站+错误码+硬件名"组合去重，避免事件风暴。
        /// </summary>
        public event EventHandler<StationAlarmEventArgs>? MasterAlarmTriggered;

        /// <summary>
        /// 人为复位的权限检查委托（参数为触发来源描述，如"物理复位按钮"/"系统复位"，返回是否允许复位）。
        /// <para>
        /// 由宿主（<c>PFApplicationBase</c>）在启动时注入，按"当前登录用户等级 ≥ 活跃报警中最高的清除等级"判定，
        /// 拒绝时由委托自行记录日志并提示用户。为 null 时不做检查（保持旧行为）。
        /// </para>
        /// <para>
        /// 生效范围：物理复位按钮、<see cref="RequestSystemResetAsync"/>（SystemResetRequestedEvent）。
        /// <see cref="ResetAllAsync"/> 本身不受控，供程序内部调用；界面上的复位入口请改走 <see cref="RequestSystemResetAsync"/>。
        /// </para>
        /// </summary>
        public Func<string, bool>? ResetAuthorization { get; set; }

        /// <summary>
        /// 指示当前是否因参数变更而需要重新初始化设备。
        /// 基类默认返回 false，子类可 override 以提供实际状态。
        /// </summary>
        public virtual bool IsReinitializationRequired => false;

        /// <summary>
        /// 当检测到需要重新初始化设备的参数变更时触发。
        /// 基类默认不会触发此事件，子类可 override 以提供实际实现。
        /// </summary>
        public virtual event EventHandler? ReinitializationRequired;

        /// <summary>日志服务，构造时注入，不允许为 null；没写分类的日志归入 Process 分类。</summary>
        protected readonly ILogService _logger;

        /// <summary>
        /// 主控日志记录器，与 <see cref="_logger"/> 同为 Process 分类（名称沿用旧版）。
        /// 主控层应优先使用此 Logger 记录全局状态机/生命周期相关日志。
        /// </summary>
        protected CategoryLogger SystemLogger =>
            _systemLogger ??= new CategoryLogger(_logger, LogCategories.Process);
        private CategoryLogger _systemLogger;

        /// <summary>
        /// 硬件输入事件总线（可选）。订阅 <see cref="HardwareInputEventBus.HardwareInputTriggered"/>，
        /// 将物理按钮（启动/暂停/复位）信号路由到对应的业务方法。
        /// </summary>
        protected readonly HardwareInputEventBus? _hardwareEventBus;

        /// <summary>受主控管理的所有子工站列表（只读快照，构造时传入）。</summary>
        protected readonly IReadOnlyList<IStation> _subStations;

        /// <summary>报警服务（可选），用于持久化活跃报警记录和触发报警通知。</summary>
        private readonly IAlarmService? _alarmService;

        /// <summary>全局 Stateless 状态机实例，表示整条产线的运行状态。</summary>
        protected readonly StateMachine<MachineState, MachineTrigger> _globalMachine;

        /// <summary>
        /// 状态变迁互斥锁（SemaphoreSlim(1,1)）。
        /// 保证同一时刻只有一个线程能执行 _globalMachine.Fire，防止并发报警与 API 调用的状态撕裂。
        /// </summary>
        private readonly SemaphoreSlim _machineLock = new(1, 1);

        /// <summary>
        /// 停止意图标志：在主控主动发起 Stop / Pause 时置 <c>true</c>，完成后置 <c>false</c>。
        /// <see cref="OnSubStationStateChanged"/> 守卫读取此标志，在预期的 Uninitialized 跳转时抑制误报。
        /// </summary>
        private volatile bool _subStationStopsAreIntentional;

        /// <summary>标记当前全局报警是否源自初始化阶段，决定复位完成后的路由目标。</summary>
        private volatile bool _masterCameFromInitAlarm;

        /// <summary>
        /// 初始化中止标志：由 <see cref="StopAllAsync"/> 在取消 <see cref="_initCts"/> 前置 <c>true</c>，
        /// <see cref="InitializeAllAsync"/> 检测到此标志后跳过后续状态触发，由 Stop 路径接管状态机。
        /// </summary>
        private volatile bool _abortInitRequested;

        /// <summary>
        /// 获取当前全局报警是否源自初始化阶段。
        /// 子类可在 <see cref="OnAfterResetSuccess"/> 中读取，决定是否需要重新初始化。
        /// </summary>
        protected bool MasterCameFromInitAlarm => _masterCameFromInitAlarm;

        /// <summary>
        /// 全线初始化的取消令牌源，由 <see cref="InitializeAllAsync"/> 创建并通过
        /// <see cref="Interlocked.Exchange"/> 原子替换；任一子工站初始化失败时，
        /// <see cref="OnSubStationStateChanged"/> 调用 Cancel 中断其余子站的并行初始化。
        /// </summary>
        private CancellationTokenSource? _initCts;

        /// <summary>
        /// 外部注册的硬件复位路由委托（通过 <see cref="RegisterHardwareResetHandler"/> 注入）。
        /// 存在时优先执行，实现 Shell 层与 Infrastructure 层的解耦。
        /// </summary>
        private Action<HardwareResetRequest>? _hardwareResetHandler;

        /// <summary>
        /// 释放标志（0 = 未释放，1 = 已释放）。
        /// 通过 Interlocked.CompareExchange 原子 check-and-set，防止并发 Dispose 双重释放。
        /// </summary>
        private int _disposed;

        /// <summary>
        /// 硬件操作互斥门（SemaphoreSlim(1,1)，非阻塞 WaitAsync(0)）。
        /// 防止硬件按钮抖动或快速重复触发时 ExecuteSmartStartAsync / ExecuteHardwareResetAsync 并发执行。
        /// 后到的指令被直接丢弃并记录警告日志，不进入等待队列。
        /// </summary>
        private readonly SemaphoreSlim _hardwareOpGate = new(1, 1);

        /// <summary>
        /// 硬件输入监控（可选）。传入后由主控按状态统一驱动安全门上锁/解锁，工站无需参与：
        /// 进入 <see cref="IsDoorLockState"/> 前检查门并上锁，离开后等所有轴停稳再解锁。
        /// </summary>
        protected readonly IHardwareInputMonitor? _safetyInputMonitor;

        /// <summary>硬件管理服务（可选），用于离开上锁状态时判断所有轴是否停稳。</summary>
        private readonly IHardwareManagerService? _hardwareManager;

        /// <summary>
        /// 门锁代次：每次上锁/发起解锁都 +1。延迟解锁任务只在代次未变时才生效，
        /// 防止"暂停后马上恢复"时旧的解锁任务把新上的锁解开。
        /// </summary>
        private long _doorLockGeneration;

        /// <summary>保护"代次校验 + 许可写入"的原子性（上锁在 _machineLock 内，解锁在后台任务里）。</summary>
        private readonly object _doorLockSync = new();

        // 工站间信号量同步（IStationSyncService）由各子类工站按需持有，主控基类本身不消费，故不在此声明。

        #endregion

        #region Constructor

        /// <summary>
        /// 初始化全局主控基类：注册子工站事件、订阅硬件输入总线、配置全局状态机。
        /// </summary>
        /// <param name="logger">日志服务，不可为 null。</param>
        /// <param name="hardwareEventBus">硬件输入事件总线，可为 null（无物理按钮时）。</param>
        /// <param name="subStations">受管理的子工站集合，不可为 null。</param>
        /// <param name="alarmService">报警持久化服务，可为 null（无 AlarmService 时）。</param>
        /// <param name="safetyInputMonitor">硬件输入监控，可为 null（不使用安全门门锁联动时）。</param>
        /// <param name="hardwareManager">硬件管理服务，可为 null；为 null 时离开上锁状态不等轴停稳直接解锁。</param>
        /// <exception cref="ArgumentNullException"><paramref name="logger"/> 或 <paramref name="subStations"/> 为 null 时抛出。</exception>
        protected BaseMasterController(
            ILogService logger,
            HardwareInputEventBus? hardwareEventBus,
            IEnumerable<IStation> subStations,
            IAlarmService? alarmService = null,
            IHardwareInputMonitor? safetyInputMonitor = null,
            IHardwareManagerService? hardwareManager = null)
        {
            _logger = (logger ?? throw new ArgumentNullException(nameof(logger))).WithCategory(LogCategories.Process);
            _alarmService = alarmService;
            _hardwareEventBus = hardwareEventBus;
            _safetyInputMonitor = safetyInputMonitor;
            _hardwareManager = hardwareManager;
            _subStations = subStations?.ToList() ?? throw new ArgumentNullException(nameof(subStations));


            // 订阅所有子工站的报警、自恢复和状态变迁事件，汇聚到主控层统一处理
            foreach (var station in _subStations)
            {
                station.StationAlarmTriggered += OnSubStationAlarm;
                station.StationAlarmAutoCleared += OnSubStationAlarmAutoCleared;
                station.StationStateChanged += OnSubStationStateChanged;
            }

            if (_hardwareEventBus != null)
            {
                // 单独订阅：子类重写 OnHardwareInputReceived 不调 base 时，急停 / 开门仍能收回例程占用；
                // 订阅在前，收回原因记成"安全门打开（SafeDoor1）"而不是报警码
                _hardwareEventBus.HardwareInputTriggered += OnHardwareInputForOccupancy;
                _hardwareEventBus.HardwareInputTriggered += OnHardwareInputReceived;
                _hardwareEventBus.HardwareInputRestored  += OnHardwareInputRestored;
            }

            _globalMachine =new StateMachine<MachineState, MachineTrigger>(MachineState.Uninitialized);
            ConfigureGlobalMachine();
        }

        #endregion

        #region State Machine Configuration

        /// <summary>
        /// 配置全局 Stateless 状态机的所有状态、允许触发器及进出动作。
        /// </summary>
        private void ConfigureGlobalMachine()
        {
            // 每次状态变迁后在独立线程通知外部订阅者，避免回调中同步调用 Fire 导致 _machineLock 死锁
            _globalMachine.OnTransitioned(t =>
            {
                _logger.Info($"【全局主控】状态切换: {t.Source} -> {t.Destination}");

                // 门锁在状态锁内同步处理，保证与状态变迁严格同序（MasterStateChanged 为异步派发，顺序无保证）
                // 例程持有门锁时不在这里解锁（例程释放占用时等轴停稳再解）
                if (!IsDoorLockState(t.Destination) && !OccupancyHoldsDoorLock)
                    BeginDeferredDoorUnlock();
                OnTransitionForOccupancy(t.Destination);

                var handler = MasterStateChanged;
                if (handler != null)
                {
                    var dest = t.Destination;
                    _ = Task.Run(() =>
                    {
                        try { handler.Invoke(this, dest); }
                        catch (Exception ex) { _logger.Error($"【主控】MasterStateChanged 订阅者异常: {ex.Message}"); }
                    });
                }
            });

            _globalMachine.Configure(MachineState.Uninitialized)
                .Permit(MachineTrigger.Initialize, MachineState.Initializing);

            _globalMachine.Configure(MachineState.Initializing)
                .Permit(MachineTrigger.InitializeDone, MachineState.Idle)
                .Permit(MachineTrigger.Error, MachineState.InitAlarm)
                .Permit(MachineTrigger.Stop, MachineState.Uninitialized);

            _globalMachine.Configure(MachineState.Idle)
                .Permit(MachineTrigger.Start, MachineState.Running)
                .Permit(MachineTrigger.Initialize, MachineState.Initializing)
                .Permit(MachineTrigger.Stop, MachineState.Uninitialized)
                .Permit(MachineTrigger.Error, MachineState.RunAlarm);

            _globalMachine.Configure(MachineState.Running)
                // 从 Start 进入：逐站启动业务循环（顺序）
                .OnEntryFromAsync(MachineTrigger.Start, StartAllSubStationsAsync)
                // 从 Resume 进入：逐站恢复业务循环（顺序）
                .OnEntryFromAsync(MachineTrigger.Resume, ResumeAllSubStationsAsync)
                // 退出到 Paused 时同步暂停所有子站（OnExit 在状态机锁内同步执行，不可异步）
                .OnExit(t =>
                {
                    if (t.Destination == MachineState.Paused)
                        PauseAllSubStationsSafely();
                })
                .Permit(MachineTrigger.Pause, MachineState.Paused)
                .Permit(MachineTrigger.Stop, MachineState.Uninitialized)
                .Permit(MachineTrigger.Error, MachineState.RunAlarm);

            _globalMachine.Configure(MachineState.Paused)
                .Permit(MachineTrigger.Resume, MachineState.Running)
                .Permit(MachineTrigger.Stop, MachineState.Uninitialized)
                .Permit(MachineTrigger.Error, MachineState.RunAlarm);

            _globalMachine.Configure(MachineState.InitAlarm)
                .OnEntry(() =>
                {

                    _masterCameFromInitAlarm = true;
                    // 级联触发所有子工站进入报警状态，使子站业务循环同步终止
                    TriggerAllSubStationAlarmsSafely();
                })
                .Permit(MachineTrigger.Reset, MachineState.Resetting);

            _globalMachine.Configure(MachineState.RunAlarm)
                .OnEntry(() =>
                {
                    _masterCameFromInitAlarm = false;
                    TriggerAllSubStationAlarmsSafely();
                })
                .Permit(MachineTrigger.Reset, MachineState.Resetting);

            _globalMachine.Configure(MachineState.Resetting)
                .Permit(MachineTrigger.ResetDone, MachineState.Idle)
                .Permit(MachineTrigger.ResetDoneUninitialized, MachineState.Uninitialized)
                // 复位过程中再次出错：动态路由回原始报警状态
                .PermitDynamic(MachineTrigger.Error,
                    () => _masterCameFromInitAlarm ? MachineState.InitAlarm : MachineState.RunAlarm);
        }

        /// <summary>
        /// 按顺序逐站启动所有子工站的业务循环。
        /// 顺序启动确保依赖前序工站就绪的工站能按正确顺序进入 Running 状态。
        /// 单个工站启动失败不阻断其余工站。
        /// </summary>
        private async Task StartAllSubStationsAsync()
        {
            foreach (var s in _subStations)
            {
                try { await s.StartAsync().ConfigureAwait(false); }
                catch (Exception ex) { _logger.Error($"【主控】启动工站 [{s.StationName}] 失败: {ex.Message}"); }
            }
            VerifySubStationsRunning("启动");
        }

        /// <summary>
        /// 按顺序逐站恢复所有子工站的业务循环（暂停后续跑）。
        /// </summary>
        private async Task ResumeAllSubStationsAsync()
        {
            foreach (var s in _subStations)
            {
                try { await s.ResumeAsync().ConfigureAwait(false); }
                catch (Exception ex) { _logger.Error($"【主控】续跑工站 [{s.StationName}] 失败: {ex.Message}"); }
            }
            VerifySubStationsRunning("续跑");
        }

        /// <summary>
        /// 逐站启动/续跑后核对子站确实进入 Running。
        /// 子站状态机拒绝 Start/Resume 时（如它处于 Uninitialized）StartAsync 会静默返回：
        /// 此前主控照样显示 Running，那个工站却根本没在跑，也没有任何报警。
        /// 已进入报警态的工站会自己上报根因，这里不重复。
        /// </summary>
        private void VerifySubStationsRunning(string action)
        {
            var notRunning = _subStations
                .Where(s => s.CurrentState is not (MachineState.Running or MachineState.InitAlarm or MachineState.RunAlarm))
                .ToList();
            if (notRunning.Count == 0) return;

            var detail = string.Join("、", notRunning.Select(s => $"{s.StationName}({s.CurrentState})"));
            _logger.Error($"【主控】{action}后有工站未进入运行：{detail}，全线进入报警。");
            _alarmService?.TriggerAlarm("主控", AlarmCodes.System.StationNotReady, $"{action}后有工站未进入运行：{detail}");

            // 当前处于状态机 OnEntry 内（持有状态锁），必须在独立线程触发，否则死锁
            _ = Task.Run(() =>
            {
                try { Fire(MachineTrigger.Error); }
                catch (Exception ex) { _logger.Error($"【主控】切入报警状态失败: {ex.Message}"); }
            });
        }

        /// <summary>
        /// 在状态机 OnExit 回调中同步暂停所有子工站。
        /// 设置 <c>_subStationStopsAreIntentional</c> 抑制 OnSubStationStateChanged 的守卫误报。
        /// </summary>
        private void PauseAllSubStationsSafely()
        {
            _subStationStopsAreIntentional = true;
            try
            {
                foreach (var s in _subStations)
                {
                    try { s.Pause(); }
                    catch (Exception ex) { _logger.Error($"工站 [{s.StationName}] 暂停失败: {ex.Message}"); }
                }
            }
            finally { _subStationStopsAreIntentional = false; }
        }

        /// <summary>
        /// 级联触发所有子工站进入报警状态（CascadeAlarm）。
        /// 在主控进入 InitAlarm / RunAlarm 时调用，使各子站业务循环同步终止并进入安全状态。
        /// </summary>
        private void TriggerAllSubStationAlarmsSafely()
        {
            foreach (var s in _subStations)
            {
                try { s.TriggerAlarm(); }
                catch (Exception ex) { _logger.Error($"【主控】级联触发工站 [{s.StationName}] 报警失败: {ex.Message}"); }
            }
        }

        #endregion

        #region Hardware Smart Routing

        /// <summary>
        /// 以"主控"为来源触发报警，供子类在 OnHardwareInputReceived 重写中调用特定硬件输入的报警。
        /// </summary>
        protected void TriggerMasterAlarm(string errorCode, string? runtimeMessage = null)
            => _alarmService?.TriggerAlarm("主控", errorCode, runtimeMessage);

        /// <summary>
        /// 以"主控"为来源清除指定报警，供子类在 OnHardwareInputRestored 重写中调用。
        /// </summary>
        protected void ClearMasterAlarm(string errorCode)
            => _alarmService?.ClearAlarmAutomatically("主控", errorCode);

        /// <summary>
        /// 处理来自 <see cref="HardwareInputEventBus"/> 的物理按钮输入。
        /// 默认路由：Start → SmartStart（带互斥门）；Pause → PauseAll；Reset → SmartReset（带互斥门）。
        /// 如需处理自定义输入类型，重写此方法并在 base.OnHardwareInputReceived 前/后添加分支。
        /// </summary>
        /// <param name="inputType">硬件输入类型（见 <see cref="HardwareInputType"/>）。</param>
        protected virtual void OnHardwareInputReceived(string inputType)
        {
            switch (inputType)
            {
                case HardwareInputType.Start: _ = ExecuteSmartStartAsync(); break;
                case HardwareInputType.Pause: PauseAll(); break;
                case HardwareInputType.Reset: _ = ExecuteHardwareResetAsync(); break;
                case HardwareInputType.SafeDoor:  HandleSafetyBreach(AlarmCodes.Safety.SafeDoorOpen);  break;
                case HardwareInputType.SafeDoor1: HandleSafetyBreach(AlarmCodes.Safety.SafeDoorOpen1); break;
                case HardwareInputType.SafeDoor2: HandleSafetyBreach(AlarmCodes.Safety.SafeDoorOpen2); break;
            }
        }

        /// <summary>
        /// 安全门在上锁状态下被打开（锁失效或被强行拉开）的统一处理：报警后按当前状态停机。
        /// <list type="bullet">
        ///   <item>Running → Pause；</item>
        ///   <item>Initializing → Error（进入 InitAlarm，级联各子站报警），再取消并行初始化；</item>
        ///   <item>其余状态只报警（Monitor 仅在持有上锁许可时触发，正常不会走到这里）。</item>
        /// </list>
        /// 子类处理自定义安全输入时调用此方法，而不是自行 PauseAll，否则初始化期间开门不会停机。
        /// </summary>
        /// <param name="alarmCode">报警码。</param>
        /// <param name="runtimeMessage">附加运行时信息。</param>
        protected void HandleSafetyBreach(string alarmCode, string? runtimeMessage = null)
        {
            _alarmService?.TriggerAlarm("主控", alarmCode, runtimeMessage);
            AbortOccupancy($"安全输入触发（{alarmCode}）");
            switch (CurrentState)
            {
                case MachineState.Running:
                    PauseAll();
                    break;
                case MachineState.Initializing:
                    // 先切 InitAlarm 再取消：反过来 InitializeAllAsync 可能在取消后抢先 Fire(InitializeDone)
                    Fire(MachineTrigger.Error);
                    try { _initCts?.Cancel(); } catch { }
                    break;
            }
        }

        /// <summary>
        /// 处理来自 <see cref="HardwareInputEventBus"/> 的 Safety 组输入恢复事件（从激活态返回静止态）。
        /// 默认路由：SafeDoor 关闭 → 清除对应报警，使下次开门能重新触发弹窗。
        /// 如需扩展其他安全装置的恢复逻辑，重写此方法。
        /// </summary>
        /// <param name="inputType">硬件输入类型（见 <see cref="HardwareInputType"/>）。</param>
        protected virtual void OnHardwareInputRestored(string inputType)
        {
            switch (inputType)
            {
                case HardwareInputType.SafeDoor:
                    _alarmService?.ClearAlarmAutomatically("主控", AlarmCodes.Safety.SafeDoorOpen);
                    _logger.Info("【全局主控】安全门已关闭，清除安全门报警记录。");
                    break;
            }
        }

        /// <summary>
        /// 硬件 Start 按钮的智能路由执行方法：
        /// 根据当前状态自动选择 Initialize+Start、Start 或 Resume。
        /// 通过 <c>_hardwareOpGate</c> 互斥门防止并发触发，后到的指令直接丢弃。
        /// </summary>
        private async Task ExecuteSmartStartAsync()
        {
            // 非阻塞尝试获取互斥门；获取失败说明另一操作正在进行，丢弃本次指令
            if (!await _hardwareOpGate.WaitAsync(0).ConfigureAwait(false))
            {
                _logger.Warn("【全局主控】SmartStart 指令被丢弃，硬件操作互斥门正忙。");
                return;
            }
            try
            {
                switch (CurrentState)
                {
                    case MachineState.Uninitialized:
                        // 未初始化时：先初始化，成功后自动启动
                        await InitializeAllAsync().ConfigureAwait(false);
                        if (CurrentState == MachineState.Idle) await StartAllAsync().ConfigureAwait(false);
                        break;
                    case MachineState.Idle:
                        await StartAllAsync().ConfigureAwait(false);
                        break;
                    case MachineState.Paused:
                        await ResumeAllAsync().ConfigureAwait(false);
                        break;
                    default:
                        _logger.Warn($"【全局主控】当前状态 {CurrentState} 忽略启动指令。");
                        break;
                }
            }
            catch (Exception ex)
            {
                _logger.Warn($"【全局主控】SmartStart 执行失败: {ex.Message}");
            }
            finally
            {
                _hardwareOpGate.Release();
            }
        }

        /// <summary>
        /// 硬件 Reset 按钮的执行方法，通过 <c>_hardwareOpGate</c> 互斥门防止并发触发。
        /// 内部调用 <see cref="ResetAllAsync"/>，后到的指令直接丢弃。
        /// </summary>
        private async Task ExecuteHardwareResetAsync()
        {
            if (!await _hardwareOpGate.WaitAsync(0).ConfigureAwait(false))
            {
                _logger.Warn("【全局主控】Reset 指令被丢弃，硬件操作互斥门正忙。");
                return;
            }
            try
            {
                if (!IsResetAuthorized("物理复位按钮")) return;
                await ResetAllAsync().ConfigureAwait(false);
            }
            catch (Exception ex) { _logger.Error($"【全局主控】硬件触发复位失败: {ex.Message}"); }
            finally { _hardwareOpGate.Release(); }
        }

        #endregion

        #region Sub-Station Events

        /// <summary>
        /// 监听子工站状态变迁，实现两个守卫逻辑：
        /// <list type="number">
        ///   <item>初始化阶段：任一子站进入报警 → 取消 <c>_initCts</c> 中断其余子站的并行初始化。</item>
        ///   <item>运行/暂停阶段：子站非预期跳回 Uninitialized → 触发全线报警（状态撕裂保护）。</item>
        /// </list>
        /// </summary>
        private void OnSubStationStateChanged(object? sender, StationStateChangedEventArgs e)
        {
            var stationName = (sender as IStation)?.StationName ?? "未知工站";
            var masterState = CurrentState;

            // 守卫一：初始化阶段任一工站失败，取消整批并行初始化任务
            if (masterState == MachineState.Initializing
                && (e.NewState == MachineState.InitAlarm || e.NewState == MachineState.RunAlarm))
            {
                _logger.Warn($"【主控】工站 [{stationName}] 初始化失败({e.NewState})，取消其余工站初始化。");
                try { _initCts?.Cancel(); } catch { }
            }

            // 守卫二：运行/暂停期间子站非预期跳回 Uninitialized（如子站独立 Stop 或异常崩溃）
            // _subStationStopsAreIntentional 为 true 时说明是主控主动 Stop/Pause，忽略此守卫
            if (!_subStationStopsAreIntentional
                && (masterState == MachineState.Running || masterState == MachineState.Paused)
                && e.NewState == MachineState.Uninitialized
                && e.OldState != MachineState.Resetting)
            {
                _logger.Warn($"【主控守卫】状态撕裂！工站 [{stationName}] 从 {e.OldState} 跳回 Uninitialized，触发全线报警。");
                // 在独立线程中触发，避免在事件回调中同步调用 Fire 导致 _machineLock 死锁
                _ = Task.Run(() =>
                {
                    try { Fire(MachineTrigger.Error); }
                    catch (Exception ex) { _logger.Error($"【主控守卫】切入报警状态失败: {ex.Message}"); }
                });
            }
        }

        /// <summary>
        /// 处理子工站上报的真实报警事件：
        /// <list type="number">
        ///   <item>过滤级联报警码（CascadeAlarm），避免主控自身触发的级联信号造成循环。</item>
        ///   <item>对相同"工站+错误码+硬件名"组合去重，防止重复写入日志和 AlarmService。</item>
        ///   <item>向上触发 <see cref="MasterAlarmTriggered"/> 事件，通知 Shell / UI 层。</item>
        ///   <item>驱动主控状态机进入 RunAlarm / InitAlarm 状态。</item>
        /// </list>
        /// </summary>
        private void OnSubStationAlarm(object? sender, StationAlarmEventArgs e)
        {
            // 忽略来自主控自身级联触发的 CascadeAlarm，防止事件回环
            if (e.ErrorCode == AlarmCodes.System.CascadeAlarm) return;

            var source = (sender as IStation)?.StationName ?? "未知工站";

            // 以 AlarmService 的活跃报警字典为唯一去重源：TriggerAlarm 幂等，
            // 首次触发返回 true。删除主控本地 _reportedAlarmKeys，避免两层去重生命周期
            // 不一致（本地仅复位时清、活跃字典随清警即清）导致"报警残留、再次触发弹不出"。
            bool isFirst = _alarmService?.TriggerAlarm(source, e.ErrorCode, e.RuntimeMessage) ?? true;
            if (isFirst)
            {
                // 有报警服务时由它按报警等级记录，这里只补充硬件名；没有时这是唯一的一条，记 Error
                _logger.Log(_alarmService != null ? LogLevel.Info : LogLevel.Error, $"【报警】{source} | {e.ErrorCode}" +
                    (e.HardwareName != null ? $" | 硬件:{e.HardwareName}" : string.Empty) +
                    (e.RuntimeMessage != null ? $" | {e.RuntimeMessage}" : string.Empty));

                try { MasterAlarmTriggered?.Invoke(this, e); }
                catch (Exception ex) { _logger.Error($"【主控】MasterAlarmTriggered 订阅者异常: {ex.Message}"); }
            }

            // 无论是否去重，均尝试驱动主控进入报警状态（Fire 内部有 CanFire 保护，重复调用安全）
            _ = Task.Run(() =>
            {
                try { Fire(MachineTrigger.Error); }
                catch (Exception ex) { _logger.Fatal($"【主控】尝试切入报警失败: {ex.Message}"); }
            });
        }

        /// <summary>
        /// 处理子工站硬件自恢复事件，通知 AlarmService 清除该工站的活跃报警记录。
        /// </summary>
        private void OnSubStationAlarmAutoCleared(object? sender, EventArgs e)
        {
            var source = (sender as IStation)?.StationName ?? "未知工站";
            _logger.Info($"【主控】工站 [{source}] 硬件自恢复，主动清除报警服务记录。");
            // 自恢复只撤销显示，不触发工站局部复位（设备自己好了不代表可以无人值守地执行复位动作，仍需操作员复位）
            _alarmService?.ClearAlarmAutomatically(source);
        }

        #endregion

        #region Global Core API

        /// <summary>
        /// 驱动全局状态机从 Idle 进入 Running，状态机 OnEntry 会自动逐站调用 StartAsync。
        /// </summary>
        public async Task StartAllAsync()
        {
            if (RefuseWhenOccupied("启动")) return;
            if (!await PrepareDoorLocksAsync(MachineTrigger.Start).ConfigureAwait(false)) return;
            try { await FireAsync(MachineTrigger.Start).ConfigureAwait(false); }
            finally { _safetyInputMonitor?.ReleasePreLock(); }
        }

        /// <summary>
        /// 并行停止所有子工站（最多 4 路并发），等待各站安全停稳后驱动主控状态机回到 Uninitialized。
        /// </summary>
        /// <remarks>
        /// <c>_subStationStopsAreIntentional</c> 在整个操作期间保持 <c>true</c>，
        /// 在 FireAsync(Stop) 完成后才归零，避免子站过渡期间 OnSubStationStateChanged 守卫触发误报。
        /// </remarks>
        public async Task StopAllAsync()
        {
            // 停止永远放行；有例程在跑时先收回占用，例程的 OnAbortAsync 负责停轴
            AbortOccupancy("停止");
            _subStationStopsAreIntentional = true;
            try
            {
                // 初始化中止：先设标志、取消 _initCts，再立即 Fire(Stop) 抢占状态机，
                // 防止 InitializeAllAsync 的 Error/InitializeDone 路径先于 Stop 触发。
                if (CurrentState == MachineState.Initializing)
                {
                    _abortInitRequested = true;
                    var initCts = Interlocked.Exchange(ref _initCts, null);
                    try { initCts?.Cancel(); } catch { }
                    try { initCts?.Dispose(); } catch { }
                    Fire(MachineTrigger.Stop);  // Initializing → Uninitialized
                }

                try
                {
                    await Parallel.ForEachAsync(_subStations,
                        new ParallelOptions { MaxDegreeOfParallelism = 4 },
                        async (station, _) =>
                        {
                            try { await station.StopAsync().ConfigureAwait(false); }
                            catch (Exception ex) { _logger.Warn($"【主控】工站 [{station.StationName}] 停止异常: {ex.Message}"); }
                        }).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.Warn($"【主控】并行停止产生异常: {ex.Message}");
                }
                // 必须在 flag 归零之前完成状态机跳转，避免仍在过渡的子站状态变更触发误报警
                // 若已由 Initializing 中止路径转移到 Uninitialized，则无需再次 Fire
                if (CurrentState != MachineState.Uninitialized)
                    await FireAsync(MachineTrigger.Stop).ConfigureAwait(false);
            }
            finally
            {
                _subStationStopsAreIntentional = false;
            }
        }

        /// <summary>
        /// 同步暂停所有子工站并驱动全局状态机进入 Paused。
        /// 实际子站暂停动作在 ConfigureGlobalMachine 的 Running.OnExit 中触发。
        /// </summary>
        /// <remarks>有例程在运行时同时收回其占用（例程停轴）。</remarks>
        public void PauseAll()
        {
            AbortOccupancy("暂停");
            Fire(MachineTrigger.Pause);
        }

        /// <summary>
        /// 驱动全局状态机从 Paused 进入 Running，状态机 OnEntry 会自动逐站调用 ResumeAsync。
        /// </summary>
        public async Task ResumeAllAsync()
        {
            if (RefuseWhenOccupied("恢复运行")) return;
            if (!await PrepareDoorLocksAsync(MachineTrigger.Resume).ConfigureAwait(false)) return;
            try { await FireAsync(MachineTrigger.Resume).ConfigureAwait(false); }
            finally { _safetyInputMonitor?.ReleasePreLock(); }
        }

        /// <summary>
        /// 设置全局运行模式并同步下发到所有子工站。
        /// 仅在 <see cref="MachineState.Idle"/> 状态下允许切换，运行中调用将被拒绝并返回 <c>false</c>。
        /// </summary>
        /// <param name="mode">目标运行模式。</param>
        /// <returns>设置成功返回 <c>true</c>；当前不在 Idle 状态返回 <c>false</c>。</returns>
        public bool SetMode(OperationMode mode)
        {
            if (CurrentState != MachineState.Idle) return false;
            CurrentMode = mode;
            foreach (var s in _subStations) s.CurrentMode = mode;
            return true;
        }

        /// <summary>
        /// 全线并行初始化（限流模式，最多 4 路并发，全局超时 120 s）。
        /// 流程：驱动主控进入 Initializing → 并行 ExecuteInitializeAsync → 检查结果 → InitializeDone 或 Error。
        /// 任一子站失败时取消其余子站的初始化（通过 <c>_initCts</c>）并触发 InitAlarm。
        /// </summary>
        public async Task InitializeAllAsync()
        {
            if (RefuseWhenOccupied("初始化")) return;
            _logger.Info("【主控】开始全线初始化(限流模式)...");
            if (!await PrepareDoorLocksAsync(MachineTrigger.Initialize).ConfigureAwait(false)) return;
            // 使用 Fire 返回值原子判断：在锁内完成 CanFire + Fire，消除 TOCTOU 竞态
            bool fired;
            try { fired = Fire(MachineTrigger.Initialize); }
            finally { _safetyInputMonitor?.ReleasePreLock(); }
            if (!fired) return;

            // 清零上一轮可能残留的中止标志（如 StopAllAsync 与上一轮初始化的异常退出路径竞态时未被消费），
            // 否则本轮初始化成功后会跳过 InitializeDone，主控永久卡在 Initializing
            _abortInitRequested = false;

            // 超时单独一个 CTS：_initCts 还会被"某工站失败 / 安全门 / Stop"主动取消，
            // 只有拆开才能在取消后分辨出"是不是超时"，从而报出超时这一根因
            var timeoutCts = new CancellationTokenSource(InitializeTimeout);
            var cts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token);
            // 原子替换 _initCts，取消并释放上次遗留的（若有）
            var oldCts = Interlocked.Exchange(ref _initCts, cts);
            try { oldCts?.Cancel(); oldCts?.Dispose(); } catch { }
            try
            {
                await Parallel.ForEachAsync(_subStations,
                    new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cts.Token },
                    async (station, token) =>
                    {
                        try { await station.ExecuteInitializeAsync(token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { throw; }  // 向上传播，终止 ForEachAsync
                        catch (Exception ex) { _logger.Error($"【主控】初始化工站 [{station.StationName}] 异常: {ex.Message}"); }
                    }).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 某工站失败触发 _initCts.Cancel() 属于预期流程（该工站已带真实报警码上报）；
                // 超时则没有任何工站会上报根因，此前现场只看到"初始化报警"、报警列表为空
                if (timeoutCts.IsCancellationRequested && !_abortInitRequested)
                {
                    var pending = string.Join("、", _subStations
                        .Where(s => s.CurrentState == MachineState.Initializing)
                        .Select(s => s.StationName));
                    _logger.Error($"【主控】全线初始化超时（{InitializeTimeout.TotalSeconds:0} s），未完成工站：{pending}");
                    _alarmService?.TriggerAlarm("主控", AlarmCodes.System.InitializationTimeout,
                        $"全线初始化超过 {InitializeTimeout.TotalSeconds:0} s 未完成" + (pending.Length > 0 ? $"，未完成工站：{pending}" : string.Empty));
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"【主控】初始化异常: {ex.Message}");
                // 提前 return 也必须消费中止标志，防止残留污染下一轮初始化
                _abortInitRequested = false;
                // 此前误报为 InitializationTimeout +"设备复位时间过长"，与实际原因无关
                _alarmService?.TriggerAlarm("主控", AlarmCodes.System.StationInitFailed, $"全线初始化异常：{ex.Message}");
                Fire(MachineTrigger.Error);
                return;
            }
            finally
            {
                // 仅在 _initCts 仍为本次 cts 时才清空，防止并发调用时误清另一次的 cts
                Interlocked.CompareExchange(ref _initCts, null, cts);
                try { cts.Dispose(); } catch { }
                try { timeoutCts.Dispose(); } catch { }
            }

            // 外部 StopAllAsync 请求中止初始化：跳过后续状态触发，由 Stop 路径负责状态机
            if (_abortInitRequested)
            {
                _abortInitRequested = false;
                return;
            }

            // 检查是否有子站仍处于报警状态（初始化失败但未抛出异常的情况）
            bool hasFailedStation = _subStations.Any(s =>
                s.CurrentState == MachineState.InitAlarm || s.CurrentState == MachineState.RunAlarm);

            if (hasFailedStation)
            {
                _logger.Error("【主控】部分工站初始化失败，进入初始化报警。");
                Fire(MachineTrigger.Error);
                return;
            }

            // 工站状态机拒绝 Initialize 时（如它处于 Paused）ExecuteInitializeAsync 会静默返回，
            // 既不报警也不就绪；若不检查，主控会带着没就绪的工站进入 Idle，之后 Start 时它静默不启动
            var notReady = _subStations.Where(s => s.CurrentState != MachineState.Idle).ToList();
            if (notReady.Count > 0)
            {
                var detail = string.Join("、", notReady.Select(s => $"{s.StationName}({s.CurrentState})"));
                _logger.Error($"【主控】初始化结束时有工站未就绪：{detail}");
                _alarmService?.TriggerAlarm("主控", AlarmCodes.System.StationNotReady, $"初始化结束时有工站未就绪：{detail}");
                Fire(MachineTrigger.Error);
                return;
            }

            Fire(MachineTrigger.InitializeDone);
        }

        /// <summary>全线初始化超时（默认 120 s），子类可按设备规模重写</summary>
        protected virtual TimeSpan InitializeTimeout => TimeSpan.FromSeconds(120);

        /// <summary>
        /// 复位超时（默认 30 s），子类可按设备规模重写。全线复位与人工清除报警触发的单工站复位共用此值。
        /// <para>模组注册了恢复慢的受监控资源（如重新加载视觉方案要几分钟）时，项目须按资源实际恢复时间调大。</para>
        /// </summary>
        protected virtual TimeSpan ResetTimeout => TimeSpan.FromSeconds(30);

        /// <summary>
        /// 全线并行复位（限流模式，最多 4 路并发，全局超时 30 s）。
        /// 流程：驱动主控进入 Resetting → 并行 ExecuteResetAsync → 触发 ResetDone 或 ResetDoneUninitialized。
        /// 超时或任意子站复位失败时触发 Error 回退到报警状态。
        /// </summary>
        public async Task ResetAllAsync()
        {
            if (RefuseWhenOccupied("复位")) return;
            _logger.Info("【主控】开始全线复位(限流并行模式)...");
            if (!Fire(MachineTrigger.Reset)) return;

            using var cts = new CancellationTokenSource(ResetTimeout);
            try
            {
                await Parallel.ForEachAsync(_subStations,
                    new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = cts.Token },
                    async (station, token) =>
                    {
                        try { await station.ExecuteResetAsync(token).ConfigureAwait(false); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex) { _logger.Error($"【主控】复位工站 [{station.StationName}] 异常: {ex.Message}"); }
                    }).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                if (cts.IsCancellationRequested)
                {
                    var pending = string.Join("、", _subStations
                        .Where(s => s.CurrentState == MachineState.Resetting)
                        .Select(s => s.StationName));
                    _logger.Error($"【主控】全线复位超时（{ResetTimeout.TotalSeconds:0} s），系统重新回到报警状态。未完成工站：{pending}");
                    // 此前只记日志：主控回到报警态，报警列表里却没有"复位超时"这一条
                    _alarmService?.TriggerAlarm("主控", AlarmCodes.System.ResetTimeout,
                        $"全线复位超过 {ResetTimeout.TotalSeconds:0} s 未完成" + (pending.Length > 0 ? $"，未完成工站：{pending}" : string.Empty));
                }
                else
                {
                    _logger.Warn("【主控】全线复位操作已被人工打断/取消。");
                }
                Fire(MachineTrigger.Error);
                return;
            }
            catch (Exception ex)
            {
                _logger.Error($"【主控】复位失败: {ex.Message}，重新回到报警状态。");
                _alarmService?.TriggerAlarm("主控", AlarmCodes.System.StationResetFailed, $"全线复位异常：{ex.Message}");
                Fire(MachineTrigger.Error);
                return;
            }

            // 检查是否有子站复位失败（与 InitializeAllAsync 的 hasFailedStation 检查对称）：
            // 子站 ExecuteResetAsync 的异常在上方 lambda 中被吞掉仅记日志，且失败子站重新进入
            // 报警态时携带的是无码 CascadeAlarm（会被 OnSubStationAlarm 过滤），若不在此检查，
            // 主控会带着仍在报警的子站清空活跃报警并回到 Idle，后续 Start 时该子站静默不启动。
            bool hasFailedStation = _subStations.Any(s =>
                s.CurrentState == MachineState.InitAlarm || s.CurrentState == MachineState.RunAlarm);
            if (hasFailedStation)
            {
                _logger.Error("【主控】部分工站复位失败，系统重新回到报警状态。");
                Fire(MachineTrigger.Error);
                return;
            }

            OnAfterResetSuccess();
            _alarmService?.ClearAllActiveAlarms();

            // 根据报警来源阶段选择复位完成触发器
            var resetTrigger = _masterCameFromInitAlarm
                ? MachineTrigger.ResetDoneUninitialized   // 初始化报警：复位后回 Uninitialized，需重新初始化
                : MachineTrigger.ResetDone;               // 运行期报警：复位后直接回 Idle，可重新启动

            await FireAsync(resetTrigger).ConfigureAwait(false);
        }

        #endregion

        #region Hardware Reset Mechanisms

        /// <summary>
        /// 系统全局复位入口，由 Shell 层在收到 SystemResetRequestedEvent 时调用，界面上的复位按钮也应走这里。
        /// 先经 <see cref="ResetAuthorization"/> 权限检查，通过后委托给 <see cref="ResetAllAsync"/>。
        /// </summary>
        public Task RequestSystemResetAsync()
        {
            if (!IsResetAuthorized("系统复位")) return Task.CompletedTask;

            _logger.Info("【主控】接收到系统复位请求，开始执行全线复位...");
            return ResetAllAsync();
        }

        /// <summary>执行 <see cref="ResetAuthorization"/> 检查；委托异常时按拒绝处理（宁可多按一次也不越权清警）。</summary>
        private bool IsResetAuthorized(string trigger)
        {
            var authorize = ResetAuthorization;
            if (authorize == null) return true;

            try
            {
                if (authorize(trigger)) return true;
                _logger.Warn($"【主控】{trigger}被拒绝：当前用户权限不足。");
                return false;
            }
            catch (Exception ex)
            {
                _logger.Error($"【主控】{trigger}权限检查异常，按拒绝处理: {ex.Message}");
                return false;
            }
        }

        /// <summary>
        /// 清空所有子工站的记忆参数。仅在设备处于未初始化状态时允许执行。
        /// </summary>
        /// <exception cref="InvalidOperationException">设备不处于未初始化状态。</exception>
        public void ClearAllStationMemory()
        {
            if (_globalMachine.State != MachineState.Uninitialized)
                throw new InvalidOperationException($"清空记忆仅允许在未初始化状态下执行，当前状态：{_globalMachine.State}");

            _logger.Info("【主控】开始清空所有子工站记忆参数...");
            foreach (var station in _subStations)
            {
                try
                {
                    station.ClearMemory();
                    _logger.Info($"【主控】已清空工站 [{station.StationName}] 的记忆参数。");
                }
                catch (Exception ex)
                {
                    _logger.Error($"【主控】清空工站 [{station.StationName}] 记忆参数失败: {ex.Message}");
                }
            }
            _logger.Success("【主控】所有子工站记忆参数已清空。");
        }

        /// <inheritdoc/>
        public void ClearStationMemory(string stationName)
        {
            if (_globalMachine.State != MachineState.Uninitialized)
                throw new InvalidOperationException($"清空记忆仅允许在未初始化状态下执行，当前状态：{_globalMachine.State}");

            var station = _subStations.FirstOrDefault(s => s.StationName == stationName);
            if (station == null)
            {
                _logger.Warn($"【主控】未找到工站 [{stationName}]，跳过记忆清除。");
                return;
            }
            try
            {
                station.ClearMemory();
                _logger.Info($"【主控】已清空工站 [{stationName}] 的记忆参数。");
            }
            catch (Exception ex)
            {
                _logger.Error($"【主控】清空工站 [{stationName}] 记忆参数失败: {ex.Message}");
                throw;
            }
        }

        /// <summary>
        /// 全线复位成功后的扩展钩子，在 AlarmService.ClearAllActiveAlarms 之前调用。
        /// 子类可在此清理业务状态、发送通知或更新 UI。默认为空操作。
        /// </summary>
        protected virtual void OnAfterResetSuccess() { }

        /// <summary>
        /// 注册硬件复位请求处理委托（由 Shell 层注入，实现 Prism 事件总线与 Infrastructure 层的解耦）。
        /// 注册后 <see cref="OnHardwareResetRequested"/> 将优先调用此委托，而非默认路由逻辑。
        /// </summary>
        /// <param name="handler">处理 <see cref="HardwareResetRequest"/> 的委托。</param>
        public void RegisterHardwareResetHandler(Action<HardwareResetRequest> handler)
            => _hardwareResetHandler = handler;

        /// <summary>
        /// 处理来自硬件层的单工站局部复位请求（如伺服驱动器自动发出的清错请求）。
        /// <list type="number">
        ///   <item>优先调用通过 <see cref="RegisterHardwareResetHandler"/> 注册的自定义委托。</item>
        ///   <item>否则按 request.Source 定位目标子站，验证其处于报警状态后，
        ///         在独立线程（带 30 s 超时）执行 ExecuteResetAsync。</item>
        /// </list>
        /// </summary>
        /// <param name="request">硬件复位请求，包含来源工站名和错误码列表。</param>
        public virtual void OnHardwareResetRequested(HardwareResetRequest request)
        {
            if (request == null) return;
            // 例程运行中不复位工站（复位会动机构，和例程抢轴）；报警留着，例程结束后再清除
            if (RefuseWhenOccupied($"工站「{request.Source}」的复位")) return;

            // 优先走注册的自定义路由（Shell 层通过 Prism 事件总线桥接）
            var handler = _hardwareResetHandler;
            if (handler != null)
            {
                try { handler(request); return; }
                catch (Exception ex) { _logger.Error($"【主控】硬件复位路由异常: {ex.Message}"); }
            }

            var station = _subStations.FirstOrDefault(s => s.StationName == request.Source);
            if (station == null) return;
            // 仅对当前处于报警状态的工站执行复位，防止误操作正常运行中的工站
            if (station.CurrentState != MachineState.InitAlarm && station.CurrentState != MachineState.RunAlarm) return;

            _logger.Info($"【主控】接收到硬件复位请求，来源：{request.Source}，错误码：{string.Join(", ", request.ErrorCodes)}");

            _ = Task.Run(async () =>
            {
                // 使用 ResetTimeout（默认 30 s）超时，防止复位操作因硬件无响应而永久阻塞线程池线程；
                // 恢复慢的受监控资源（如重新加载视觉方案）由项目重写 ResetTimeout 放宽
                var timeout = ResetTimeout;
                using var resetCts = new CancellationTokenSource(timeout);
                try { await station.ExecuteResetAsync(resetCts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { _logger.Warn($"【主控】子站局部硬件复位超时（{timeout.TotalSeconds:0} s），来源：{request.Source}"); }
                catch (Exception ex) { _logger.Error($"【主控】硬件复位请求执行失败，来源：{request.Source}: {ex.Message}"); }
            });
        }

        #endregion

        #region Safety Door Locks (安全门门锁联动)

        /// <summary>
        /// 需要锁门的主控状态。默认 Initializing / Running（有运动）；
        /// Resetting 按框架约定只清状态不动作，不锁。
        /// </summary>
        protected virtual bool IsDoorLockState(MachineState state)
            => state is MachineState.Initializing or MachineState.Running;

        /// <summary>离开上锁状态后等待所有轴停稳的超时；超时后保持上锁并报警，停稳后自动解锁。</summary>
        protected virtual TimeSpan DoorUnlockHaltTimeout => TimeSpan.FromSeconds(5);

        /// <summary>等待轴停稳的轮询间隔。</summary>
        protected virtual TimeSpan DoorUnlockPollInterval => TimeSpan.FromMilliseconds(50);

        /// <summary>
        /// 进入上锁状态前的"先锁后验"（状态锁之外、Fire 之前调用）：
        /// 预上锁 → 等锁定监控型门的信号稳定 → 检查门。未关好则撤销预上锁、报警并拒绝。
        /// 通过后由 Fire 内的 <see cref="TryArmDoorLocks"/> 再查一次（此时信号已可信）并转为上锁许可，
        /// 调用方须在 Fire 之后调用 ReleasePreLock（锁已由许可接管，输出不会闪断）。
        /// </summary>
        /// <returns>true = 放行（或无需门锁处理）；false = 拒绝，调用方直接返回。</returns>
        private async Task<bool> PrepareDoorLocksAsync(MachineTrigger trigger)
        {
            var monitor = _safetyInputMonitor;
            if (monitor == null || !TriggerEntersDoorLockState(trigger)) return true;
            // 当前状态本就不允许这次触发时不去动门锁（Fire 内仍会再判一次）
            if (!_globalMachine.CanFire(trigger)) return true;

            // 初始化 / 启动是"从头开始"，先清掉工站开门窗口残留的停用标记，预上锁才覆盖到这些门
            if (trigger != MachineTrigger.Resume)
                monitor.ResetAllSafetyDoorsEnabled();

            IReadOnlyList<string> notClosed;
            try
            {
                notClosed = await monitor.PreLockAndVerifyAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                monitor.ReleasePreLock();
                _logger.Error($"【主控】安全门先锁后验异常，拒绝 {trigger}：{ex.Message}");
                return false;
            }

            if (notClosed.Count == 0) return true;

            monitor.ReleasePreLock();
            var doors = string.Join("、", notClosed);
            _logger.Warn($"【主控】安全门未关闭或门锁未吸合，拒绝 {trigger}：{doors}");
            _alarmService?.TriggerAlarm("主控", AlarmCodes.Safety.DoorNotClosed, $"未关闭或门锁未吸合：{doors}");
            return false;
        }

        private MachineState? DoorLockTargetOf(MachineTrigger trigger) => trigger switch
        {
            MachineTrigger.Initialize => MachineState.Initializing,
            MachineTrigger.Start      => MachineState.Running,
            MachineTrigger.Resume     => MachineState.Running,
            _ => null
        };

        private bool TriggerEntersDoorLockState(MachineTrigger trigger)
            => DoorLockTargetOf(trigger) is { } dest && IsDoorLockState(dest);

        /// <summary>
        /// 进入上锁状态前的门禁检查（在 <c>_machineLock</c> 内、Fire 之前调用）：
        /// 有已启用且未屏蔽的门未关闭 → 报警并拒绝本次触发；否则先上锁再放行，保证运动开始前门已锁。
        /// </summary>
        /// <returns>true = 放行；false = 拒绝触发。</returns>
        private bool TryArmDoorLocks(MachineTrigger trigger)
        {
            var monitor = _safetyInputMonitor;
            if (monitor == null || !TriggerEntersDoorLockState(trigger)) return true;

            // 初始化 / 启动是"从头开始"，清掉工站开门窗口残留的停用标记；
            // 恢复（Resume）保留，工站重新进入原步序时会自行再开窗口
            if (trigger != MachineTrigger.Resume)
                monitor.ResetAllSafetyDoorsEnabled();

            var openDoors = monitor.GetOpenArmedDoors();
            if (openDoors.Count > 0)
            {
                var doors = string.Join("、", openDoors);
                _logger.Warn($"【主控】安全门未关闭，拒绝 {trigger}：{doors}");
                _alarmService?.TriggerAlarm("主控", AlarmCodes.Safety.DoorNotClosed, $"未关闭或门锁未吸合：{doors}");
                return false;
            }

            _alarmService?.ClearAlarmAutomatically("主控", AlarmCodes.Safety.DoorNotClosed);
            lock (_doorLockSync)
            {
                // 代次 +1 使尚未完成的延迟解锁任务作废
                Interlocked.Increment(ref _doorLockGeneration);
                monitor.SetLockPermit(true);
            }
            return true;
        }

        /// <summary>
        /// 离开上锁状态：后台等所有轴停稳后撤销上锁许可。
        /// 超时仍未停稳 → 保持上锁并报警，继续等待，停稳后自动解锁并清除该报警。
        /// </summary>
        private void BeginDeferredDoorUnlock()
        {
            var monitor = _safetyInputMonitor;
            if (monitor == null || !monitor.IsLockPermitted) return;

            long generation = Interlocked.Increment(ref _doorLockGeneration);
            _ = Task.Run(async () =>
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                bool alarmed = false;
                try
                {
                    while (true)
                    {
                        if (Volatile.Read(ref _disposed) != 0) return;
                        if (Interlocked.Read(ref _doorLockGeneration) != generation) return;

                        var moving = GetMovingAxes();
                        if (moving.Count == 0) break;

                        if (!alarmed && sw.Elapsed >= DoorUnlockHaltTimeout)
                        {
                            alarmed = true;
                            var axes = string.Join("、", moving);
                            _logger.Warn($"【主控】离开上锁状态 {DoorUnlockHaltTimeout.TotalSeconds:0.#}s 后轴仍未停稳，安全门保持上锁：{axes}");
                            _alarmService?.TriggerAlarm("主控", AlarmCodes.Safety.DoorUnlockBlocked, $"未停稳：{axes}");
                        }
                        await Task.Delay(DoorUnlockPollInterval).ConfigureAwait(false);
                    }

                    lock (_doorLockSync)
                    {
                        if (Interlocked.Read(ref _doorLockGeneration) != generation) return;
                        monitor.SetLockPermit(false);
                    }
                    _logger.Info($"【主控】所有轴已停稳（{sw.ElapsedMilliseconds} ms），安全门解锁。");
                }
                catch (Exception ex)
                {
                    _logger.Error($"【主控】安全门延迟解锁异常，门保持上锁：{ex.Message}");
                }
                finally
                {
                    if (alarmed) _alarmService?.ClearAlarmAutomatically("主控", AlarmCodes.Safety.DoorUnlockBlocked);
                }
            });
        }

        /// <summary>
        /// 返回仍在运动的轴名称。
        /// 仿真轴视为已停稳；断开连接的轴不受控也无法确认，视为已停稳（否则断线会把门永久锁死）；
        /// 在线但读不到 IO 状态的轴无法确认停稳，按未停稳处理。
        /// 未注入 <see cref="IHardwareManagerService"/> 时不做判断，直接视为全部停稳。
        /// </summary>
        private List<string> GetMovingAxes()
        {
            var result = new List<string>();
            if (_hardwareManager == null) return result;

            foreach (var axis in _hardwareManager.ActiveDevices.OfType<IAxis>())
            {
                if (axis.IsSimulated || !axis.IsConnected) continue;
                var status = axis.AxisIOStatus;
                if (status == null || status.ReadFailed)
                    result.Add($"{axis.DeviceId}(状态未知)");
                else if (status.Moving || status.Homing)
                    result.Add(axis.DeviceId);
            }
            return result;
        }

        #endregion

        #region Thread-Safe Triggers

        /// <summary>
        /// 线程安全地同步触发全局状态机变迁（阻塞获取锁，最多等待 5 s）。
        /// </summary>
        /// <param name="trigger">要触发的状态机触发器。</param>
        /// <returns><c>true</c> 表示变迁成功；<c>false</c> 表示已释放、锁超时或当前状态不允许此触发。</returns>
        private bool Fire(MachineTrigger trigger)
        {
            if (Volatile.Read(ref _disposed) != 0) return false;
            bool acquired = false;
            try
            {
                acquired = _machineLock.Wait(TimeSpan.FromSeconds(5));
                if (!acquired)
                {
                    _logger.Error($"【主控】Fire({trigger}) 获取状态锁超时。");
                    return false;
                }
                if (!_globalMachine.CanFire(trigger)) return false;
                if (IsTriggerBlockedByOccupancy(trigger)) return false;
                if (!TryArmDoorLocks(trigger)) return false;
                _globalMachine.Fire(trigger);
                return true;
            }
            catch (ObjectDisposedException) { return false; }
            finally
            {
                if (acquired) { try { _machineLock.Release(); } catch (ObjectDisposedException) { } }
            }
        }

        /// <summary>
        /// 线程安全地异步触发全局状态机变迁（异步等待锁，最多等待 5 s）。
        /// 供含异步 OnEntry 动作（如 StartAllSubStationsAsync）的状态机触发使用。
        /// </summary>
        /// <param name="trigger">要触发的状态机触发器。</param>
        private async Task FireAsync(MachineTrigger trigger)
        {
            if (Volatile.Read(ref _disposed) != 0) return;
            bool acquired = false;
            try
            {
                acquired = await _machineLock.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
                if (!acquired)
                {
                    _logger.Error($"【主控】FireAsync({trigger}) 获取状态锁超时。");
                    return;
                }
                if (_globalMachine.CanFire(trigger) && !IsTriggerBlockedByOccupancy(trigger) && TryArmDoorLocks(trigger))
                    await _globalMachine.FireAsync(trigger).ConfigureAwait(false);
            }
            catch (ObjectDisposedException) { }
            finally
            {
                if (acquired) { try { _machineLock.Release(); } catch (ObjectDisposedException) { } }
            }
        }

        #endregion

        #region IDisposable

        /// <summary>
        /// 释放主控资源：注销所有事件订阅、取消并释放 <c>_initCts</c>、释放状态锁和硬件操作门。
        /// 注意：此方法不调用子工站的 Dispose，子工站生命周期由外部容器管理。
        /// </summary>
        public virtual void Dispose()
        {
            // 原子 check-and-set 防止并发 Dispose 双重释放
            if (Interlocked.CompareExchange(ref _disposed, 1, 0) != 0) return;

            AbortOccupancy("主控释放");

            // 注销硬件输入总线订阅，防止 Dispose 后仍收到硬件事件
            if (_hardwareEventBus != null)
            {
                _hardwareEventBus.HardwareInputTriggered -= OnHardwareInputReceived;
                _hardwareEventBus.HardwareInputRestored  -= OnHardwareInputRestored;
                _hardwareEventBus.HardwareInputTriggered -= OnHardwareInputForOccupancy;
            }

            // 注销所有子工站事件，防止子站报警事件触发已释放主控的回调
            foreach (var station in _subStations)
            {
                station.StationAlarmTriggered -= OnSubStationAlarm;
                station.StationAlarmAutoCleared -= OnSubStationAlarmAutoCleared;
                station.StationStateChanged -= OnSubStationStateChanged;
            }

            // 原子取出 _initCts 并取消，中断可能仍在进行的并行初始化
            var initCts = Interlocked.Exchange(ref _initCts, null);
            try { initCts?.Cancel(); } catch { }
            try { initCts?.Dispose(); } catch { }
            try { _machineLock.Dispose(); } catch { }
            try { _hardwareOpGate.Dispose(); } catch { }

            GC.SuppressFinalize(this);
        }

        #endregion
    }
}
