using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PF.UI.Infrastructure.Behaviors
{
    /// <summary>
    /// 按路径给 Image 加载大图：后台线程解码、宽度超过 <see cref="MaxPixelWidth"/> 时缩小解码、结果缓存。
    /// <para>用于产品图、报警配图这类现场随手放进来的高分辨率图片。直接绑定 <c>Image.Source</c> 时，
    /// 8500×5000 的图每次打开页面都在界面线程解码约 170 MB 像素，界面会停顿数百毫秒。</para>
    /// <para>用法：<c>&lt;Image behaviors:ScaledImage.Path="{Binding ImagePath}" /&gt;</c>，不要再设置 Source。</para>
    /// </summary>
    public static class ScaledImage
    {
        /// <summary>解码后的最大像素宽度；更小的图按原尺寸解码，不放大。</summary>
        public const int MaxPixelWidth = 1920;

        private const int MaxCacheCount = 16;

        // 只在界面线程访问
        private static readonly Dictionary<string, Task<ImageSource?>> Cache = new();

        /// <summary>图片路径：程序集资源（/程序集;component/…、pack://…）或磁盘文件路径；为空时清空图片。</summary>
        public static readonly DependencyProperty PathProperty =
            DependencyProperty.RegisterAttached("Path", typeof(string), typeof(ScaledImage),
                new PropertyMetadata(null, OnPathChanged));

        /// <summary>设置图片路径</summary>
        public static void SetPath(DependencyObject element, string? value) => element.SetValue(PathProperty, value);

        /// <summary>获取图片路径</summary>
        public static string? GetPath(DependencyObject element) => (string?)element.GetValue(PathProperty);

        private static async void OnPathChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Image image) return;

            var path = e.NewValue as string;
            if (string.IsNullOrWhiteSpace(path))
            {
                image.Source = null;
                return;
            }

            var task = GetOrLoad(path);
            if (!task.IsCompleted) image.Source = null; // 不留着上一张图
            var source = await task;

            // 等待期间路径可能又变了
            if (GetPath(image) == path) image.Source = source;
        }

        private static Task<ImageSource?> GetOrLoad(string path)
        {
            var uri = ToUri(path);
            var isFile = uri is { IsAbsoluteUri: true, IsFile: true };
            var key = isFile ? $"{path}|{File.GetLastWriteTimeUtc(uri!.LocalPath).Ticks}" : path; // 文件被替换后重新加载

            if (Cache.TryGetValue(key, out var cached)) return cached;
            if (Cache.Count >= MaxCacheCount) Cache.Clear();

            var task = LoadAsync(uri, isFile, path);
            Cache[key] = task;
            return task;
        }

        private static async Task<ImageSource?> LoadAsync(Uri? uri, bool isFile, string path)
        {
            try
            {
                if (uri == null) return null;

                // 程序集资源在界面线程取出字节（很快），解码放到后台
                var bytes = isFile ? null : ReadResource(uri);
                return await Task.Run(() => Decode(bytes ?? File.ReadAllBytes(uri.LocalPath)));
            }
            catch (Exception ex)
            {
                // 与直接绑定 Source 一致：图片缺失或损坏只是不显示，不影响页面
                Trace.WriteLine($"[ScaledImage] 加载图片 {path} 失败：{ex.Message}");
                return null;
            }
        }

        private static Uri? ToUri(string path)
        {
            if (path.StartsWith('/')) return new Uri($"pack://application:,,,{path}", UriKind.Absolute);
            if (Uri.TryCreate(path, UriKind.Absolute, out var absolute)) return absolute;
            return Uri.TryCreate($"pack://application:,,,/{path}", UriKind.Absolute, out var relative) ? relative : null;
        }

        private static byte[] ReadResource(Uri uri)
        {
            using var stream = System.Windows.Application.GetResourceStream(uri).Stream;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return buffer.ToArray();
        }

        private static ImageSource Decode(byte[] bytes)
        {
            // 先只读文件头拿尺寸，避免把小图放大
            using var header = new MemoryStream(bytes);
            var width = BitmapDecoder.Create(header, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0].PixelWidth;

            using var stream = new MemoryStream(bytes);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            if (width > MaxPixelWidth) bitmap.DecodePixelWidth = MaxPixelWidth;
            bitmap.StreamSource = stream;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
    }
}
