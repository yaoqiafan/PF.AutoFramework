using PF.UI.Shared.Data;
using PF.UI.Shared.Tools;
using System.Windows;
using System.Windows.Media;

namespace PF.Application.Base.Configuration
{
    /// <summary>把公共参数里的外观设置（主题、界面风格、品牌主色、界面密度）应用到界面。启动和保存公共参数共用这一处。</summary>
    internal static class AppearanceSettings
    {
        /// <summary>当前界面是否已经是设置里的外观。</summary>
        public static bool IsApplied(CommonSettings settings) =>
            ThemeManager.Style == settings.UIStyle
            && ThemeManager.IsDark == (settings.Skin == SkinType.Dark)
            && ThemeManager.Accent == ParseAccent(settings.AccentColor)
            && ThemeManager.Density == settings.UIDensity;

        /// <summary>应用全部外观设置；已经是目标外观的部分不会重复加载。</summary>
        public static void Apply(CommonSettings settings, ResourceDictionary? resources = null)
        {
            ThemeManager.ApplyStyle(settings.UIStyle, resources);
            ThemeManager.ApplyTheme(settings.Skin, resources);
            ThemeManager.ApplyAccent(ParseAccent(settings.AccentColor), resources);
            ThemeManager.ApplyDensity(settings.UIDensity, resources);
        }

        /// <summary>解析 <c>#RRGGBB</c>；留空或写错时返回 null，即默认的绿色，不能因为颜色写错就启动不了。</summary>
        private static Color? ParseAccent(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            try
            {
                return ColorConverter.ConvertFromString(text.Trim()) is Color color ? Color.FromRgb(color.R, color.G, color.B) : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}