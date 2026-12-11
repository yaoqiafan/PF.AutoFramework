using System.Text.Json;
using PF.Core.Constants;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Logging;
using PF.Vision.VisionMaster.Settings;

namespace PF.Vision.VisionMaster;

/// <summary>
/// VisionMaster 管理服务：按配置文件创建方案实例，程序退出时让 worker 按规矩关闭。设计见 DOC/VisionMaster集成设计稿.md §5.3。
/// 页面改配置后经 <see cref="ApplySettingsAsync"/> 立即生效（DOC/调试观察页设计稿.md §6.1）。
/// </summary>
public sealed class VisionMasterManager : IVisionMasterManager, IDisposable
{
    private static readonly JsonSerializerOptions CompareJson = new() { WriteIndented = false };

    private readonly ILogService? _log;
    private readonly IHardwareManagerService? _hardware;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private List<VisionMasterInstance> _instances = new();
    private Dictionary<string, string> _rejected = new(StringComparer.Ordinal);
    private int _shutdown;

    /// <summary>读取配置并创建实例（不启动 worker；预加载由 <see cref="StartPreload"/> 触发）。</summary>
    /// <param name="log">日志服务</param>
    /// <param name="hardware">硬件管理服务（相机归属检查用，可为 null）</param>
    /// <param name="defaults">配置文件不存在时的默认配置（同时写出一份文件）</param>
    public VisionMasterManager(ILogService? log, IHardwareManagerService? hardware, Func<VisionMasterSettings>? defaults = null)
    {
        _log = log;
        _hardware = hardware;
        var settings = VisionMasterSettingsStore.Load(log, defaults);

        VisionMasterInstance? realInstance = null;
        foreach (var s in settings.Instances)
        {
            if (string.IsNullOrWhiteSpace(s.Name))
            {
                _log?.Error("[VisionMaster] 配置里有未命名的实例，已忽略", LogCategories.Vision);
                continue;
            }
            if (_instances.Any(i => i.Name == s.Name) || _rejected.ContainsKey(s.Name))
            {
                _log?.Error($"[VisionMaster] 实例名「{s.Name}」重复，已忽略后一个", LogCategories.Vision);
                continue;
            }
            // 整机只能运行一个 worker（VisionMaster SDK 限制，现场实测）
            if (!s.IsSimulated && realInstance != null)
            {
                string reason = SingleWorkerMessage(realInstance.Name, s.Name);
                _rejected[s.Name] = reason;
                _log?.Error("[VisionMaster] " + reason, LogCategories.Vision);
                continue;
            }

            var instance = new VisionMasterInstance(Clone(s), log, hardware);
            _instances.Add(instance);
            if (!s.IsSimulated) realInstance = instance;
            _log?.Info($"[VisionMaster] 实例「{s.Name}」：{(s.IsSimulated ? "仿真" : instance.SolutionPath)}", LogCategories.Vision);
        }

        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    /// <inheritdoc/>
    public IReadOnlyList<IVisionMasterService> Instances { get { lock (_lock) return _instances.ToList(); } }

    /// <inheritdoc/>
    public string SettingsFilePath => VisionMasterSettingsStore.FilePath;

    /// <inheritdoc/>
    public event EventHandler? InstancesChanged;

    /// <inheritdoc/>
    public IVisionMasterService Get(string name)
    {
        if (TryGet(name, out var instance)) return instance;
        string? reason;
        lock (_lock) _rejected.TryGetValue(name, out reason);
        if (reason != null) throw new KeyNotFoundException(reason);
        throw new KeyNotFoundException(
            $"未配置 VisionMaster 实例「{name}」（现有：{string.Join("、", Instances.Select(i => i.Name))}），配置文件 {SettingsFilePath}");
    }

    /// <inheritdoc/>
    public bool TryGet(string name, out IVisionMasterService instance)
    {
        lock (_lock) instance = _instances.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.Ordinal))!;
        return instance != null;
    }

    /// <summary>后台预加载配置了 <c>PreloadOnStartup</c> 的实例（不等待）。</summary>
    public void StartPreload()
    {
        List<VisionMasterInstance> list;
        lock (_lock) list = _instances.ToList();
        foreach (var i in list.Where(i => i.PreloadOnStartup && !i.IsSimulated))
            i.StartPreload();
    }

    /// <inheritdoc/>
    public VisionMasterSettings LoadSettings() => VisionMasterSettingsStore.Load(_log);

    /// <inheritdoc/>
    public async Task<VisionMasterApplyResult> ApplySettingsAsync(VisionMasterSettings settings, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (Volatile.Read(ref _shutdown) == 1) return VisionMasterApplyResult.Fail("程序正在退出");

        // ── 校验（不通过时配置文件不写、实例不动）──
        var list = settings.Instances ?? new List<VisionMasterInstanceSettings>();
        if (list.Any(s => string.IsNullOrWhiteSpace(s.Name)))
            return VisionMasterApplyResult.Fail("有实例没填名称");
        var dup = list.GroupBy(s => s.Name.Trim(), StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (dup != null) return VisionMasterApplyResult.Fail($"实例名「{dup.Key}」重复");
        var real = list.Where(s => !s.IsSimulated).ToList();
        if (real.Count > 1)
            return VisionMasterApplyResult.Fail(SingleWorkerMessage(real[0].Name, real[1].Name));
        if (real.Count == 1 && string.IsNullOrWhiteSpace(real[0].SolutionPath))
            return VisionMasterApplyResult.Fail($"非仿真实例「{real[0].Name}」没填方案路径");

        await _applyGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            VisionMasterSettingsStore.Save(settings);

            List<VisionMasterInstance> current;
            lock (_lock) current = _instances.ToList();
            var created = new List<string>();
            var restarted = new List<string>();
            var removed = new List<string>();

            // 先关掉删除的（非仿真实例可能正占着唯一的 worker），再改、再建
            foreach (var old in current.Where(i => list.All(s => s.Name != i.Name)).ToList())
            {
                try { await old.ShutdownAsync().ConfigureAwait(false); }
                catch (Exception ex) { _log?.Warn($"[VisionMaster] 关闭实例「{old.Name}」异常：{ex.Message}", LogCategories.Vision); }
                old.Dispose();
                removed.Add(old.Name);
            }

            var next = new List<VisionMasterInstance>();
            // 由"非仿真改仿真"的实例先应用，释放 worker 后再让别的实例变成非仿真
            var ordered = list.OrderBy(s => s.IsSimulated ? 0 : 1).ToList();
            var applied = new Dictionary<string, VisionMasterInstance>(StringComparer.Ordinal);
            foreach (var s in ordered)
            {
                var existing = current.FirstOrDefault(i => i.Name == s.Name && !removed.Contains(i.Name));
                if (existing == null)
                {
                    var instance = new VisionMasterInstance(Clone(s), _log, _hardware);
                    applied[s.Name] = instance;
                    created.Add(s.Name);
                    if (!s.IsSimulated && s.PreloadOnStartup) instance.StartPreload();
                    continue;
                }
                applied[s.Name] = existing;
                if (Same(existing.Settings, s)) continue;
                await existing.ApplySettingsAsync(Clone(s)).ConfigureAwait(false);
                restarted.Add(s.Name);
            }
            foreach (var s in list) next.Add(applied[s.Name]);   // 保持配置里的顺序

            lock (_lock)
            {
                _instances = next;
                _rejected = new Dictionary<string, string>(StringComparer.Ordinal);
            }

            var msg = $"已应用：新增 {Names(created)}，重启 {Names(restarted)}，删除 {Names(removed)}";
            _log?.Info("[VisionMaster] " + msg, LogCategories.Vision);
            try { InstancesChanged?.Invoke(this, EventArgs.Empty); }
            catch (Exception ex) { _log?.Error($"[VisionMaster] InstancesChanged 订阅者异常：{ex.Message}", LogCategories.Vision); }
            return new VisionMasterApplyResult { Success = true, Message = msg, Created = created, Restarted = restarted, Removed = removed };
        }
        catch (Exception ex)
        {
            _log?.Error($"[VisionMaster] 应用配置异常：{ex}", LogCategories.Vision);
            return VisionMasterApplyResult.Fail("应用配置异常：" + ex.Message);
        }
        finally
        {
            _applyGate.Release();
        }

        static string Names(List<string> n) => n.Count == 0 ? "无" : string.Join("、", n);
    }

    /// <inheritdoc/>
    public async Task ShutdownAsync()
    {
        if (Interlocked.Exchange(ref _shutdown, 1) == 1) return;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        List<VisionMasterInstance> list;
        lock (_lock) list = _instances.ToList();
        foreach (var i in list)
        {
            try { await i.ShutdownAsync().ConfigureAwait(false); }
            catch (Exception ex) { _log?.Warn($"[VisionMaster] 关闭实例「{i.Name}」异常：{ex.Message}", LogCategories.Vision); }
        }
    }

    private static string SingleWorkerMessage(string first, string second)
        => $"整机只能运行一个 VisionMaster worker，已有非仿真实例「{first}」，实例「{second}」不能也是非仿真。请把流程合并到同一个方案里，或把它改为仿真";

    private static VisionMasterInstanceSettings Clone(VisionMasterInstanceSettings s)
        => JsonSerializer.Deserialize<VisionMasterInstanceSettings>(JsonSerializer.Serialize(s, CompareJson), CompareJson)!;

    private static bool Same(VisionMasterInstanceSettings a, VisionMasterInstanceSettings b)
        => JsonSerializer.Serialize(a, CompareJson) == JsonSerializer.Serialize(b, CompareJson);

    private int InstanceCount { get { lock (_lock) return _instances.Count; } }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        // 退出时让 worker 先释放 VmSolution 再退出；每个实例最多等 5 秒。worker 也会监视主程序进程号兜底退出
        try { ShutdownAsync().Wait(TimeSpan.FromSeconds(6 * Math.Max(1, InstanceCount))); }
        catch { /* 退出阶段不抛 */ }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        try { ShutdownAsync().Wait(TimeSpan.FromSeconds(6 * Math.Max(1, InstanceCount))); }
        catch { }
        List<VisionMasterInstance> list;
        lock (_lock) list = _instances.ToList();
        foreach (var i in list) i.Dispose();
    }
}

/// <summary><see cref="IVisionMasterManager.ApplySettingsAsync"/> 的结果。</summary>
public sealed class VisionMasterApplyResult
{
    /// <summary>是否成功。失败时配置文件未写、实例未动。</summary>
    public bool Success { get; init; }

    /// <summary>说明（失败原因，或"新增 / 重启 / 删除了哪些"）。</summary>
    public string Message { get; init; } = "";

    /// <summary>新增的实例名。</summary>
    public IReadOnlyList<string> Created { get; init; } = Array.Empty<string>();

    /// <summary>配置有变化、已就地重启的实例名。</summary>
    public IReadOnlyList<string> Restarted { get; init; } = Array.Empty<string>();

    /// <summary>已关闭并移除的实例名。</summary>
    public IReadOnlyList<string> Removed { get; init; } = Array.Empty<string>();

    internal static VisionMasterApplyResult Fail(string message) => new() { Success = false, Message = message };
}
