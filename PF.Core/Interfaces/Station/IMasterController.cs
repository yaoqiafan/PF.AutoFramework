using PF.Core.Enums;
using PF.Core.Events;
using PF.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace PF.Core.Interfaces.Station
{
    /// <summary>
    /// 全局主控调度器接口。
    /// 负责统筹和协调整个机台或生产线上所有子工站的生命周期、状态流转以及运行模式控制。
    /// </summary>
    public interface IMasterController: IDisposable
    {
        /// <summary>
        /// 获取当前主控调度器所处的设备运行状态（如：未初始化、待机、运行中、报警等）。
        /// </summary>
        MachineState CurrentState { get; }

        /// <summary>
        /// 获取当前设备的运行模式（如：正常生产、空跑、维修调试等）。
        /// </summary>
        OperationMode CurrentMode { get; }

        /// <summary>
        /// 当主控调度器的运行状态发生流转/改变时触发的事件。
        /// </summary>
        event EventHandler<MachineState> MasterStateChanged;

        /// <summary>
        /// 指示当前是否因参数变更而需要重新初始化设备。
        /// 当工位屏蔽参数发生变更时置为 true，初始化成功后（进入 Idle）自动清除。
        /// </summary>
        bool IsReinitializationRequired { get; }

        /// <summary>
        /// 当检测到需要重新初始化设备的参数变更时触发。
        /// </summary>
        event EventHandler? ReinitializationRequired;

        /// <summary>
        /// 丰富报警事件，当主控或任一子工站触发真实报警时引发，携带硬件名、运行时消息及错误码等上下文。
        /// </summary>
        event EventHandler<StationAlarmEventArgs> MasterAlarmTriggered;

        /// <summary>
        /// 异步执行全线初始化。
        /// 指挥所有受控子工站执行上电、回原点、连接检测等初始化准备动作。
        /// </summary>
        /// <returns>表示异步初始化操作的任务</returns>
        Task InitializeAllAsync();

        /// <summary>
        /// 异步启动全线设备。
        /// 指挥所有受控子工站进入正式的生产循环流程。
        /// </summary>
        /// <returns>表示异步启动操作的任务</returns>
        Task StartAllAsync();

        /// <summary>
        /// 异步恢复全线运行。
        /// 将处于暂停状态（Paused）的所有子工站唤醒，继续执行未完成的生产动作。
        /// </summary>
        /// <returns>表示异步恢复操作的任务</returns>
        Task ResumeAllAsync();

        /// <summary>
        /// 同步挂起全线设备。
        /// 触发所有子工站的暂停逻辑，安全地挂起当前轴运动或工艺流程（通常不切断伺服使能）。
        /// </summary>
        void PauseAll();

        /// <summary>
        /// 异步停止全线设备。
        /// 打断所有子工站的生产循环，执行机构级物理制动，并等待各工站安全停稳。
        /// </summary>
        /// <returns>表示异步停止操作的任务</returns>
        Task StopAllAsync();

        /// <summary>
        /// 异步复位全线设备。
        /// 用于在报警解除后，指挥各机构执行清错、退刀、回安全位等自恢复动作，使设备重返待机状态。
        /// <para>
        /// 不做报警清除权限检查，供程序内部调用。界面上由用户触发的复位请调用
        /// <see cref="RequestSystemResetAsync"/>（或发布 SystemResetRequestedEvent），否则会绕过权限管控。
        /// </para>
        /// </summary>
        /// <returns>表示异步复位操作的任务</returns>
        Task ResetAllAsync();

        /// <summary>
        /// 设置设备的全局运行模式（通常仅在设备处于 Idle 待机状态时允许切换）。
        /// </summary>
        /// <param name="mode">要设置的目标运行模式</param>
        /// <returns>如果当前状态允许切换且设置成功，返回 true；否则返回 false</returns>
        bool SetMode(OperationMode mode);

        /// <summary>
        /// 注册硬件报警复位请求处理委托。
        /// 宿主（Shell）通过此方法将 Prism 事件总线与主控解耦：
        /// Shell 订阅 HardwareResetRequestedEvent，触发时调用此处注册的委托，
        /// 主控从委托中执行工站级物理复位，从而使 PF.Infrastructure 层无需直接依赖 Prism 框架。
        /// </summary>
        /// <param name="handler">处理硬件复位请求的动作委托</param>
        void RegisterHardwareResetHandler(Action<HardwareResetRequest> handler);

        /// <summary>
        /// 系统全局复位入口：先做报警清除权限检查（当前用户等级 ≥ 活跃报警中最高的清除等级），
        /// 通过后执行 <see cref="ResetAllAsync"/> 清除所有活跃报警并使整个系统恢复至 Idle 待机状态；不通过则直接返回。
        /// 通常由 Shell 界面在收到 <c>SystemResetRequestedEvent</c> 时于后台线程调用，界面复位按钮也应调用此方法。
        /// </summary>
        /// <returns>表示异步系统复位操作的任务</returns>
        Task RequestSystemResetAsync();

        /// <summary>
        /// 清空机台上所有子工站的记忆参数（仅允许在未初始化状态下调用）。
        /// 将每个工站的内存参数重置为默认值，并删除对应的磁盘持久化文件。
        /// </summary>
        /// <exception cref="InvalidOperationException">当设备不处于未初始化状态时抛出。</exception>
        void ClearAllStationMemory();

        /// <summary>
        /// 清空指定名称工站的记忆参数（仅允许在未初始化状态下调用）。
        /// </summary>
        /// <param name="stationName">工站名称，对应 <c>StationBase.StationName</c></param>
        /// <exception cref="InvalidOperationException">当设备不处于未初始化状态时抛出。</exception>
        void ClearStationMemory(string stationName);

        /// <summary>当前占用主控的例程名；未被占用时为 null。见 <see cref="TryAcquireOccupancyAsync"/>。</summary>
        string? OccupiedBy => null;

        /// <summary>占用状态变化时触发（申请成功、释放）。可能在后台线程触发。</summary>
        event EventHandler? OccupancyChanged { add { } remove { } }

        /// <summary>
        /// 申请主控占用（供例程执行器使用，业务代码一般不直接调用）。
        /// <para>
        /// 只能在 Idle / Uninitialized / InitAlarm 下申请，且同一时刻只有一个占用者；判断与登记在主控状态锁内完成。
        /// <paramref name="requiresDoorLock"/> 为 true 时走与启动相同的"先锁后验"，门没关好就拒绝。
        /// </para>
        /// <para>默认实现直接拒绝；<c>BaseMasterController</c> 提供完整实现。</para>
        /// </summary>
        /// <param name="owner">占用者名称（例程名）。</param>
        /// <param name="requiresDoorLock">是否同时取得安全门上锁许可。</param>
        /// <param name="token">取消申请（等待门锁信号稳定期间）。</param>
        /// <returns>成功时 <c>Data</c> 为占用凭据（用完 Dispose）；失败时 <c>ErrorMessage</c> 为拒绝原因。</returns>
        Task<MechResult<IMasterOccupancy>> TryAcquireOccupancyAsync(string owner, bool requiresDoorLock, CancellationToken token = default)
            => Task.FromResult(MechResult<IMasterOccupancy>.Fail(MasterOccupancyErrors.NotSupported, "当前主控不支持例程占用"));
    }

    /// <summary><see cref="IMasterController.TryAcquireOccupancyAsync"/> 失败时的错误码。</summary>
    public static class MasterOccupancyErrors
    {
        /// <summary>主控未实现占用。</summary>
        public const string NotSupported = "OCCUPANCY_NOT_SUPPORTED";
        /// <summary>主控当前状态不允许（不在 Idle / Uninitialized / InitAlarm）。</summary>
        public const string InvalidState = "OCCUPANCY_INVALID_STATE";
        /// <summary>已被其他例程占用。</summary>
        public const string AlreadyOccupied = "OCCUPANCY_BUSY";
        /// <summary>安全门未关闭或门锁未吸合。</summary>
        public const string DoorNotClosed = "OCCUPANCY_DOOR_NOT_CLOSED";
    }
}