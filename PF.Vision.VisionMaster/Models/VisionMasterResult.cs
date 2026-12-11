using PF.Core.Interfaces.Vision;

namespace PF.Vision.VisionMaster.Models;

/// <summary>执行失败的原因分类。</summary>
public enum VisionMasterFailureKind
{
    /// <summary>成功。</summary>
    None = 0,

    /// <summary>相机取图失败（VisionMaster 自己取图时）。同时报警 <see cref="VisionMasterAlarmCodes.ImageAcquireFailed"/>，下一次取图成功后自动消警。</summary>
    ImageAcquireFailed = 1,

    /// <summary>算法失败（没找到目标、结果不合格等）。不报警，由工站决定怎么处理。</summary>
    AlgorithmFailed = 2,

    /// <summary>执行超时（worker 卡住）。同时报警 <see cref="VisionMasterAlarmCodes.ExecutionTimeout"/>，后台重启 worker。</summary>
    Timeout = 3,

    /// <summary>实例未就绪（worker 未启动、方案未加载、正在重启）。执行请求不会顺带启动 worker。</summary>
    NotReady = 4,

    /// <summary>请求不合法（流程不存在、取图方式不符、图像格式不支持等）。是调用方的问题，不报警。</summary>
    InvalidRequest = 5,
}

/// <summary>流程内某个模块的运行错误（VmProcedure.GetModuErrorInfoList，最多 16 条）。</summary>
public sealed class VisionMasterModuleError
{
    /// <summary>模块名（类型名）。</summary>
    public string ModuleName { get; init; } = "";

    /// <summary>模块显示名。</summary>
    public string DisplayName { get; init; } = "";

    /// <summary>错误码（相机类错误为 0x8000xxxx）。</summary>
    public int ErrorCode { get; init; }

    /// <inheritdoc/>
    public override string ToString() => $"{DisplayName}({ModuleName}) 0x{ErrorCode:X8}";
}

/// <summary>矩形框（原图像素坐标，中心点 + 宽高 + 角度）。对应 VisionMaster 的 ROIBOX / RECT（RECT 的角度为 0）。</summary>
public sealed class VisionRect
{
    /// <summary>中心 X</summary>
    public float CenterX { get; init; }
    /// <summary>中心 Y</summary>
    public float CenterY { get; init; }
    /// <summary>宽</summary>
    public float Width { get; init; }
    /// <summary>高</summary>
    public float Height { get; init; }
    /// <summary>角度</summary>
    public float Angle { get; init; }
}

/// <summary>点（原图像素坐标）。对应 VisionMaster 的 POINT；pointset 为 <c>VisionPoint[][]</c>。</summary>
public sealed class VisionPoint
{
    /// <summary>X</summary>
    public float X { get; init; }
    /// <summary>Y</summary>
    public float Y { get; init; }

    /// <inheritdoc/>
    public override string ToString() => $"({X:0.###}, {Y:0.###})";
}

/// <summary>圆（原图像素坐标）。对应 VisionMaster 的 CIRCLE（找圆模块的 OutputCircle 等）。</summary>
public sealed class VisionCircle
{
    /// <summary>圆心 X</summary>
    public float CenterX { get; init; }
    /// <summary>圆心 Y</summary>
    public float CenterY { get; init; }
    /// <summary>半径</summary>
    public float Radius { get; init; }

    /// <inheritdoc/>
    public override string ToString() => $"圆心({CenterX:0.###}, {CenterY:0.###}) R={Radius:0.###}";
}

/// <summary>线段（原图像素坐标）。对应 VisionMaster 的 LINE（找直线模块的 OutputLine 等）。角度可由起止点自行计算。</summary>
public sealed class VisionLine
{
    /// <summary>起点 X</summary>
    public float StartX { get; init; }
    /// <summary>起点 Y</summary>
    public float StartY { get; init; }
    /// <summary>终点 X</summary>
    public float EndX { get; init; }
    /// <summary>终点 Y</summary>
    public float EndY { get; init; }

    /// <inheritdoc/>
    public override string ToString() => $"({StartX:0.###}, {StartY:0.###})→({EndX:0.###}, {EndY:0.###})";
}

/// <summary>圆环区域（原图像素坐标）。对应 VisionMaster 的 ROIANNULUS；角度单位与 VisionMaster 一致（度）。</summary>
public sealed class VisionAnnulus
{
    /// <summary>圆心 X</summary>
    public float CenterX { get; init; }
    /// <summary>圆心 Y</summary>
    public float CenterY { get; init; }
    /// <summary>内半径</summary>
    public float InnerRadius { get; init; }
    /// <summary>外半径</summary>
    public float OuterRadius { get; init; }
    /// <summary>起始角度</summary>
    public float StartAngle { get; init; }
    /// <summary>角度范围</summary>
    public float AngleExtend { get; init; }
}

/// <summary>
/// VisionMaster 执行结果（<see cref="IVisionResult"/> 的实现）。
/// <para><see cref="IVisionResult.ControlOutputs"/>：键为"模块名.输出名"，值一律是数组（只有一个值也是长度 1 的数组）：
/// int → <c>int[]</c>，float → <c>float[]</c>，string → <c>string[]</c>，ROIBOX / RECT → <see cref="VisionRect"/>[]，
/// POINT → <see cref="VisionPoint"/>[]，pointset → <see cref="VisionPoint"/>[][]，CIRCLE → <see cref="VisionCircle"/>[]，
/// LINE → <see cref="VisionLine"/>[]，ROIANNULUS → <see cref="VisionAnnulus"/>[]。其它复合类型（FIXTURE、ELLIPSE 等）暂不采集。
/// 用 <see cref="VisionResultRecordExtensions.ToRecords"/> 按下标组装成"一个目标一条记录"。</para>
/// <para><see cref="IVisionResult.IconicOutputs"/>：请求里点名的图像输出，值为 <c>PF.Core.Entities.Vision.VisionImage</c>（托管数组，不需要释放）。</para>
/// </summary>
public sealed class VisionMasterResult : IVisionResult
{
    /// <inheritdoc/>
    public bool Success { get; init; }

    /// <inheritdoc/>
    public string? ErrorMessage { get; init; }

    /// <inheritdoc/>
    public TimeSpan ElapsedTime { get; init; }

    /// <inheritdoc/>
    public string ProcedureName { get; init; } = "";

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, object?> ControlOutputs { get; init; } = new Dictionary<string, object?>();

    /// <inheritdoc/>
    public IReadOnlyDictionary<string, object?> IconicOutputs { get; init; } = new Dictionary<string, object?>();

    /// <summary>失败原因分类。</summary>
    public VisionMasterFailureKind FailureKind { get; init; }

    /// <summary>流程内模块的运行错误（原样带出，便于现场排查）。</summary>
    public IReadOnlyList<VisionMasterModuleError> ModuleErrors { get; init; } = Array.Empty<VisionMasterModuleError>();

    /// <summary>
    /// worker 侧分段耗时（毫秒）：FrameMs 取共享内存、FeedMs 喂图、ClearMs 清历史结果、RunMs 算法本体、CheckMs 判定、CollectMs 采集输出、ParseMs 解析请求。
    /// RunMs 与 VisionMaster 软件里显示的耗时对照，可看出时间花在链路还是算法上。失败或仿真时为空。
    /// </summary>
    public IReadOnlyDictionary<string, float> SegmentTimings { get; init; } = new Dictionary<string, float>();

    /// <summary>是否为仿真结果。</summary>
    public bool IsSimulated { get; init; }

    internal static VisionMasterResult Failure(string procedure, VisionMasterFailureKind kind, string message, TimeSpan elapsed,
        IReadOnlyList<VisionMasterModuleError>? errors = null) => new()
    {
        Success = false,
        ProcedureName = procedure,
        FailureKind = kind,
        ErrorMessage = message,
        ElapsedTime = elapsed,
        ModuleErrors = errors ?? Array.Empty<VisionMasterModuleError>(),
    };
}
