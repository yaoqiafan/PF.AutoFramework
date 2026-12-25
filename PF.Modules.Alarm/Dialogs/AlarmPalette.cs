using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using PF.Core.Enums;
using PF.Core.Models;
using PF.Modules.Alarm.Views;
using PF.UI.Shared.Tools;

namespace PF.Modules.Alarm.Dialogs
{
    /// <summary>
    /// 报警弹窗配色：顶部（标题栏 + 报警内容）和边框用等级实色；下方底色、卡片、分隔线取当前主题的颜色，
    /// 再按等级染色，既有警示感又和其他页面是同一套外观。
    /// <para>扁平风格：只有报警内容那一块用等级实色，标题栏、底色、卡片都是未染色的主题色。</para>
    /// <para>窗口外壳和内容各自调用 <see cref="Attach"/>，把画刷写进自己的 Resources，XAML 用 DynamicResource 引用。</para>
    /// </summary>
    internal static class AlarmPalette
    {
        /// <param name="Top">顶部色块上端颜色，也是标题栏颜色</param>
        /// <param name="Bottom">顶部色块下端颜色</param>
        /// <param name="Ink">同色系深色，用于白底按钮上的文字</param>
        private sealed record Palette(string Top, string Bottom, string Ink);

        private static readonly Palette Information = new("#0E8F77", "#067059", "#04624D");
        private static readonly Palette Warning = new("#C46A00", "#9E5200", "#7A3E00");
        private static readonly Palette Error = new("#D6343B", "#AE1F29", "#9B1822");
        private static readonly Palette Fatal = new("#A0142A", "#6B0D1B", "#6B0D1B");
        private static readonly Palette Cleared = new("#6E7A78", "#4D5856", "#3F4947");
        /// <summary>按元素 DataContext 里的报警设置配色，报警数据变化时自动更新。</summary>
        public static void Attach(FrameworkElement element)
        {
            // 风格在弹出时定下：弹窗开着时切换风格，排版保持不变，配色也要跟排版一致
            var flat = ThemeManager.State.IsFlat;
            void Apply() => ApplyTo(element, (element.DataContext as AlarmDetailCardViewModel)?.Alarm, flat);
            void OnThemeChanged(object sender, EventArgs e) => Apply();
            void OnChanged(object sender, PropertyChangedEventArgs e)
            {
                if (e.PropertyName == nameof(AlarmDetailCardViewModel.Alarm)) Apply();
            }

            element.DataContextChanged += (_, e) =>
            {
                if (e.OldValue is AlarmDetailCardViewModel oldVm) oldVm.PropertyChanged -= OnChanged;
                if (e.NewValue is AlarmDetailCardViewModel newVm) newVm.PropertyChanged += OnChanged;
                Apply();
            };
            // 弹窗开着时切换深浅主题，按新主题重新取色
            element.Loaded += (_, _) => { ThemeManager.ThemeChanged -= OnThemeChanged; ThemeManager.ThemeChanged += OnThemeChanged; };
            element.Unloaded += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
            Apply();
        }

        /// <summary>把报警对应的画刷写进元素资源；没有报警数据时按"错误"配色。</summary>
        private static void ApplyTo(FrameworkElement element, AlarmRecord alarm, bool flat)
        {
            var c = alarm is null ? Error
                : !alarm.IsActive ? Cleared
                : alarm.Severity switch
                {
                    AlarmSeverity.Information => Information,
                    AlarmSeverity.Warning => Warning,
                    AlarmSeverity.Fatal => Fatal,
                    _ => Error
                };

            var res = element.Resources;
            var accent = Parse(c.Top);
            res["PrimaryBrush"] = Solid(accent); // 窗口模板的边框线直接取 PrimaryBrush，只在本窗口内覆盖
            res["Alarm.Ink"] = Solid(Parse(c.Ink));
            if (flat)
            {
                res["Alarm.Title"] = Theme("RegionBrush");
                res["Alarm.TitleText"] = Theme("PrimaryTextBrush");
                res["Alarm.TitleMark"] = Solid(accent);
                res["Alarm.CloseHover"] = Theme("CloseButtonHoverBrush");
                res["Alarm.Header"] = Solid(accent);
                return;
            }

            res["Alarm.Title"] = Solid(accent);
            res["Alarm.TitleText"] = Brushes.White;
            res["Alarm.TitleMark"] = Brushes.White;
            res["Alarm.CloseHover"] = Solid(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
            res["Alarm.Header"] = Gradient(accent, Parse(c.Bottom));

            // 主题画刷染色后用原来的键放进本窗口，内容仍按平常的写法引用
            Tint(res, "BackgroundBrush", accent, 0.20);
            Tint(res, "RegionBrush", accent, 0.05);
            Tint(res, "SecondaryRegionBrush", accent, 0.10);
            Tint(res, "BorderBrush", accent, 0.40);
        }

        /// <summary>取应用里当前主题的画刷。</summary>
        private static object Theme(string key) => Application.Current?.TryFindResource(key);

        /// <summary>从应用资源（未染色的主题色）取色，和等级色按比例混合。</summary>
        private static void Tint(ResourceDictionary res, string key, Color accent, double ratio)
        {
            if (Application.Current?.TryFindResource(key) is not SolidColorBrush theme) return;
            byte Mix(byte from, byte to) => (byte)Math.Round(from + (to - from) * ratio);
            var t = theme.Color;
            res[key] = Solid(Color.FromRgb(Mix(t.R, accent.R), Mix(t.G, accent.G), Mix(t.B, accent.B)));
        }

        private static Brush Solid(Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            return brush;
        }

        private static Brush Gradient(Color top, Color bottom)
        {
            var brush = new LinearGradientBrush(top, bottom, 90);
            brush.Freeze();
            return brush;
        }

        private static Color Parse(string color) => (Color)ColorConverter.ConvertFromString(color);
    }
}
