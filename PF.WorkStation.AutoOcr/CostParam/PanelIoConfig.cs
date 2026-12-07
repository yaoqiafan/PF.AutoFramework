using PF.Core.Constants;
using PF.Core.Interfaces.Device.Hardware;
using PF.Workstation.AutoOcr.CostParam;
using System.Collections.Generic;

namespace PF.WorkStation.AutoOcr.CostParam
{
    /// <summary>
    /// 单个硬件输入点的配置实现。
    /// </summary>
    public class HardwareInputConfig : IHardwareInputConfig
    {
        /// <summary>获取输入类型</summary>
        public string InputType { get; }
        /// <summary>获取端口号</summary>
        public int Port { get; }
        /// <summary>获取防抖时间(ms)</summary>
        public int DebounceMs { get; }
        /// <summary>获取输入名称</summary>
        public string Name { get; }
        /// <summary>获取扫描分组</summary>
        public InputScanGroup ScanGroup { get; }
        /// <summary>获取或设置是否静默</summary>
        public bool IsMuted { get; set; } = false;
        /// <summary>接线方式：false=常闭NC（默认），true=常开NO</summary>
        public bool NormallyOpen { get; }
        /// <summary>运行时屏蔽参数键名（null=不支持动态屏蔽）</summary>
        public string? MuteParamKey { get; }
        /// <summary>门锁输出端口（null=无门锁）</summary>
        public IReadOnlyList<int>? LockOutputPorts { get; }
        /// <summary>门锁输出有效电平：true=输出ON上锁，false=输出OFF上锁</summary>
        public bool LockOutputActiveHigh { get; }
        /// <summary>信号仅上锁后有效（锁定监控型安全开关）</summary>
        public bool SignalValidOnlyWhenLocked { get; }
        /// <summary>上锁后信号稳定时间(ms)，0=框架默认</summary>
        public int LockSettleMs { get; }
        /// <summary>绑定的屏蔽输入源名称（null=不绑定），见 PanelIoConfig.SafetyBypassInputs</summary>
        public string? BypassInputName { get; }

        /// <summary>
        /// 初始化硬件输入配置
        /// </summary>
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
            BypassInputName      = bypassInputName;
            InputType    = inputType;
            Port         = port;
            DebounceMs   = debounceMs;
            Name         = name;
            ScanGroup    = scanGroup;
            NormallyOpen = normallyOpen;
            MuteParamKey = muteParamKey;
            LockOutputPorts      = lockOutputPorts;
            LockOutputActiveHigh = lockOutputActiveHigh;
            SignalValidOnlyWhenLocked = signalValidOnlyWhenLocked;
            LockSettleMs         = lockSettleMs;
        }
    }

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
