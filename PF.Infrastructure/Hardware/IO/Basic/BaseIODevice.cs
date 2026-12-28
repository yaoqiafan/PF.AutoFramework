using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Device.Hardware.Card;
using PF.Core.Interfaces.Device.Hardware.IO.Analog;
using PF.Core.Interfaces.Device.Hardware.IO.Basic;
using PF.Core.Interfaces.Logging;
using System.Runtime.CompilerServices;

namespace PF.Infrastructure.Hardware.IO.Basic
{
    /// <summary>
    /// IO 控制器通用代理基类（Proxy Wrapper）
    ///
    /// 继承链：ConcreteIO（可选）→ BaseIODevice → BaseDevice → IHardwareDevice
    ///                                                      → IIOController
    ///                                                      → IAttachedDevice
    ///
    /// 重构说明（代理/委托模式）：
    ///   · 本类不再包含抽象 IO 读写方法，不依赖厂商 SDK。
    ///   · ReadInput / WriteOutput / ReadOutput 均委托给 ParentCard（IMotionCard）的对应方法执行。
    ///   · WaitInputAsync 在本类内使用 ReadInput 轮询实现，天然复用代理链，无需再委托给板卡。
    ///   · InputCount / OutputCount 保留 abstract，由子类/配置提供（表示本控制器管辖的端口数量）。
    ///   · 新增硬件品牌时，只需实现一个 XXXMotionCard 类，无需再修改本类或 IO 设备代码。
    ///
    /// WaitInputAsync 轮询策略：
    ///   每 20ms 采样一次 ReadInput，使用 Task.Delay + ConfigureAwait(false) 避免死锁；
    ///   超时返回 false 并记录警告日志；外部取消令牌触发时上抛 OperationCanceledException。
    ///   若板卡 SDK 提供原生等待机制，子类可 override 此方法以获得更低延迟。
    /// </summary>
    public abstract class BaseIODevice : AttachedDeviceBase<IMotionCard>, IIOController, IAnalogCarrier, IIOSignalHost
    {
        #region 信号覆盖与仿真镜像

        // 由 IIOSignalOverrideService 在设备加入硬件管理时挂上；没挂（工具宿主、自行 new 的设备）时行为与旧版完全一致
        private volatile IIOSignalOverrideService? _signals;

        /// <inheritdoc/>
        public void AttachSignalService(IIOSignalOverrideService? service) => _signals = service;

        #endregion

        #region 板卡挂载

        /// <summary>
        /// 归属的父运动控制卡（<see cref="AttachedDeviceBase{TParent}.Parent"/> 的领域别名，
        /// 保持既有调用点与日志语义不变）。
        /// </summary>
        public IMotionCard? ParentCard => Parent;

        /// <summary>
        /// 模拟量宿主能力：本 IO 模块可作为模拟量设备的父设备（随本模块分组），
        /// 通道原语转发到本模块所在的板卡；板卡不支持模拟量或尚未挂载时为 null。
        /// <para>只在本基类实现，不进入 <see cref="IIOController"/>，自行实现 IIOController 的类不受影响。</para>
        /// </summary>
        public IAnalogCard? AnalogCard => ParentCard as IAnalogCard;

        /// <summary>将本 IO 设备挂载到运动控制卡。等价于 <see cref="AttachedDeviceBase{TParent}.AttachTo"/>。</summary>
        public void AttachToCard(IMotionCard card) => AttachTo(card);

        /// <inheritdoc/>
        protected override void OnAttached(IMotionCard parent)
        {
            _logger?.Debug($"[{DeviceName}] 已挂载到板卡: '{parent.DeviceName}' (CardIndex={parent.CardIndex})");
        }

        #endregion

        /// <summary>
        /// 构造IO设备
        /// </summary>
        protected BaseIODevice(string deviceId, string deviceName, bool isSimulated, ILogService logger)
            : base(deviceId, deviceName, isSimulated, logger)
        {
            Category = Core.Enums.HardwareCategory.IOController;
        }




        // ── IIOController 端口数量（保留 abstract — 由子类/配置提供本控制器管辖的端口总数）─

        /// <inheritdoc/>
        public abstract int InputCount { get; }

        /// <inheritdoc/>
        public abstract int OutputCount { get; }

        // ── IIOController IO 读写方法（委托给 ParentCard，替代原来的抽象方法）──────────

        /// <summary>
        /// 读取指定输入端口信号（委托给父板卡执行）。
        /// </summary>
        /// <param name="portIndex">端口号（板卡内物理端口索引）</param>
        /// <returns>true = 高电平（有信号），false = 低电平（无信号）</returns>
        public virtual bool? ReadInput(int portIndex)
        {
            EnsureCardAttached();

            // 输入覆盖（真机、仿真都生效）与仿真镜像；服务不接管时照常读硬件
            var signals = _signals;
            if (signals != null &&
                signals.TryResolveInput(DeviceId, portIndex, IsSimulated, p => ParentCard!.ReadOutputPort(p), out var resolved))
            {
                return resolved;
            }

            if (IsSimulated)
            {
                return false;
            }
            return ParentCard!.ReadInputPort(portIndex);
        }


        /// <summary>
        /// 使用枚举名称读取输入端口（转调 int 版，覆盖与仿真规则同样生效）
        /// </summary>
        public virtual bool? ReadInput<T>(T InPutName) where T : Enum
        {
            return this.ReadInput(Convert.ToInt32(InPutName));
        }
        /// <summary>
        /// 设置指定输出端口信号（委托给父板卡执行）。
        /// </summary>
        /// <param name="portIndex">端口号（板卡内物理端口索引）</param>
        /// <param name="value">true = 开启输出，false = 关闭输出</param>
        public virtual bool WriteOutput(int portIndex, bool value)
        {
            EnsureCardAttached();
            if (IsSimulated)
            {
                // 仿真：记入输出镜像（可读回、驱动联动规则）
                _signals?.OnOutputWritten(DeviceId, portIndex, value);
                return true ;
            }
            bool ok = ParentCard!.WriteOutputPort(portIndex, value);
            if (ok) _signals?.OnOutputWritten(DeviceId, portIndex, value);
            return ok;
        }

        /// <summary>
        /// 使用枚举名称写入输出端口（转调 int 版）
        /// </summary>
        public virtual bool WriteOutput<T>(T OutputName, bool value) where T : Enum
        {
            return this.WriteOutput(Convert.ToInt32(OutputName), value);
        }

        /// <summary>
        /// 读取指定输出端口的当前锁存状态（委托给父板卡执行，用于 UI 回显）。
        /// 仿真下读回写入值（从没写过为 false）。
        /// </summary>
        /// <param name="portIndex">端口号（板卡内物理端口索引）</param>
        public virtual bool? ReadOutput(int portIndex)
        {
            EnsureCardAttached();
            if (IsSimulated)
            {
                return _signals?.GetSimulatedOutput(DeviceId, portIndex) ?? false;
            }
            return ParentCard!.ReadOutputPort(portIndex);
        }

        /// <summary>
        /// 使用枚举名称读取输出端口（转调 int 版）
        /// </summary>
        public virtual bool? ReadOutput<T>(T InPutName) where T : Enum
        {
            return this.ReadOutput(Convert.ToInt32(InPutName));
        }



        // ── IIOController WaitInputAsync（本类内轮询实现，复用 ReadInput 代理链）────────

        /// <summary>
        /// 异步等待指定输入端口达到目标状态（自带防卡死超时机制）。
        ///
        /// 实现策略：每 20ms 轮询一次 ReadInput，使用非阻塞 Task.Delay 避免占用线程，
        /// ConfigureAwait(false) 防止同步上下文死锁。
        /// 超时返回 false 并记录警告日志；外部取消令牌触发时上抛 OperationCanceledException。
        /// 若板卡 SDK 提供原生等待机制，子类可 override 此方法以获得更低延迟。
        /// </summary>
        /// <param name="portIndex">端口号（板卡内物理端口索引）</param>
        /// <param name="targetState">期望的目标状态（true = 高电平，false = 低电平）</param>
        /// <param name="timeoutMs">超时时间（毫秒，默认 5000ms）</param>
        /// <param name="token">取消令牌</param>
        /// <returns>在超时前达到目标状态返回 true，超时或取消返回 false</returns>
        public virtual async Task<bool> WaitInputAsync(
            int portIndex,
            bool targetState,
            int timeoutMs = 5000,
            CancellationToken token = default)
        {
            EnsureCardAttached();

            // 模拟模式：端口配了联动规则 / 仿真默认值 / 手动值 / 覆盖时，按仿真镜像真实轮询（读和等结果一致）；
            // 什么都没配的端口保持旧语义"立即满足"，否则老项目仿真运行时依赖 IO 的流程都会以超时失败
            if (IsSimulated && _signals?.ShouldPollInSimulation(DeviceId, portIndex) != true)
            {
                return true;
            }

            const int PollingIntervalMs = 20;
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);

            // 外部取消（Stop/Pause）直接上抛 OperationCanceledException，与 WaitAxisMoveDoneAsync 语义对齐；
            // 若吞掉取消并返回 false，调用方会把"用户暂停"误判为"IO 超时"而触发假报警
            while (DateTime.UtcNow < deadline)
            {
                token.ThrowIfCancellationRequested();

                if (ReadInput(portIndex) == targetState)
                    return true;

                await Task.Delay(PollingIntervalMs, token).ConfigureAwait(false);
            }

            _logger?.Warn(
                $"[{DeviceName}] WaitInputAsync 超时：" +
                $"端口 {portIndex} 未在 {timeoutMs}ms 内达到目标状态 {targetState}");
            return false;
        }






        /// <summary>
        /// 使用枚举名称异步等待输入端口达到目标状态
        /// </summary>
        public virtual Task<bool> WaitInputAsync<T>(T InputName, bool targetState, int timeoutMs = 5000, CancellationToken token = default) where T : Enum
        {
            return this.WaitInputAsync(Convert.ToInt32(InputName), targetState, timeoutMs, token);
        }



        // ── 私有工具 ────────────────────────────────────────────────────────────

        /// <summary>
        /// 检查父板卡是否已挂载，未挂载则记录错误日志并抛出 InvalidOperationException。
        /// </summary>
        private void EnsureCardAttached([CallerMemberName] string caller = "")
        {
            if (ParentCard is null)
            {
                var msg = $"[{DeviceName}] '{caller}'：设备尚未挂载到板卡，请先调用 AttachToCard()。";
                _logger?.Error(msg);
                throw new InvalidOperationException(msg);
            }
        }


    }
}
