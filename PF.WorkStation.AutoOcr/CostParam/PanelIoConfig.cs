using PF.Core.Constants;
using PF.Core.Interfaces.Device.Hardware;
using PF.Workstation.AutoOcr.CostParam;
using System.Collections.Generic;

namespace PF.WorkStation.AutoOcr.CostParam
{
    // 输入点用框架的 PF.Core.Interfaces.Device.Hardware.HardwareInputConfig，项目里不再复制实现类

    /// <summary>
    /// AutoOcr 工站实体面板的 IO 监控配置。
    ///
    /// Standard 组（普通按键，DebounceMs = 20）：Start / Pause / Reset
    /// Safety   组（安全传感器，DebounceMs = 0）：EStop / 安全门1 / 安全门2
    /// </summary>
    public class PanelIoConfig : IPanelIoConfig
    {
        /// <summary>获取IO设备ID</summary>
        public string IoDeviceId { get; } = "IO_Collectorll";

        /// <summary>获取监控的输入列表</summary>
        public IEnumerable<IHardwareInputConfig> MonitoredInputs { get; } =
            new List<IHardwareInputConfig>
            {
                // ── 普通按键（Standard 组，20ms 防抖，常开NO接线）────────────────
                new HardwareInputConfig(HardwareInputTypeExtension.WorkStation1Start,
                    port: (int)E_InPutName.上晶圆左启动按钮, debounceMs: 20,
                    name: "工位1启动按钮", InputScanGroup.Standard,
                    normallyOpen: true),

                new HardwareInputConfig(HardwareInputTypeExtension.WorkStation2Start,
                    port: (int)E_InPutName.上晶圆右启动按钮, debounceMs: 20,
                    name: "工位2启动按钮", InputScanGroup.Standard,
                    normallyOpen: true),

                // ── 安全门（Safety 组，0ms 防抖，常开接线，支持运行时屏蔽）────
                //new HardwareInputConfig(HardwareInputType.SafeDoor,
                //    port: (int)E_InPutName.电磁门锁1_2信号, debounceMs: 0,
                //    name: nameof(E_InPutName.电磁门锁1_2信号), InputScanGroup.Safety,
                //    normallyOpen: false,
                //    muteParamKey: nameof(E_Params.SafeDoor_1_2_Muted)),

                 new HardwareInputConfig(HardwareInputType.SafeDoor1,
                    port: (int)E_InPutName.工位1门锁, debounceMs: 0,
                    name: nameof(E_InPutName.工位1门锁), InputScanGroup.Safety,
                    normallyOpen: false,
                    muteParamKey: nameof(E_Params.SafeDoor_1_Muted),
                    lockOutputPorts: new[] { (int)E_OutPutName.电磁门锁1 },
                    bypassInputName: nameof(E_InPutName.安全钥匙1)),
                  new HardwareInputConfig(HardwareInputType.SafeDoor2,
                    port: (int)E_InPutName.工位2门锁, debounceMs: 0,
                    name: nameof(E_InPutName.工位2门锁), InputScanGroup.Safety,
                    normallyOpen: false,
                    muteParamKey: nameof(E_Params.SafeDoor_2_Muted),
                    lockOutputPorts: new[] { (int)E_OutPutName.电磁门锁2 },
                    bypassInputName: nameof(E_InPutName.安全钥匙2)),


                new HardwareInputConfig(HardwareInputType.SafeDoor,
                    port: (int)E_InPutName.电磁门锁3_4信号, debounceMs: 0,
                    name: nameof(E_InPutName.电磁门锁3_4信号), InputScanGroup.Safety,
                    normallyOpen: false,
                    muteParamKey: nameof(E_Params.SafeDoor_3_4_Muted),
                    lockOutputPorts: new[] { (int)E_OutPutName.电磁门锁3, (int)E_OutPutName.电磁门锁4 }),

                new HardwareInputConfig(HardwareInputType.SafeDoor,
                    port: (int)E_InPutName.电磁门锁5_6信号, debounceMs: 0,
                    name: nameof(E_InPutName.电磁门锁5_6信号), InputScanGroup.Safety,
                    normallyOpen: false,
                    muteParamKey: nameof(E_Params.SafeDoor_5_6_Muted),
                    lockOutputPorts: new[] { (int)E_OutPutName.电磁门锁5, (int)E_OutPutName.电磁门锁6 }),

                new HardwareInputConfig(HardwareInputType.SafeDoor,
                    port: (int)E_InPutName.电磁门锁7_8信号, debounceMs: 0,
                    name: nameof(E_InPutName.电磁门锁7_8信号), InputScanGroup.Safety,
                    normallyOpen: false ,
                    muteParamKey: nameof(E_Params.SafeDoor_7_8_Muted),
                    lockOutputPorts: new[] { (int)E_OutPutName.电磁门锁7, (int)E_OutPutName.电磁门锁8 }),
            };

        /// <summary>
        /// 安全门屏蔽输入源（安全钥匙等）：安全钥匙1 屏蔽工位1安全门，安全钥匙2 屏蔽工位2安全门。
        /// 门在 MonitoredInputs 里用 bypassInputName 按名称引用；多扇门可绑定同一个屏蔽源；
        /// 与屏蔽参数为"或"关系；常开生效（信号 ON 时屏蔽）优先，常闭生效断线即屏蔽。
        /// 端口须与 IoDeviceId 同一张 IO 卡，且不能与安全门信号点重复。
        /// </summary>
        public IEnumerable<SafetyBypassInputConfig> SafetyBypassInputs { get; } =
            new List<SafetyBypassInputConfig>
            {
                new SafetyBypassInputConfig(nameof(E_InPutName.安全钥匙1),
                    port: (int)E_InPutName.安全钥匙1, activeWhenOn: true, debounceMs: 50),
                new SafetyBypassInputConfig(nameof(E_InPutName.安全钥匙2),
                    port: (int)E_InPutName.安全钥匙2, activeWhenOn: true, debounceMs: 50),
            };
    }
}
