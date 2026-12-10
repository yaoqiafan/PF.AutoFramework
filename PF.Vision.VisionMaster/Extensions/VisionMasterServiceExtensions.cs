using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Logging;
using PF.Vision.VisionMaster.Settings;
using Prism.Ioc;

namespace PF.Vision.VisionMaster.Extensions;

/// <summary>VisionMaster 服务 DI 注册扩展。</summary>
public static class VisionMasterServiceExtensions
{
    /// <summary>
    /// 注册 <see cref="IVisionMasterManager"/>（单例），并在后台预加载方案。在 App 的 <c>RegisterVisionServices</c> 里调用：
    /// <code>
    /// containerRegistry.AddVisionMaster(() => new VisionMasterSettings
    /// {
    ///     Instances = { new VisionMasterInstanceSettings { Name = "主方案", SolutionPath = "主方案.sol", IsSimulated = true } }
    /// });
    /// </code>
    /// 配置文件 <c>{配置目录}\VisionMaster\VisionMasterSettings.json</c> 存在时以文件为准，<paramref name="defaults"/> 只在文件不存在时用来生成文件。
    /// <para>注册不等于报警：实例出故障时要进报警列表，必须在用到它的模组里 <c>RegisterResource(instance)</c>，
    /// 或者在 <c>IMonitoredResourceRegistry</c> 全局登记（两者选一）。</para>
    /// </summary>
    /// <param name="containerRegistry">Prism 容器注册器</param>
    /// <param name="defaults">配置文件不存在时的默认配置</param>
    /// <param name="preload">是否立即在后台预加载（默认 true；实例自己的 PreloadOnStartup 为 false 时仍不加载）</param>
    public static IContainerRegistry AddVisionMaster(this IContainerRegistry containerRegistry,
        Func<VisionMasterSettings>? defaults = null, bool preload = true)
    {
        // 先解析日志与硬件管理服务（RegisterVisionServices 在 RegisterTypes 末尾调用，二者此时已注册），
        // 立即创建管理服务以便尽早开始加载方案——方案加载常常要几十秒到几分钟，等到工站初始化才开始就太晚了
        // （Prism 的容器扩展同时实现 IContainerRegistry 与 IContainerProvider；不是的话退回首次解析时创建）
        if (containerRegistry is not IContainerProvider provider)
        {
            containerRegistry.RegisterSingleton<IVisionMasterManager>(cp =>
            {
                var m = new VisionMasterManager(TryResolve<ILogService>(cp), TryResolve<IHardwareManagerService>(cp), defaults);
                if (preload) m.StartPreload();
                return m;
            });
            return containerRegistry;
        }

        var manager = new VisionMasterManager(TryResolve<ILogService>(provider), TryResolve<IHardwareManagerService>(provider), defaults);
        containerRegistry.RegisterInstance<IVisionMasterManager>(manager);
        if (preload) manager.StartPreload();
        return containerRegistry;

        T? TryResolve<T>(IContainerProvider cp) where T : class
            => containerRegistry.IsRegistered<T>() ? cp.Resolve<T>() : null;
    }
}
