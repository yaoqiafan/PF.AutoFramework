using PF.Core.Constants;
using PF.Core.Entities.Communication.FileTransfer;
using PF.Core.Enums.FileTransfer;
using PF.Core.Interfaces.Communication;
using PF.Core.Interfaces.Logging;
using PF.Infrastructure.Configuration;
using System.IO.Ports;
using System.Text.Json;

namespace PF.Infrastructure.Communication
{
    /// <summary>
    /// 框架标准通讯实例的工厂，名称见 <see cref="CommunicationKeys"/>。
    /// PFApplicationBase 启动时自动注册，之后才执行项目的 RegisterCommunicationFactories，同名时以项目的为准。
    /// </summary>
    public static class StandardCommunicationFactories
    {
        /// <summary>注册全部标准通讯工厂。</summary>
        public static void RegisterStandardFactories(this ICommunicationManagerService commManager, ILogService logger)
        {
            commManager.RegisterFactory(CommunicationKeys.TcpServer, cfg => new TCP.TcpServer(cfg.DisplayName, cfg.InstanceId, logger)
            {
                BindIp = cfg.ConnectionParameters.GetText("IP", "0.0.0.0"),
                BindPort = cfg.ConnectionParameters.GetInt("Port", 0),
                Backlog = cfg.ConnectionParameters.GetInt("Backlog", 10)
            });

            commManager.RegisterFactory(CommunicationKeys.TcpClient, cfg => new TCP.TCPClient(cfg.DisplayName, cfg.InstanceId, logger)
            {
                TargetServerIp = cfg.ConnectionParameters.GetText("ServerIp", string.Empty),
                TargetServerPort = cfg.ConnectionParameters.GetInt("ServerPort", 0)
            });

            commManager.RegisterFactory(CommunicationKeys.FileTransferChannel, cfg =>
                new FileTransfer.FileTransferChannel(ReadFileTransferOptions(cfg.ConnectionParameters), cfg.InstanceId, logger));

            // 通用串口：只做透明收发，不解析协议，协议语义留给使用它的设备（如海康串口光源控制器）
            commManager.RegisterFactory(CommunicationKeys.SerialPort, cfg =>
            {
                var s = ReadSerialSettings(cfg.ConnectionParameters);
                return new Serial.SerialPortCommunication(
                    s.PortName, s.BaudRate, s.Parity, s.DataBits, s.StopBits, cfg.InstanceId, cfg.DisplayName, logger);
            });

            commManager.RegisterFactory(CommunicationKeys.ModbusRtuMaster, cfg =>
            {
                var s = ReadSerialSettings(cfg.ConnectionParameters);
                var master = new Modbus.ModbusRtuMaster(
                    s.PortName, s.BaudRate, cfg.InstanceId, s.Parity, s.DataBits, s.StopBits, logger);
                var o = ReadModbusOptions(cfg.ConnectionParameters);
                if (o.TimeoutMs is int t) master.TimeoutMs = t;
                if (o.AutoReconnect is bool a) master.AutoReconnect = a;
                if (o.ReconnectIntervalMs is int r) master.ReconnectIntervalMs = r;
                return master;
            });

            commManager.RegisterFactory(CommunicationKeys.ModbusTcpMaster, cfg =>
            {
                var p = cfg.ConnectionParameters;
                int port = p.TryGetValue("Port", out var raw) && int.TryParse(raw, out var v) ? v : 502;
                var master = new Modbus.ModbusTcpMaster(p.GetText("IP", string.Empty)!, port, cfg.InstanceId, logger);
                var o = ReadModbusOptions(p);
                if (o.TimeoutMs is int t) master.TimeoutMs = t;
                if (o.AutoReconnect is bool a) master.AutoReconnect = a;
                if (o.ReconnectIntervalMs is int r) master.ReconnectIntervalMs = r;
                return master;
            });
        }

        private static FileTransferOptions ReadFileTransferOptions(Dictionary<string, string> p)
        {
            var role = Enum.Parse<FileTransferRole>(p.GetValueOrDefault("Role", nameof(FileTransferRole.Server)));
            var links = JsonSerializer.Deserialize<List<FileTransferLinkEndpoint>>(p.GetValueOrDefault("LinksJson", "[]")) ?? new();

            // 可选键缺省或非法时沿用 FileTransferOptions 的默认值（借一个临时实例取，不在这里复写默认字面量）
            var defaults = new FileTransferOptions { Role = role, Links = links };
            return new FileTransferOptions
            {
                Role = role,
                Links = links,
                ReceiveDirectory = p.GetText("ReceiveDirectory", defaults.ReceiveDirectory),
                InMemoryReceiveThresholdBytes =
                    p.TryGetValue("InMemoryReceiveThresholdMb", out var mbText) && int.TryParse(mbText, out var mb) && mb > 0
                        ? mb * 1024L * 1024
                        : defaults.InMemoryReceiveThresholdBytes,
                OnLaneFailure = Enum.TryParse<LaneFailurePolicy>(p.GetValueOrDefault("OnLaneFailure"), true, out var policy)
                    ? policy
                    : defaults.OnLaneFailure
            };
        }

        /// <summary>串口帧参数，缺省或非法时为 9600 N81。</summary>
        private static (string PortName, int BaudRate, Parity Parity, int DataBits, StopBits StopBits) ReadSerialSettings(
            Dictionary<string, string> p)
        {
            int baudRate = p.TryGetValue("BaudRate", out var br) && int.TryParse(br, out var brv) ? brv : 9600;
            var parity = p.TryGetValue("Parity", out var pa) && Enum.TryParse<Parity>(pa, true, out var pav) ? pav : Parity.None;
            int dataBits = p.TryGetValue("DataBits", out var db) && int.TryParse(db, out var dbv) ? dbv : 8;
            var stopBits = p.TryGetValue("StopBits", out var sb) && Enum.TryParse<StopBits>(sb, true, out var sbv) ? sbv : StopBits.One;
            return (p.GetText("PortName", string.Empty)!, baudRate, parity, dataBits, stopBits);
        }

        /// <summary>Modbus 主站的可选键，缺省或非法时返回 null，保留实现内的默认值（1000ms / true / 5000ms）。</summary>
        private static (int? TimeoutMs, bool? AutoReconnect, int? ReconnectIntervalMs) ReadModbusOptions(Dictionary<string, string> p)
        {
            int? timeout = p.TryGetValue("TimeoutMs", out var to) && int.TryParse(to, out var tov) && tov > 0 ? tov : null;
            bool? autoReconnect = p.TryGetValue("AutoReconnect", out var ar) && bool.TryParse(ar, out var arv) ? arv : null;
            int? interval = p.TryGetValue("ReconnectIntervalMs", out var ri) && int.TryParse(ri, out var riv) && riv > 0 ? riv : null;
            return (timeout, autoReconnect, interval);
        }
    }
}
