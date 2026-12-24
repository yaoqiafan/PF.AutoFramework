using PF.Core.Constants;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Device.Hardware.IO;
using PF.Core.Interfaces.Device.Hardware.IO.Basic;
using PF.Core.Interfaces.Identity;
using PF.Core.Models.Device.Hardware.IO;
using PF.Infrastructure.Hardware;
using PF.UI.Infrastructure.PrismBase;
using Prism.Ioc;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;

namespace PF.Modules.Debug.ViewModels
{
    /// <summary>
    /// IO 调试视图模型
    /// 通过 IIOMappingService 实现业务层与通用 UI 的解耦
    /// </summary>
    public class IODebugViewModel : RegionViewModelBase
    {
        /// <summary>未标注 [Display(GroupName=)] 的信号归入的默认分组名</summary>
        private const string SharedCategoryName = "其他信号";

        private IIOController _ioController;
        private BaseDevice _baseDevice;
        private DispatcherTimer _pollingTimer;
        private readonly IIOMappingService _ioMappingService;

        // 安全门监控（可选）：不是所有项目都有安全门，未注册时本页不做任何门锁处理
        private readonly IHardwareInputMonitor? _inputMonitor;
        // 当前板卡上由安全门监控驱动的门锁输出口 → 所属门名称；为空表示本卡没有门锁
        private Dictionary<int, string> _doorLockPorts = new();
        // 当前板卡上的安全门屏蔽输入口（安全钥匙等）→ 屏蔽源名称；为空表示本卡没有屏蔽输入
        private Dictionary<int, string> _bypassPorts = new();
        private readonly List<IOPortModel> _bypassPortModels = new();
        // 屏蔽状态刷新节流：轮询 50ms 一次，屏蔽状态每 10 次（500ms）刷新一次
        private int _bypassRefreshTick;

        // 构造函数注入映射服务
        /// <summary>初始化 IO 调试 ViewModel</summary>
        public IODebugViewModel(IIOMappingService ioMappingService)
        {
            _ioMappingService = ioMappingService;

            var container = ContainerLocator.Container;
            if (container.IsRegistered<IHardwareInputMonitor>())
                _inputMonitor = container.Resolve<IHardwareInputMonitor>();
            if (container.IsRegistered<IIOSignalOverrideService>())
                _signals = container.Resolve<IIOSignalOverrideService>();
            if (container.IsRegistered<IUserService>())
                _userService = container.Resolve<IUserService>();

            ClearAllOverridesCommand = new DelegateCommand(ClearAllOverrides, () => HasOverrides)
                .ObservesProperty(() => HasOverrides);

            ToggleLockOverrideCommand = new DelegateCommand(ToggleLockOverride,
                () => IsLockManualOverride || CanLockManualOverride)
                .ObservesProperty(() => IsLockManualOverride)
                .ObservesProperty(() => CanLockManualOverride);

            // 初始化命令
            // 运行中这张卡的输入/输出归工站和安全门监控使用，断开或复位会让它们读到全 false
            ConnectCommand = new DelegateCommand(async () => { if (_baseDevice != null && Allowed("连接 IO 板卡")) await _baseDevice.ConnectAsync(System.Threading.CancellationToken.None); });
            DisconnectCommand = new DelegateCommand(async () => { if (_baseDevice != null && Allowed("断开 IO 板卡")) await _baseDevice.DisconnectAsync(); });
            ResetCommand = new DelegateCommand(async () => { if (_baseDevice != null && Allowed("复位 IO 板卡")) await _baseDevice.ResetAsync(System.Threading.CancellationToken.None); });
            SimulateAlarmCommand = new DelegateCommand(() =>
            {
                _baseDevice?.SimulateAlarm(AlarmCodes.Hardware.IoModuleError, "调试页面手动模拟IO模块报警");
            });

            // 工控常用的 IO 刷新率通常在 50ms - 100ms
            _pollingTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            _pollingTimer.Tick += OnPollingTimerTick;
        }

        #region 【Prism 导航生命周期】

        /// <summary>导航进入时加载 IO 设备数据</summary>
        public override void OnNavigatedTo(NavigationContext navigationContext)
        {
            base.OnNavigatedTo(navigationContext);

            if (navigationContext.Parameters.ContainsKey("Device"))
            {
                _ioController = navigationContext.Parameters.GetValue<IIOController>("Device");
                _baseDevice = _ioController as BaseDevice;

                if (_baseDevice != null)
                {
                    DeviceName = _baseDevice.DeviceName;
                    DeviceDescription = $"设备类别: {_baseDevice.Category} | 模拟状态: {(_baseDevice.IsSimulated ? "是" : "否")}";
                }
                else
                {
                    DeviceName = "未知 IO 设备";
                    DeviceDescription = "无法获取底层设备信息";
                }

                if (_ioController != null)
                {
                    InitializePorts();
                    _pollingTimer.Start();
                }
            }

            if (_signals != null)
            {
                _signals.OverridesChanged -= OnOverridesChanged;
                _signals.OverridesChanged += OnOverridesChanged;
            }
        }

        /// <summary>导航离开时停止轮询</summary>
        public override void OnNavigatedFrom(NavigationContext navigationContext)
        {
            base.OnNavigatedFrom(navigationContext);
            _pollingTimer.Stop(); // 离开页面务必停止轮询，防止内存泄漏
            if (_signals != null) _signals.OverridesChanged -= OnOverridesChanged;

            // 手动接管只在本页有效：离开即交还安全门监控，锁输出按期望写回
            if (_inputMonitor?.IsLockManualOverride == true)
                _inputMonitor.TrySetLockManualOverride(false);
            IsLockManualOverride = false;
        }

        #endregion

        #region 【设备基础属性】

        private string _deviceName = "未选中IO板卡";
        /// <summary>获取或设置设备名称</summary>
        public string DeviceName { get => _deviceName; set => SetProperty(ref _deviceName, value); }

        private string _deviceDescription = "等待设备接入...";
        /// <summary>获取或设置设备描述</summary>
        public string DeviceDescription { get => _deviceDescription; set => SetProperty(ref _deviceDescription, value); }

        private bool _isConnected;
        /// <summary>获取或设置是否已连接</summary>
        public bool IsConnected { get => _isConnected; set => SetProperty(ref _isConnected, value); }

        /// <summary>连接命令</summary>
        public DelegateCommand ConnectCommand { get; private set; }
        /// <summary>断开连接命令</summary>
        public DelegateCommand DisconnectCommand { get; private set; }
        /// <summary>复位命令</summary>
        public DelegateCommand ResetCommand { get; private set; }
        /// <summary>模拟硬件报警命令</summary>
        public DelegateCommand SimulateAlarmCommand { get; private set; }

        #endregion

        #region 【门锁手动接管】

        private bool _hasDoorLocks;
        /// <summary>当前板卡上是否有由安全门监控驱动的门锁输出（为 false 时本页不显示任何门锁相关内容）</summary>
        public bool HasDoorLocks { get => _hasDoorLocks; private set => SetProperty(ref _hasDoorLocks, value); }

        private bool _isLockManualOverride;
        /// <summary>门锁是否处于手动接管（接管期间门锁口可直接写出，监控不会写回）</summary>
        public bool IsLockManualOverride { get => _isLockManualOverride; private set => SetProperty(ref _isLockManualOverride, value); }

        private bool _canLockManualOverride;
        /// <summary>当前是否允许进入手动接管（机台初始化中/运行中持有上锁许可时不允许）</summary>
        public bool CanLockManualOverride { get => _canLockManualOverride; private set => SetProperty(ref _canLockManualOverride, value); }

        /// <summary>进入/退出门锁手动接管命令</summary>
        public DelegateCommand ToggleLockOverrideCommand { get; }

        private void ToggleLockOverride()
        {
            if (_inputMonitor == null) return;

            bool target = !IsLockManualOverride;
            if (!_inputMonitor.TrySetLockManualOverride(target))
            {
                MessageService.ShowMessage("机台处于初始化或运行中，门锁由安全门监控控制，不能手动接管。",
                    "门锁手动接管", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            IsLockManualOverride = _inputMonitor.IsLockManualOverride;
        }

        #endregion

        #region 【安全门屏蔽输入】

        private bool _hasBypassInputs;
        /// <summary>当前板卡上是否有安全门屏蔽输入源（为 false 时本页不显示屏蔽相关内容）</summary>
        public bool HasBypassInputs { get => _hasBypassInputs; private set => SetProperty(ref _hasBypassInputs, value); }

        private string _doorMuteSummary = string.Empty;
        /// <summary>安全门屏蔽汇总，如"当前 3 扇安全门处于屏蔽状态（参数 1 扇，屏蔽输入 2 扇）"</summary>
        public string DoorMuteSummary { get => _doorMuteSummary; private set => SetProperty(ref _doorMuteSummary, value); }

        private void RefreshBypassStates()
        {
            if (!HasBypassInputs || _inputMonitor == null) return;

            var states = _inputMonitor.GetSafetyBypassStates().ToDictionary(s => s.Name);
            foreach (var port in _bypassPortModels)
            {
                if (port.BypassName == null || !states.TryGetValue(port.BypassName, out var s)) continue;

                string result = s.IsBypassing switch
                {
                    true  => "屏蔽中",
                    false => "未屏蔽",
                    null  => "状态未知"
                };
                string condition = s.ActiveWhenOn ? "信号 ON 时屏蔽" : "信号 OFF 时屏蔽，断线即屏蔽";
                string doors = s.DoorNames.Count > 0 ? string.Join("、", s.DoorNames) : "（无）";
                port.IsBypassing = s.IsBypassing == true;
                port.BypassTagText = $"{s.ActiveModeText}·{result}";
                port.BypassToolTip =
                    $"安全门屏蔽输入 [{s.Name}]（{s.ActiveModeText}：{condition}）\n" +
                    $"影响安全门：{doors}\n" +
                    $"当前：{result}" +
                    (s.IsBypassing == true ? "，以上安全门不上锁、不检测开门"
                     : s.IsBypassing == null ? "（信号读取失败 / 板卡不可用 / 仿真，按未屏蔽处理）" : string.Empty);
            }

            var doorStates = _inputMonitor.GetSafetyDoorSnapshot();
            int muted = doorStates.Count(d => d.IsMuted);
            int byParam = doorStates.Count(d => d.MuteSource.HasFlag(SafetyDoorMuteSource.Param));
            int byBypass = doorStates.Count(d => d.MuteSource.HasFlag(SafetyDoorMuteSource.Bypass));
            DoorMuteSummary = muted == 0
                ? "安全门均未屏蔽"
                : $"当前 {muted} 扇安全门处于屏蔽状态（参数 {byParam} 扇，屏蔽输入 {byBypass} 扇）";
        }

        #endregion

        #region 【输入屏蔽与仿真】

        // 未注册（工具宿主等）时本页不显示屏蔽 / 仿真操作，行为与原来一致
        private readonly IIOSignalOverrideService? _signals;
        private readonly IUserService? _userService;
        private readonly List<IOPortModel> _inputPortModels = new();

        /// <summary>本页是否提供输入屏蔽（信号服务已注册）</summary>
        public bool SupportsOverride => _signals != null;

        /// <summary>当前设备是否处于仿真（仿真下点击输入可手动切换）</summary>
        public bool IsSimulatedDevice => _baseDevice?.IsSimulated == true;

        private bool _hasOverrides;
        /// <summary>本卡是否有输入处于屏蔽状态</summary>
        public bool HasOverrides { get => _hasOverrides; private set => SetProperty(ref _hasOverrides, value); }

        private string _overrideSummary = string.Empty;
        /// <summary>屏蔽汇总，如"当前 2 个输入处于屏蔽状态（全机 3 个）"</summary>
        public string OverrideSummary { get => _overrideSummary; private set => SetProperty(ref _overrideSummary, value); }

        /// <summary>恢复本卡全部输入屏蔽</summary>
        public DelegateCommand ClearAllOverridesCommand { get; }

        private string CurrentUserName => _userService?.CurrentUser?.UserName ?? "未知用户";

        private void OnOverridesChanged(object? sender, EventArgs e)
            => System.Windows.Application.Current?.Dispatcher.BeginInvoke(RefreshOverrideStates);

        private void RefreshOverrideStates()
        {
            if (_signals == null) return;
            string deviceId = _baseDevice?.DeviceId ?? "Default";
            var all = _signals.GetActiveOverrides();
            var mine = all.Where(o => o.DeviceId == deviceId).ToDictionary(o => o.Port);

            foreach (var port in _inputPortModels)
            {
                port.OverrideMode = mine.TryGetValue(port.Index, out var e) ? e.Mode : InputOverrideMode.None;
                port.OverrideToolTip = e == null ? string.Empty
                    : $"{ModeText(e.Mode)}：真实信号不起作用\n设置人：{e.SetBy ?? "未知"}  {e.SetAt:yyyy-MM-dd HH:mm}" +
                      (string.IsNullOrWhiteSpace(e.Reason) ? string.Empty : $"\n原因：{e.Reason}");
            }

            HasOverrides = mine.Count > 0;
            OverrideSummary = all.Count == 0 ? string.Empty
                : mine.Count == all.Count ? $"当前 {mine.Count} 个输入处于屏蔽状态"
                : $"本卡 {mine.Count} 个输入处于屏蔽状态（全机 {all.Count} 个）";
        }

        private async void SetOverride(IOPortModel port, InputOverrideMode mode)
        {
            if (_signals == null || port == null || _baseDevice == null) return;

            if (!_signals.CanOverride(_baseDevice.DeviceId, port.Index, mode, out var reason))
            {
                MessageService.ShowMessage($"[{port.PortName}] 不能设为「{ModeText(mode)}」：\n{reason}",
                    "输入屏蔽", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            // 与切换输出同一道关：运行 / 初始化 / 复位中不允许（超级用户可越过）
            if (!Allowed(mode == InputOverrideMode.None ? $"恢复输入 [{port.PortName}]" : $"屏蔽输入 [{port.PortName}]")) return;

            if (mode != InputOverrideMode.None)
            {
                var confirm = await MessageService.ShowMessageAsync(
                    $"把 [{port.PortName}] 设为「{ModeText(mode)}」？\n\n" +
                    "屏蔽期间该感应器的真实信号不起作用，重启后仍然保留，修好后请回到本页恢复。",
                    "输入屏蔽", MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                if (confirm != ButtonResult.OK) return;
            }

            var result = _signals.SetOverride(_baseDevice.DeviceId, port.Index, mode, CurrentUserName);
            if (!result.IsSuccess)
                MessageService.ShowMessage(result.ErrorMessage, "输入屏蔽", MessageBoxButton.OK, MessageBoxImage.Warning);
            RefreshOverrideStates();
        }

        private void ClearAllOverrides()
        {
            if (_signals == null || _baseDevice == null) return;
            if (!Allowed("恢复全部输入屏蔽")) return;

            var mine = _signals.GetActiveOverrides().Where(o => o.DeviceId == _baseDevice.DeviceId).ToList();
            foreach (var e in mine)
                _signals.SetOverride(e.DeviceId, e.Port, InputOverrideMode.None, CurrentUserName);
            RefreshOverrideStates();
        }

        // 仿真下点击输入：在当前值基础上翻转为手动值；手动值只在本次运行有效
        private void ToggleSimInput(IOPortModel port)
        {
            if (_signals == null || port == null || _baseDevice == null || !_baseDevice.IsSimulated) return;
            _signals.SetSimulatedInput(_baseDevice.DeviceId, port.Index, !port.State);
            port.IsSimManual = true;
        }

        private void ClearSimInput(IOPortModel port)
        {
            if (_signals == null || port == null || _baseDevice == null) return;
            _signals.SetSimulatedInput(_baseDevice.DeviceId, port.Index, null);
            port.IsSimManual = false;
        }

        private static string ModeText(InputOverrideMode mode) => mode switch
        {
            InputOverrideMode.ForceOn => "强制亮",
            InputOverrideMode.ForceOff => "强制灭",
            InputOverrideMode.FollowOutput => "按输出推断",
            _ => "正常"
        };

        #endregion

        #region 【IO 端口分组与初始化】

        private List<IOPortGroup> _inputGroups = new();
        /// <summary>获取输入端口分组列表（按 [Display(GroupName=)] 分组，绑定到 UI 的外层 ItemsControl）</summary>
        public List<IOPortGroup> InputGroups { get => _inputGroups; private set => SetProperty(ref _inputGroups, value); }

        private List<IOPortGroup> _outputGroups = new();
        /// <summary>获取输出端口分组列表（按 [Display(GroupName=)] 分组，绑定到 UI 的外层 ItemsControl）</summary>
        public List<IOPortGroup> OutputGroups { get => _outputGroups; private set => SetProperty(ref _outputGroups, value); }

        private string _inputSearchText = string.Empty;
        /// <summary>获取或设置输入端口的搜索关键字</summary>
        public string InputSearchText
        {
            get => _inputSearchText;
            set
            {
                if (SetProperty(ref _inputSearchText, value))
                    foreach (var group in InputGroups) group.Refresh();
            }
        }

        private string _outputSearchText = string.Empty;
        /// <summary>获取或设置输出端口的搜索关键字</summary>
        public string OutputSearchText
        {
            get => _outputSearchText;
            set
            {
                if (SetProperty(ref _outputSearchText, value))
                    foreach (var group in OutputGroups) group.Refresh();
            }
        }

        private bool FilterInputPort(object obj) => MatchesSearch(obj, InputSearchText);
        private bool FilterOutputPort(object obj) => MatchesSearch(obj, OutputSearchText);

        private static bool MatchesSearch(object obj, string searchText)
        {
            if (string.IsNullOrWhiteSpace(searchText)) return true;
            if (obj is not IOPortModel port) return false;

            return port.PortName?.Contains(searchText, StringComparison.OrdinalIgnoreCase) == true
                || port.Index.ToString().Contains(searchText, StringComparison.OrdinalIgnoreCase);
        }

        private void InitializePorts()
        {
            string deviceId = _baseDevice?.DeviceId ?? "Default";

            // 只认安全门监控所管的那张卡：其他 IO 卡、或项目没有门锁时映射为空，本页行为与原来一致
            _doorLockPorts = (_inputMonitor?.GetDoorLockOutputs() ?? Array.Empty<DoorLockOutput>())
                .Where(o => o.DeviceId == deviceId)
                .GroupBy(o => o.Port)
                .ToDictionary(g => g.Key, g => g.First().DoorName);
            HasDoorLocks = _doorLockPorts.Count > 0;
            RefreshLockOverrideState();

            // 同样只认安全门监控所管的那张卡；没配屏蔽源的项目映射为空，本页不显示屏蔽相关内容
            _bypassPorts = (_inputMonitor?.GetSafetyBypassStates() ?? Array.Empty<SafetyBypassState>())
                .Where(b => b.DeviceId == deviceId)
                .GroupBy(b => b.Port)
                .ToDictionary(g => g.Key, g => g.First().Name);
            _bypassPortModels.Clear();
            _inputPortModels.Clear();
            RaisePropertyChanged(nameof(IsSimulatedDevice));
            RaisePropertyChanged(nameof(SupportsOverride));
            HasBypassInputs = _bypassPorts.Count > 0;

            InputGroups = BuildGroups(_ioController.InputCount,
                i => _ioMappingService.GetInputInfo(deviceId, i), "DI", isOutput: false, FilterInputPort);
            OutputGroups = BuildGroups(_ioController.OutputCount,
                i => _ioMappingService.GetOutputInfo(deviceId, i), "DO", isOutput: true, FilterOutputPort);

            _bypassRefreshTick = 0;
            RefreshBypassStates();
            RefreshOverrideStates();
        }

        // 过滤 [Browsable(false)] 引脚 → 按 [Display(Order=)] 排序 → 按 [Display(GroupName=)] 分组
        // （未指定顺序/分组的分别退化为物理索引排序、归入"其他信号"）
        private List<IOPortGroup> BuildGroups(int count, Func<int, IOMapInfo> getInfo, string prefix, bool isOutput, Predicate<object> filter)
        {
            var candidates = new List<(int Order, int Index, string Name, string Category)>();
            for (int i = 0; i < count; i++)
            {
                var ioInfo = getInfo(i);
                if (ioInfo != null && !ioInfo.IsBrowsable) continue;

                string showName = ioInfo?.Name ?? $"{prefix} {i:D2}";
                int order = ioInfo?.Order ?? int.MaxValue;
                candidates.Add((order == int.MaxValue ? i : order, i, showName, ioInfo?.Category));
            }

            var groups = new List<IOPortGroup>();
            foreach (var bucket in candidates.OrderBy(c => c.Order).ThenBy(c => c.Index)
                                              .GroupBy(c => c.Category ?? SharedCategoryName))
            {
                var group = new IOPortGroup(bucket.Key, filter);
                foreach (var c in bucket)
                {
                    var port = new IOPortModel { Index = c.Index, PortName = c.Name, IsOutput = isOutput };
                    if (isOutput)
                    {
                        port.ToggleCommand = new DelegateCommand<IOPortModel>(ToggleOutputPort);
                        if (_doorLockPorts.TryGetValue(c.Index, out var doorName)) port.DoorLockName = doorName;
                    }
                    else
                    {
                        if (_bypassPorts.TryGetValue(c.Index, out var bypassName))
                        {
                            port.BypassName = bypassName;
                            _bypassPortModels.Add(port);
                        }
                        if (_signals != null)
                        {
                            port.SupportsOverride = true;
                            port.IsSimulated = IsSimulatedDevice;
                            port.IsSimManual = _baseDevice != null && _signals.GetSimulatedInputManual(_baseDevice.DeviceId, c.Index).HasValue;
                            port.SetOverrideCommand = new DelegateCommand<string>(m =>
                                SetOverride(port, Enum.TryParse<InputOverrideMode>(m, out var mode) ? mode : InputOverrideMode.None));
                            port.ToggleSimInputCommand = new DelegateCommand(() => ToggleSimInput(port));
                            port.ClearSimInputCommand = new DelegateCommand(() => ClearSimInput(port));
                            _inputPortModels.Add(port);
                        }
                    }
                    group.Items.Add(port);
                }
                group.RecomputeVisibility();
                groups.Add(group);
            }
            return groups;
        }

        private void ToggleOutputPort(IOPortModel port)
        {
            if (port == null || _ioController == null) return;

            // 门锁口由安全门监控按机台状态驱动（并周期对账），未接管时直接写出会在 0.5s 内被写回
            if (port.IsDoorLock && _inputMonitor?.IsLockManualOverride != true)
            {
                MessageService.ShowMessage($"[{port.PortName}] 是安全门 [{port.DoorLockName}] 的门锁输出，由安全门监控控制。\n请先开启「门锁手动接管」再操作。",
                    "门锁手动接管", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            // 运行中翻转输出等于替工站动气缸/真空，可能撞机或掉料
            if (!Allowed($"切换输出 [{port.PortName}]")) return;

            bool targetState = !port.State; // 取反
            _ioController.WriteOutput(port.Index, targetState);
        }

        private bool Allowed(string action) => PF.Modules.Debug.Models.DebugOperationGuard.EnsureHardwareOperationAllowed(MessageService, action);

        #endregion

        #region 【定时器轮询状态】

        private void OnPollingTimerTick(object sender, EventArgs e)
        {
            if (_ioController == null) return;

            // =========================================================================
            // ⚠️ TODO: 替换为你实际的读取状态方法 (例如 ReadDI, ReadDO 等)
            // 如果底层方法比较耗时，建议在底层维护好缓存，这里只读缓存状态以防阻塞 UI
            // =========================================================================

            // 1. 刷新输入端口 (DI)
            foreach (var group in InputGroups)
                foreach (var port in group.Items)
                    port.State = Convert.ToBoolean(_ioController.ReadInput(port.Index));

            // 2. 刷新输出端口 (DO) 的反馈状态
            foreach (var group in OutputGroups)
                foreach (var port in group.Items)
                    port.State = Convert.ToBoolean(_ioController.ReadOutput(port.Index));

            // 3. 刷新连接状态
             if (_baseDevice != null) IsConnected = _baseDevice.IsConnected;

            // 4. 刷新门锁接管状态（主控初始化/启动时会强制收回接管）
            RefreshLockOverrideState();

            // 5. 刷新安全门屏蔽输入状态（节流）
            if (HasBypassInputs && ++_bypassRefreshTick >= 10)
            {
                _bypassRefreshTick = 0;
                RefreshBypassStates();
            }
        }

        private void RefreshLockOverrideState()
        {
            if (!HasDoorLocks || _inputMonitor == null) return;
            IsLockManualOverride = _inputMonitor.IsLockManualOverride;
            CanLockManualOverride = !_inputMonitor.IsLockPermitted;
        }

        #endregion
    }

    /// <summary>
    /// IO 端口分组：承载同一分类（如"工位1"/"工位2"/"其他信号"）下的端口列表，
    /// 自带独立的搜索过滤视图与"过滤后是否还有可见项"标记（用于隐藏空分组的分割线）
    /// </summary>
    public class IOPortGroup : BindableBase
    {
        /// <summary>获取分组名称（对应 [Display(GroupName=)] 特性）</summary>
        public string CategoryName { get; }

        /// <summary>获取该分组下的端口集合（承载真实数据，含轮询刷新的 State）</summary>
        public ObservableCollection<IOPortModel> Items { get; } = new ObservableCollection<IOPortModel>();

        /// <summary>获取该分组的搜索过滤视图，绑定到 UI 的 ItemsControl</summary>
        public ICollectionView View { get; }

        private bool _hasVisibleItems = true;
        /// <summary>获取过滤后该分组是否还有可见端口；为 false 时应隐藏分割线与列表</summary>
        public bool HasVisibleItems { get => _hasVisibleItems; private set => SetProperty(ref _hasVisibleItems, value); }

        /// <summary>创建一个 IO 端口分组，并绑定其搜索过滤谓词</summary>
        public IOPortGroup(string categoryName, Predicate<object> filter)
        {
            CategoryName = categoryName;
            View = CollectionViewSource.GetDefaultView(Items);
            View.Filter = filter;
        }

        /// <summary>重新计算过滤后是否还有可见项</summary>
        public void RecomputeVisibility() => HasVisibleItems = View.Cast<object>().Any();

        /// <summary>搜索关键字变化时调用：刷新过滤视图并重新计算可见性</summary>
        public void Refresh()
        {
            View.Refresh();
            RecomputeVisibility();
        }
    }

    /// <summary>
    /// 单个 IO 端口的视图模型
    /// </summary>
    public class IOPortModel : BindableBase
    {
        /// <summary>获取或设置IO端口索引</summary>
        public int Index { get; set; }
        /// <summary>获取或设置端口名称</summary>
        public string PortName { get; set; }
        /// <summary>获取或设置是否为输出端口</summary>
        public bool IsOutput { get; set; }

        /// <summary>门锁输出所属的安全门名称；null 表示不是门锁口</summary>
        public string? DoorLockName { get; set; }
        /// <summary>是否为安全门门锁输出口（由安全门监控驱动）</summary>
        public bool IsDoorLock => DoorLockName != null;

        /// <summary>安全门屏蔽输入源名称（安全钥匙等）；null 表示不是屏蔽输入口</summary>
        public string? BypassName { get; set; }
        /// <summary>是否为安全门屏蔽输入口</summary>
        public bool IsBypassInput => BypassName != null;

        private string _bypassTagText = string.Empty;
        /// <summary>屏蔽输入口标签，如"常开生效·屏蔽中"</summary>
        public string BypassTagText { get => _bypassTagText; set => SetProperty(ref _bypassTagText, value); }

        private string _bypassToolTip = string.Empty;
        /// <summary>屏蔽输入口说明：生效方式、影响的安全门、当前结果</summary>
        public string BypassToolTip { get => _bypassToolTip; set => SetProperty(ref _bypassToolTip, value); }

        private bool _isBypassing;
        /// <summary>该屏蔽输入源当前是否处于屏蔽（标签高亮）</summary>
        public bool IsBypassing { get => _isBypassing; set => SetProperty(ref _isBypassing, value); }

        private bool _state;
        /// <summary>获取或设置端口状态</summary>
        public bool State
        {
            get => _state;
            set => SetProperty(ref _state, value);
        }

        /// <summary>切换端口状态命令</summary>
        public DelegateCommand<IOPortModel> ToggleCommand { get; set; }

        // ── 输入屏蔽 / 仿真（仅输入口，信号服务已注册时）──

        /// <summary>是否提供屏蔽菜单</summary>
        public bool SupportsOverride { get; set; }

        /// <summary>所在设备是否仿真（仿真下可手动切换输入）</summary>
        public bool IsSimulated { get; set; }

        private InputOverrideMode _overrideMode;
        /// <summary>当前屏蔽方式</summary>
        public InputOverrideMode OverrideMode
        {
            get => _overrideMode;
            set
            {
                if (SetProperty(ref _overrideMode, value))
                {
                    RaisePropertyChanged(nameof(IsOverridden));
                    RaisePropertyChanged(nameof(OverrideTagText));
                }
            }
        }

        /// <summary>是否处于屏蔽</summary>
        public bool IsOverridden => OverrideMode != InputOverrideMode.None;

        /// <summary>屏蔽角标文字</summary>
        public string OverrideTagText => OverrideMode switch
        {
            InputOverrideMode.ForceOn => "强制亮",
            InputOverrideMode.ForceOff => "强制灭",
            InputOverrideMode.FollowOutput => "推断",
            _ => string.Empty
        };

        private string _overrideToolTip = string.Empty;
        /// <summary>屏蔽说明（设置人、时间、原因）</summary>
        public string OverrideToolTip { get => _overrideToolTip; set => SetProperty(ref _overrideToolTip, value); }

        private bool _isSimManual;
        /// <summary>仿真下该输入是否被手动设置过</summary>
        public bool IsSimManual { get => _isSimManual; set => SetProperty(ref _isSimManual, value); }

        /// <summary>设置屏蔽方式（参数为 <see cref="InputOverrideMode"/> 名称）</summary>
        public DelegateCommand<string>? SetOverrideCommand { get; set; }

        /// <summary>仿真下翻转输入</summary>
        public DelegateCommand? ToggleSimInputCommand { get; set; }

        /// <summary>仿真下撤销手动值</summary>
        public DelegateCommand? ClearSimInputCommand { get; set; }
    }
}
