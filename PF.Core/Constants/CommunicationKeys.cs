namespace PF.Core.Constants
{
    /// <summary>
    /// 框架标准通讯实例的实现类名称（通讯工厂 key），用于 <c>CommunicationConfig.ImplementationClassName</c>，
    /// 即 Config.xlsx「通讯实例」表的「实现类」列。名称不一定等于 C# 类名，一律以这里为准；已发布的值不能修改。
    /// </summary>
    public static class CommunicationKeys
    {
        /// <summary>TCP 服务端。连接参数：IP（默认 0.0.0.0）、Port、Backlog（默认 10）</summary>
        public const string TcpServer = "TcpServer";

        /// <summary>TCP 客户端。连接参数：ServerIp、ServerPort</summary>
        public const string TcpClient = "TcpClient";

        /// <summary>
        /// 文件传输通道。连接参数：Role（Server / Client）、LinksJson、ReceiveDirectory、InMemoryReceiveThresholdMb、
        /// OnLaneFailure（FailFast / RerouteToSurvivingLanes）
        /// </summary>
        public const string FileTransferChannel = "FileTransferChannel";

        /// <summary>串口（透明收发）。连接参数：PortName、BaudRate（默认 9600）、Parity、DataBits、StopBits（默认 N81）</summary>
        public const string SerialPort = "SerialPort";

        /// <summary>Modbus RTU 主站。连接参数同 <see cref="SerialPort"/>，另有 TimeoutMs、AutoReconnect、ReconnectIntervalMs</summary>
        public const string ModbusRtuMaster = "ModbusRtuMaster";

        /// <summary>Modbus TCP 主站。连接参数：IP、Port（默认 502）、TimeoutMs、AutoReconnect、ReconnectIntervalMs</summary>
        public const string ModbusTcpMaster = "ModbusTcpMaster";
    }
}
