using PF.Core.Models;

namespace PF.Core.Interfaces.Device.Hardware.IO.Basic
{
    /// <summary>单个数字量输入的覆盖（屏蔽）方式。</summary>
    public enum InputOverrideMode
    {
        /// <summary>正常：真机读硬件，仿真读仿真镜像。</summary>
        None = 0,

        /// <summary>强制亮：恒读到 true。</summary>
        ForceOn = 1,

        /// <summary>强制灭：恒读到 false。</summary>
        ForceOff = 2,

        /// <summary>按输出推断：用该输入的联动规则（跟随哪个输出）推断，代替坏掉的到位传感器。</summary>
        FollowOutput = 3
    }

    /// <summary>一条生效中的输入覆盖记录（持久化，重启后保留）。</summary>
    public sealed class InputOverrideEntry
    {
        /// <summary>IO 设备 ID（硬件配置的 DeviceId）。</summary>
        public string DeviceId { get; set; } = string.Empty;

        /// <summary>输入端口号（板卡物理索引）。</summary>
        public int Port { get; set; }

        /// <summary>端口显示名，只用于界面与日志。</summary>
        public string? PortName { get; set; }

        /// <summary>覆盖方式（不会是 <see cref="InputOverrideMode.None"/>）。</summary>
        public InputOverrideMode Mode { get; set; }

        /// <summary>设置人。</summary>
        public string? SetBy { get; set; }

        /// <summary>设置时间（本地时间）。</summary>
        public DateTime SetAt { get; set; }

        /// <summary>原因（可空）。</summary>
        public string? Reason { get; set; }
    }

    /// <summary>
    /// 数字量 IO 信号覆盖与仿真服务（单例）。
    /// <list type="bullet">
    ///   <item><b>输入屏蔽</b>：单个输入强制亮 / 强制灭 / 按输出推断，真机与仿真都生效，持久化，重启后保留；
    ///   安全门监控配置（<see cref="IPanelIoConfig"/>）里的输入与安全钥匙不允许覆盖。</item>
    ///   <item><b>仿真镜像</b>：仿真模式下输出写入可读回，输入按 手动值 → 联动规则 → 仿真默认值 → false 取值。</item>
    /// </list>
    /// 状态按 DeviceId + 端口号保存在服务里，硬件热重载重建设备后照用。
    /// 只对继承 <c>BaseIODevice</c> 的设备生效；自行实现 <see cref="IIOController"/> 的类不受影响。
    /// <para><b>本接口不做权限判断</b>（供程序内部调用）；界面入口须自行判断权限与机台状态。</para>
    /// </summary>
    public interface IIOSignalOverrideService
    {
        // ── 输入屏蔽 ─────────────────────────────────────────────────────────

        /// <summary>取某个输入当前的覆盖方式。</summary>
        InputOverrideMode GetOverride(string deviceId, int port);

        /// <summary>判断能否把某个输入设成指定覆盖方式；不能时 <paramref name="reason"/> 给出原因。</summary>
        bool CanOverride(string deviceId, int port, InputOverrideMode mode, out string? reason);

        /// <summary>设置覆盖（<see cref="InputOverrideMode.None"/> = 恢复正常），立即持久化并写 Warn 日志。</summary>
        MechResult SetOverride(string deviceId, int port, InputOverrideMode mode, string? user, string? reason = null);

        /// <summary>恢复全部覆盖，返回恢复的条数。</summary>
        int ClearAllOverrides(string? user);

        /// <summary>当前生效的覆盖。</summary>
        IReadOnlyList<InputOverrideEntry> GetActiveOverrides();

        /// <summary>覆盖发生变化（设置、恢复、加载）。可能在任意线程触发。</summary>
        event EventHandler? OverridesChanged;

        /// <summary>该输入是否配置了联动规则（跟随某个输出）。</summary>
        bool HasFollowRule(string deviceId, int port);

        // ── 仿真镜像 ─────────────────────────────────────────────────────────

        /// <summary>仿真下手动设置输入值（IO 调试页点击翻转用）；null = 撤销手动值。不持久化。</summary>
        void SetSimulatedInput(string deviceId, int port, bool? value);

        /// <summary>仿真下该输入是否被手动设置过，返回手动值；没有返回 null。</summary>
        bool? GetSimulatedInputManual(string deviceId, int port);

        // ── 供 IO 设备读写路径调用 ──────────────────────────────────────────

        /// <summary>
        /// 解析输入值。返回 true 表示由本服务决定（覆盖生效，或处于仿真），值在 <paramref name="value"/>；
        /// 返回 false 表示照常读硬件。
        /// </summary>
        /// <param name="deviceId">IO 设备 ID。</param>
        /// <param name="port">输入端口号。</param>
        /// <param name="isSimulated">设备是否处于仿真模式。</param>
        /// <param name="readOutputLatched">真机"按输出推断"且启动后还没写过对应输出时，用它读板卡输出锁存状态。</param>
        /// <param name="value">解析出的值；null 表示读取失败。</param>
        bool TryResolveInput(string deviceId, int port, bool isSimulated, Func<int, bool?> readOutputLatched, out bool? value);

        /// <summary>仿真下等待该输入时是否需要真实轮询（有覆盖、手动值、联动规则或默认值）；否则维持"立即满足"。</summary>
        bool ShouldPollInSimulation(string deviceId, int port);

        /// <summary>输出写入成功后调用（真机与仿真都调），用于联动规则与仿真读回。</summary>
        void OnOutputWritten(string deviceId, int port, bool value);

        /// <summary>仿真下读回输出的写入值；从没写过返回 null。</summary>
        bool? GetSimulatedOutput(string deviceId, int port);
    }

    /// <summary>
    /// 能接入 <see cref="IIOSignalOverrideService"/> 的 IO 设备（<c>BaseIODevice</c> 实现）。
    /// 由服务在设备加入硬件管理时挂上，业务代码不需要调用。
    /// </summary>
    public interface IIOSignalHost
    {
        /// <summary>挂上（或撤下，传 null）信号服务。</summary>
        void AttachSignalService(IIOSignalOverrideService? service);
    }
}
