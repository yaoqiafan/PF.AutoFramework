using PF.Core.Entities.Vision;
using PF.Core.Interfaces.Vision;

namespace PF.Vision.VisionMaster.Models;

/// <summary>
/// VisionMaster 执行请求。<see cref="VisionRequest.ProcedureName"/> 是方案里的流程名，<see cref="VisionRequest.Timeout"/> 是本次执行的超时
/// （VisionMaster 自己取图时要大于「相机软触发超时 + 算法耗时」）。
/// <para>两种取图方式：</para>
/// <list type="bullet">
///   <item>程序传图：填 <see cref="Image"/>；方案里图像源须保存为 SDK 或本地图像模式。流程里只有一个这样的图像源时 <see cref="ImageSourceModule"/> 可留空。</item>
///   <item>VisionMaster 自己取图：不填 <see cref="Image"/>；方案里图像源保存为相机模式，执行时由 VisionMaster 软触发相机。</item>
/// </list>
/// 请求带不带图与方案里图像源保存的模式不符时，直接返回 <see cref="VisionMasterFailureKind.InvalidRequest"/>。
/// <para>也可以直接传基类 <see cref="VisionRequest"/>：<c>IconicInputs</c> 里第一个 <see cref="VisionImage"/> 作为图像（键为图像源模块名），
/// <c>IconicFilePaths</c> 里的第一个文件在主程序侧解码后送入；<c>ControlInputs</c> 暂不支持（记 Warn 日志）；此时不采集任何输出。</para>
/// </summary>
public sealed class VisionMasterRequest : VisionRequest
{
    /// <summary>程序传图时喂给哪个图像源模块（模块显示名）；不传图留空。</summary>
    public string? ImageSourceModule { get; init; }

    /// <summary>程序传图时的图像：支持 Mono8、Rgb8Packed、Jpeg（主程序侧解码）；Mono10/12/16、Bayer 不支持。</summary>
    public VisionImage? Image { get; init; }

    /// <summary>要采集全部输出的模块（模块显示名）。结果键为"模块名.输出名"。</summary>
    public IReadOnlyList<string> OutputModules { get; init; } = Array.Empty<string>();

    /// <summary>额外取回的图像输出："模块名.输出名"（图像默认不取，一张几 MB 会拖慢节拍）。</summary>
    public IReadOnlyList<string> OutputImages { get; init; } = Array.Empty<string>();
}
