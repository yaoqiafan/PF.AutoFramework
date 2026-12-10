namespace PF.Core.Interfaces.Device.Hardware.IO.Basic
{
    /// <summary>
    /// 项目的 IO 联动规则与仿真默认值配置。
    /// <para>通常由 VS 扩展 ConfigGen 从 Config.xlsx「IO点位」表（仿真默认 / 联动输出 / 联动延时(ms) 三列）生成
    /// <c>CostParam\IoSignalConfig.cs</c>，在 App 里 <c>RegisterSingleton&lt;IIOSignalConfig, IoSignalConfig&gt;()</c> 注册；
    /// 框架在加载硬件之前调用一次 <see cref="Configure"/>。没注册就没有规则，行为与旧版一致。</para>
    /// </summary>
    public interface IIOSignalConfig
    {
        /// <summary>注册联动规则与仿真默认值。</summary>
        void Configure(IIOSignalBuilder io);
    }

    /// <summary>IO 联动规则构建器。</summary>
    public interface IIOSignalBuilder
    {
        /// <summary>选定一个 IO 设备（硬件配置的 DeviceId）。</summary>
        IIODeviceSignalBuilder Device(string deviceId);
    }

    /// <summary>单个 IO 设备的联动规则构建器。重复注册同一个输入以最后一次为准。</summary>
    public interface IIODeviceSignalBuilder
    {
        /// <summary>
        /// 输入跟随输出：输入 = 输出当前值（<paramref name="invert"/> 时取反），输出变化后经 <paramref name="delayMs"/> 毫秒生效，
        /// 延时内保持变化前的值。仿真下据此模拟气缸到位；真机上只在该输入被设为"按输出推断"时使用。
        /// 双电控气缸：两个到位信号各跟各的阀（前提：程序切换时先关一侧再开另一侧）；单电控：伸出到位跟阀，缩回到位跟阀并取反。
        /// </summary>
        IIODeviceSignalBuilder Follow<TIn, TOut>(TIn input, TOut output, bool invert = false, int delayMs = 200)
            where TIn : Enum where TOut : Enum;

        /// <summary>按端口号注册输入跟随输出，语义同枚举重载。</summary>
        IIODeviceSignalBuilder Follow(int inputPort, int outputPort, bool invert = false, int delayMs = 200);

        /// <summary>仿真默认值，只在仿真模式下生效（对应输出还没写过时也用它）。</summary>
        IIODeviceSignalBuilder SimDefault<TIn>(TIn input, bool value) where TIn : Enum;

        /// <summary>按端口号设置仿真默认值。</summary>
        IIODeviceSignalBuilder SimDefault(int inputPort, bool value);
    }
}
