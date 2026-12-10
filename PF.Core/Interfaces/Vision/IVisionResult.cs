namespace PF.Core.Interfaces.Vision;

/// <summary>
/// 视觉过程执行结果契约。
/// 控制量和图标量均以 object 装箱传递，<b>值的具体类型由引擎决定</b>：
/// HALCON（PF.Vision.Halcon）是装箱的 HTuple / HObject，由 UI 层（PF.Modules.Halcon）强转；
/// VisionMaster（PF.Vision.VisionMaster）控制量是 int[] / float[] / string[] 等托管数组，图像是 <see cref="PF.Core.Entities.Vision.VisionImage"/>。
/// </summary>
public interface IVisionResult
{
    /// <summary>执行是否成功</summary>
    bool Success { get; }

    /// <summary>失败时的错误信息（成功时为 null）</summary>
    string? ErrorMessage { get; }

    /// <summary>执行耗时</summary>
    TimeSpan ElapsedTime { get; }

    /// <summary>执行的过程名称</summary>
    string ProcedureName { get; }

    /// <summary>
    /// 控制量输出（数值 / 字符串类型变量）。
    /// HALCON：Key 为 .hdev 中的变量名，Value 为装箱的 HTuple，由 UI 层强转后使用。
    /// VisionMaster：Key 为"模块名.输出名"，Value 为托管数组（见 PF.Vision.VisionMaster 的说明）。
    /// </summary>
    IReadOnlyDictionary<string, object?> ControlOutputs { get; }

    /// <summary>
    /// 图标量输出（图像 / 区域 / 轮廓类型变量）。
    /// HALCON：Key 为 .hdev 中的变量名，Value 为装箱的 HObject，由 UI 层强转后显示。
    /// VisionMaster：Value 为 <see cref="PF.Core.Entities.Vision.VisionImage"/>（托管数组，不需要释放）。
    /// <para>
    /// 所有权（HALCON）：HObject 为非托管 HALCON 内存。通过 ExecuteAsync / ExecutePipelineAsync
    /// 返回值拿到的结果归调用方所有，用毕必须释放；
    /// 通过 ProcedureExecuted 事件拿到的结果仅在回调期间有效，保留必须自行克隆。
    /// </para>
    /// </summary>
    IReadOnlyDictionary<string, object?> IconicOutputs { get; }
}
