namespace PF.Vision.VisionMaster.Models;

/// <summary>图像源模块在方案里保存时的取图方式。</summary>
public enum ImageSourceMode
{
    /// <summary>未识别的模式。</summary>
    Unknown = 0,

    /// <summary>SDK 模式：程序传图（SetImageData）。</summary>
    Sdk = 1,

    /// <summary>本地图像模式：程序传图（worker 写临时 BMP 挂进图片列表）。</summary>
    LocalImage = 2,

    /// <summary>相机模式：VisionMaster 自己取图（执行时软触发），请求不能带图。</summary>
    Camera = 3,
}

/// <summary>流程中的一个图像源模块。</summary>
public sealed class ImageSourceInfo
{
    /// <summary>模块显示名。</summary>
    public string ModuleName { get; init; } = "";

    /// <summary>方案保存时的取图方式（加载后第一次读取的值；运行时改过后 SDK 读回的是假值，所以只认这一次）。</summary>
    public ImageSourceMode Mode { get; init; }

    /// <summary>是否接收程序传图。</summary>
    public bool AcceptsImage => Mode is ImageSourceMode.Sdk or ImageSourceMode.LocalImage;
}

/// <summary>方案里的一个流程。</summary>
public sealed class ProcedureInfo
{
    /// <summary>流程名。</summary>
    public string Name { get; init; } = "";

    /// <summary>流程里的图像源模块。</summary>
    public IReadOnlyList<ImageSourceInfo> ImageSources { get; init; } = Array.Empty<ImageSourceInfo>();
}

/// <summary>已加载方案的概况（加载后立即读取一次）。</summary>
public sealed class SolutionInfo
{
    /// <summary>方案文件完整路径。</summary>
    public string SolutionPath { get; init; } = "";

    /// <summary>方案中的流程。</summary>
    public IReadOnlyList<ProcedureInfo> Procedures { get; init; } = Array.Empty<ProcedureInfo>();

    /// <summary>方案使用的相机序列号（加载过程中上线的相机）。</summary>
    public IReadOnlyList<string> CameraSerials { get; init; } = Array.Empty<string>();

    /// <summary>加载耗时（毫秒）。</summary>
    public double LoadMs { get; init; }

    /// <summary>加载时报错的模块（多为授权不含该模块类别）。</summary>
    public IReadOnlyList<string> ModuleLoadWarnings { get; init; } = Array.Empty<string>();

    /// <summary>按名字找流程，找不到返回 null。</summary>
    public ProcedureInfo? FindProcedure(string name)
        => Procedures.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
}

/// <summary>模块的一个输出（名字 + VisionMaster 类型名，如 int / float / string / ROIBOX / RECT / IMAGE / POINT / pointset / FIXTURE）。</summary>
public sealed class VisionIoInfo
{
    /// <summary>输出名。</summary>
    public string Name { get; init; } = "";

    /// <summary>VisionMaster 给的类型名，原样带出。</summary>
    public string TypeName { get; init; } = "";

    /// <summary>是否为图像输出（可放进请求的 OutputImages 取回）。</summary>
    public bool IsImage => string.Equals(TypeName, "IMAGE", StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc/>
    public override string ToString() => $"{Name} ({TypeName})";
}

/// <summary>worker 的版本信息（连接后 Ping 得到）。</summary>
public sealed class VisionMasterWorkerInfo
{
    /// <summary>协议版本。</summary>
    public int ProtocolVersion { get; init; }

    /// <summary>worker 程序版本。</summary>
    public string WorkerVersion { get; init; } = "";

    /// <summary>worker 加载的 VisionMaster SDK（VM.Core.dll）文件版本。</summary>
    public string SdkVersion { get; init; } = "";

    /// <summary>worker 进程号。</summary>
    public int ProcessId { get; init; }
}
