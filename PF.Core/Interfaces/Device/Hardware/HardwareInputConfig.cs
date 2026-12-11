using System.Collections.Generic;

namespace PF.Core.Interfaces.Device.Hardware
{
    /// <summary>
    /// <see cref="IHardwareInputConfig"/> 的标准实现：单个硬件输入点（按键、急停、安全门）的扫描参数。
    /// 在项目的 <see cref="IPanelIoConfig.MonitoredInputs"/> 里直接 <c>new</c>（ConfigGen 生成的 PanelIoConfig.cs 即如此）。
    /// <para>框架以后给 <see cref="IHardwareInputConfig"/> 加的参数都会同步加到这里的构造函数（可选参数，默认等于旧行为），
    /// 项目不要再自己复制一份实现类，否则新参数配不进去、读到的永远是接口默认值。</para>
    /// </summary>
    public class HardwareInputConfig : IHardwareInputConfig
    {
        /// <inheritdoc/>
        public string InputType { get; }

        /// <inheritdoc/>
        public int Port { get; }

        /// <inheritdoc/>
        public int DebounceMs { get; }

        /// <inheritdoc/>
        public string Name { get; }

        /// <inheritdoc/>
        public InputScanGroup ScanGroup { get; }

        /// <inheritdoc/>
        public bool IsMuted { get; set; }

        /// <inheritdoc/>
        public bool NormallyOpen { get; }

        /// <inheritdoc/>
        public string? MuteParamKey { get; }

        /// <inheritdoc/>
        public IReadOnlyList<int>? LockOutputPorts { get; }

        /// <inheritdoc/>
        public bool LockOutputActiveHigh { get; }

        /// <inheritdoc/>
        public bool SignalValidOnlyWhenLocked { get; }

        /// <inheritdoc/>
        public int LockSettleMs { get; }

        /// <inheritdoc/>
        public string? BypassInputName { get; }

        /// <summary>创建一个输入点配置。</summary>
        /// <param name="inputType">输入类型，<c>HardwareInputType</c> 常量或项目自定义字符串。</param>
        /// <param name="port">IO 卡输入端口号。</param>
        /// <param name="debounceMs">防抖时间（毫秒），Safety 组必须为 0。</param>
        /// <param name="name">点位名称（日志、安全门引用都用它）。</param>
        /// <param name="scanGroup">扫描分组。</param>
        /// <param name="normallyOpen">接线方式：false = 常闭 NC（默认），true = 常开 NO。</param>
        /// <param name="muteParamKey">运行时屏蔽参数键名，null = 不支持参数屏蔽。</param>
        /// <param name="lockOutputPorts">门锁输出端口，null = 无门锁（仅 Safety 组）。</param>
        /// <param name="lockOutputActiveHigh">门锁输出有效电平：true = 输出 ON 为上锁。</param>
        /// <param name="signalValidOnlyWhenLocked">锁定监控型安全开关：信号仅上锁后有效，须同时配门锁输出。</param>
        /// <param name="lockSettleMs">上锁后信号稳定时间（毫秒），0 = 框架默认 500ms。</param>
        /// <param name="bypassInputName">绑定的屏蔽输入源名称（<see cref="SafetyBypassInputConfig.Name"/>），null = 不绑定。</param>
        public HardwareInputConfig(
            string inputType,
            int port,
            int debounceMs,
            string name,
            InputScanGroup scanGroup,
            bool normallyOpen = false,
            string? muteParamKey = null,
            IReadOnlyList<int>? lockOutputPorts = null,
            bool lockOutputActiveHigh = true,
            bool signalValidOnlyWhenLocked = false,
            int lockSettleMs = 0,
            string? bypassInputName = null)
        {
            InputType = inputType;
            Port = port;
            DebounceMs = debounceMs;
            Name = name;
            ScanGroup = scanGroup;
            NormallyOpen = normallyOpen;
            MuteParamKey = muteParamKey;
            LockOutputPorts = lockOutputPorts;
            LockOutputActiveHigh = lockOutputActiveHigh;
            SignalValidOnlyWhenLocked = signalValidOnlyWhenLocked;
            LockSettleMs = lockSettleMs;
            BypassInputName = bypassInputName;
        }

        /// <inheritdoc/>
        public override string ToString() => $"{Name}（{InputType}，端口 {Port}，{ScanGroup}）";
    }
}
