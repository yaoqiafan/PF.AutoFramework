using System.Collections.Generic;

// ⚠️ 本文件同时编译进主程序侧（net8，System.Text.Json）和 worker（net48，Newtonsoft.Json，链接编译）：
//    - 只用两边都有的 C# 语法（不用 init / record / required）；
//    - 只用公开的 get/set 属性（System.Text.Json 默认不序列化字段）；
//    - 枚举一律按整数传；浮点数里可能出现 NaN，两端都按字符串 "NaN" 读写（见两端的序列化设置）。
//    改了消息结构就把 ProtocolVersion 加 1，两端一起发布。移植自 WinForms 仓库，之后各自维护，不跨仓库引用。
namespace PF.Vision.VisionMaster.Protocol
{
    /// <summary>主程序与 worker 之间的协议常量。</summary>
    internal static class WorkerProtocol
    {
        /// <summary>
        /// 协议版本。连接后 Ping 时比对，不一致就拒绝使用该 worker 并报警（worker 与主程序版本不一致）。
        /// </summary>
        public const int Version = 2;   // 2：结果增加 CIRCLE / LINE / ROIANNULUS

        /// <summary>命名管道与共享内存名前缀（与 WinForms 版的 "PF.Vision." 区分开）。</summary>
        public const string NamePrefix = "PF.VisionMaster.";

        /// <summary>worker 可执行文件名。</summary>
        public const string WorkerExeName = "PF.VisionMaster.Worker.exe";

        /// <summary>主程序输出目录下存放 worker 的子目录名。</summary>
        public const string WorkerSubDirectory = "VisionWorker";

        /// <summary>worker 退出码：无法加载 VisionMaster SDK（本机未安装运行时，或版本 / 位数不符）。</summary>
        public const int ExitCodeSdkMissing = 3;
    }

    /// <summary>主程序发给 worker 的命令。</summary>
    internal static class WorkerCommands
    {
        public const string Ping = "Ping";
        public const string LoadSolution = "LoadSolution";
        public const string CloseSolution = "CloseSolution";
        public const string DescribeSolution = "DescribeSolution";
        public const string Run = "Run";
        public const string ListModules = "ListModules";
        public const string ListOutputs = "ListOutputs";
        public const string Shutdown = "Shutdown";
    }

    /// <summary>worker 消息种类。</summary>
    internal static class WorkerMessageKinds
    {
        /// <summary>对某条请求的应答（按 Id 对应）。</summary>
        public const string Response = "Response";

        /// <summary>worker 主动推送的事件（SDK 回调转发），Id 为 0。</summary>
        public const string Event = "Event";
    }

    /// <summary>worker 主动推送的事件名（<see cref="WorkerMessage.Command"/>）。</summary>
    internal static class WorkerEvents
    {
        /// <summary>相机上下线（<see cref="CameraStatusEvent"/>）。</summary>
        public const string CameraConnectStatus = "CameraConnectStatus";

        /// <summary>加密狗状态变化（<see cref="DongleEvent"/>）。</summary>
        public const string Dongle = "Dongle";

        /// <summary>VisionMaster 服务进程断线或崩溃（单进程版本不触发）。</summary>
        public const string ServerStatus = "ServerStatus";

        /// <summary>VisionMaster 代理进程崩溃（单进程版本不触发）。</summary>
        public const string ProxyCrash = "ProxyCrash";

        /// <summary>方案加载进度（<see cref="LoadProgressEvent"/>）。</summary>
        public const string LoadProgress = "LoadProgress";
    }

    /// <summary>worker 侧错误码（<see cref="WorkerMessage.ErrorCode"/>）中由 worker 自己定义的几种。</summary>
    internal static class WorkerErrorCodes
    {
        /// <summary>请求不合法（流程不存在、取图方式与请求不符、图像数据不对等），不是 worker 故障。</summary>
        public const string InvalidRequest = "InvalidRequest";

        /// <summary>尚未加载方案。</summary>
        public const string NoSolution = "NoSolution";
    }

    /// <summary>请求信封。一行一条 UTF-8 JSON。</summary>
    internal sealed class WorkerRequest
    {
        public int Id { get; set; }
        public string Command { get; set; } = "";
        public int ProtocolVersion { get; set; } = WorkerProtocol.Version;
        public string? PayloadJson { get; set; }
    }

    /// <summary>worker 发出的消息信封：应答或事件。</summary>
    internal sealed class WorkerMessage
    {
        /// <summary><see cref="WorkerMessageKinds"/>。旧端没有这个字段时按应答处理。</summary>
        public string Kind { get; set; } = WorkerMessageKinds.Response;

        /// <summary>应答对应的请求 Id；事件为 0。</summary>
        public int Id { get; set; }

        /// <summary>事件名（仅事件）。</summary>
        public string? Command { get; set; }

        public int ProtocolVersion { get; set; } = WorkerProtocol.Version;
        public bool Ok { get; set; }
        public string? ErrorCode { get; set; }
        public string? ErrorMessage { get; set; }
        public string? PayloadJson { get; set; }
    }

    // ── Ping ───────────────────────────────────────────────────────────────

    internal sealed class PingResult
    {
        public int ProtocolVersion { get; set; }
        public string WorkerVersion { get; set; } = "";
        public string SdkVersion { get; set; } = "";
        public int ProcessId { get; set; }
    }

    // ── 方案 ───────────────────────────────────────────────────────────────

    internal sealed class LoadSolutionPayload
    {
        public string Path { get; set; } = "";
        public string Password { get; set; } = "";
    }

    internal sealed class LoadSolutionResult
    {
        public double LoadMs { get; set; }

        /// <summary>加载时报错的模块（OnModelLoadWarnEvent，常见原因：授权不含该模块类别）。</summary>
        public List<string> ModuleLoadWarnings { get; set; } = new List<string>();

        /// <summary>加载过程中上线的相机序列号（相机连接状态事件里看到的），用于相机归属检查。</summary>
        public List<string> CameraSerials { get; set; } = new List<string>();
    }

    internal sealed class SolutionDescription
    {
        public string SolutionPath { get; set; } = "";
        public List<ProcedureDescription> Procedures { get; set; } = new List<ProcedureDescription>();
        public List<string> CameraSerials { get; set; } = new List<string>();
    }

    internal sealed class ProcedureDescription
    {
        public string Name { get; set; } = "";
        public List<ImageSourceDescription> ImageSources { get; set; } = new List<ImageSourceDescription>();
    }

    internal sealed class ImageSourceDescription
    {
        public string ModuleName { get; set; } = "";

        /// <summary>方案保存时的取图方式，<see cref="ImageSourceModes"/>。</summary>
        public string Mode { get; set; } = "";
    }

    /// <summary>图像源保存时的取图方式（字符串传输，旧端遇到不认识的值按 Unknown 处理）。</summary>
    internal static class ImageSourceModes
    {
        public const string Sdk = "SDK";
        public const string LocalImage = "LocalImage";
        public const string Camera = "Camera";
        public const string Unknown = "Unknown";
    }

    internal sealed class ListModulesPayload
    {
        public string ProcedureName { get; set; } = "";
    }

    internal sealed class ListOutputsPayload
    {
        public string ProcedureName { get; set; } = "";
        public string ModuleName { get; set; } = "";
    }

    internal sealed class IoInfo
    {
        public string Name { get; set; } = "";
        public string TypeName { get; set; } = "";
    }

    // ── 执行 ───────────────────────────────────────────────────────────────

    /// <summary>传输用图像：Format 1 = Mono8，2 = RGB24（R、G、B 顺序）。</summary>
    internal sealed class WireImage
    {
        public const int FormatMono8 = 1;
        public const int FormatRgb24 = 2;

        public int Width { get; set; }
        public int Height { get; set; }
        public int Format { get; set; } = FormatRgb24;

        /// <summary>像素；走共享内存时为空，由 worker 从槽位里取。</summary>
        public byte[]? Pixels { get; set; }

        public int BytesPerPixel => Format == FormatRgb24 ? 3 : 1;
    }

    internal sealed class RunPayload
    {
        public string ProcedureName { get; set; } = "";

        /// <summary>程序传图时喂给哪个图像源模块；不传图为空。</summary>
        public string? ImageSourceModuleName { get; set; }

        public WireImage? Image { get; set; }

        /// <summary>要采集全部输出的模块。</summary>
        public List<string> OutputModules { get; set; } = new List<string>();

        /// <summary>要取回的图像输出："模块名.输出名"。</summary>
        public List<string> OutputImages { get; set; } = new List<string>();

        public string? FrameChannelName { get; set; }
        public int FrameSlotIndex { get; set; } = -1;
    }

    /// <summary>worker 判定的失败类型（字符串传输）。</summary>
    internal static class RunFailureKinds
    {
        public const string None = "None";
        public const string ImageAcquireFailed = "ImageAcquireFailed";
        public const string AlgorithmFailed = "AlgorithmFailed";
    }

    internal sealed class RunResultPayload
    {
        /// <summary>流程是否执行正常（VmProcedure.GetIsExecuteNormal() == 1）。</summary>
        public bool ExecuteNormal { get; set; } = true;

        /// <summary><see cref="RunFailureKinds"/>。</summary>
        public string FailureKind { get; set; } = RunFailureKinds.None;

        public List<ModuleError> ModuleErrors { get; set; } = new List<ModuleError>();

        public Dictionary<string, int[]> IntValues { get; set; } = new Dictionary<string, int[]>();
        public Dictionary<string, float[]> FloatValues { get; set; } = new Dictionary<string, float[]>();
        public Dictionary<string, string[]> StringValues { get; set; } = new Dictionary<string, string[]>();
        public Dictionary<string, WireRect[]> RectValues { get; set; } = new Dictionary<string, WireRect[]>();
        public Dictionary<string, WirePoint[]> PointValues { get; set; } = new Dictionary<string, WirePoint[]>();
        public Dictionary<string, WirePoint[][]> PointSetValues { get; set; } = new Dictionary<string, WirePoint[][]>();
        public Dictionary<string, WireCircle[]> CircleValues { get; set; } = new Dictionary<string, WireCircle[]>();
        public Dictionary<string, WireLine[]> LineValues { get; set; } = new Dictionary<string, WireLine[]>();
        public Dictionary<string, WireAnnulus[]> AnnulusValues { get; set; } = new Dictionary<string, WireAnnulus[]>();
        public Dictionary<string, WireImage> ImageValues { get; set; } = new Dictionary<string, WireImage>();

        /// <summary>分段耗时（毫秒）：FrameMs / FeedMs / ClearMs / RunMs / CheckMs / CollectMs / ParseMs。</summary>
        public Dictionary<string, float> Timings { get; set; } = new Dictionary<string, float>();
    }

    internal sealed class ModuleError
    {
        public string ModuleName { get; set; } = "";
        public string DisplayName { get; set; } = "";
        public int ErrorCode { get; set; }
    }

    internal sealed class WireRect
    {
        public float CenterX { get; set; }
        public float CenterY { get; set; }
        public float Width { get; set; }
        public float Height { get; set; }
        public float Angle { get; set; }
    }

    internal sealed class WirePoint
    {
        public float X { get; set; }
        public float Y { get; set; }
    }

    internal sealed class WireCircle
    {
        public float CenterX { get; set; }
        public float CenterY { get; set; }
        public float Radius { get; set; }
    }

    internal sealed class WireLine
    {
        public float StartX { get; set; }
        public float StartY { get; set; }
        public float EndX { get; set; }
        public float EndY { get; set; }
    }

    internal sealed class WireAnnulus
    {
        public float CenterX { get; set; }
        public float CenterY { get; set; }
        public float InnerRadius { get; set; }
        public float OuterRadius { get; set; }
        public float StartAngle { get; set; }
        public float AngleExtend { get; set; }
    }

    // ── 事件 ───────────────────────────────────────────────────────────────

    internal sealed class CameraStatusEvent
    {
        public uint CameraId { get; set; }
        public string SerialNumber { get; set; } = "";

        /// <summary>SDK 原样给出的连接状态值。</summary>
        public uint ConnectStatus { get; set; }

        /// <summary>worker 按 ConnectStatus 判定的是否在线（非 0 视为在线，待上机核实）。</summary>
        public bool Connected { get; set; }
    }

    internal sealed class DongleEvent
    {
        /// <summary>0 正常，非 0 为错误码。</summary>
        public int Status { get; set; }
        public string DongleType { get; set; } = "";
    }

    internal sealed class LoadProgressEvent
    {
        public uint Percent { get; set; }
    }

    internal sealed class ServiceStatusEvent
    {
        public long Status { get; set; }
    }
}
