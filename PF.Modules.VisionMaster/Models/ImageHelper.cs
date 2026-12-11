using PF.Core.Entities.Vision;
using PF.Core.Enums.Hardware.Vision;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PF.Modules.VisionMaster.Models;

/// <summary>图片文件 ↔ <see cref="VisionImage"/> ↔ 显示用位图。</summary>
internal static class ImageHelper
{
    /// <summary>支持的图片扩展名。</summary>
    public static readonly string[] Extensions = { ".bmp", ".png", ".jpg", ".jpeg", ".tif", ".tiff" };

    /// <summary>打开文件对话框的过滤器。</summary>
    public const string FileFilter = "图片 (*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff)|*.bmp;*.png;*.jpg;*.jpeg;*.tif;*.tiff";

    /// <summary>
    /// 读取图片：8 位灰度（含灰度调色板）→ Mono8，其余 → Rgb8Packed（转 24 位）。
    /// 返回送给 VisionMaster 的图像与显示用位图（已冻结，可跨线程）。
    /// </summary>
    public static (VisionImage Image, BitmapSource Display) Load(string path)
    {
        var bytes = File.ReadAllBytes(path);   // 先读成内存，不锁文件
        using var ms = new MemoryStream(bytes, writable: false);
        var decoder = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        BitmapSource src = decoder.Frames[0];

        bool gray = src.Format == PixelFormats.Gray8
                    || (src.Format == PixelFormats.Indexed8 && IsGrayPalette(src.Palette));
        var target = gray ? PixelFormats.Gray8 : PixelFormats.Rgb24;
        BitmapSource converted = src.Format == target ? src : new FormatConvertedBitmap(src, target, null, 0);

        int w = converted.PixelWidth, h = converted.PixelHeight, bpp = gray ? 1 : 3;
        var pixels = new byte[(long)w * h * bpp];
        converted.CopyPixels(pixels, w * bpp, 0);

        var display = BitmapSource.Create(w, h, 96, 96, target, null, pixels, w * bpp);
        display.Freeze();
        var image = new VisionImage
        {
            Width = w,
            Height = h,
            PixelFormat = gray ? ImagePixelFormat.Mono8 : ImagePixelFormat.Rgb8Packed,
            Data = pixels,
        };
        return (image, display);
    }

    /// <summary><see cref="VisionImage"/>（结果里取回的图像）转显示用位图；不支持的格式返回 null。</summary>
    public static BitmapSource? ToDisplay(VisionImage image)
    {
        if (image.Width <= 0 || image.Height <= 0) return null;
        var (format, bpp) = image.PixelFormat switch
        {
            ImagePixelFormat.Mono8 => (PixelFormats.Gray8, 1),
            ImagePixelFormat.Rgb8Packed => (PixelFormats.Rgb24, 3),
            _ => (default(PixelFormat), 0),
        };
        if (bpp == 0 || image.Data.LongLength < (long)image.Width * image.Height * bpp) return null;
        var bmp = BitmapSource.Create(image.Width, image.Height, 96, 96, format, null, image.Data, image.Width * bpp);
        bmp.Freeze();
        return bmp;
    }

    private static bool IsGrayPalette(BitmapPalette? palette)
    {
        if (palette == null || palette.Colors.Count != 256) return false;
        for (int i = 0; i < 256; i++)
        {
            var c = palette.Colors[i];
            if (c.R != i || c.G != i || c.B != i) return false;
        }
        return true;
    }
}
