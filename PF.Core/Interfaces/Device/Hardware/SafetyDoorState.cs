namespace PF.Core.Interfaces.Device.Hardware
{
    /// <summary>
    /// 安全门状态快照（只读）。
    /// </summary>
    /// <remarks>
    /// 构造
    /// </remarks>
    /// <param name="name"></param>
    /// <param name="isEnabled"></param>
    /// <param name="isMuted">实际生效的屏蔽（参数屏蔽或屏蔽输入源任一生效）。</param>
    /// <param name="signalValue"></param>
    /// <param name="isActive"></param>
    /// <param name="isLocked"></param>
    /// <param name="muteSource">屏蔽来源；省略时按 isMuted 推断为 Param（兼容旧调用）。</param>
    /// <param name="bypassInputName">绑定的屏蔽输入源名称，未绑定为 null。</param>
    public sealed class SafetyDoorState(string name, bool isEnabled, bool isMuted,
        bool? signalValue, bool? isActive, bool? isLocked = null,
        SafetyDoorMuteSource? muteSource = null, string? bypassInputName = null)
    {

        /// <summary>可读名称，如"电磁门锁1_2信号"。</summary>
        public string Name { get; } = name;

        /// <summary>是否启用（运行时业务控制）。</summary>
        public bool IsEnabled { get; } = isEnabled;

        /// <summary>
        /// 是否屏蔽（实际生效值）：屏蔽参数（持久化到数据库）或屏蔽输入源（安全钥匙等）任一生效即为 true。
        /// 来源见 <see cref="MuteSource"/>。
        /// </summary>
        public bool IsMuted { get; } = isMuted;

        /// <summary>屏蔽来源（可组合），未屏蔽为 None。</summary>
        public SafetyDoorMuteSource MuteSource { get; } =
            muteSource ?? (isMuted ? SafetyDoorMuteSource.Param : SafetyDoorMuteSource.None);

        /// <summary>该门绑定的屏蔽输入源名称（<see cref="IHardwareInputConfig.BypassInputName"/>），未绑定为 null。</summary>
        public string? BypassInputName { get; } = bypassInputName;

        /// <summary>当前 IO 信号原始值，null 表示无法读取。</summary>
        public bool? SignalValue { get; } = signalValue;

        /// <summary>
        /// 当前是否处于激活态（信号值 == NormallyOpen）。
        /// null 表示无法判定（SignalValue 为 null）。
        /// </summary>
        public bool? IsActive { get; } = isActive;

        /// <summary>
        /// 门锁当前是否处于上锁态（按输出回读值与有效电平判定，多把锁时全部上锁才为 true）。
        /// null 表示该门未配置门锁输出，或输出无法回读。
        /// </summary>
        public bool? IsLocked { get; } = isLocked;

        /// <summary>
        /// 屏蔽方式文字："参数" / 屏蔽源名称 / "参数+屏蔽源名称"；未屏蔽为空串。
        /// </summary>
        public string MuteSourceText => MuteSource switch
        {
            SafetyDoorMuteSource.Param => "参数",
            SafetyDoorMuteSource.Bypass => BypassInputName ?? "屏蔽输入",
            SafetyDoorMuteSource.Param | SafetyDoorMuteSource.Bypass => $"参数+{BypassInputName ?? "屏蔽输入"}",
            _ => string.Empty
        };

    }
}
