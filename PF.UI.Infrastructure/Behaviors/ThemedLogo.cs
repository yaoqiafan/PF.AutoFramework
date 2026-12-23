using PF.UI.Shared.Tools;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PF.UI.Infrastructure.Behaviors
{
    /// <summary>
    /// 单色 LOGO 跟随主题：深色主题下换成同形状的亮绿色（与启动屏自带 LOGO 一致），浅色主题显示原图；切换主题时即时更新。
    /// <para>用法：在 Image 上设 <c>ThemedLogo.Source</c>，代替 <c>Image.Source</c>。只适合透明底的单色图，多色图会被染成一种颜色。</para>
    /// </summary>
    public static class ThemedLogo
    {
        /// <summary>深色主题下的 LOGO 颜色，与 PF.UI.Resources 启动屏相同。</summary>
        private static readonly Color DarkColor = Color.FromRgb(0x3B, 0xD9, 0xB6);

        // 换色要逐像素处理，同一张图只算一次；弱引用键，原图不用后自动释放
        private static readonly ConditionalWeakTable<BitmapSource, BitmapSource> DarkCache = new();

        /// <summary>LOGO 原图（浅色主题用的版本）。</summary>
        public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
            "Source", typeof(ImageSource), typeof(ThemedLogo), new PropertyMetadata(null, OnSourceChanged));

        private static readonly DependencyProperty HandlerProperty = DependencyProperty.RegisterAttached(
            "Handler", typeof(EventHandler), typeof(ThemedLogo));

        /// <summary>读取 LOGO 原图。</summary>
        public static ImageSource? GetSource(DependencyObject element) => (ImageSource?)element.GetValue(SourceProperty);

        /// <summary>设置 LOGO 原图。</summary>
        public static void SetSource(DependencyObject element, ImageSource? value) => element.SetValue(SourceProperty, value);

        /// <summary>返回当前主题下应显示的图：深色主题为亮绿版本，浅色主题为原图。</summary>
        public static ImageSource? ForCurrentTheme(ImageSource? source) =>
            ThemeManager.IsDark && source is BitmapSource bitmap ? DarkCache.GetValue(bitmap, Recolor) : source;

        private static void OnSourceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Image image) return;

            // XAML 里写的 CroppedBitmap 等在赋值这一刻还没初始化完，读像素会抛异常：未初始化时等 Initialized 再换色
            if (image.IsInitialized) image.Source = ForCurrentTheme(e.NewValue as ImageSource);
            if (image.GetValue(HandlerProperty) != null) return;

            // ThemeChanged 是静态事件：只在控件显示期间订阅，否则每次打开的登录窗口都不会被回收
            EventHandler handler = (_, _) => image.Source = ForCurrentTheme(GetSource(image));
            image.SetValue(HandlerProperty, handler);
            image.Initialized += handler;
            image.Loaded += (_, _) =>
            {
                ThemeManager.ThemeChanged -= handler;
                ThemeManager.ThemeChanged += handler;
                handler(null, EventArgs.Empty); // 未显示期间可能切换过主题
            };
            image.Unloaded += (_, _) => ThemeManager.ThemeChanged -= handler;
            if (image.IsLoaded) ThemeManager.ThemeChanged += handler;
        }

        /// <summary>保留每个像素的透明度，颜色统一换成 <see cref="DarkColor"/>。</summary>
        private static BitmapSource Recolor(BitmapSource source)
        {
            var bgra = new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0);
            var stride = bgra.PixelWidth * 4;
            var pixels = new byte[stride * bgra.PixelHeight];
            bgra.CopyPixels(pixels, stride, 0);
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = DarkColor.B;
                pixels[i + 1] = DarkColor.G;
                pixels[i + 2] = DarkColor.R;
            }

            var result = BitmapSource.Create(bgra.PixelWidth, bgra.PixelHeight, source.DpiX, source.DpiY,
                PixelFormats.Bgra32, null, pixels, stride);
            result.Freeze();
            return result;
        }
    }
}
