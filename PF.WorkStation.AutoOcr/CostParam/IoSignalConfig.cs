using PF.Core.Interfaces.Device.Hardware.IO.Basic;
using PF.Workstation.AutoOcr.CostParam;

namespace PF.WorkStation.AutoOcr.CostParam
{
    /// <summary>
    /// IO 联动规则与仿真默认值（Demo 手写；用 Config.xlsx 的项目由 ConfigGen 从「IO点位」表生成同结构的文件）。
    /// <para>联动规则：仿真下气缸到位信号跟着阀走；真机上只在该输入被设为"按输出推断"时使用。</para>
    /// <para>仿真默认值：只列需要非 false 的物料 / 工艺传感器。</para>
    /// </summary>
    public partial class IoSignalConfig : IIOSignalConfig
    {
        /// <summary>Demo 的 IO 板卡（与 App.RegisterIOMappings 里的 DeviceId 一致）。</summary>
        public const string IoDeviceId = "IO_Collectorll";

        /// <inheritdoc/>
        public void Configure(IIOSignalBuilder io)
        {
            var dev = io.Device(IoDeviceId);

            // ── 工位1：夹爪 / 轨道调宽 / 夹爪 X 轴（8/12 寸转换），均为双电控、程序先关一侧再开另一侧 ──
            dev.Follow(E_InPutName.晶圆夹爪左气缸张开, E_OutPutName.夹爪气缸左张开);
            dev.Follow(E_InPutName.晶圆夹爪左气缸闭合, E_OutPutName.夹爪气缸左闭合);
            dev.Follow(E_InPutName.晶圆轨道左调宽气缸打开, E_OutPutName.晶圆轨道左调宽气缸伸出);
            dev.Follow(E_InPutName.晶圆轨道左调宽气缸缩回, E_OutPutName.晶圆轨道左调宽气缸收回);
            dev.Follow(E_InPutName.晶圆夹爪左12寸气缸打开, E_OutPutName.夹爪左X轴气缸伸出);
            dev.Follow(E_InPutName.晶圆夹爪左8寸气缸缩回, E_OutPutName.夹爪左X轴气缸缩回);

            // ── 工位2 ──
            dev.Follow(E_InPutName.晶圆夹爪右气缸张开, E_OutPutName.夹爪气缸右张开);
            dev.Follow(E_InPutName.晶圆夹爪右气缸闭合, E_OutPutName.夹爪气缸右闭合);
            dev.Follow(E_InPutName.晶圆轨道右调宽气缸打开, E_OutPutName.晶圆轨道右调宽气缸伸出);
            dev.Follow(E_InPutName.晶圆轨道右调宽气缸缩回, E_OutPutName.晶圆轨道右调宽气缸收回);
            dev.Follow(E_InPutName.晶圆夹爪右12寸气缸打开, E_OutPutName.夹爪右X轴气缸伸出);
            dev.Follow(E_InPutName.晶圆夹爪右8寸气缸缩回, E_OutPutName.夹爪右X轴气缸缩回);

            // ── 仿真默认值：料盒在位（8 寸）、铁环方向正确；12 寸配方仿真时在 IO 调试页手动切换 ──
            dev.SimDefault(E_InPutName.上晶圆左料盒公用到位检测, true);
            dev.SimDefault(E_InPutName.上晶圆左8寸料盒到位检测, true);
            dev.SimDefault(E_InPutName.上晶圆左8寸铁环防反检测, true);
            dev.SimDefault(E_InPutName.上晶圆右料盒公用到位, true);
            dev.SimDefault(E_InPutName.上晶圆右8寸料盒到位检测, true);
            dev.SimDefault(E_InPutName.上晶圆右8寸铁环防反检测, true);

            ConfigureExtra(io);
        }

        /// <summary>表格表达不了的规则写在另一个 partial 文件里实现。</summary>
        partial void ConfigureExtra(IIOSignalBuilder io);
    }
}
