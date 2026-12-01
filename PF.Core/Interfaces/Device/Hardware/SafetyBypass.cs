using System;
using System.Collections.Generic;

namespace PF.Core.Interfaces.Device.Hardware
{
    /// <summary>
    /// 安全门屏蔽输入源（如安全钥匙开关）：一个输入点可同时屏蔽多扇安全门，
    /// 门通过 <see cref="IHardwareInputConfig.BypassInputName"/> 按 <see cref="Name"/> 引用。
    /// </summary>
    /// <remarks>
    /// 与参数屏蔽（<see cref="IHardwareInputConfig.MuteParamKey"/>）为"或"关系：任一生效即屏蔽。
    /// 状态变化立即生效（运行中同样生效）。进入屏蔽需信号连续稳定 <see cref="DebounceMs"/>，
    /// 退出屏蔽（恢复检测）立即生效；信号读取失败 / 板卡不可用 / 仿真 IO 一律按未屏蔽处理。
    /// <para>
    /// 常闭生效（<see cref="ActiveWhenOn"/> = false）时断线即等于屏蔽，所有绑定的门失去保护，
    /// 框架允许但启动时记 Warn，优先使用常开生效。
    /// </para>
    /// </remarks>
    /// <param name="name">屏蔽源名称（唯一），用于门引用、日志与界面显示，如"安全钥匙1"。</param>
    /// <param name="port">输入端口号，位于 <see cref="IPanelIoConfig.IoDeviceId"/> 同一张 IO 卡。</param>
    /// <param name="activeWhenOn">生效方式：true = 常开生效（信号 ON 时屏蔽，默认）；false = 常闭生效（信号 OFF 时屏蔽）。</param>
    /// <param name="debounceMs">进入屏蔽前信号须稳定的时间（毫秒），默认 50。</param>
    public sealed class SafetyBypassInputConfig(string name, int port, bool activeWhenOn = true, int debounceMs = 50)
    {
        /// <summary>屏蔽源名称（唯一）。</summary>
        public string Name { get; } = name;

        /// <summary>输入端口号。</summary>
        public int Port { get; } = port;

        /// <summary>生效方式：true = 常开生效（信号 ON 时屏蔽）；false = 常闭生效（信号 OFF 时屏蔽）。</summary>
        public bool ActiveWhenOn { get; } = activeWhenOn;

        /// <summary>进入屏蔽前信号须稳定的时间（毫秒）。</summary>
        public int DebounceMs { get; } = debounceMs;
    }

    /// <summary>
    /// 安全门屏蔽来源（可组合）。
    /// </summary>
    [Flags]
    public enum SafetyDoorMuteSource
    {
        /// <summary>未屏蔽。</summary>
        None = 0,
        /// <summary>屏蔽参数（MuteParamKey）。</summary>
        Param = 1,
        /// <summary>屏蔽输入源（安全钥匙等，见 <see cref="SafetyBypassInputConfig"/>）。</summary>
        Bypass = 2
    }

    /// <summary>
    /// 安全门屏蔽输入源状态快照（只读）。
    /// </summary>
    /// <param name="name">屏蔽源名称。</param>
    /// <param name="deviceId">所在 IO 板卡 DeviceId。</param>
    /// <param name="port">输入端口号。</param>
    /// <param name="activeWhenOn">生效方式：true = 常开生效，false = 常闭生效。</param>
    /// <param name="signalValue">当前原始信号，null = 读取失败 / 板卡不可用。</param>
    /// <param name="isBypassing">当前是否处于屏蔽，null = 无法判定（按未屏蔽处理）。</param>
    /// <param name="doorNames">绑定到该屏蔽源的安全门名称。</param>
    public sealed class SafetyBypassState(string name, string deviceId, int port, bool activeWhenOn,
        bool? signalValue, bool? isBypassing, IReadOnlyList<string> doorNames)
    {
        /// <summary>屏蔽源名称。</summary>
        public string Name { get; } = name;

        /// <summary>所在 IO 板卡 DeviceId。</summary>
        public string DeviceId { get; } = deviceId;

        /// <summary>输入端口号。</summary>
        public int Port { get; } = port;

        /// <summary>生效方式：true = 常开生效（信号 ON 时屏蔽），false = 常闭生效（信号 OFF 时屏蔽）。</summary>
        public bool ActiveWhenOn { get; } = activeWhenOn;

        /// <summary>当前原始信号，null = 读取失败 / 板卡不可用。</summary>
        public bool? SignalValue { get; } = signalValue;

        /// <summary>
        /// 当前是否处于屏蔽（已过防抖、实际生效的结论）。null = 无法判定（读取失败 / 板卡不可用 / 仿真 IO），按未屏蔽处理。
        /// </summary>
        public bool? IsBypassing { get; } = isBypassing;

        /// <summary>绑定到该屏蔽源的安全门名称。</summary>
        public IReadOnlyList<string> DoorNames { get; } = doorNames;

        /// <summary>生效方式文字："常开生效" / "常闭生效"。</summary>
        public string ActiveModeText => ActiveWhenOn ? "常开生效" : "常闭生效";
    }
}
