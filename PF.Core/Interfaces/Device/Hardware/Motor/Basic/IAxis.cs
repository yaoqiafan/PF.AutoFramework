using PF.Core.Entities.Hardware;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Device.Hardware.Card;
using PF.Core.Interfaces.Device.Hardware.Encoder.Basic;
using System.Numerics;

namespace PF.Core.Interfaces.Device.Hardware.Motor.Basic
{
    /// <summary>
    /// 单轴运动控制器接口，继承自基础硬件设备接口。
    /// </summary>
    /// <remarks>
    /// 单位约定：轴对外的位置、速度、加减速一律为负载侧工程单位。轴参数 <c>Param.GearRatio</c>（减速比，默认 1）不为 1 时，
    /// 由轴设备在收发运动控制卡时自行换算，业务代码与点表不感知减速比。
    /// <para>
    /// 同时实现 <see cref="IEncoderCarrier"/>：<c>EncoderCard</c> 转发到本轴已挂载的 <c>ParentCard</c>，
    /// 使辅助编码器（<c>Encoder.Basic.IAuxEncoder</c>）既能直接挂在运动控制卡下单独使用，
    /// 也能挂在某根轴下随轴分组编排——两条路径最终落到同一块物理板卡。
    /// </para>
    /// </remarks>
    public interface IAxis : IEncoderCarrier
    {
        #region 点表管理 (Point Table)

        /// <summary>当前轴的所有预设点位（只读快照，修改请通过 AddOrUpdatePoint）</summary>
        IReadOnlyList<AxisPoint> PointTable { get; }

        /// <summary>
        /// 按名称移动到预设点位（坐标和速度从点表中自动取得）。
        /// 若点位不存在，抛出 <see cref="KeyNotFoundException"/>。
        /// </summary>
        Task<bool> MoveToPointAsync(string pointName, CancellationToken token = default);

        /// <summary>添加新点位或按 Name 覆盖已有点位</summary>
        void AddOrUpdatePoint(AxisPoint point);

        /// <summary>按名称删除点位，返回是否删除成功</summary>
        bool DeletePoint(string pointName);

        /// <summary>将当前内存中的点表持久化保存到存储介质</summary>
        void SavePointTable();

        #endregion

        #region 轴状态属性

        /// <summary>轴在系统中的索引号 (如 0, 1, 2...)</summary>
        int AxisIndex { get; }

        /// <summary>当前实时物理位置 (负载侧工程单位，如 mm)</summary>
        double? CurrentPosition { get; }

        /// <summary>
        /// 最近一次定位指令的目标位置（负载侧工程单位），供等待到位时核对是否真的走到。
        /// 没有可核对的目标时为 null：还没发过定位指令、指令下发失败、回零、点动、任意速度规划，或轴实现不支持。
        /// </summary>
        double? CommandedPosition => null;



        /// <summary>
        /// 轴参数列表
        /// </summary>
        AxisParam Param { get; set; }


        /// <summary>
        /// 轴IO映射状态
        /// </summary>
        MotionIOStatus? AxisIOStatus { get; }
        #endregion

        #region 轴控制指令

        /// <summary>伺服使能</summary>
        Task<bool> EnableAsync(CancellationToken token = default);

        /// <summary>伺服断使能</summary>
        Task<bool> DisableAsync(CancellationToken token = default);

        /// <summary>停止运动 (减速停止或急停，由具体实现决定)</summary>
        Task<bool> StopAsync(CancellationToken token = default);

        /// <summary>回原点动作 (Home)</summary>
        Task<bool> HomeAsync(CancellationToken token = default);

        /// <summary>绝对位置定位</summary>
        Task<bool> MoveAbsoluteAsync(double targetPosition, double velocity, double Acc, double Dec, double STime, CancellationToken token = default);

        /// <summary>相对位置定位</summary>
        Task<bool> MoveRelativeAsync(double distance, double velocity, double Acc, double Dec, double STime, CancellationToken token = default);

        /// <summary>持续点动 (Jog)</summary>
        Task<bool> JogAsync(double velocity, bool isPositive, double Acc, double Dec);








        #endregion




        #region 高级功能

        #region 位置锁存



        /// <summary>
        /// 设置位置锁存参数。
        /// 硬件锁存（LatchType=1）锁哪一路辅助编码器，由本轴当前挂载的 IAuxEncoder 决定
        /// （硬件配置中把该编码器的 ParentDeviceId 指向本轴即可），调用方无需、也不能指定通道号——
        /// 本轴尚未挂载辅助编码器时，硬件锁存会抛 <see cref="InvalidOperationException"/>。
        /// </summary>
        /// <param name="LatchNo">锁存器ID</param>
        /// <param name="InPutPort">输入端口号</param>
        /// <param name="LtcMode">锁存模式</param>
        /// <param name="LtcLogic">锁存逻辑</param>
        /// <param name="Filter">滤波器</param>
        /// <param name="LatchSource">锁存源</param>
        /// <param name="LatchType">锁存类型  0：软件锁存  1： 硬件锁存</param>
        /// <param name="encoder">锁存绑定辅助编码器；缺省（null）时自动取本轴已挂载的 IAuxEncoder，
        /// 未挂载则抛 <see cref="InvalidOperationException"/>。显式传入时以调用方指定的为准，
        /// 用于需要临时越过绑定关系操作另一路编码器的场景。</param>
        /// <param name="token">取消令牌</param>
        /// <returns></returns>
        Task<bool> SetLatchMode(int LatchNo, int InPutPort, int LtcMode = 1, int LtcLogic = 0, double Filter = 0, double LatchSource = 0, int LatchType = 0, IAuxEncoder encoder = null, CancellationToken token = default);



        /// <summary>
        /// 读取位置锁存个数。硬件锁存（LatchType=1）同样通过本轴挂载的 IAuxEncoder 读取，
        /// 说明见 <see cref="SetLatchMode"/>。
        /// </summary>
        /// <param name="LatchNo">锁存器ID</param>
        /// <param name="LatchType">锁存类型  0：软件锁存  1： 硬件锁存</param>
        /// <param name="encoder">锁存绑定辅助编码器；缺省（null）时自动取本轴已挂载的 IAuxEncoder，
        /// 未挂载则抛 <see cref="InvalidOperationException"/>。显式传入时以调用方指定的为准，
        /// 用于需要临时越过绑定关系操作另一路编码器的场景。</param>
        /// <param name="token">取消令牌</param>
        /// <returns></returns>
        Task<int> GetLatchNumber(int LatchNo, int LatchType = 0, IAuxEncoder encoder = null, CancellationToken token = default);



        /// <summary>
        /// 读取锁存位置。硬件锁存（LatchType=1）同样通过本轴挂载的 IAuxEncoder 读取
        /// （编码器倍率取该编码器自身的 Multiplier），说明见 <see cref="SetLatchMode"/>。
        /// </summary>
        /// <param name="LatchNo">锁存器ID</param>
        /// <param name="LatchType">锁存类型  0：软件锁存  1： 硬件锁存</param>
        /// <param name="encoder">锁存绑定辅助编码器；缺省（null）时自动取本轴已挂载的 IAuxEncoder，
        /// 未挂载则抛 <see cref="InvalidOperationException"/>。显式传入时以调用方指定的为准，
        /// 用于需要临时越过绑定关系操作另一路编码器的场景。</param>
        /// <param name="token">取消令牌</param>
        /// <returns></returns>
        Task<double?> GetLatchPos(int LatchNo, int LatchType = 0, IAuxEncoder encoder = null, CancellationToken token = default);








        #endregion 位置锁存

        #region 任意速度规划 (PVT)

        /// <summary>
        /// 按"位移分段占比 + 速度分段占比"自动规划 PTT（梯形速度）单轴任意速度运动，并启动执行。
        /// 内部将 targetPosition 与当前实际位置的差值，按 segmentPercents 拆分为多段位移，
        /// 每段速度取 standardVelocity * segmentVelocityPercents[i] / 100，据此推算各段耗时，
        /// 再换算为 PTT 所需的 时间/位置 表并下发执行。
        /// </summary>
        /// <param name="targetPosition">绝对目标位置（工程单位）</param>
        /// <param name="standardVelocity">标准/基准速度（100% 对应的速度，工程单位/s）</param>
        /// <param name="segmentPercents">各段位移占总位移的百分比，总和须为 100</param>
        /// <param name="segmentVelocityPercents">各段速度占 standardVelocity 的百分比，与 segmentPercents 等长</param>
        /// <param name="token">取消令牌</param>
        Task<bool> MoveVelocityProfileAsync(double targetPosition, double standardVelocity, double[] segmentPercents, double[] segmentVelocityPercents, CancellationToken token = default);

        /// <summary>
        /// 按"位移分段占比 + 速度分段占比"自动规划 PTS（平滑速度）单轴任意速度运动，并启动执行。
        /// 参数含义同 <see cref="MoveVelocityProfileAsync"/>，额外附加各转折点的加减速平滑占比。
        /// </summary>
        /// <param name="targetPosition">绝对目标位置（工程单位）</param>
        /// <param name="standardVelocity">标准/基准速度（100% 对应的速度，工程单位/s）</param>
        /// <param name="segmentPercents">各段位移占总位移的百分比，总和须为 100</param>
        /// <param name="segmentVelocityPercents">各段速度占 standardVelocity 的百分比，与 segmentPercents 等长</param>
        /// <param name="smoothPercent">各转折点加减速时间占比（%），默认 30</param>
        /// <param name="token">取消令牌</param>
        Task<bool> MoveVelocityProfileSmoothAsync(double targetPosition, double standardVelocity, double[] segmentPercents, double[] segmentVelocityPercents, double smoothPercent = 30, CancellationToken token = default);

        #endregion 任意速度规划 (PVT)

        #region 辅助编码器功能

        /// <summary>
        /// 设置辅助编码器的位置。
        /// </summary>
        /// <param name="Channel">辅助编码器通道号</param>
        /// <param name="Pos">位置值</param>
        /// <param name="Mulit">编码器倍率</param>
        /// <param name="token">取消令牌</param>
        /// <returns></returns>
        [Obsolete("辅助编码器已抽取为独立的 IAuxEncoder 设备（挂在本轴或运动控制卡下均可）。" +
            "请改为在硬件配置中新增一个 IAuxEncoder（ParentDeviceId 指向本轴或所在运动控制卡），" +
            "并调用其 SetPositionAsync。本方法保留仅为兼容旧调用点，行为不变，将在后续版本移除。")]
        Task<bool> SetExtraPos(int Channel, int Pos, double Mulit = 2, CancellationToken token = default);




        #endregion 辅助编码器功能




        #endregion 高级功能


    }


    /// <summary>
    /// 轴参数信息
    /// </summary>
    public class AxisParam
    {

        /// <summary>
        /// 运行速度
        /// </summary>
        public double Vel { get; set; }


        /// <summary>
        /// 运行加速度
        /// </summary>
        public double Acc { get; set; }


        /// <summary>
        /// 运行减速度
        /// </summary>
        public double Dec { get; set; }

        /// <summary>
        /// 正极限硬限位启用标志
        /// </summary>
        public bool PelVisEnabled { get; set; }

        /// <summary>
        /// 负极限硬限位启用标志
        /// </summary>

        public bool MelVisEnabled { get; set; }


        /// <summary>
        /// 原点限位启用标志
        /// </summary>

        public bool ORGVisEnabled { get; set; }


        /// <summary>
        /// 回零模式
        /// </summary>
        public int HomeModel { get; set; }



        /// <summary>
        /// 回零速度
        /// </summary>
        public double HomeVel { get; set; }

        /// <summary>
        /// 回零低速倍率（除数）：回零低速 = <see cref="HomeVel"/> ÷ 本值，默认 10。
        /// <para>低速用于回零第二段（压原点后反向慢速寻原点 / 寻 Z 相），高速即 <see cref="HomeVel"/>。
        /// 升级前的老配置没有这个字段，读出来是默认 10，与原先写死的"高速 / 10"一致；小于 1 的值由运动控制卡按 10 处理。</para>
        /// </summary>
        public double HomeLowVelRatio { get; set; } = 10;

        /// <summary>
        /// 回零加速度
        /// </summary>
        public double HomeAcc { get; set; }

        /// <summary>
        /// 回零减速度
        /// </summary>
        public double HomeDec { get; set; }


        /// <summary>
        /// 回零偏移
        /// </summary>
        public double HomeOffset { get; set; }



        /// <summary>
        /// 回零模式固定标志
        /// </summary>
        public bool HomeModelFixed { get; set; }


        /// <summary>
        /// 正极限回零模式
        /// </summary>
        public int PelHomeModel { get; set; }


        /// <summary>
        /// 负极限回零模式
        /// </summary>
        public int MelHomeModel { get; set; }


        /// <summary>
        /// 软限位启用标志，默认 false：不启用时完全不检查软限位。
        /// <para>启用后，目标超出 [<see cref="LimitMel"/>, <see cref="LimitPel"/>] 的定位指令会被拒绝；已在限位外时只允许往回点动。
        /// 点动途中越界不会自动停。位置以回零后的坐标为准；正极限不大于负极限时视为未配置，不检查并记警告。</para>
        /// </summary>
        public bool LimitVisEnable { get; set; }


        /// <summary>
        /// 正极限软限位（负载侧单位，<see cref="LimitVisEnable"/> 为 true 时才生效）
        /// </summary>

        public double LimitPel { get; set; }


        /// <summary>
        /// 负极限软限位（负载侧单位，<see cref="LimitVisEnable"/> 为 true 时才生效）
        /// </summary>

        public double LimitMel { get; set; }



        /// <summary>
        /// 轴定位精度
        /// </summary>
        public double PositioningAccuracy { get; set; }

        /// <summary>
        /// 减速比（电机侧 → 负载侧的传动比）：电机转 N 圈、负载侧转 1 圈时为 N，默认 1（直连，不换算）。
        /// <para>不为 1 时，轴对外的位置、速度、加减速一律按负载侧单位：轴设备下发板卡前乘以本值，读回位置除以本值；
        /// S 段时间、回零低速倍率这类时间 / 无量纲量不换算。板卡的脉冲当量要按电机侧配置——已经按负载侧配好脉冲当量的轴，
        /// 本值保持 1。非法取值（≤ 0 / NaN / 无穷）时拒绝运动，位置显示按 1 换算并记警告。</para>
        /// <para>升级前的老配置没有这个字段，读出来是默认 1，各数值原样进出板卡，行为与此前一致。</para>
        /// </summary>
        public double GearRatio { get; set; } = 1;
    }
}
