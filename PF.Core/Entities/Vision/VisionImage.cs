using PF.Core.Entities.Hardware.Vision;
using PF.Core.Enums.Hardware.Vision;

namespace PF.Core.Entities.Vision;

/// <summary>
/// 与具体视觉库无关的图像：只有像素数据和宽高、格式。
/// <para>用于在框架相机、视觉引擎（VisionMaster 等）之间传图，调用方不需要引用任何视觉库。
/// 数据是托管数组，不需要释放；大图（线扫拼图）用完尽快丢掉引用，避免长期占用大对象堆。</para>
/// <para>像素布局：<see cref="ImagePixelFormat.Mono8"/> 每像素 1 字节；<see cref="ImagePixelFormat.Rgb8Packed"/>
/// 每像素 3 字节，按 R、G、B 顺序；<see cref="ImagePixelFormat.Jpeg"/> 时 <see cref="Data"/> 是整个 JPEG 文件内容。
/// 行与行之间不留填充。</para>
/// </summary>
public sealed class VisionImage
{
    /// <summary>图像宽度（像素）。</summary>
    public int Width { get; init; }

    /// <summary>图像高度（像素）。</summary>
    public int Height { get; init; }

    /// <summary>像素格式。</summary>
    public ImagePixelFormat PixelFormat { get; init; } = ImagePixelFormat.Unknown;

    /// <summary>像素数据（或 JPEG 文件内容）。</summary>
    public byte[] Data { get; init; } = Array.Empty<byte>();

    /// <summary>
    /// 按宽高与格式计算的裸像素字节数；JPEG、未知格式返回 -1。
    /// Mono10/12/16 按每像素 2 字节，Bayer 按每像素 1 字节。
    /// </summary>
    public long ExpectedDataLength => PixelFormat switch
    {
        ImagePixelFormat.Mono8 or ImagePixelFormat.BayerRG8 or ImagePixelFormat.BayerGB8
            or ImagePixelFormat.BayerGR8 or ImagePixelFormat.BayerBG8 => (long)Width * Height,
        ImagePixelFormat.Mono10 or ImagePixelFormat.Mono12 or ImagePixelFormat.Mono16 => (long)Width * Height * 2,
        ImagePixelFormat.Rgb8Packed => (long)Width * Height * 3,
        _ => -1,
    };

    /// <summary>
    /// 由线阵相机帧构造。字段一一对应，<b>不拷贝像素</b>（两者共用同一个数组）。
    /// </summary>
    public static VisionImage FromLineScanFrame(LineScanFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        return new VisionImage
        {
            Width = frame.Width,
            Height = frame.Height,
            PixelFormat = frame.PixelFormat,
            Data = frame.Data,
        };
    }
}
