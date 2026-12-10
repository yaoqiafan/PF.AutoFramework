using PF.Core.Constants;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Logging;
using PF.Vision.VisionMaster.Settings;

namespace PF.Vision.VisionMaster;

/// <summary>
/// VisionMaster 管理服务：按配置文件创建方案实例，程序退出时让 worker 按规矩关闭。设计见 DOC/VisionMaster集成设计稿.md §5.3。
/// </summary>
public sealed class VisionMasterManager : IVisionMasterManager, IDisposable
{
    private readonly ILogService? _log;
    private readonly List<VisionMasterInstance> _instances = new();
    private readonly Dictionary<string, string> _rejected = new(StringComparer.Ordinal);
    private int _shutdown;

    /// <summary>读取配置并创建实例（不启动 worker；预加载由 <see cref="StartPreload"/> 触发）。</summary>
    /// <param name="log">日志服务</param>
    /// <param name="hardware">硬件管理服务（相机归属检查用，可为 null）</param>
    /// <param name="defaults">配置文件不存在时的默认配置（同时写出一份文件）</param>
    public VisionMasterManager(ILogService? log, IHardwareManagerService? hardware, Func<VisionMasterSettings>? defaults = null)
    {
        _log = log;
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
                string reason = $"整机只能运行一个 VisionMaster worker，已有非仿真实例「{realInstance.Name}」，实例「{s.Name}」未创建。" +
                                "请把流程合并到同一个方案里，或把它改为仿真";
                _rejected[s.Name] = reason;
                _log?.Error("[VisionMaster] " + reason, LogCategories.Vision);
                continue;
            }

            var instance = new VisionMasterInstance(s, log, hardware);
            _instances.Add(instance);
            if (!s.IsSimulated) realInstance = instance;
            _log?.Info($"[VisionMaster] 实例「{s.Name}」：{(s.IsSimulated ? "仿真" : instance.SolutionPath)}", LogCategories.Vision);
        }

        AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
    }

    /// <inheritdoc/>
    public IReadOnlyList<IVisionMasterService> Instances => _instances;

    /// <inheritdoc/>
    public string SettingsFilePath => VisionMasterSettingsStore.FilePath;

    /// <inheritdoc/>
    public IVisionMasterService Get(string name)
    {
        if (TryGet(name, out var instance)) return instance;
        if (_rejected.TryGetValue(name, out var reason))
            throw new KeyNotFoundException(reason);
        throw new KeyNotFoundException(
            $"未配置 VisionMaster 实例「{name}」（现有：{string.Join("、", _instances.Select(i => i.Name))}），配置文件 {SettingsFilePath}");
    }

    /// <inheritdoc/>
    public bool TryGet(string name, out IVisionMasterService instance)
    {
        instance = _instances.FirstOrDefault(i => string.Equals(i.Name, name, StringComparison.Ordinal))!;
        return instance != null;
    }

    /// <summary>后台预加载配置了 <c>PreloadOnStartup</c> 的实例（不等待）。</summary>
    public void StartPreload()
    {
        foreach (var i in _instances.Where(i => i.PreloadOnStartup && !i.IsSimulated))
            i.StartPreload();
    }

    /// <inheritdoc/>
    public async Task ShutdownAsync()
    {
        if (Interlocked.Exchange(ref _shutdown, 1) == 1) return;
        AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
        foreach (var i in _instances)
        {
            try { await i.ShutdownAsync().ConfigureAwait(false); }
            catch (Exception ex) { _log?.Warn($"[VisionMaster] 关闭实例「{i.Name}」异常：{ex.Message}", LogCategories.Vision); }
        }
    }

    private void OnProcessExit(object? sender, EventArgs e)
    {
        // 退出时让 worker 先释放 VmSolution 再退出；每个实例最多等 5 秒。worker 也会监视主程序进程号兜底退出
        try { ShutdownAsync().Wait(TimeSpan.FromSeconds(6 * Math.Max(1, _instances.Count))); }
        catch { /* 退出阶段不抛 */ }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        try { ShutdownAsync().Wait(TimeSpan.FromSeconds(6 * Math.Max(1, _instances.Count))); }
        catch { }
        foreach (var i in _instances) i.Dispose();
    }
}
