using PF.Core.Constants;
using PF.Core.Enums.Hardware.Vision;
using PF.Core.Interfaces.Communication;
using PF.Core.Interfaces.Communication.Serial;
using PF.Core.Interfaces.Communication.TCP;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Device.Hardware.Motor.Basic;
using PF.Core.Interfaces.Logging;
using PF.Infrastructure.Configuration;
using PF.Infrastructure.Hardware.BarcodeScan;
using PF.Infrastructure.Hardware.IO.Analog;
using System.Text.Json;

namespace PF.Infrastructure.Hardware
{
    /// <summary>
    /// 框架标准硬件的工厂，名称见 <see cref="HardwareKeys"/>。
    /// PFApplicationBase 启动时自动注册，之后才执行项目的 RegisterHardwareFactories，同名时以项目的为准。
    /// <para>
    /// 驱动新增连接参数时在这里读取，各项目升级框架即可生效，不用改项目代码。
    /// </para>
    /// <para>
    /// 必须写成 lambda，不要改成 <c>Xxx.Create</c> 这样的方法组：方法组在注册时就会加载驱动类型及其引用的厂商 DLL，
    /// 没装该厂商 SDK 包的项目会启动失败；lambda 到真正创建设备时才加载。
    /// </para>
    /// </summary>
    public static class StandardHardwareFactories
    {
        /// <summary>注册全部标准硬件工厂。</summary>
        /// <param name="hwManager">硬件管理服务</param>
        /// <param name="commManager">通讯管理服务，供走通讯实例的设备按 InstanceId 取用</param>
        /// <param name="logger">日志服务</param>
        public static void RegisterStandardFactories(
            this IHardwareManagerService hwManager, ICommunicationManagerService commManager, ILogService logger)
        {
            RegisterMotion(hwManager, logger);
            RegisterBarcodeScanners(hwManager, commManager, logger);
            RegisterCameras(hwManager, commManager, logger);
            RegisterLights(hwManager, commManager, logger);
        }

        private static void RegisterMotion(IHardwareManagerService hwManager, ILogService logger)
        {
            hwManager.RegisterFactory(HardwareKeys.LTDMCMotionCard, cfg => new Card.LTDMC.LTMDCMotionCard(
                cfg.ConnectionParameters.GetInt("CardIndex", 0), cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, logger));

            hwManager.RegisterFactory(HardwareKeys.EtherCatAxis, cfg =>
            {
                var axisParam = cfg.ConnectionParameters.TryGetValue("AxisParam", out var json)
                    ? JsonSerializer.Deserialize<AxisParam>(json) ?? new AxisParam()
                    : new AxisParam();
                return new Motor.EtherCatAxis(cfg.DeviceId, cfg.ConnectionParameters.GetInt("AxisIndex", 0), axisParam,
                    cfg.DeviceName, cfg.IsSimulated, logger, ConstGlobalParam.ConfigPath);
            });

            hwManager.RegisterFactory(HardwareKeys.EtherCatIO, cfg => new IO.EtherCatIO(
                cfg.ConnectionParameters.GetInt("InPutCount", 0), cfg.ConnectionParameters.GetInt("OutPutCount", 0),
                cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, logger));

            // 父设备填运动控制卡 = 单独使用，填轴 = 随该轴分组，由 HardwareManagerService 按 IEncoderCarrier 自动挂载
            hwManager.RegisterFactory(HardwareKeys.EtherCatAuxEncoder, cfg => new Encoder.EtherCatAuxEncoder(
                cfg.DeviceId, cfg.DeviceName, cfg.ConnectionParameters.GetInt("Channel", 0),
                cfg.ConnectionParameters.GetDouble("Multiplier", 2), cfg.IsSimulated, logger));

            // 父设备填运动控制卡 = 单独使用，填 IO 模块 = 随其分组（不继承节点号）。NodeId 留空 = 板卡本体 AD/DA
            hwManager.RegisterFactory(HardwareKeys.EtherCatAnalogIO, cfg =>
            {
                cfg.ConnectionParameters.TryGetValue(AnalogChannelJson.NodeIdKey, out var nodeText);
                if (!AnalogChannelJson.TryParseNodeId(nodeText, out var nodeId))
                    throw new InvalidOperationException($"模拟量设备 [{cfg.DeviceId}] 的节点号 '{nodeText}' 不是非负整数（留空表示板卡本体）");

                cfg.ConnectionParameters.TryGetValue(AnalogChannelJson.ChannelsKey, out var channelsJson);
                var channels = AnalogChannelJson.Parse(channelsJson, msg => logger.Error($"[{cfg.DeviceName}] {msg}"));
                return new EtherCatAnalogIO(cfg.DeviceId, cfg.DeviceName, nodeId, channels, cfg.IsSimulated, logger);
            });
        }

        private static void RegisterBarcodeScanners(
            IHardwareManagerService hwManager, ICommunicationManagerService commManager, ILogService logger)
        {
            hwManager.RegisterFactory(HardwareKeys.MvCodeReaderBarcodeScan, cfg =>
            {
                var p = cfg.ConnectionParameters;
                // 用户参数组未配置或填写非法时按 1；-1 表示不加载
                int userSet = p.TryGetValue("UserSet", out var us) && int.TryParse(us, out var parsed) ? parsed : 1;
                return new BarcodeScan.Hikvision.MvCodeReaderBarcodeScan(p.GetText("IP"), p.GetInt("TimeOutMs", 0),
                    cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, logger, userSet)
                {
                    // 默认 0 = 收到首帧立即返回；读码器一次触发输出多帧时在硬件参数里设置
                    FrameCollectMs = p.GetInt("FrameCollectMs", 0),
                    ImageSave = BarcodeImageSaveOptions.FromParameters(p)
                };
            });

            // 两条 TCP 通道由通讯管理服务创建（AutoStart=false），连接时机由设备自己驱动
            hwManager.RegisterFactory(HardwareKeys.HKBarcodeScan, cfg =>
            {
                var p = cfg.ConnectionParameters;
                var trigger = commManager.GetCommunication<IClient>(p.GetRequired("TriggerCommInstanceId", cfg.DeviceId));
                var userPower = commManager.GetCommunication<IClient>(p.GetRequired("UserPowerCommInstanceId", cfg.DeviceId));
#pragma warning disable CS0618 // 已弃用，仅兼容现网 "HKBarcodeScan" 配置
                return new BarcodeScan.HKRobot.HKBarcodeScan(trigger, userPower, p.GetInt("TimeOutMs", 0),
                    cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, logger);
#pragma warning restore CS0618
            });

            hwManager.RegisterFactory(HardwareKeys.KeyenceBarcodeScan, cfg => new BarcodeScan.Keyence.KeyenceBarcodeScan(
                cfg.ConnectionParameters.GetText("IP"), cfg.ConnectionParameters.GetInt("TimeOutMs", 0),
                cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, logger));
        }

        private static void RegisterCameras(
            IHardwareManagerService hwManager, ICommunicationManagerService commManager, ILogService logger)
        {
            hwManager.RegisterFactory(HardwareKeys.KeyenceIntelligentCamera, cfg =>
                new Camera.IntelligentCamera.Keyence.KeyenceIntelligentCamera(
                    commManager.GetCommunication<IClient>(cfg.ConnectionParameters.GetRequired("CommInstanceId", cfg.DeviceId)),
                    cfg.ConnectionParameters.GetInt("TimeOutms", 0), cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, logger));

            hwManager.RegisterFactory(HardwareKeys.KeyenceIntelligent_IVCamera, cfg =>
                new Camera.IntelligentCamera.Keyence.KeyenceIntelligent_IVCamera(
                    commManager.GetCommunication<IClient>(cfg.ConnectionParameters.GetRequired("CommInstanceId", cfg.DeviceId)),
                    cfg.ConnectionParameters.GetInt("TimeOutms", 0), cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, logger));

            // 原生库由 PF.Vendor.Infrastructure ≥ 1.3.0 提供
            hwManager.RegisterFactory(HardwareKeys.HikNetworkCamera, cfg =>
            {
                var p = cfg.ConnectionParameters;
                // 格式名拼错时回退 Jpeg，不让一个笔误阻断设备实例化
                var format = Enum.TryParse<ImageFileFormat>(p.GetText("SaveFormat"), true, out var f) ? f : ImageFileFormat.Jpeg;
                return new Camera.Network.Hikvision.HikNetworkCamera(
                    p.GetValueOrDefault("IP"), p.GetInt("Port", 8000), p.GetValueOrDefault("UserName"), p.GetValueOrDefault("Password"),
                    p.GetInt("Channel", 0), p.GetInt("CaptureBufferMB", 8),
                    cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, logger, format, p.GetValueOrDefault("SaveDirectory"));
            });

            // CameraLink 相机的帧长 / 帧触发落在采集卡上，采集卡是独立的顶级设备，由拓扑初始化保证先于相机
            hwManager.RegisterFactory(HardwareKeys.HikFrameGrabberCard, cfg => new FrameGrabber.Hikvision.HikFrameGrabberCard(
                cfg.ConnectionParameters.GetText("SerialNumber"), cfg.ConnectionParameters.GetInt("Index", 0),
                cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, logger));

            hwManager.RegisterFactory(HardwareKeys.HikLineScanCamera, cfg =>
            {
                var p = cfg.ConnectionParameters;
                // 像素精度（μm/行）：非编码器直连时相机算不出行间距，由这里配置，线扫模组据此校验曝光不超过行周期
                double lineSpacingUm = p.TryGetValue("LineSpacingUm", out var ls) && double.TryParse(ls,
                    System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var lsv) ? lsv : 0;
                // ImageNodeNum 直接决定 SDK 内存占用（≈ 单帧字节数 × 本值），大帧时要按实际调小
                return new Camera.LineScan.Hikvision.HikLineScanCamera(
                    p.GetText("SerialNumber"), p.GetInt("Index", 0), p.GetInt("ImageNodeNum", 3),
                    cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, logger, lineSpacingUm);
            });
        }

        private static void RegisterLights(
            IHardwareManagerService hwManager, ICommunicationManagerService commManager, ILogService logger)
        {
            hwManager.RegisterFactory(HardwareKeys.CTS_LightController, cfg => new LightController.CTS.CTSLightController(
                cfg.ConnectionParameters.GetText("COM"), cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, logger,
                cfg.ConnectionParameters.GetInt("ChannelCount", 4)));

            // 串口由通讯层持有（CommInstanceId 指向一条 SerialPort 通讯实例），设备只管协议
            hwManager.RegisterFactory(HardwareKeys.HikComLightController, cfg => new LightController.HikCom.HikComLightController(
                commManager.GetCommunication<ISerialCommunication>(cfg.ConnectionParameters.GetRequired("CommInstanceId", cfg.DeviceId)),
                cfg.DeviceId, cfg.DeviceName, cfg.IsSimulated, logger, cfg.ConnectionParameters.GetInt("ChannelCount", 4)));
        }
    }
}
