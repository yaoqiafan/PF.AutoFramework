namespace PF.Core.Constants
{
    /// <summary>
    /// 框架标准硬件的实现类名称（硬件工厂 key），用于 <c>HardwareConfig.ImplementationClassName</c>，
    /// 即 Config.xlsx「硬件设备」表的「实现类」列。
    /// <para>
    /// 名称不一定等于 C# 类名（如 <see cref="LTDMCMotionCard"/>、<see cref="CTS_LightController"/>），一律以这里为准。
    /// 现场数据库里存的就是这些字符串，已发布的值不能修改。
    /// </para>
    /// <para>项目自己的设备不用加到这里，在 App 的 RegisterHardwareFactories 里自定名称即可。</para>
    /// </summary>
    public static class HardwareKeys
    {
        /// <summary>雷赛运动控制卡。连接参数：CardIndex</summary>
        public const string LTDMCMotionCard = "LTDMCMotionCard";

        /// <summary>EtherCAT 伺服轴，父设备为运动控制卡。连接参数：AxisIndex、AxisParam（JSON）</summary>
        public const string EtherCatAxis = "EtherCatAxis";

        /// <summary>EtherCAT 数字 IO，父设备为运动控制卡。连接参数：InPutCount、OutPutCount</summary>
        public const string EtherCatIO = "EtherCatIO";

        /// <summary>辅助编码器，父设备为运动控制卡或轴。连接参数：Channel、Multiplier（默认 2）</summary>
        public const string EtherCatAuxEncoder = "EtherCatAuxEncoder";

        /// <summary>模拟量模块，父设备为运动控制卡或 IO 模块。连接参数：NodeId（留空 = 板卡本体）、Channels（通道表 JSON）</summary>
        public const string EtherCatAnalogIO = "EtherCatAnalogIO";

        /// <summary>
        /// 海康读码器（SDK 版，推荐）。连接参数：IP、TimeOutMs、UserSet（默认 1）、FrameCollectMs（默认 0），
        /// 异常图保存 ImageSaveMode、ImageSaveDir、ImageRetentionDays、ImageSaveNormalSample
        /// </summary>
        public const string MvCodeReaderBarcodeScan = "MvCodeReaderBarcodeScan";

        /// <summary>海康读码器（TCP 透传版，已弃用，仅兼容老配置）。连接参数：TriggerCommInstanceId、UserPowerCommInstanceId、TimeOutMs</summary>
        public const string HKBarcodeScan = "HKBarcodeScan";

        /// <summary>基恩士读码器（SDK 版）。连接参数：IP、TimeOutMs</summary>
        public const string KeyenceBarcodeScan = "KeyenceBarcodeScan";

        /// <summary>基恩士 VS 系列智能相机。连接参数：CommInstanceId（TcpClient 通讯实例）、TimeOutms</summary>
        public const string KeyenceIntelligentCamera = "KeyenceIntelligentCamera";

        /// <summary>基恩士 IV 系列智能相机。连接参数：CommInstanceId（TcpClient 通讯实例）、TimeOutms</summary>
        public const string KeyenceIntelligent_IVCamera = "KeyenceIntelligent_IVCamera";

        /// <summary>
        /// 海康网络摄像机。连接参数：IP、Port（默认 8000）、UserName、Password、Channel（0 = 自动）、
        /// CaptureBufferMB（默认 8）、SaveFormat（默认 Jpeg）、SaveDirectory
        /// </summary>
        public const string HikNetworkCamera = "HikNetworkCamera";

        /// <summary>海康图像采集卡。连接参数：SerialNumber、Index</summary>
        public const string HikFrameGrabberCard = "HikFrameGrabberCard";

        /// <summary>
        /// 海康线阵相机，父设备填采集卡则走采集卡链路，留空为网口 / USB 直连。
        /// 连接参数：SerialNumber、Index、ImageNodeNum（默认 3）、LineSpacingUm
        /// </summary>
        public const string HikLineScanCamera = "HikLineScanCamera";

        /// <summary>康视达光源控制器。连接参数：COM、ChannelCount（默认 4）</summary>
        public const string CTS_LightController = "CTS_LightController";

        /// <summary>海康串口光源控制器。连接参数：CommInstanceId（SerialPort 通讯实例）、ChannelCount（默认 4）</summary>
        public const string HikComLightController = "HikComLightController";
    }
}
