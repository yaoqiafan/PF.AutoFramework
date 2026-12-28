using PF.Core.Attributes;
using PF.Core.Enums;

namespace PF.Core.Constants
{
    /// <summary>
    /// 全局报警代码常量库。
    /// 所有报警代码必须在此处以常量形式定义，并打上 <see cref="AlarmInfoAttribute"/> 标签。
    /// 严禁在业务代码中硬编码字符串，调用时必须引用此类中的常量。
    /// </summary>
    public static class AlarmCodes
    {
        // ─────────────────────────────────────────────────────────────────────
        // 硬件层 (HW_*)
        // ─────────────────────────────────────────────────────────────────────
        /// <summary>
        /// 硬件相关报警代码
        /// </summary>
        public static class Hardware
        {
            #region 伺服驱动器 (SRV)
            /// <summary>伺服驱动器离线或报错</summary>
            [AlarmInfo("硬件异常", "伺服驱动器离线或报错", "Servo drive offline or error", AlarmSeverity.Fatal,
    "1. 检查伺服驱动器电源指示灯是否正常;\n" +
                "2. 检查伺服驱动器与运动控制卡之间的通讯线是否松动;\n" +
                "3. 查看驱动器面板报警代码，对照手册处理;\n" +
                "4. 重启驱动器后点击【复位】按钮;",
    50000, "Servo drive offline or error",
    "/PF.UI.Infrastructure;component/HardwareImage/驱动器.png")]
            public const string ServoError = "HW_SRV_001";
            #endregion

            #region IO 模块 (IO)
            /// <summary>IO模块连接失败</summary>
            [AlarmInfo("硬件异常", "IO 模块连接失败", "IO module connection failed", AlarmSeverity.Error,
    "1. 检查 EtherCAT 通讯线是否正确连接;\n" +
                "2. 检查 IO 模块供电是否正常;\n" +
                "3. 在调试页面尝试重新初始化硬件;\n" +
                "4. 重新上电后点击【复位】按钮;",
    50001, "IO module connection failed",
    "/PF.UI.Infrastructure;component/HardwareImage/IO模块.png")]
            public const string IoModuleError = "HW_IO_001";

            /// <summary>IO模块读取异常</summary>
            [AlarmInfo("硬件异常", "IO 读取异常", "IO read error", AlarmSeverity.Error,
    "1. 检查 EtherCAT 通讯线是否正确连接;\n" +
                "2. 检查 IO 模块供电是否正常;\n" +
                "3. 在调试页面尝试重新初始化硬件;\n" +
                "4. 重新上电后点击【复位】按钮;",
    50002, "IO read error",
    "/PF.UI.Infrastructure;component/HardwareImage/IO模块.png")]
            public const string IoGetError = "HW_IO_002";

            /// <summary>IO模块设置异常</summary>
            [AlarmInfo("硬件异常", "IO 设置异常", "IO set error", AlarmSeverity.Error,
    "1. 检查 EtherCAT 通讯线是否正确连接;\n" +
                "2. 检查 IO 模块供电是否正常;\n" +
                "3. 在调试页面尝试重新初始化硬件;\n" +
                "4. 重新上电后点击【复位】按钮;",
    50003, "IO set error",
    "/PF.UI.Infrastructure;component/HardwareImage/IO模块.png")]
            public const string IoSetError = "HW_IO_003";
            #endregion

            #region 运动控制卡 (CARD)
            /// <summary>运动控制卡初始化失败</summary>
            [AlarmInfo("硬件异常", "运动控制卡初始化失败", "Motion card init failed", AlarmSeverity.Fatal,
    "1. 检查运动控制卡是否安装到位;\n" +
                "2. 检查控制卡驱动是否安装;\n" +
                "3. 检查设备管理器中是否存在控制卡设备;\n" +
                "4. 尝试重启电脑后重新启动软件;",
    50004, "Motion card init failed",
    "/PF.UI.Infrastructure;component/HardwareImage/运动控制卡.png")]
            public const string MotionCardInitFailed = "HW_CARD_001";

            /// <summary>运动控制卡总线通讯错误</summary>
            [AlarmInfo("硬件异常", "运动控制卡总线通讯错误（运行期检测）", "Motion card bus comm error", AlarmSeverity.Fatal,
    "1. 检查 EtherCAT 总线连接线是否松动或断开;\n" +
                "2. 检查各伺服驱动器及 IO 模块供电是否正常;\n" +
                "3. 在调试页面重新初始化运动控制卡;\n" +
                "4. 尝试重启设备后重新启动软件;",
    50005, "Motion card bus comm error",
    "/PF.UI.Infrastructure;component/HardwareImage/运动控制卡.png")]
            public const string MotionCardBusError = "HW_CARD_002";
            #endregion

            #region 相机 (CAM)
            /// <summary>相机连接超时</summary>
            [AlarmInfo("硬件异常", "相机连接超时", "Camera connection timeout", AlarmSeverity.Error,
    "1. 检查相机网线是否正确连接;\n" +
                "2. 检查网络适配器 IP 配置是否与相机在同一网段;\n" +
                "3. 使用 Ping 命令测试相机 IP 是否可达;\n" +
                "4. 检查相机供电;\n" +
                "5. 重启相机后重新初始化;",
    50006, "Camera connection timeout",
    "/PF.UI.Infrastructure;component/HardwareImage/相机.png")]
            public const string CameraTimeout = "HW_CAM_001";

            /// <summary>相机通讯心跳超时</summary>
            [AlarmInfo("硬件异常", "相机通讯心跳超时（TCP 连接丢失）", "Camera heartbeat timeout", AlarmSeverity.Error,
    "1. 检查相机网线是否松动或断开;\n" +
                "2. 使用 Ping 命令验证相机 IP 是否可达;\n" +
                "3. 确认网络适配器 IP 与相机在同一网段;\n" +
                "4. 重启相机后点击【复位】重新连接;",
    50007, "Camera heartbeat timeout",
    "/PF.UI.Infrastructure;component/HardwareImage/相机.png")]
            public const string CameraHeartbeatTimeout = "HW_CAM_002";

            /// <summary>线阵相机取帧超时</summary>
            [AlarmInfo("硬件异常", "线阵相机取帧超时（未在预期时间内收满一帧）", "Line scan frame timeout", AlarmSeverity.Error,
    "1. 确认扫描轴是否已运动，线阵相机无位移即无行触发;\n" +
                "2. 编码器模式下检查读数头信号线与相机 IO 接线（A/B 相）;\n" +
                "3. 检查帧长设置是否远大于实际扫描行程对应的行数;\n" +
                "4. 检查帧触发信号是否已发出;\n" +
                "5. 经采集卡时确认帧超时(FrameTimeoutTime)配置是否合理;",
    50010, "Line scan frame timeout",
    "/PF.UI.Infrastructure;component/HardwareImage/相机.png")]
            public const string LineScanFrameTimeout = "HW_CAM_003";

            /// <summary>网络摄像机登录失败</summary>
            [AlarmInfo("硬件异常", "网络摄像机登录失败", "Network camera login failed", AlarmSeverity.Error,
    "1. 检查相机 IP 与端口(默认8000)是否可达;\n" +
                "2. 核对用户名密码（默认 admin，出厂密码见相机标签）;\n" +
                "3. 查看错误码：1=密码错 7=网络不通 89=密码错误次数过多被锁定 96=IP白名单;\n" +
                "4. 用浏览器访问 http://相机IP 验证相机是否在线;\n" +
                "5. 修正后点击【复位】重新登录;",
    50027, "Network camera login failed",
    "/PF.UI.Infrastructure;component/HardwareImage/相机.png")]
            public const string NetworkCameraLoginFailed = "HW_CAM_004";

            /// <summary>网络摄像机抓图失败</summary>
            [AlarmInfo("硬件异常", "网络摄像机抓图失败", "Network camera capture failed", AlarmSeverity.Error,
    "1. 确认相机已登录（未登录时先复位重新连接）;\n" +
                "2. 检查通道号是否正确（NVR 下通道号不等于 1）;\n" +
                "3. 错误码 43=缓冲区太小，调大抓图缓冲区配置;\n" +
                "4. 错误码 4=通道号错误，检查通道高低位拼接;\n" +
                "5. 确认相机码流正常（用浏览器页面能看到画面）;",
    50028, "Network camera capture failed",
    "/PF.UI.Infrastructure;component/HardwareImage/相机.png")]
            public const string NetworkCameraCaptureFailed = "HW_CAM_005";
            #endregion

            #region 采集卡 (FG)
            /// <summary>采集卡初始化失败</summary>
            [AlarmInfo("硬件异常", "采集卡打开失败", "Frame grabber open failed", AlarmSeverity.Error,
    "1. 确认采集卡驱动(MVFG)已正确安装;\n" +
                "2. 在设备管理器中确认采集卡已被系统识别;\n" +
                "3. 确认采集卡未被其他程序(如 MVS 客户端)占用;\n" +
                "4. 重启工控机后重试;",
    50011, "Frame grabber open failed",
    "/PF.UI.Infrastructure;component/HardwareImage/相机.png")]
            public const string FrameGrabberOpenFailed = "HW_FG_001";

            /// <summary>采集卡连接中断</summary>
            [AlarmInfo("硬件异常", "采集卡连接中断", "Frame grabber disconnected", AlarmSeverity.Error,
    "1. 检查采集卡与相机之间的线缆是否松动;\n" +
                "2. 确认采集卡供电正常;\n" +
                "3. 点击【复位】重新打开采集卡;",
    50012, "Frame grabber disconnected",
    "/PF.UI.Infrastructure;component/HardwareImage/相机.png")]
            public const string FrameGrabberDisconnected = "HW_FG_002";
            #endregion

            #region 条码扫描 (BCR)
            /// <summary>条码扫描枪连接失败</summary>
            [AlarmInfo("硬件异常", "条码扫描枪连接失败", "Barcode scanner conn failed", AlarmSeverity.Warning,
    "1. 检查扫描枪 USB 或串口连接是否正常;\n" +
                "2. 尝试重新插拔扫描枪;\n" +
                "3. 检查设备管理器中是否正确识别;\n" +
                "4. 确认端口号与参数配置一致;",
    50008, "Barcode scanner conn failed",
    "/PF.UI.Infrastructure;component/HardwareImage/海康读码器.png")]
            public const string BarcodeReaderError = "HW_BCR_001";

            /// <summary>扫码枪通讯心跳超时</summary>
            [AlarmInfo("硬件异常", "扫码枪通讯心跳超时（TCP 连接丢失）", "Scanner heartbeat timeout", AlarmSeverity.Warning,
    "1. 检查扫码枪网线或 USB 连接是否正常;\n" +
                "2. 使用 Ping 命令验证扫码枪 IP 是否可达;\n" +
                "3. 重启扫码枪后点击【复位】重新连接;\n" +
                "4. 确认端口号与配置文件一致;",
    50009, "Scanner heartbeat timeout",
    "/PF.UI.Infrastructure;component/HardwareImage/海康读码器.png")]
            public const string BarcodeScannerHeartbeatTimeout = "HW_BCR_002";
            #endregion

            #region 光源控制 (LGT)
            /// <summary>光源控制器通讯异常</summary>
            [AlarmInfo("硬件异常", "光源控制器通讯异常", "Light controller comm error", AlarmSeverity.Error,
    "1. 检查光源控制器串口线是否连接;\n" +
                "2. 确认波特率等串口参数配置正确;\n" +
                "3. 重启光源控制器;\n" +
                "4. 在参数页面核对 COM 端口号;",
    50010, "Light controller comm error",
    "/PF.UI.Infrastructure;component/HardwareImage/控制器.png")]
            public const string LightControllerError = "HW_LGT_001";
            #endregion

            #region 伺服轴 (AXIS)
            /// <summary>伺服轴触发限位保护</summary>
            [AlarmInfo("硬件异常", "伺服轴触发限位保护（PEL/MEL）", "Servo axis limit triggered", AlarmSeverity.Error,
    "1. 检查轴当前位置是否超出行程范围;\n" +
                "2. 手动将轴移离限位开关后点击【复位】;\n" +
                "3. 确认限位开关接线和信号极性是否正确;\n" +
                "4. 检查运动参数中行程保护设置是否合理;",
    50011, "Servo axis limit triggered",
    "/PF.UI.Infrastructure;component/HardwareImage/驱动器.png")]
            public const string AxisLimitError = "HW_AXIS_002";

            /// <summary>伺服轴运动完成等待超时</summary>
            [AlarmInfo("运动超时", "伺服轴运动完成等待超时", "Axis motion done timeout", AlarmSeverity.Error,
    "1. 检查伺服驱动器是否报警（查看驱动器面板代码）;\n" +
                "2. 检查轴当前是否卡在中途（机械干涉、摩擦过大）;\n" +
                "3. 手动点动该轴，确认运动是否正常;\n" +
                "4. 检查运动参数（速度/加速度）是否合理;\n" +
                "5. 复位后重新运行;",
    50012, "Axis motion done timeout",
    "/PF.UI.Infrastructure;component/HardwareImage/驱动器.png")]
            public const string AxisMoveTimeout = "HW_AXIS_003";

            /// <summary>伺服轴回原点完成等待超时</summary>
            [AlarmInfo("运动超时", "伺服轴回原点完成等待超时", "Axis homing done timeout", AlarmSeverity.Error,
    "1. 检查原点传感器信号是否正常;\n" +
                "2. 检查限位开关是否触发;\n" +
                "3. 确认回零方向与速度参数配置是否正确;\n" +
                "4. 手动移动轴后重新执行初始化;",
    50013, "Axis homing done timeout",
    "/PF.UI.Infrastructure;component/HardwareImage/驱动器.png")]
            public const string HomingTimeout = "HW_AXIS_004";

            /// <summary>伺服轴到位精度超限</summary>
            [AlarmInfo("定位异常", "伺服轴到位精度超限，实际位置与目标位置偏差过大", "Axis positioning accuracy exceeded", AlarmSeverity.Error,
    "1. 检查轴机械传动是否存在间隙或磨损;\n" +
                "2. 确认定位精度参数设置是否合理;\n" +
                "3. 检查伺服增益参数;\n" +
                "4. 复位后重新运行;",
    50014, "Axis positioning accuracy exceeded",
    "/PF.UI.Infrastructure;component/HardwareImage/驱动器.png")]
            public const string AxisMoveInaccuratePositioning = "HW_AXIS_005";

            /// <summary>伺服轴获取当前位置失败</summary>
            [AlarmInfo("定位异常", "伺服轴获取当前位置失败，无法进行定位精度校验", "Axis position read failed", AlarmSeverity.Error,
    "1. 检查伺服驱动器与运动控制卡通讯是否正常;\n" +
                "2. 确认轴编码器反馈信号是否正常;\n" +
                "3. 复位后重新运行;",
    50015, "Axis position read failed",
    "/PF.UI.Infrastructure;component/HardwareImage/驱动器.png")]
            public const string AxisGetCurrentPositionFailed = "HW_AXIS_006";
            #endregion

            #region 辅助编码器 (ENC)
            /// <summary>辅助编码器所在运动控制卡已断开</summary>
            [AlarmInfo("硬件异常", "辅助编码器所在运动控制卡已断开", "Aux encoder card disconnected", AlarmSeverity.Error,
    "1. 检查运动控制卡与工控机之间的总线连接是否松动或断开;\n" +
                "2. 检查运动控制卡供电是否正常;\n" +
                "3. 若辅助编码器挂在某根轴下，先确认该轴自身是否可正常连接;\n" +
                "4. 点击【复位】重新连接;",
    50026, "Aux encoder card disconnected",
    "/PF.UI.Infrastructure;component/HardwareImage/运动控制卡.png")]
            public const string AuxEncoderCardDisconnected = "HW_ENC_001";
            #endregion

            #region 模拟量模块 (AIO)
            /// <summary>模拟量模块所在板卡/IO 模块已断开，或所在板卡不支持模拟量</summary>
            [AlarmInfo("硬件异常", "模拟量模块不可用（所在板卡断开或不支持模拟量）", "Analog IO module unavailable", AlarmSeverity.Error,
    "1. 检查运动控制卡与工控机之间的总线连接是否松动或断开;\n" +
                "2. 若模拟量模块挂在某个 IO 模块下，先确认该 IO 模块自身是否可正常连接;\n" +
                "3. 报警信息为\"所在板卡不支持模拟量\"时，检查硬件配置的父设备是否填错;\n" +
                "4. 点击【复位】重新连接;",
    50029, "Analog IO module unavailable",
    "/PF.UI.Infrastructure;component/HardwareImage/IO模块.png")]
            public const string AnalogModuleUnavailable = "HW_AIO_001";

            /// <summary>模拟量通讯中断或数据过期（扫描型通讯类模拟量设备预留，当前版本未启用）</summary>
            [AlarmInfo("硬件异常", "模拟量通讯中断或数据过期", "Analog IO comm lost or data stale", AlarmSeverity.Error,
    "1. 检查模拟量模块通讯线（网线/485 线）是否松动;\n" +
                "2. 检查模块供电与通讯参数（站号、波特率、IP）是否正确;\n" +
                "3. 在通讯调试页面确认主站能正常收发;\n" +
                "4. 恢复后点击【复位】;",
    50030, "Analog IO comm lost or data stale",
    "/PF.UI.Infrastructure;component/HardwareImage/IO模块.png")]
            public const string AnalogCommLost = "HW_AIO_002";
            #endregion

            #region 通用设备 (DEV) —— BaseDevice 生命周期内置报警
            /// <summary>设备连接失败（重试次数用尽）</summary>
            [AlarmInfo("硬件异常", "设备连接失败（已重试）", "Device connect failed", AlarmSeverity.Error,
    "1. 查看报警详情中的设备名称;\n" +
                "2. 检查该设备供电、通讯线及通讯参数（IP/端口/串口/卡号）;\n" +
                "3. 在硬件调试页手动【连接】确认;\n" +
                "4. 排除后点击【复位】;",
    50031, "Device connect failed")]
            public const string DeviceConnectFailed = "HW_DEV_001";

            /// <summary>设备复位失败</summary>
            [AlarmInfo("硬件异常", "设备复位失败", "Device reset failed", AlarmSeverity.Error,
    "1. 查看日志中的复位失败原因;\n" +
                "2. 检查设备是否仍处于报警或断开状态;\n" +
                "3. 排除后再次点击【复位】;",
    50032, "Device reset failed")]
            public const string DeviceResetFailed = "HW_DEV_002";

            /// <summary>设备健康检查异常（健康检查代码本身抛出异常）</summary>
            [AlarmInfo("硬件异常", "设备健康检查异常", "Device health check error", AlarmSeverity.Error,
    "1. 查看日志中的异常信息;\n" +
                "2. 检查设备通讯是否正常;\n" +
                "3. 反复出现请联系开发人员;",
    50033, "Device health check error")]
            public const string DeviceHealthCheckError = "HW_DEV_003";
            #endregion
        }

       

        // ─────────────────────────────────────────────────────────────────────
        // 系统层 (SYS_*)
        // ─────────────────────────────────────────────────────────────────────
        /// <summary>
        /// 系统相关报警代码
        /// </summary>
        public static class System
        {
            /// <summary>系统初始化超时</summary>
            [AlarmInfo("系统异常", "系统初始化超时，硬件未全部就绪", "System init timeout, HW not ready", AlarmSeverity.Fatal,
    "1. 检查所有硬件设备连接状态;\n" +
                "2. 查看调试页面中各硬件连接指示灯;\n" +
                "3. 逐一排除连接失败的设备;\n" +
                "4. 全部就绪后点击【复位】按钮;",
    50016, "System init timeout, HW not ready")]
            public const string InitializationTimeout = "SYS_INIT_001";

            /// <summary>数据库写入失败</summary>
            [AlarmInfo("系统异常", "数据库写入失败", "Database write failed", AlarmSeverity.Error,
    "1. 检查程序运行目录磁盘空间是否充足;\n" +
                "2. 检查数据库文件是否被其他程序占用;\n" +
                "3. 以管理员权限重启软件;\n" +
                "4. 联系维护人员检查数据库文件完整性;",
    50017, "Database write failed")]
            public const string DatabaseWriteError = "SYS_DB_001";

            /// <summary>工站同步服务异常</summary>
            [AlarmInfo("系统异常", "工站同步服务异常", "Station sync service error", AlarmSeverity.Error,
    "1. 检查各工站状态机是否处于正常态;\n" +
                "2. 查看日志中工站异常原因;\n" +
                "3. 逐一复位各工站;\n" +
                "4. 重启同步服务（重启软件）;",
    50018, "Station sync service error")]
            public const string StationSyncError = "SYS_SYNC_001";

            /// <summary>
            /// 级联报警内部标识码。
            /// 仅用于主控级联 TriggerAlarm 时标识非根因报警，不应对外暴露。
            /// 与 StationSyncError（真实兜底报警码）严格区分，避免真实报警被静默吞没。
            /// </summary>
            public const string CascadeAlarm = "SYS_CASCADE_INTERNAL";

            /// <summary>
            /// 报警触发时上游未提供错误码的兜底占位码。
            /// 出现即表示某调用方触发报警时未传 errorCode，已降级处理以防报警被静默吞没。
            /// </summary>
            [AlarmInfo("系统异常", "报警触发时未提供错误码（已兜底）", "No error code provided", AlarmSeverity.Error,
    "1. 此报警表示某处触发报警时未携带错误码，已被框架兜底;\n" +
                "2. 记录复现步骤并联系开发人员排查触发点;\n" +
                "3. 复位后即可恢复;",
    50019, "No error code provided")]
            public const string UndefinedAlarm = "SYS_UNDEFINED_001";

            /// <summary>调试页面手动触发报警</summary>
            [AlarmInfo("调试测试", "调试页面手动触发的模拟报警", "Debug page manual test alarm", AlarmSeverity.Warning,
    "此为调试测试报警，复位后即可恢复;",
    50020, "Debug page manual test alarm")]
            public const string ManualTestAlarm = "SYS_TEST_001";


            /// <summary>状态机指针漂移，进入未定义步序</summary>
            [AlarmInfo("系统异常", "状态机指针漂移，进入未定义步序", "State machine undefined step", AlarmSeverity.Fatal,
    "1. 记录当前操作步骤并联系开发人员;\n" +
                "2. 查看日志中异常步序编号;\n" +
                "3. 重启软件后重新运行;\n" +
                "4. 提供日志文件给技术支持;",
    50021, "State machine undefined step")]
            public const string UndefinedStep = "SYS_SYNC_002";

            /// <summary>工站初始化失败（初始化钩子抛出异常；具体原因见报警的运行时信息）</summary>
            [AlarmInfo("系统异常", "工站初始化失败", "Station initialization failed", AlarmSeverity.Error,
    "1. 查看报警详情中的失败原因;\n" +
                "2. 检查该工站所用硬件是否已连接、是否有报警;\n" +
                "3. 排除后点击【复位】，再重新初始化;",
    50034, "Station initialization failed")]
            public const string StationInitFailed = "SYS_INIT_002";

            /// <summary>初始化结束后有工站未进入 Idle，或启动/续跑后有工站未进入 Running</summary>
            [AlarmInfo("系统异常", "有工站未进入预期状态（初始化/启动/续跑后）", "Station not in expected state", AlarmSeverity.Error,
    "1. 查看报警详情中的工站及其当前状态;\n" +
                "2. 在工站调试页确认该工站状态（是否被单独停止或未初始化）;\n" +
                "3. 复位后重新初始化;",
    50038, "Station not in expected state")]
            public const string StationNotReady = "SYS_INIT_003";

            /// <summary>工站复位失败（复位钩子抛出异常；具体原因见报警的运行时信息）</summary>
            [AlarmInfo("系统异常", "工站复位失败", "Station reset failed", AlarmSeverity.Error,
    "1. 查看报警详情中的失败原因;\n" +
                "2. 检查该工站所用硬件是否已连接、是否有报警;\n" +
                "3. 排除后再次点击【复位】;",
    50035, "Station reset failed")]
            public const string StationResetFailed = "SYS_RESET_001";

            /// <summary>全线复位超时</summary>
            [AlarmInfo("系统异常", "全线复位超时", "System reset timeout", AlarmSeverity.Error,
    "1. 查看日志确认哪个工站复位未完成;\n" +
                "2. 检查该工站复位动作（回原点等）是否卡住;\n" +
                "3. 排除后再次点击【复位】;",
    50036, "System reset timeout")]
            public const string ResetTimeout = "SYS_RESET_002";

            /// <summary>工站业务流程抛出未处理异常（具体原因见报警的运行时信息）</summary>
            [AlarmInfo("系统异常", "工站业务流程异常", "Station workflow exception", AlarmSeverity.Error,
    "1. 查看报警详情中的异常信息;\n" +
                "2. 记录当时的步序与操作，联系开发人员;\n" +
                "3. 复位后重新运行;",
    50037, "Station workflow exception")]
            public const string StationWorkflowException = "SYS_FLOW_001";

        }

        // ─────────────────────────────────────────────────────────────────────
        // 安全层 (SAFE_*)
        // ─────────────────────────────────────────────────────────────────────
        /// <summary>安全相关报警代码</summary>
        public static class Safety
        {
            /// <summary>安全门打开，设备已暂停（通用，适用于非独立通道）</summary>
            [AlarmInfo("安全防护", "安全门打开，设备已暂停", "Safety door open, paused", AlarmSeverity.Warning,
    "1. 确认人员已撤离设备操作区域;\n" +
                "2. 关闭安全门（报警将自动消除）;\n" +
                "3. 点击【启动】继续运行;\n" +
                "4. 如门锁无法正常关闭，请检查传感器接线;\n" +
                "5. 确认门锁信号正常后重新操作;",
    50022, "Safety door open, paused",
    "/PF.UI.Infrastructure;component/HardwareImage/安全门.png")]
            public const string SafeDoorOpen = "HW_SAFE_001";

            /// <summary>工位1安全门打开，设备已暂停</summary>
            [AlarmInfo("安全防护", "工位1安全门打开，设备已暂停", "Station 1 safety door open", AlarmSeverity.Warning,
    "1. 确认人员已撤离工位1操作区域;\n" +
                "2. 关闭工位1安全门（报警将自动消除）;\n" +
                "3. 点击【启动】继续运行;\n" +
                "4. 如门锁无法正常关闭，请检查传感器接线;\n" +
                "5. 确认门锁信号正常后重新操作;",
    50023, "Station 1 safety door open",
    "/PF.UI.Infrastructure;component/HardwareImage/安全门.png")]
            public const string SafeDoorOpen1 = "HW_SAFE_001_1";

            /// <summary>工位2安全门打开，设备已暂停</summary>
            [AlarmInfo("安全防护", "工位2安全门打开，设备已暂停", "Station 2 safety door open", AlarmSeverity.Warning,
    "1. 确认人员已撤离工位2操作区域;\n" +
                "2. 关闭工位2安全门（报警将自动消除）;\n" +
                "3. 点击【启动】继续运行;\n" +
                "4. 如门锁无法正常关闭，请检查传感器接线;\n" +
                "5. 确认门锁信号正常后重新操作;",
    50024, "Station 2 safety door open",
    "/PF.UI.Infrastructure;component/HardwareImage/安全门.png")]
            public const string SafeDoorOpen2 = "HW_SAFE_001_2";

            /// <summary>安全监控IO连续读取失败，安全门检测可能已失效</summary>
            [AlarmInfo("安全防护", "安全监控IO连续读取失败，安全门检测可能已失效", "Safety IO fail, door detect lost", AlarmSeverity.Fatal,
    "1. 立即检查 IO 模块连接状态;\n" +
                "2. 检查运动控制卡通讯是否正常;\n" +
                "3. 若无法恢复请立即停止设备;\n" +
                "4. 联系维护人员检查硬件;",
    50025, "Safety IO fail, door detect lost",
    "/PF.UI.Infrastructure;component/HardwareImage/安全门.png")]
            public const string MonitorFailure = "HW_SAFE_002";

            /// <summary>安全门未关闭或门锁未吸合，拒绝启动/继续动作</summary>
            [AlarmInfo("安全防护", "安全门未关闭或门锁未吸合，拒绝启动", "Door not closed or lock not engaged", AlarmSeverity.Warning,
    "1. 按报警信息中列出的门逐一确认已关闭;\n" +
                "2. 关门后重新执行【初始化】/【启动】，或重新按工位启动按钮 / 确认下料;\n" +
                "3. 若门已关闭仍报警，请检查门磁/门锁接线及门锁是否能吸合;",
    49001, "Door not closed or lock not engaged",
    "/PF.UI.Infrastructure;component/HardwareImage/安全门.png")]
            public const string DoorNotClosed = "HW_SAFE_003";

            /// <summary>门锁输出写入失败</summary>
            [AlarmInfo("安全防护", "门锁输出写入失败，门锁可能未生效", "Door lock output write failed", AlarmSeverity.Error,
    "1. 检查 IO 模块连接状态;\n" +
                "2. 检查门锁输出点位配置是否正确;\n" +
                "3. 在 IO 调试页手动验证门锁输出;",
    49002, "Door lock output write failed",
    "/PF.UI.Infrastructure;component/HardwareImage/安全门.png")]
            public const string DoorLockFailure = "HW_SAFE_004";

            /// <summary>停机后轴未在超时内停稳，门锁保持上锁</summary>
            [AlarmInfo("安全防护", "轴未停稳，安全门保持上锁", "Axes not halted, doors stay locked", AlarmSeverity.Warning,
    "1. 等待设备运动停止，停稳后门锁自动解锁、报警自动清除;\n" +
                "2. 若长时间未解锁，检查报警信息中列出的轴状态;\n" +
                "3. 必要时按急停后由维护人员处理;",
    49003, "Axes not halted, doors stay locked",
    "/PF.UI.Infrastructure;component/HardwareImage/安全门.png")]
            public const string DoorUnlockBlocked = "HW_SAFE_005";
        }

        // ─────────────────────────────────────────────────────────────────────
        // 受监控资源 (RES_*) —— MonitoredResourceBase 内置报警
        // 编号用 491xx：框架 500xx 号段与业务项目号段交错，不再往后追加
        // ─────────────────────────────────────────────────────────────────────
        /// <summary>
        /// 受监控资源（非硬件：外部进程、服务、通讯链路等）通用报警代码
        /// </summary>
        public static class Resource
        {
            /// <summary>资源健康检查异常（健康检查代码本身抛出异常）</summary>
            [AlarmInfo("资源异常", "资源健康检查异常", "Resource health check error", AlarmSeverity.Error,
    "1. 查看报警详情中的资源名称;\n" +
                "2. 查看日志中的异常信息;\n" +
                "3. 排除后点击【复位】;反复出现请联系开发人员;",
    49101, "Resource health check error")]
            public const string HealthCheckError = "RES_001";
        }

        // ─────────────────────────────────────────────────────────────────────
        // IO 输入屏蔽 (HW_IO_OVR_*) —— IIOSignalOverrideService 常驻提示
        // 编号用 493xx（同上，不再往 500xx 追加；492xx 是 PF.Vision.VisionMaster 的 VM_*）
        // ─────────────────────────────────────────────────────────────────────
        /// <summary>IO 输入屏蔽相关报警代码</summary>
        public static class IoOverride
        {
            /// <summary>有感应器处于屏蔽状态（强制亮 / 强制灭 / 按输出推断）。全部恢复后自动消除；人工清除不取消屏蔽。</summary>
            [AlarmInfo("硬件异常/IO", "感应器处于屏蔽状态", "Sensor input overridden", AlarmSeverity.Warning,
    "1. 报警详情列出被屏蔽的感应器;\n" +
                "2. 传感器修好后到【硬件调试 → IO 调试】恢复正常;\n" +
                "3. 屏蔽期间该感应器的真实信号不起作用，注意人工确认;",
    49301, "Sensor input overridden")]
            public const string InputOverridden = "HW_IO_OVR_001";
        }

        // ─────────────────────────────────────────────────────────────────────
        // 本机资源占用 (SYS_RES_*) —— 公共参数打开「资源超限时报警」后才会产生，编号用 494xx
        // ─────────────────────────────────────────────────────────────────────
        /// <summary>本机 CPU / 内存占用相关报警代码。占用降下来后自动消除。</summary>
        public static class SystemResource
        {
            /// <summary>整机 CPU 占用持续超过阈值</summary>
            [AlarmInfo("系统异常", "CPU 占用持续过高", "CPU usage too high", AlarmSeverity.Warning,
    "1. 报警详情列出整机占用和本程序占用;\n" +
                "2. 打开任务管理器，关闭占用高的无关软件;\n" +
                "3. 本程序占用高且长时间不下降时，停机后重启软件并联系开发人员;",
    49401, "CPU usage too high")]
            public const string CpuExceeded = "SYS_RES_001";

            /// <summary>整机内存占用持续超过阈值</summary>
            [AlarmInfo("系统异常", "内存占用持续过高", "Memory usage too high", AlarmSeverity.Warning,
    "1. 报警详情列出整机占用和本程序占用;\n" +
                "2. 打开任务管理器，关闭占用高的无关软件;\n" +
                "3. 本程序占用持续上涨时，停机后重启软件并联系开发人员;",
    49402, "Memory usage too high")]
            public const string MemoryExceeded = "SYS_RES_002";
        }    }

    
}
