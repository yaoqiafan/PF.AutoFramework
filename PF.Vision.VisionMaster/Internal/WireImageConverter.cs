using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using PF.Core.Entities.Vision;
using PF.Core.Enums.Hardware.Vision;
using PF.Vision.VisionMaster.Protocol;

namespace PF.Vision.VisionMaster.Internal;

/// <summary>
/// <see cref="VisionImage"/> 与传输用 <see cref="WireImage"/> 之间的转换。
/// VisionMaster 只收 8 位灰度和 RGB24：Mono8 / Rgb8Packed 直接送；JPEG 与图片文件在主程序侧解码；
/// Mono10/12/16、Bayer 不偷偷转换，直接拒绝并说明原因。
/// </summary>
internal static class WireImageConverter
{
    /// <summary>转换为传输图像；不支持时返回 null 并给出原因。</summary>
    public static WireImage? ToWire(VisionImage image, out string? error)
    {
        error = null;
        switch (image.PixelFormat)
        {
            case ImagePixelFormat.Mono8:
            case ImagePixelFormat.Rgb8Packed:
            {
                int format = image.PixelFormat == ImagePixelFormat.Mono8 ? WireImage.FormatMono8 : WireImage.FormatRgb24;
                long expected = image.ExpectedDataLength;
                if (image.Width <= 0 || image.Height <= 0 || image.Data.LongLength != expected)
                {
                    error = $"图像数据长度（{image.Data.LongLength}）与 {image.PixelFormat} {image.Width}x{image.Height} 不符（应为 {expected}）";
                    return null;
                }
                return new WireImage { Width = image.Width, Height = image.Height, Format = format, Pixels = image.Data };
            }
            case ImagePixelFormat.Jpeg:
                try
                {
                    using var ms = new MemoryStream(image.Data, writable: false);
                    using var bmp = new Bitmap(ms);
                    return FromBitmap(bmp);
                }
                catch (Exception ex)
                {
                    error = $"JPEG 解码失败：{ex.Message}";
                    return null;
                }
            default:
                error = $"VisionMaster 只接收 Mono8 / Rgb8Packed / Jpeg 图像，当前为 {image.PixelFormat}（Mono10/12/16、Bayer 请先在程序里转换）";
                return null;
        }
    }

    /// <summary>读取图片文件（BMP / PNG / JPG 等）并转换为传输图像。</summary>
    public static WireImage? FromFile(string path, out string? error)
    {
        error = null;
        try
        {
            // 先读成内存再解码，不锁住文件
            using var ms = new MemoryStream(File.ReadAllBytes(path), writable: false);
            using var bmp = new Bitmap(ms);
            return FromBitmap(bmp);
        }
        catch (Exception ex)
        {
            error = $"读取图片文件失败（{path}）：{ex.Message}";
            return null;
        }
    }

    /// <summary>传输图像转 <see cref="VisionImage"/>（结果里的图像输出）。</summary>
    public static VisionImage ToVisionImage(WireImage wire) => new()
    {
        Width = wire.Width,
        Height = wire.Height,
        PixelFormat = wire.Format == WireImage.FormatMono8 ? ImagePixelFormat.Mono8 : ImagePixelFormat.Rgb8Packed,
        Data = wire.Pixels ?? Array.Empty<byte>(),
    };

    /// <summary>位图 → RGB24（R、G、B 顺序；8 位索引灰度图转 Mono8）。</summary>
    private static WireImage FromBitmap(Bitmap source)
    {
        int w = source.Width, h = source.Height;
        bool gray = source.PixelFormat == PixelFormat.Format8bppIndexed && IsGrayPalette(source.Palette);
        var lockFormat = gray ? PixelFormat.Format8bppIndexed : PixelFormat.Format24bppRgb;

        Bitmap? converted = null;
        try
        {
            var bmp = source;
            if (!gray && source.PixelFormat != PixelFormat.Format24bppRgb)
            {
                converted = new Bitmap(w, h, PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(converted)) g.DrawImage(source, 0, 0, w, h);
                bmp = converted;
            }

            var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, lockFormat);
            try
            {
                int bpp = gray ? 1 : 3;
                var pixels = new byte[(long)w * h * bpp];
                var row = new byte[Math.Abs(data.Stride)];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(data.Scan0 + y * data.Stride, row, 0, row.Length);
                    int dst = y * w * bpp;
                    if (gray)
                    {
                        Buffer.BlockCopy(row, 0, pixels, dst, w);
                    }
                    else
                    {
                        for (int x = 0; x < w; x++)
                        {
                            int p = x * 3;
                            pixels[dst + p] = row[p + 2];     // GDI+ 是 BGR
                            pixels[dst + p + 1] = row[p + 1];
                            pixels[dst + p + 2] = row[p];
                        }
                    }
                }
                return new WireImage { Width = w, Height = h, Format = gray ? WireImage.FormatMono8 : WireImage.FormatRgb24, Pixels = pixels };
            }
            finally
            {
                bmp.UnlockBits(data);
            }
        }
        finally
        {
            converted?.Dispose();
        }
    }

    private static bool IsGrayPalette(ColorPalette palette)
    {
        var entries = palette.Entries;
        if (entries.Length != 256) return false;
        for (int i = 0; i < 256; i++)
        {
            var c = entries[i];
            if (c.R != i || c.G != i || c.B != i) return false;
        }
        return true;
    }
}
