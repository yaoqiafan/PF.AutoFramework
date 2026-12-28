using PF.Infrastructure.Logging;
using PF.Core.Constants;
using PF.Core.Interfaces.Alarm;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Device.Hardware.IO;
using PF.Core.Interfaces.Device.Hardware.IO.Basic;
using PF.Core.Interfaces.Logging;
using PF.Core.Models;
using PF.Infrastructure.Persistence;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PF.Services.Hardware;

/// <summary>
/// 数字量 IO 信号覆盖（单个感应器屏蔽）与仿真镜像服务，见 <see cref="IIOSignalOverrideService"/>。
/// <list type="bullet">
///   <item>状态按 DeviceId + 端口号保存在本服务里：硬件热重载重建设备后照用；设备经 <see cref="IHardwareManagerService.DeviceAdded"/> 自动挂上。</item>
///   <item>覆盖持久化到 <c>{ConfigPath}\IO\InputOverrides.json</c>（AtomicFile），重启后保留；只要有覆盖就挂一条 Warning 报警。</item>
///   <item>联动规则计算在读的时候做，不起定时器。</item>
/// </list>
/// 启动顺序由宿主保证：<see cref="RegisterProtectedInputs"/> → <see cref="ApplyConfig"/> → <see cref="LoadOverrides"/> → 加载硬件。
/// </summary>
public sealed class IOSignalOverrideService : IIOSignalOverrideService, IIOSignalBuilder
{
    /// <summary>常驻报警的 Source。</summary>
    public const string AlarmSource = "IO输入屏蔽";

    private const string Cat = LogCategories.HaraWare;

    private static string FilePath => Path.Combine(ConstGlobalParam.ConfigPath, "IO", "InputOverrides.json");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly ILogService _logger;
    private readonly IAlarmService _alarmService;
    private readonly IHardwareManagerService _hardware;
    private readonly IIOMappingService? _mapping;

    private readonly object _lock = new();
    private readonly Dictionary<PortKey, InputOverrideEntry> _overrides = new();
    private readonly Dictionary<PortKey, FollowRule> _follows = new();
    private readonly Dictionary<PortKey, bool> _defaults = new();
    private readonly Dictionary<PortKey, bool> _manual = new();
    private readonly Dictionary<PortKey, OutputState> _outputs = new();
    private readonly Dictionary<string, HashSet<int>> _protected = new(StringComparer.Ordinal);
    private bool _alarmActive;

    /// <inheritdoc/>
    public event EventHandler? OverridesChanged;

    /// <summary>构造并挂到已加入的 IO 设备上，之后加入的设备经 DeviceAdded 自动挂上。</summary>
    public IOSignalOverrideService(ILogService logger, IAlarmService alarmService,
        IHardwareManagerService hardware, IIOMappingService mapping)
    {
        _logger = logger.WithCategory(LogCategories.Hardware);
        _alarmService = alarmService;
        _hardware = hardware;
        _mapping = mapping;

        _hardware.DeviceAdded += OnDeviceAdded;
        foreach (var device in _hardware.ActiveDevices)
            OnDeviceAdded(this, device);
    }

    private void OnDeviceAdded(object? sender, IHardwareDevice device)
    {
        if (device is IIOSignalHost host)
            host.AttachSignalService(this);
    }

    // ═════════════════════════════════════════════════════════════════════
    // 启动配置
    // ═════════════════════════════════════════════════════════════════════

    /// <summary>
    /// 登记不允许覆盖的输入：安全门监控配置里的全部输入 + 安全钥匙等屏蔽输入源。
    /// 安全门监控也是经 ReadInput 读这些端口的，不拦会被覆盖值骗过。
    /// </summary>
    public void RegisterProtectedInputs(IPanelIoConfig panel)
    {
        if (panel == null || string.IsNullOrEmpty(panel.IoDeviceId)) return;
        lock (_lock)
        {
            if (!_protected.TryGetValue(panel.IoDeviceId, out var set))
                _protected[panel.IoDeviceId] = set = new HashSet<int>();
            foreach (var input in panel.MonitoredInputs ?? Enumerable.Empty<IHardwareInputConfig>())
                set.Add(input.Port);
            foreach (var bypass in panel.SafetyBypassInputs ?? Enumerable.Empty<SafetyBypassInputConfig>())
                set.Add(bypass.Port);
            _logger.Info($"[IO屏蔽] 设备 '{panel.IoDeviceId}' 有 {set.Count} 个安全相关输入不允许屏蔽", Cat);
        }
    }

    /// <summary>执行项目的联动规则与仿真默认值配置（<see cref="IIOSignalConfig"/>）。</summary>
    public void ApplyConfig(IIOSignalConfig config)
    {
        try
        {
            config.Configure(this);
            int follows, defaults;
            lock (_lock) { follows = _follows.Count; defaults = _defaults.Count; }
            _logger.Info($"[IO屏蔽] 已加载 IO 联动规则 {follows} 条、仿真默认值 {defaults} 条（{config.GetType().Name}）", Cat);
        }
        catch (Exception ex)
        {
            // 规则配置写错不该让整机起不来：只是仿真跑不通 / 不能按输出推断
            _logger.Error($"[IO屏蔽] 执行 IO 联动配置 {config.GetType().Name} 失败，联动规则可能不完整", Cat, ex);
        }
    }

    /// <summary>从配置目录加载持久化的覆盖，逐条写 Warn，并按结果挂 / 撤常驻报警。</summary>
    public void LoadOverrides()
    {
        List<InputOverrideEntry>? loaded = null;
        var path = FilePath;
        if (File.Exists(path))
        {
            try
            {
                loaded = JsonSerializer.Deserialize<List<InputOverrideEntry>>(File.ReadAllText(path, Encoding.UTF8), JsonOptions);
            }
            catch (Exception ex)
            {
                var backup = AtomicFile.BackupCorrupt(path);
                _logger.Error($"[IO屏蔽] 读取 {path} 失败，按无屏蔽继续（损坏文件已备份到 {backup ?? "无"}）", Cat, ex);
            }
        }

        bool dropped = false;
        lock (_lock)
        {
            _overrides.Clear();
            foreach (var e in loaded ?? new List<InputOverrideEntry>())
            {
                if (e == null || string.IsNullOrEmpty(e.DeviceId) || e.Mode == InputOverrideMode.None) continue;
                var key = new PortKey(e.DeviceId, e.Port);
                if (IsProtectedLocked(key))
                {
                    _logger.Warn($"[IO屏蔽] 输入 {Describe(e)} 现在属于安全相关输入，丢弃这条屏蔽", Cat);
                    dropped = true;
                    continue;
                }
                _overrides[key] = e;
            }
        }

        foreach (var e in GetActiveOverrides())
        {
            var io = _hardware.GetDevice(e.DeviceId) as IIOController;
            var note = io == null ? "（设备当前不存在，设备加入后生效）"
                : e.Port >= io.InputCount ? $"（端口超出设备输入数 {io.InputCount}，不会生效）" : string.Empty;
            _logger.Warn($"[IO屏蔽] 输入 {Describe(e)} 处于屏蔽状态：{ModeText(e.Mode)}（{e.SetBy ?? "未知"}，{e.SetAt:yyyy-MM-dd HH:mm}）{note}", Cat);
        }

        if (dropped) Save();
        UpdateAlarm();
        RaiseChanged();
    }

    // ═════════════════════════════════════════════════════════════════════
    // IIOSignalBuilder
    // ═════════════════════════════════════════════════════════════════════

    /// <inheritdoc/>
    public IIODeviceSignalBuilder Device(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) throw new ArgumentException("IO 设备 ID 不能为空", nameof(deviceId));
        return new DeviceBuilder(this, deviceId);
    }

    private sealed class DeviceBuilder(IOSignalOverrideService owner, string deviceId) : IIODeviceSignalBuilder
    {
        public IIODeviceSignalBuilder Follow<TIn, TOut>(TIn input, TOut output, bool invert = false, int delayMs = 200)
            where TIn : Enum where TOut : Enum
            => Follow(Convert.ToInt32(input), Convert.ToInt32(output), invert, delayMs);

        public IIODeviceSignalBuilder Follow(int inputPort, int outputPort, bool invert = false, int delayMs = 200)
        {
            lock (owner._lock)
                owner._follows[new PortKey(deviceId, inputPort)] = new FollowRule(outputPort, invert, Math.Max(0, delayMs));
            return this;
        }

        public IIODeviceSignalBuilder SimDefault<TIn>(TIn input, bool value) where TIn : Enum
            => SimDefault(Convert.ToInt32(input), value);

        public IIODeviceSignalBuilder SimDefault(int inputPort, bool value)
        {
            lock (owner._lock)
                owner._defaults[new PortKey(deviceId, inputPort)] = value;
            return this;
        }
    }

    // ═════════════════════════════════════════════════════════════════════
    // 输入屏蔽
    // ═════════════════════════════════════════════════════════════════════

    /// <inheritdoc/>
    public InputOverrideMode GetOverride(string deviceId, int port)
    {
        lock (_lock)
            return _overrides.TryGetValue(new PortKey(deviceId, port), out var e) ? e.Mode : InputOverrideMode.None;
    }

    /// <inheritdoc/>
    public bool CanOverride(string deviceId, int port, InputOverrideMode mode, out string? reason)
    {
        reason = null;
        if (mode == InputOverrideMode.None) return true;

        var key = new PortKey(deviceId, port);
        lock (_lock)
        {
            if (IsProtectedLocked(key))
            {
                reason = "该输入属于安全门监控 / 安全钥匙配置，不能屏蔽；请用安全门屏蔽或安全钥匙";
                return false;
            }
            if (mode == InputOverrideMode.FollowOutput && !_follows.ContainsKey(key))
            {
                reason = "该输入没有联动规则，不能按输出推断（在 Config.xlsx「IO点位」表填联动输出并重新生成）";
                return false;
            }
        }

        if (_hardware.GetDevice(deviceId) is not IIOController io)
        {
            reason = $"设备 '{deviceId}' 不存在或不是 IO 设备";
            return false;
        }
        if (port < 0 || port >= io.InputCount)
        {
            reason = $"端口 {port} 超出设备输入数 {io.InputCount}";
            return false;
        }
        return true;
    }

    /// <inheritdoc/>
    public MechResult SetOverride(string deviceId, int port, InputOverrideMode mode, string? user, string? reason = null)
    {
        if (!CanOverride(deviceId, port, mode, out var refuse))
            return MechResult.Fail(AlarmCodes.IoOverride.InputOverridden, refuse ?? "不允许屏蔽");

        var key = new PortKey(deviceId, port);
        InputOverrideMode old;
        string portName = PortName(deviceId, port);
        lock (_lock)
        {
            old = _overrides.TryGetValue(key, out var e) ? e.Mode : InputOverrideMode.None;
            if (old == mode) return MechResult.Success();

            if (mode == InputOverrideMode.None)
                _overrides.Remove(key);
            else
                _overrides[key] = new InputOverrideEntry
                {
                    DeviceId = deviceId, Port = port, PortName = portName, Mode = mode,
                    SetBy = user, SetAt = DateTime.Now, Reason = reason
                };
        }

        _logger.Warn($"[IO屏蔽] {user ?? "未知用户"} 把输入 [{deviceId}/{portName}] 从「{ModeText(old)}」改为「{ModeText(mode)}」" +
                     (string.IsNullOrWhiteSpace(reason) ? string.Empty : $"，原因：{reason}"), Cat);
        Save();
        UpdateAlarm();
        RaiseChanged();
        return MechResult.Success();
    }

    /// <inheritdoc/>
    public int ClearAllOverrides(string? user)
    {
        int count;
        lock (_lock)
        {
            count = _overrides.Count;
            _overrides.Clear();
        }
        if (count == 0) return 0;

        _logger.Warn($"[IO屏蔽] {user ?? "未知用户"} 恢复了全部 {count} 个输入屏蔽", Cat);
        Save();
        UpdateAlarm();
        RaiseChanged();
        return count;
    }

    /// <inheritdoc/>
    public IReadOnlyList<InputOverrideEntry> GetActiveOverrides()
    {
        lock (_lock)
            return _overrides.Values.OrderBy(e => e.DeviceId, StringComparer.Ordinal).ThenBy(e => e.Port).ToList();
    }

    /// <inheritdoc/>
    public bool HasFollowRule(string deviceId, int port)
    {
        lock (_lock) return _follows.ContainsKey(new PortKey(deviceId, port));
    }

    // ═════════════════════════════════════════════════════════════════════
    // 仿真镜像
    // ═════════════════════════════════════════════════════════════════════

    /// <inheritdoc/>
    public void SetSimulatedInput(string deviceId, int port, bool? value)
    {
        lock (_lock)
        {
            var key = new PortKey(deviceId, port);
            if (value.HasValue) _manual[key] = value.Value;
            else _manual.Remove(key);
        }
    }

    /// <inheritdoc/>
    public bool? GetSimulatedInputManual(string deviceId, int port)
    {
        lock (_lock) return _manual.TryGetValue(new PortKey(deviceId, port), out var v) ? v : null;
    }

    // ═════════════════════════════════════════════════════════════════════
    // 设备读写路径
    // ═════════════════════════════════════════════════════════════════════

    /// <inheritdoc/>
    public bool TryResolveInput(string deviceId, int port, bool isSimulated, Func<int, bool?> readOutputLatched, out bool? value)
    {
        var key = new PortKey(deviceId, port);
        FollowRule rule = default;
        bool needLatched = false;

        lock (_lock)
        {
            // 1. 覆盖（真机、仿真都生效）
            if (_overrides.TryGetValue(key, out var entry))
            {
                switch (entry.Mode)
                {
                    case InputOverrideMode.ForceOn: value = true; return true;
                    case InputOverrideMode.ForceOff: value = false; return true;
                    case InputOverrideMode.FollowOutput when _follows.TryGetValue(key, out rule):
                        if (TryFollowLocked(deviceId, rule, isSimulated, out value)) return true;
                        needLatched = true;   // 真机、启动后还没写过该输出：锁外读一次板卡锁存值
                        break;
                    // 规则已被删掉的"按输出推断"：按正常处理（读硬件 / 仿真镜像）
                }
            }

            if (!needLatched)
            {
                if (!isSimulated) { value = null; return false; }

                // 2. 仿真：手动值 → 联动（输出写过）→ 默认值 → 联动初值 → false
                if (_manual.TryGetValue(key, out var manual)) { value = manual; return true; }
                bool hasRule = _follows.TryGetValue(key, out rule);
                if (hasRule && _outputs.ContainsKey(new PortKey(deviceId, rule.OutputPort)))
                {
                    TryFollowLocked(deviceId, rule, true, out value);
                    return true;
                }
                if (_defaults.TryGetValue(key, out var def)) { value = def; return true; }
                if (hasRule) { TryFollowLocked(deviceId, rule, true, out value); return true; }
                value = false;
                return true;
            }
        }

        // 锁外读板卡（避免持锁做硬件 I/O），读到后记为"已稳定"的当前输出值
        bool? latched;
        try { latched = readOutputLatched(rule.OutputPort); }
        catch (Exception ex)
        {
            _logger.Warn($"[IO屏蔽] 按输出推断读取 [{deviceId}] 输出 {rule.OutputPort} 锁存状态失败", Cat, ex);
            latched = null;
        }
        if (latched == null) { value = null; return true; }

        lock (_lock)
        {
            var outKey = new PortKey(deviceId, rule.OutputPort);
            if (!_outputs.ContainsKey(outKey))
                _outputs[outKey] = new OutputState { Current = latched.Value, Previous = latched.Value, ChangedAt = long.MinValue / 2 };
            TryFollowLocked(deviceId, rule, false, out value);
        }
        return true;
    }

    /// <inheritdoc/>
    public bool ShouldPollInSimulation(string deviceId, int port)
    {
        var key = new PortKey(deviceId, port);
        lock (_lock)
            return _overrides.ContainsKey(key) || _manual.ContainsKey(key) || _follows.ContainsKey(key) || _defaults.ContainsKey(key);
    }

    /// <inheritdoc/>
    public void OnOutputWritten(string deviceId, int port, bool value)
    {
        long now = Environment.TickCount64;
        var key = new PortKey(deviceId, port);
        lock (_lock)
        {
            if (!_outputs.TryGetValue(key, out var s))
            {
                // 第一次写：之前视为 false（仿真初值）；写 false 等于没变化，直接视为已稳定
                _outputs[key] = new OutputState { Current = value, Previous = false, ChangedAt = value ? now : long.MinValue / 2 };
                return;
            }
            if (s.Current == value) return;

            // 变化前的"有效值"：上一次变化还在延时内时，外界看到的仍是更早的值。
            // 不同输入延时不同，这里按"已稳定"取 Current；延时内再次变化的极端情况按新的变化重新计时
            s.Previous = s.Current;
            s.Current = value;
            s.ChangedAt = now;
        }
    }

    /// <inheritdoc/>
    public bool? GetSimulatedOutput(string deviceId, int port)
    {
        lock (_lock) return _outputs.TryGetValue(new PortKey(deviceId, port), out var s) ? s.Current : null;
    }

    // ═════════════════════════════════════════════════════════════════════
    // 内部
    // ═════════════════════════════════════════════════════════════════════

    // 返回 false = 真机且该输出还没有已知值（需要读锁存）
    private bool TryFollowLocked(string deviceId, FollowRule rule, bool isSimulated, out bool? value)
    {
        if (!_outputs.TryGetValue(new PortKey(deviceId, rule.OutputPort), out var s))
        {
            if (!isSimulated) { value = null; return false; }
            value = rule.Invert;   // 仿真初值：输出 false
            return true;
        }
        bool settled = Environment.TickCount64 - s.ChangedAt >= rule.DelayMs;
        bool output = settled ? s.Current : s.Previous;
        value = output ^ rule.Invert;
        return true;
    }

    private bool IsProtectedLocked(PortKey key)
        => _protected.TryGetValue(key.DeviceId, out var set) && set.Contains(key.Port);

    private void Save()
    {
        List<InputOverrideEntry> snapshot;
        lock (_lock) snapshot = _overrides.Values.ToList();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            AtomicFile.WriteAllText(FilePath, JsonSerializer.Serialize(snapshot, JsonOptions));
        }
        catch (Exception ex)
        {
            _logger.Error($"[IO屏蔽] 保存 {FilePath} 失败，重启后屏蔽可能丢失", Cat, ex);
        }
    }

    // 有屏蔽就挂一条 Warning 报警，内容随屏蔽清单更新（重新报出）；全部恢复后程序自动清除。
    // 人工清除这条报警不取消屏蔽：下一次变化或重启时又会报出来
    private void UpdateAlarm()
    {
        var active = GetActiveOverrides();
        try
        {
            if (_alarmActive)
            {
                _alarmService.ClearAlarmAutomatically(AlarmSource, AlarmCodes.IoOverride.InputOverridden);
                _alarmActive = false;
            }
            if (active.Count == 0) return;

            var list = string.Join("；", active.Take(8).Select(e => $"{e.PortName ?? e.Port.ToString()}={ModeText(e.Mode)}"));
            if (active.Count > 8) list += $" 等";
            _alarmService.TriggerAlarm(AlarmSource, AlarmCodes.IoOverride.InputOverridden,
                $"{active.Count} 个感应器处于屏蔽状态：{list}");
            _alarmActive = true;
        }
        catch (Exception ex)
        {
            _logger.Warn("[IO屏蔽] 更新屏蔽提示报警失败", Cat, ex);
        }
    }

    private void RaiseChanged()
    {
        try { OverridesChanged?.Invoke(this, EventArgs.Empty); }
        catch (Exception ex) { _logger.Warn("[IO屏蔽] OverridesChanged 订阅者异常", Cat, ex); }
    }

    private string PortName(string deviceId, int port)
    {
        try
        {
            var name = _mapping?.GetInputName(deviceId, port);
            return string.IsNullOrWhiteSpace(name) ? $"DI{port:D2}" : $"DI{port:D2} {name}";
        }
        catch { return $"DI{port:D2}"; }
    }

    private static string Describe(InputOverrideEntry e) => $"[{e.DeviceId}/{e.PortName ?? "DI" + e.Port}]";

    /// <summary>覆盖方式的中文名。</summary>
    public static string ModeText(InputOverrideMode mode) => mode switch
    {
        InputOverrideMode.ForceOn => "强制亮",
        InputOverrideMode.ForceOff => "强制灭",
        InputOverrideMode.FollowOutput => "按输出推断",
        _ => "正常"
    };

    private readonly record struct PortKey(string DeviceId, int Port);

    private readonly record struct FollowRule(int OutputPort, bool Invert, int DelayMs);

    private sealed class OutputState
    {
        public bool Current;
        public bool Previous;
        public long ChangedAt;
    }
}
