using System.Diagnostics;
using PF.Core.Constants;
using PF.Core.Entities.Vision;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Logging;
using PF.Core.Interfaces.Vision;
using PF.Infrastructure.Logging;
using PF.Infrastructure.Monitoring;
using PF.Vision.VisionMaster.Internal;
using PF.Vision.VisionMaster.Models;
using PF.Vision.VisionMaster.Protocol;
using PF.Vision.VisionMaster.Settings;

namespace PF.Vision.VisionMaster;

/// <summary>
/// VisionMaster 方案实例：一个方案 = 一个 worker 进程。由 <see cref="VisionMasterManager"/> 按配置创建，业务代码经
/// <see cref="IVisionMasterManager.Get"/> 取用。设计见 DOC/VisionMaster集成设计稿.md §5.4 / §5.6。
/// <para>生命周期：</para>
/// <list type="bullet">
///   <item>启动（预加载、<see cref="EnsureStartedAsync"/>、重启）同一时刻只有一个在跑，后来的调用等它。</item>
///   <item>worker 意外退出 / 管道断开：报警并在后台自动重启一次，成功后自动消警；失败则等人工复位。</item>
///   <item>执行超时：本次返回失败并报警，worker 被结束，后台重启；人工复位时等重启完成。</item>
///   <item>执行请求从不顺带启动 worker（未就绪直接返回 <see cref="VisionMasterFailureKind.NotReady"/>）。</item>
/// </list>
/// </summary>
public sealed class VisionMasterInstance : MonitoredResourceBase, IVisionMasterService
{
    private static readonly TimeSpan ShutdownWait = TimeSpan.FromSeconds(5);

    private VisionMasterInstanceSettings _settings;   // ApplySettingsAsync 就地替换（实例对象不变，模组手里的引用继续有效）
    private readonly IHardwareManagerService? _hardware;
    private readonly string _tag;

    private readonly object _sync = new();
    private WorkerClient? _client;
    private Task<bool>? _startTask;
    private VisionMasterInstanceState _state;
    private SolutionInfo? _solution;
    private VisionMasterWorkerInfo? _workerInfo;
    private volatile bool _warmupPending;
    private volatile bool _disposed;
    private bool _cameraCheckedWithHardware;

    private readonly object _cameraLock = new();
    private readonly HashSet<string> _offlineCameras = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _seenCameras = new(StringComparer.OrdinalIgnoreCase);
    private int _dongleStatus;

    private readonly object _procLock = new();
    private readonly List<string> _registeredProcedures = new();

    /// <summary>由 <see cref="VisionMasterManager"/> 创建。</summary>
    internal VisionMasterInstance(VisionMasterInstanceSettings settings, ILogService? logger, IHardwareManagerService? hardware)
        : base("VisionMaster." + settings.Name, $"VisionMaster[{settings.Name}]", logger.WithCategory(LogCategories.Vision))
    {
        _settings = settings;
        _hardware = hardware;
        _tag = DisplayName;
        Name = settings.Name;
        SolutionPath = VisionMasterSettingsStore.ResolveSolutionPath(settings.SolutionPath);

        if (IsSimulated)
        {
            _solution = BuildSimulatedSolution();
            _state = VisionMasterInstanceState.Ready;
        }
    }

    // ── 状态 ────────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public string Name { get; }

    /// <inheritdoc/>
    public string SolutionPath { get; private set; }

    /// <summary>当前生效的配置（副本，界面编辑用）。</summary>
    internal VisionMasterInstanceSettings Settings => _settings;

    /// <inheritdoc/>
    public override string? StatusText
    {
        get
        {
            if (IsSimulated) return "仿真";
            return State switch
            {
                VisionMasterInstanceState.Stopped => "未启动",
                VisionMasterInstanceState.Starting => _lastLoadPercent is > 0 and < 100 ? $"启动中 {_lastLoadPercent}%" : "启动中",
                VisionMasterInstanceState.Ready => "就绪",
                VisionMasterInstanceState.Faulted => "故障",
                _ => null,
            };
        }
    }

    private volatile int _lastLoadPercent;

    /// <inheritdoc/>
    public bool IsSimulated => _settings.IsSimulated;

    /// <inheritdoc/>
    public VisionMasterInstanceState State { get { lock (_sync) return _state; } }

    /// <inheritdoc/>
    public bool IsReady
    {
        get
        {
            if (IsSimulated) return true;
            lock (_sync) return _state == VisionMasterInstanceState.Ready && _client?.IsAlive == true;
        }
    }

    /// <inheritdoc/>
    public SolutionInfo? Solution { get { lock (_sync) return _solution; } }

    /// <inheritdoc/>
    public VisionMasterWorkerInfo? WorkerInfo { get { lock (_sync) return _workerInfo; } }

    /// <summary>是否在程序启动后预加载。</summary>
    internal bool PreloadOnStartup => _settings.PreloadOnStartup;

    /// <inheritdoc/>
    public event EventHandler<VisionMasterInstanceState>? StateChanged;

    /// <inheritdoc/>
    public event EventHandler<int>? LoadProgressChanged;

    /// <inheritdoc/>
    public event EventHandler<IVisionResult>? ProcedureExecuted;

    /// <inheritdoc/>
    /// <remarks>方案（重新）加载完成后触发，参数为方案路径。</remarks>
    public event EventHandler<string>? ProcedureDirectoryChanged;

    /// <inheritdoc/>
    protected override bool IsHealthCheckActive => !IsSimulated && State == VisionMasterInstanceState.Ready;

    private void SetState(VisionMasterInstanceState state)
    {
        lock (_sync)
        {
            if (_state == state) return;
            _state = state;
        }
        try { StateChanged?.Invoke(this, state); }
        catch (Exception ex) { _logger?.Error($"[{_tag}] StateChanged 订阅者异常：{ex.Message}", LogCategories.Vision); }
    }

    // ── 启动 / 重启 ────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<bool> EnsureStartedAsync(CancellationToken token = default)
    {
        if (_disposed) return false;
        if (IsSimulated) return true;

        Task<bool> task;
        lock (_sync)
        {
            if (_state == VisionMasterInstanceState.Ready && _client?.IsAlive == true)
                task = Task.FromResult(true);
            else
            {
                if (_startTask == null || _startTask.IsCompleted)
                    _startTask = Task.Run(() => StartCoreAsync("启动"));
                task = _startTask;
            }
        }

        bool ok = await task.WaitAsync(token).ConfigureAwait(false);
        // 预加载可能早于硬件配置加载，相机归属在这里补查一次
        return ok && CheckCameraOwnershipAfterStart();
    }

    /// <inheritdoc/>
    public async Task<bool> RestartAsync(CancellationToken token = default)
    {
        if (_disposed) return false;
        if (IsSimulated) return true;

        Task<bool> task;
        lock (_sync)
        {
            var previous = _startTask;
            task = _startTask = Task.Run(async () =>
            {
                if (previous != null)
                {
                    try { await previous.ConfigureAwait(false); } catch { /* 上一次的结果不影响这次重启 */ }
                }
                return await StartCoreAsync("重启").ConfigureAwait(false);
            });
        }
        return await task.WaitAsync(token).ConfigureAwait(false);
    }

    /// <summary>程序启动后的后台预加载（由管理服务调用，不等待）。</summary>
    internal void StartPreload()
    {
        if (_disposed || IsSimulated) return;
        lock (_sync)
        {
            if (_startTask != null) return;
            _startTask = Task.Run(() => StartCoreAsync("预加载"));
        }
    }

    /// <summary>后台自动重启（worker 意外退出、执行超时后）。已有启动在跑就不再排一个。</summary>
    private void ScheduleRestart(string reason)
    {
        if (_disposed) return;
        lock (_sync)
        {
            if (_startTask is { IsCompleted: false }) return;
            _logger?.Warn($"[{_tag}] {reason}，后台重启 worker 并重新加载方案", LogCategories.Vision);
            _startTask = Task.Run(() => StartCoreAsync(reason));
        }
    }

    /// <summary>
    /// 启动 worker 并加载方案。同一时刻只有一个在跑（见 <see cref="_startTask"/> 的赋值处）。
    /// 失败时报警、状态置 Faulted、结束 worker，返回 false；不再自动重试（避免故障时反复拉起进程）。
    /// </summary>
    private async Task<bool> StartCoreAsync(string trigger)
    {
        if (_disposed) return false;
        var sw = Stopwatch.StartNew();
        _lastLoadPercent = 0;
        SetState(VisionMasterInstanceState.Starting);
        _logger?.Info($"[{_tag}] {trigger}：启动 worker 并加载方案 {SolutionPath}", LogCategories.Vision);

        ReplaceClient(null, "重新启动");
        lock (_cameraLock)
        {
            _offlineCameras.Clear();
            _seenCameras.Clear();
        }

        if (FindCameraConflict(_settings.GetCameraSerials(), out var conflict))
            return Fail(VisionMasterAlarmCodes.CameraOwnershipConflict, conflict);

        if (string.IsNullOrWhiteSpace(SolutionPath) || !File.Exists(SolutionPath))
            return Fail(VisionMasterAlarmCodes.SolutionLoadFailed,
                $"方案文件不存在：{(string.IsNullOrWhiteSpace(SolutionPath) ? "（未配置）" : SolutionPath)}，配置文件 {VisionMasterSettingsStore.FilePath}");

        var client = new WorkerClient(_settings, _logger, _tag);
        client.EventReceived += OnWorkerEvent;
        client.Disconnected += OnWorkerDisconnected;
        client.RequestTimedOut += OnWorkerRequestTimedOut;
        ReplaceClient(client, null);

        // 1. 启动并连接
        try
        {
            await client.StartAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (WorkerProtocolMismatchException ex)
        {
            return Fail(VisionMasterAlarmCodes.ProtocolMismatch, ex.Message);
        }
        catch (Exception ex)
        {
            return Fail(VisionMasterAlarmCodes.WorkerStartFailed,
                $"{ex.Message}。若 VisionMaster 运行时已正常安装，检查本机是否有其他 VisionMaster 二次开发程序在运行（整机只能有一个）");
        }
        lock (_sync)
        {
            var p = client.Ping!;
            _workerInfo = new VisionMasterWorkerInfo
            {
                ProtocolVersion = p.ProtocolVersion,
                WorkerVersion = p.WorkerVersion,
                SdkVersion = p.SdkVersion,
                ProcessId = p.ProcessId,
            };
        }

        // 2. 加载方案
        LoadSolutionResult load;
        try
        {
            var resp = await client.SendAsync(WorkerCommands.LoadSolution,
                new LoadSolutionPayload { Path = SolutionPath, Password = _settings.SolutionPassword ?? "" },
                TimeSpan.FromMilliseconds(Math.Max(1000, _settings.LoadTimeoutMs)), CancellationToken.None).ConfigureAwait(false);
            if (!resp.Ok)
                return Fail(VisionMasterAlarmCodes.SolutionLoadFailed, $"[{resp.ErrorCode}] {resp.ErrorMessage}（方案 {SolutionPath}）");
            load = WorkerJson.Deserialize<LoadSolutionResult>(resp.PayloadJson) ?? new LoadSolutionResult();
        }
        catch (WorkerTimeoutException)
        {
            return Fail(VisionMasterAlarmCodes.SolutionLoadFailed,
                $"加载方案超时（{_settings.LoadTimeoutMs}ms）：{SolutionPath}。按实际加载时间调大实例的 LoadTimeoutMs");
        }
        catch (Exception ex)
        {
            return Fail(VisionMasterAlarmCodes.SolutionLoadFailed, $"加载方案时 worker 异常：{ex.Message}");
        }

        if (load.ModuleLoadWarnings.Count > 0)
            return Fail(VisionMasterAlarmCodes.SolutionLoadFailed,
                "以下模块加载失败（多为授权不含该模块类别）：" + string.Join("；", load.ModuleLoadWarnings));

        // 3. 方案概况（图像源取图方式）
        SolutionDescription desc;
        try
        {
            var resp = await client.SendAsync(WorkerCommands.DescribeSolution, null,
                TimeSpan.FromMilliseconds(Math.Max(1000, _settings.RequestTimeoutMs)), CancellationToken.None).ConfigureAwait(false);
            if (!resp.Ok)
                return Fail(VisionMasterAlarmCodes.SolutionLoadFailed, $"读取方案信息失败[{resp.ErrorCode}]：{resp.ErrorMessage}");
            desc = WorkerJson.Deserialize<SolutionDescription>(resp.PayloadJson) ?? new SolutionDescription();
        }
        catch (Exception ex)
        {
            return Fail(VisionMasterAlarmCodes.SolutionLoadFailed, $"读取方案信息失败：{ex.Message}");
        }

        var info = ToSolutionInfo(desc, load);
        if (FindCameraConflict(info.CameraSerials, out conflict))
            return Fail(VisionMasterAlarmCodes.CameraOwnershipConflict, conflict);

        lock (_sync)
        {
            if (!ReferenceEquals(_client, client) || _disposed) return false; // 期间被关闭 / 换掉
            _solution = info;
            _cameraCheckedWithHardware = HardwareConfigsAvailable();
        }
        _warmupPending = _settings.WarmupFirstRun;
        SetState(VisionMasterInstanceState.Ready);
        StartHealthMonitor();

        _logger?.Info($"[{_tag}] 方案已加载：{info.Procedures.Count} 个流程，加载 {load.LoadMs:0}ms，合计 {sw.ElapsedMilliseconds}ms", LogCategories.Vision);

        // 重启成功能解决的报警，自动撤销；其余（如服务崩溃）等人工复位确认
        if (ActiveAlarmCode is VisionMasterAlarmCodes.WorkerExited or VisionMasterAlarmCodes.PipeBroken)
            ClearAlarmAutomatically();

        try { ProcedureDirectoryChanged?.Invoke(this, SolutionPath); }
        catch (Exception ex) { _logger?.Error($"[{_tag}] ProcedureDirectoryChanged 订阅者异常：{ex.Message}", LogCategories.Vision); }
        return true;

        bool Fail(string code, string message)
        {
            RaiseAlarm(code, $"{_tag} {message}");
            ReplaceClient(null, "启动失败");
            SetState(VisionMasterInstanceState.Faulted);
            return false;
        }
    }

    /// <summary>换掉当前 worker 连接（旧的结束进程）。</summary>
    private void ReplaceClient(WorkerClient? next, string? reason)
    {
        WorkerClient? old;
        lock (_sync)
        {
            old = _client;
            _client = next;
            if (next == null) _workerInfo = null;
        }
        if (old == null || ReferenceEquals(old, next)) return;
        old.EventReceived -= OnWorkerEvent;
        old.Disconnected -= OnWorkerDisconnected;
        old.RequestTimedOut -= OnWorkerRequestTimedOut;
        old.Kill(reason ?? "替换", expected: true);
        old.Dispose();
    }

    // ── 相机归属 ────────────────────────────────────────────────────────────

    private bool HardwareConfigsAvailable()
    {
        try { return _hardware?.GetAllConfigs().Any() == true; }
        catch { return false; }
    }

    /// <summary>启动后（硬件配置已加载时）补查一次相机归属；冲突则报警、结束 worker。</summary>
    private bool CheckCameraOwnershipAfterStart()
    {
        IEnumerable<string> serials;
        lock (_sync)
        {
            if (_cameraCheckedWithHardware || _solution == null) return true;
            if (!HardwareConfigsAvailable()) return true;
            _cameraCheckedWithHardware = true;
            serials = _solution.CameraSerials.ToList();
        }
        if (!FindCameraConflict(serials.Concat(_settings.GetCameraSerials()), out var conflict)) return true;

        RaiseAlarm(VisionMasterAlarmCodes.CameraOwnershipConflict, $"{_tag} {conflict}");
        ReplaceClient(null, "相机归属冲突");
        SetState(VisionMasterInstanceState.Faulted);
        return false;
    }

    /// <summary>与框架硬件配置（启用、非仿真、带 SerialNumber 连接参数的设备）比对相机序列号。</summary>
    private bool FindCameraConflict(IEnumerable<string> vmSerials, out string message)
    {
        message = "";
        var wanted = new HashSet<string>(vmSerials.Where(s => !string.IsNullOrWhiteSpace(s)), StringComparer.OrdinalIgnoreCase);
        if (wanted.Count == 0 || _hardware == null) return false;

        List<string> hits = new();
        try
        {
            foreach (var cfg in _hardware.GetAllConfigs())
            {
                if (!cfg.IsEnabled || cfg.IsSimulated) continue;
                foreach (var kv in cfg.ConnectionParameters)
                {
                    if (!string.Equals(kv.Key, "SerialNumber", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!string.IsNullOrWhiteSpace(kv.Value) && wanted.Contains(kv.Value.Trim()))
                        hits.Add($"相机 {kv.Value.Trim()} 同时被硬件设备「{cfg.DeviceName}」和 VisionMaster 方案使用");
                }
            }
        }
        catch (Exception ex)
        {
            _logger?.Warn($"[{_tag}] 读取硬件配置失败，跳过相机归属检查：{ex.Message}", LogCategories.Vision);
            return false;
        }

        if (hits.Count == 0) return false;
        message = string.Join("；", hits) + "。一台相机只能由框架或 VisionMaster 中的一方打开";
        return true;
    }

    // ── worker 事件 ────────────────────────────────────────────────────────

    private void OnWorkerDisconnected(object? sender, WorkerDisconnectedEventArgs e)
    {
        if (e.Expected) return;
        HandleUnexpectedLoss(sender as WorkerClient, e.ProcessAlive, e.Reason);
    }

    /// <summary>就绪状态下 worker 意外断开：报警并后台重启（启动过程中的失败由 StartCoreAsync 自己处理）。</summary>
    private void HandleUnexpectedLoss(WorkerClient? client, bool processAlive, string reason)
    {
        lock (_sync)
        {
            if (client == null || !ReferenceEquals(client, _client) || _state != VisionMasterInstanceState.Ready) return;
            _state = VisionMasterInstanceState.Starting;
        }
        try { StateChanged?.Invoke(this, VisionMasterInstanceState.Starting); } catch { }

        RaiseAlarm(processAlive ? VisionMasterAlarmCodes.PipeBroken : VisionMasterAlarmCodes.WorkerExited, $"{_tag} {reason}");
        ScheduleRestart("worker 意外断开");
    }

    private void OnWorkerRequestTimedOut(object? sender, string command)
    {
        lock (_sync)
        {
            // 启动 / 加载阶段的超时由 StartCoreAsync 按加载失败处理
            if (!ReferenceEquals(sender, _client) || _state != VisionMasterInstanceState.Ready) return;
            _state = VisionMasterInstanceState.Starting;
        }
        try { StateChanged?.Invoke(this, VisionMasterInstanceState.Starting); } catch { }

        RaiseAlarm(VisionMasterAlarmCodes.ExecutionTimeout,
            $"{_tag} 命令 {command} 等待应答超时，worker 可能卡住，已结束并在后台重启");
        ScheduleRestart("执行超时");
    }

    private void OnWorkerEvent(object? sender, WorkerMessage msg)
    {
        if (!ReferenceEquals(sender, _client)) return;
        switch (msg.Command)
        {
            case WorkerEvents.CameraConnectStatus:
            {
                var e = WorkerJson.Deserialize<CameraStatusEvent>(msg.PayloadJson);
                if (e == null || string.IsNullOrWhiteSpace(e.SerialNumber)) return;
                bool clear = false;
                lock (_cameraLock)
                {
                    _seenCameras.Add(e.SerialNumber);
                    if (e.Connected)
                        clear = _offlineCameras.Remove(e.SerialNumber) && _offlineCameras.Count == 0;
                    else
                        _offlineCameras.Add(e.SerialNumber);
                }
                _logger?.Info($"[{_tag}] 相机 {e.SerialNumber} {(e.Connected ? "上线" : "离线")}（状态值 {e.ConnectStatus}）", LogCategories.Vision);
                if (!e.Connected)
                    RaiseAlarm(VisionMasterAlarmCodes.CameraOffline, $"{_tag} 相机 {e.SerialNumber} 离线（状态值 {e.ConnectStatus}）");
                else if (clear && ActiveAlarmCode == VisionMasterAlarmCodes.CameraOffline)
                    ClearAlarmAutomatically();
                break;
            }
            case WorkerEvents.Dongle:
            {
                var e = WorkerJson.Deserialize<DongleEvent>(msg.PayloadJson);
                if (e == null) return;
                Volatile.Write(ref _dongleStatus, e.Status);
                if (e.Status != 0)
                    RaiseAlarm(VisionMasterAlarmCodes.DongleAbnormal, $"{_tag} 加密狗状态异常（0x{e.Status:X8}，型号 {e.DongleType}）");
                else if (ActiveAlarmCode == VisionMasterAlarmCodes.DongleAbnormal)
                    ClearAlarmAutomatically();
                break;
            }
            case WorkerEvents.ServerStatus:
            case WorkerEvents.ProxyCrash:
            {
                var e = WorkerJson.Deserialize<ServiceStatusEvent>(msg.PayloadJson);
                RaiseAlarm(VisionMasterAlarmCodes.ServiceCrashed,
                    $"{_tag} VisionMaster {(msg.Command == WorkerEvents.ServerStatus ? "服务" : "代理")}进程断线或崩溃（状态值 {e?.Status}）");
                break;
            }
            case WorkerEvents.LoadProgress:
            {
                var e = WorkerJson.Deserialize<LoadProgressEvent>(msg.PayloadJson);
                if (e == null) return;
                _lastLoadPercent = (int)Math.Min(100, e.Percent);
                try { LoadProgressChanged?.Invoke(this, _lastLoadPercent); } catch { }
                break;
            }
        }
    }

    // ── 健康检查 / 复位（受监控资源） ──────────────────────────────────────

    /// <inheritdoc/>
    /// <remarks>只看 worker 进程与管道，不发 Ping（执行中占着管道，Ping 会排队）。进程退出、管道断开的事件会先到，这里是兜底。</remarks>
    protected override Task CheckHealthAsync(CancellationToken token)
    {
        WorkerClient? client;
        lock (_sync) client = _client;
        if (client == null || !client.IsAlive)
            HandleUnexpectedLoss(client, client?.IsProcessAlive == true, "健康检查发现 worker 不可用");
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// 只在有报警时被调用（没报警时 <see cref="MonitoredResourceBase.ResetAsync"/> 直接返回）：
    /// 取图失败、相机离线只清报警（相机由 VisionMaster 自己重连）；加密狗异常要等状态恢复；
    /// 其余先等后台重启（如有），已恢复就成功，否则重启 worker 并<b>等方案重新加载完成</b>。
    /// </remarks>
    protected override async Task<bool> InternalResetAsync(CancellationToken token)
    {
        if (IsSimulated) return true;

        string? code = ActiveAlarmCode;
        switch (code)
        {
            case VisionMasterAlarmCodes.ImageAcquireFailed:
            case VisionMasterAlarmCodes.CameraOffline:
                return true;

            case VisionMasterAlarmCodes.DongleAbnormal:
                if (Volatile.Read(ref _dongleStatus) == 0) return true;
                _logger?.Warn($"[{_tag}] 加密狗状态仍异常，复位未清除报警", LogCategories.Vision);
                return false;
        }

        Task<bool>? running;
        lock (_sync) running = _startTask is { IsCompleted: false } ? _startTask : null;
        if (running != null)
        {
            _logger?.Info($"[{_tag}] 复位：等待正在进行的重启完成", LogCategories.Vision);
            try { await running.WaitAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch { /* 结果看下面的状态 */ }
        }

        if (code is VisionMasterAlarmCodes.ExecutionTimeout or VisionMasterAlarmCodes.WorkerExited or VisionMasterAlarmCodes.PipeBroken
            && IsReady)
            return true;

        _logger?.Info($"[{_tag}] 复位：重启 worker 并重新加载方案（报警 {code}）", LogCategories.Vision);
        return await RestartAsync(token).ConfigureAwait(false);
    }

    // ── 执行 ────────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public Task<VisionMasterResult> RunAsync(VisionMasterRequest request, CancellationToken token = default)
        => RunCoreAsync(request, token);

    /// <inheritdoc/>
    public async Task<IVisionResult> ExecuteAsync(VisionRequest request, CancellationToken cancellationToken = default)
        => await RunCoreAsync(request, cancellationToken).ConfigureAwait(false);

    private async Task<VisionMasterResult> RunCoreAsync(VisionRequest request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request);
        var sw = Stopwatch.StartNew();

        if (IsSimulated)
            return Publish(await SimulateAsync(request, sw, token).ConfigureAwait(false));

        WorkerClient? client;
        SolutionInfo? solution;
        VisionMasterInstanceState state;
        lock (_sync)
        {
            client = _client;
            solution = _solution;
            state = _state;
        }
        if (state != VisionMasterInstanceState.Ready || client?.IsAlive != true)
            return Publish(VisionMasterResult.Failure(request.ProcedureName, VisionMasterFailureKind.NotReady,
                $"VisionMaster 实例 {Name} 未就绪（{state}）", sw.Elapsed));

        if (!TryBuildRunPayload(request, solution, out var payload, out var invalid))
            return Publish(VisionMasterResult.Failure(request.ProcedureName, VisionMasterFailureKind.InvalidRequest, invalid!, sw.Elapsed));

        // 方案（重新）加载后的第一次执行先空跑一遍，结果丢弃（模型首帧慢）
        if (_warmupPending)
        {
            _warmupPending = false;
            try
            {
                TryBuildRunPayload(request, solution, out var warm, out _);
                await client.SendRunAsync(warm!, request.Timeout, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (WorkerTimeoutException ex)
            {
                return Publish(VisionMasterResult.Failure(request.ProcedureName, VisionMasterFailureKind.Timeout, "预热执行" + ex.Message, sw.Elapsed));
            }
            catch (Exception ex)
            {
                _logger?.Warn($"[{_tag}] 预热执行失败（不影响正式执行）：{ex.Message}", LogCategories.Vision);
            }
        }

        WorkerMessage resp;
        try
        {
            resp = await client.SendRunAsync(payload!, request.Timeout, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (WorkerTimeoutException ex)
        {
            // 报警与后台重启在 OnWorkerRequestTimedOut 里
            return Publish(VisionMasterResult.Failure(request.ProcedureName, VisionMasterFailureKind.Timeout, ex.Message, sw.Elapsed));
        }
        catch (Exception ex)
        {
            return Publish(VisionMasterResult.Failure(request.ProcedureName, VisionMasterFailureKind.NotReady,
                $"VisionMaster worker 不可用：{ex.Message}", sw.Elapsed));
        }

        if (!resp.Ok)
        {
            var kind = resp.ErrorCode switch
            {
                WorkerErrorCodes.InvalidRequest => VisionMasterFailureKind.InvalidRequest,
                WorkerErrorCodes.NoSolution => VisionMasterFailureKind.NotReady,
                _ => VisionMasterFailureKind.AlgorithmFailed,
            };
            return Publish(VisionMasterResult.Failure(request.ProcedureName, kind, $"[{resp.ErrorCode}] {resp.ErrorMessage}", sw.Elapsed));
        }

        var run = WorkerJson.Deserialize<RunResultPayload>(resp.PayloadJson) ?? new RunResultPayload();
        var result = ToResult(request.ProcedureName, run, sw.Elapsed);

        bool usesCamera = solution?.FindProcedure(request.ProcedureName)?.ImageSources.Any(s => s.Mode == ImageSourceMode.Camera) == true;
        if (result.FailureKind == VisionMasterFailureKind.ImageAcquireFailed)
            RaiseAlarm(VisionMasterAlarmCodes.ImageAcquireFailed,
                $"{_tag} 流程 {request.ProcedureName} 取图失败：{string.Join("；", result.ModuleErrors)}");
        else if (usesCamera && ActiveAlarmCode == VisionMasterAlarmCodes.ImageAcquireFailed)
            ClearAlarmAutomatically();

        if (run.Timings.Count > 0)
            _logger?.Debug($"[{_tag}] {request.ProcedureName} 完成 {sw.ElapsedMilliseconds}ms：" +
                           string.Join(" ", run.Timings.Select(kv => $"{kv.Key}={kv.Value:0.#}")), LogCategories.Vision);
        return Publish(result);
    }

    private VisionMasterResult Publish(VisionMasterResult result)
    {
        try { ProcedureExecuted?.Invoke(this, result); }
        catch (Exception ex) { _logger?.Error($"[{_tag}] ProcedureExecuted 订阅者异常：{ex.Message}", LogCategories.Vision); }
        return result;
    }

    /// <summary>组装执行请求并按方案里图像源保存的模式校验（设计稿 §4.4）。</summary>
    private bool TryBuildRunPayload(VisionRequest request, SolutionInfo? solution, out RunPayload? payload, out string? error)
    {
        payload = null;
        error = null;
        string proc = request.ProcedureName;

        var procedure = solution?.FindProcedure(proc);
        if (solution != null && procedure == null)
        {
            error = $"方案里没有流程「{proc}」（现有：{string.Join("、", solution.Procedures.Select(p => p.Name))}）";
            return false;
        }

        WireImage? image = null;
        string? sourceName = null;
        var outputModules = new List<string>();
        var outputImages = new List<string>();

        if (request is VisionMasterRequest vm)
        {
            if (vm.Image != null)
            {
                image = WireImageConverter.ToWire(vm.Image, out error);
                if (image == null) return false;
            }
            sourceName = vm.ImageSourceModule;
            outputModules.AddRange(vm.OutputModules);
            outputImages.AddRange(vm.OutputImages);
        }
        else
        {
            foreach (var kv in request.IconicInputs)
            {
                if (kv.Value is not VisionImage img) continue;
                image = WireImageConverter.ToWire(img, out error);
                if (image == null) return false;
                sourceName = kv.Key;
                break;
            }
            if (image == null && request.IconicFilePaths.Count > 0)
            {
                var first = request.IconicFilePaths.First();
                image = WireImageConverter.FromFile(first.Value, out error);
                if (image == null) return false;
                sourceName = first.Key;
            }
            if (request.ControlInputs.Count > 0)
                _logger?.Warn($"[{_tag}] VisionMaster 暂不支持 ControlInputs，已忽略：{string.Join("、", request.ControlInputs.Keys)}", LogCategories.Vision);
        }

        if (procedure != null)
        {
            var feedable = procedure.ImageSources.Where(s => s.AcceptsImage).ToList();
            var camera = procedure.ImageSources.Where(s => s.Mode == ImageSourceMode.Camera).ToList();

            if (image != null)
            {
                if (string.IsNullOrWhiteSpace(sourceName))
                {
                    if (feedable.Count == 1) sourceName = feedable[0].ModuleName;
                    else if (feedable.Count == 0)
                    {
                        error = camera.Count > 0
                            ? $"流程「{proc}」的图像源由 VisionMaster 自己取图（相机模式），不能传图"
                            : $"流程「{proc}」没有可接收程序传图的图像源";
                        return false;
                    }
                    else
                    {
                        error = $"流程「{proc}」有多个可传图的图像源（{string.Join("、", feedable.Select(s => s.ModuleName))}），请在请求里指定 ImageSourceModule";
                        return false;
                    }
                }
                else
                {
                    var src = procedure.ImageSources.FirstOrDefault(s => string.Equals(s.ModuleName, sourceName, StringComparison.Ordinal));
                    if (src == null)
                    {
                        error = $"流程「{proc}」中没有图像源模块「{sourceName}」";
                        return false;
                    }
                    if (src.Mode == ImageSourceMode.Camera)
                    {
                        error = $"图像源「{sourceName}」由 VisionMaster 自己取图（相机模式），不能传图";
                        return false;
                    }
                }
            }
            else if (feedable.Count > 0 && camera.Count == 0)
            {
                error = $"流程「{proc}」的图像源 {string.Join("、", feedable.Select(s => s.ModuleName))} 需要程序传图（方案里保存为 SDK / 本地图像模式）";
                return false;
            }
        }
        else if (image != null && string.IsNullOrWhiteSpace(sourceName))
        {
            error = "传图时须指定图像源模块（ImageSourceModule）";
            return false;
        }

        payload = new RunPayload
        {
            ProcedureName = proc,
            ImageSourceModuleName = image != null ? sourceName : null,
            Image = image,
            OutputModules = outputModules,
            OutputImages = outputImages,
        };
        return true;
    }

    private static VisionMasterResult ToResult(string procedure, RunResultPayload run, TimeSpan elapsed)
    {
        var control = new Dictionary<string, object?>();
        foreach (var kv in run.IntValues) control[kv.Key] = kv.Value;
        foreach (var kv in run.FloatValues) control[kv.Key] = kv.Value;
        foreach (var kv in run.StringValues) control[kv.Key] = kv.Value;
        foreach (var kv in run.RectValues)
            control[kv.Key] = kv.Value.Select(r => new VisionRect { CenterX = r.CenterX, CenterY = r.CenterY, Width = r.Width, Height = r.Height, Angle = r.Angle }).ToArray();
        foreach (var kv in run.PointValues)
            control[kv.Key] = kv.Value.Select(p => new VisionPoint { X = p.X, Y = p.Y }).ToArray();
        foreach (var kv in run.PointSetValues)
            control[kv.Key] = kv.Value.Select(set => set.Select(p => new VisionPoint { X = p.X, Y = p.Y }).ToArray()).ToArray();
        foreach (var kv in run.CircleValues)
            control[kv.Key] = kv.Value.Select(c => new VisionCircle { CenterX = c.CenterX, CenterY = c.CenterY, Radius = c.Radius }).ToArray();
        foreach (var kv in run.LineValues)
            control[kv.Key] = kv.Value.Select(l => new VisionLine { StartX = l.StartX, StartY = l.StartY, EndX = l.EndX, EndY = l.EndY }).ToArray();
        foreach (var kv in run.AnnulusValues)
            control[kv.Key] = kv.Value.Select(a => new VisionAnnulus
            {
                CenterX = a.CenterX, CenterY = a.CenterY, InnerRadius = a.InnerRadius, OuterRadius = a.OuterRadius,
                StartAngle = a.StartAngle, AngleExtend = a.AngleExtend,
            }).ToArray();

        var iconic = new Dictionary<string, object?>();
        foreach (var kv in run.ImageValues) iconic[kv.Key] = WireImageConverter.ToVisionImage(kv.Value);

        var kind = run.FailureKind switch
        {
            RunFailureKinds.ImageAcquireFailed => VisionMasterFailureKind.ImageAcquireFailed,
            RunFailureKinds.AlgorithmFailed => VisionMasterFailureKind.AlgorithmFailed,
            _ => run.ExecuteNormal ? VisionMasterFailureKind.None : VisionMasterFailureKind.AlgorithmFailed,
        };
        var errors = run.ModuleErrors
            .Select(e => new VisionMasterModuleError { ModuleName = e.ModuleName, DisplayName = e.DisplayName, ErrorCode = e.ErrorCode })
            .ToList();

        return new VisionMasterResult
        {
            Success = kind == VisionMasterFailureKind.None,
            ErrorMessage = kind switch
            {
                VisionMasterFailureKind.None => null,
                VisionMasterFailureKind.ImageAcquireFailed => "相机取图失败：" + string.Join("；", errors),
                _ => errors.Count > 0 ? "流程执行异常：" + string.Join("；", errors) : "流程执行异常",
            },
            ProcedureName = procedure,
            ElapsedTime = elapsed,
            ControlOutputs = control,
            IconicOutputs = iconic,
            FailureKind = kind,
            ModuleErrors = errors,
            SegmentTimings = run.Timings,
        };
    }

    // ── 仿真 ────────────────────────────────────────────────────────────────

    private SolutionInfo BuildSimulatedSolution() => new()
    {
        SolutionPath = SolutionPath,
        Procedures = _settings.SimulatedProcedures.Select(kv => new ProcedureInfo
        {
            Name = kv.Key,
            ImageSources = kv.Value.RequiresImage switch
            {
                true => new[] { new ImageSourceInfo { ModuleName = "图像源1", Mode = ImageSourceMode.Sdk } },
                false => new[] { new ImageSourceInfo { ModuleName = "图像源1", Mode = ImageSourceMode.Camera } },
                null => Array.Empty<ImageSourceInfo>(),
            },
        }).ToList(),
    };

    private async Task<VisionMasterResult> SimulateAsync(VisionRequest request, Stopwatch sw, CancellationToken token)
    {
        _settings.SimulatedProcedures.TryGetValue(request.ProcedureName, out var sim);

        bool hasImage = request is VisionMasterRequest vm
            ? vm.Image != null
            : request.IconicInputs.Values.Any(v => v is VisionImage) || request.IconicFilePaths.Count > 0;
        if (sim?.RequiresImage == true && !hasImage)
            return SimFailure($"（仿真）流程「{request.ProcedureName}」需要程序传图");
        if (sim?.RequiresImage == false && hasImage)
            return SimFailure($"（仿真）流程「{request.ProcedureName}」由 VisionMaster 自己取图，不能传图");

        if (sim?.DelayMs > 0) await Task.Delay(sim.DelayMs, token).ConfigureAwait(false);

        var control = new Dictionary<string, object?>();
        if (sim != null)
        {
            foreach (var kv in sim.IntOutputs) control[kv.Key] = kv.Value.ToArray();
            foreach (var kv in sim.FloatOutputs) control[kv.Key] = kv.Value.ToArray();
            foreach (var kv in sim.StringOutputs) control[kv.Key] = kv.Value.ToArray();
        }
        bool ok = sim?.Success ?? true;
        return new VisionMasterResult
        {
            Success = ok,
            ErrorMessage = ok ? null : "（仿真）算法失败",
            FailureKind = ok ? VisionMasterFailureKind.None : VisionMasterFailureKind.AlgorithmFailed,
            ProcedureName = request.ProcedureName,
            ElapsedTime = sw.Elapsed,
            ControlOutputs = control,
            IsSimulated = true,
        };

        VisionMasterResult SimFailure(string message) => new()
        {
            Success = false,
            ProcedureName = request.ProcedureName,
            FailureKind = VisionMasterFailureKind.InvalidRequest,
            ErrorMessage = message,
            ElapsedTime = sw.Elapsed,
            IsSimulated = true,
        };
    }

    // ── 查询 ────────────────────────────────────────────────────────────────

    /// <inheritdoc/>
    public async Task<SolutionInfo> DescribeSolutionAsync(CancellationToken token = default)
    {
        if (IsSimulated) return Solution ?? BuildSimulatedSolution();

        var resp = await QueryAsync(WorkerCommands.DescribeSolution, null, token).ConfigureAwait(false);
        var desc = WorkerJson.Deserialize<SolutionDescription>(resp.PayloadJson) ?? new SolutionDescription();
        SolutionInfo info;
        lock (_sync)
        {
            var old = _solution;
            info = ToSolutionInfo(desc, new LoadSolutionResult
            {
                LoadMs = old?.LoadMs ?? 0,
                ModuleLoadWarnings = old?.ModuleLoadWarnings.ToList() ?? new List<string>(),
            });
            _solution = info;
        }
        return info;
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<string>> ListModulesAsync(string procedureName, CancellationToken token = default)
    {
        if (IsSimulated) return Array.Empty<string>();
        var resp = await QueryAsync(WorkerCommands.ListModules, new ListModulesPayload { ProcedureName = procedureName }, token).ConfigureAwait(false);
        return WorkerJson.Deserialize<string[]>(resp.PayloadJson) ?? Array.Empty<string>();
    }

    /// <inheritdoc/>
    public async Task<IReadOnlyList<VisionIoInfo>> ListOutputsAsync(string procedureName, string moduleName, CancellationToken token = default)
    {
        if (IsSimulated) return Array.Empty<VisionIoInfo>();
        var resp = await QueryAsync(WorkerCommands.ListOutputs,
            new ListOutputsPayload { ProcedureName = procedureName, ModuleName = moduleName }, token).ConfigureAwait(false);
        var list = WorkerJson.Deserialize<IoInfo[]>(resp.PayloadJson) ?? Array.Empty<IoInfo>();
        return list.Select(i => new VisionIoInfo { Name = i.Name, TypeName = i.TypeName }).ToList();
    }

    /// <summary>
    /// 查询类请求：worker 不可用或超时时等待（或触发）重启后重试一次（设计稿 §8：只有查询类自动重试，执行不重试）。
    /// worker 返回业务错误时抛 <see cref="InvalidOperationException"/>。
    /// </summary>
    private async Task<WorkerMessage> QueryAsync(string command, object? payload, CancellationToken token)
    {
        var timeout = TimeSpan.FromMilliseconds(Math.Max(1000, _settings.RequestTimeoutMs));
        for (int attempt = 0; ; attempt++)
        {
            WorkerClient? client;
            lock (_sync) client = _state == VisionMasterInstanceState.Ready ? _client : null;

            try
            {
                if (client == null)
                    throw new WorkerUnavailableException($"VisionMaster 实例 {Name} 未就绪（{State}）");
                var resp = await client.SendAsync(command, payload, timeout, token).ConfigureAwait(false);
                if (!resp.Ok)
                    throw new InvalidOperationException($"VisionMaster {command} 失败[{resp.ErrorCode}]：{resp.ErrorMessage}");
                return resp;
            }
            catch (Exception ex) when (attempt == 0 && ex is WorkerUnavailableException or WorkerTimeoutException)
            {
                _logger?.Warn($"[{_tag}] {command} 失败（{ex.Message}），等待 worker 恢复后重试一次", LogCategories.Vision);
                if (!await EnsureStartedAsync(token).ConfigureAwait(false))
                    throw new InvalidOperationException($"VisionMaster 实例 {Name} 无法启动，{command} 失败：{ex.Message}", ex);
            }
        }
    }

    private SolutionInfo ToSolutionInfo(SolutionDescription desc, LoadSolutionResult load)
    {
        List<string> seen;
        lock (_cameraLock) seen = _seenCameras.ToList();
        return new SolutionInfo
        {
            SolutionPath = string.IsNullOrEmpty(desc.SolutionPath) ? SolutionPath : desc.SolutionPath,
            LoadMs = load.LoadMs,
            ModuleLoadWarnings = load.ModuleLoadWarnings,
            CameraSerials = desc.CameraSerials.Concat(load.CameraSerials).Concat(seen)
                .Where(s => !string.IsNullOrWhiteSpace(s)).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Procedures = desc.Procedures.Select(p => new ProcedureInfo
            {
                Name = p.Name,
                ImageSources = p.ImageSources.Select(s => new ImageSourceInfo
                {
                    ModuleName = s.ModuleName,
                    Mode = s.Mode switch
                    {
                        ImageSourceModes.Sdk => ImageSourceMode.Sdk,
                        ImageSourceModes.LocalImage => ImageSourceMode.LocalImage,
                        ImageSourceModes.Camera => ImageSourceMode.Camera,
                        _ => ImageSourceMode.Unknown,
                    },
                }).ToList(),
            }).ToList(),
        };
    }

    // ── IVisionService 其余成员 ────────────────────────────────────────────

    /// <inheritdoc/>
    /// <remarks>方案里的流程名（方案未加载时为空）。</remarks>
    public IReadOnlyList<string> GetAvailableProcedures()
        => Solution?.Procedures.Select(p => p.Name).ToList() ?? (IReadOnlyList<string>)Array.Empty<string>();

    /// <inheritdoc/>
    /// <remarks>VisionMaster 的流程随方案一起加载，这里只返回经 <see cref="LoadProcedureAsync"/> 登记过的名字。</remarks>
    public IReadOnlyList<string> GetLoadedProcedures()
    {
        lock (_procLock) return _registeredProcedures.ToList();
    }

    /// <inheritdoc/>
    /// <remarks>只做登记（流程随方案一起加载）；方案已加载且没有该流程时返回 false。</remarks>
    public Task<bool> LoadProcedureAsync(string procedureName, CancellationToken cancellationToken = default)
    {
        var solution = Solution;
        if (solution != null && !IsSimulated && solution.FindProcedure(procedureName) == null)
            return Task.FromResult(false);
        lock (_procLock)
        {
            if (!_registeredProcedures.Contains(procedureName)) _registeredProcedures.Add(procedureName);
        }
        return Task.FromResult(true);
    }

    /// <inheritdoc/>
    public Task UnloadProcedureAsync(string procedureName, CancellationToken cancellationToken = default)
    {
        lock (_procLock) _registeredProcedures.Remove(procedureName);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>VisionMaster 的流程在方案里编排，不支持框架的 JSON 管线。</remarks>
    public Task<IVisionResult> ExecutePipelineAsync(VisionPipelineDefinition pipeline, Dictionary<string, object?>? externalInputs = null,
        CancellationToken cancellationToken = default)
        => throw new NotSupportedException("VisionMaster 的流程在方案里编排，不支持 ExecutePipelineAsync；请用 ExecuteAsync / RunAsync 执行方案里的流程。");

    // ── 应用新配置（VisionMaster 页「保存」） ──────────────────────────────

    /// <summary>
    /// 就地换成新配置：等正在进行的启动结束 → 按规矩关闭 worker → 换配置 → 清报警 →
    /// 仿真直接就绪；非仿真且 <c>PreloadOnStartup</c> 时后台重新加载，否则停在"未启动"等 <see cref="EnsureStartedAsync"/>。
    /// 实例对象、<see cref="Name"/>、ResourceId 不变。
    /// </summary>
    internal async Task ApplySettingsAsync(VisionMasterInstanceSettings next)
    {
        if (_disposed) return;
        Task<bool>? pending;
        lock (_sync) pending = _startTask;
        if (pending != null)
        {
            try { await pending.ConfigureAwait(false); } catch { /* 旧配置的启动结果无关紧要 */ }
        }

        await StopHealthMonitorAsync().ConfigureAwait(false);
        WorkerClient? client;
        lock (_sync)
        {
            client = _client;
            _client = null;
            _workerInfo = null;
            _startTask = null;
        }
        if (client != null)
        {
            client.EventReceived -= OnWorkerEvent;
            client.Disconnected -= OnWorkerDisconnected;
            client.RequestTimedOut -= OnWorkerRequestTimedOut;
            await client.ShutdownAsync(ShutdownWait).ConfigureAwait(false);
            client.Dispose();
        }

        lock (_sync)
        {
            _settings = next;
            SolutionPath = VisionMasterSettingsStore.ResolveSolutionPath(next.SolutionPath);
            _solution = next.IsSimulated ? BuildSimulatedSolution() : null;
            _cameraCheckedWithHardware = false;
        }
        lock (_cameraLock)
        {
            _offlineCameras.Clear();
            _seenCameras.Clear();
        }
        ClearAlarmAutomatically();
        SetState(next.IsSimulated ? VisionMasterInstanceState.Ready : VisionMasterInstanceState.Stopped);
        _logger?.Info($"[{_tag}] 已应用新配置：{(next.IsSimulated ? "仿真" : SolutionPath)}", LogCategories.Vision);

        if (!next.IsSimulated && next.PreloadOnStartup) StartPreload();
    }

    // ── 关闭 ────────────────────────────────────────────────────────────────

    /// <summary>按规矩关闭 worker（先释放 VisionMaster 方案）。</summary>
    internal async Task ShutdownAsync()
    {
        _disposed = true;
        await StopHealthMonitorAsync().ConfigureAwait(false);
        WorkerClient? client;
        lock (_sync)
        {
            client = _client;
            _client = null;
            _state = VisionMasterInstanceState.Stopped;
        }
        if (client == null) return;
        client.EventReceived -= OnWorkerEvent;
        client.Disconnected -= OnWorkerDisconnected;
        client.RequestTimedOut -= OnWorkerRequestTimedOut;
        await client.ShutdownAsync(ShutdownWait).ConfigureAwait(false);
        client.Dispose();
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _disposed = true;
            ReplaceClient(null, "释放");
        }
        base.Dispose(disposing);
    }
}
