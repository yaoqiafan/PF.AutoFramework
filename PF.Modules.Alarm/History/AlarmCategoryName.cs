using System;

namespace PF.Modules.Alarm.History
{
    /// <summary>
    /// 报警分类名的解析。分类写成"大类/小类"（如"流程异常/执行器"），没有小类时只写大类（如"硬件异常"）。
    /// </summary>
    internal static class AlarmCategoryName
    {
        private const char Separator = '/';

        public const string Unspecified = "未分类";

        /// <summary>大类，即"/"之前的部分</summary>
        public static string Major(string? category)
        {
            var name = Normalize(category);
            int i = name.IndexOf(Separator);
            return i < 0 ? name : name[..i];
        }

        /// <summary>小类，即"/"之后的部分；没有则为空</summary>
        public static string Minor(string? category)
        {
            var name = Normalize(category);
            int i = name.IndexOf(Separator);
            return i < 0 ? string.Empty : name[(i + 1)..];
        }

        /// <summary>空分类统一显示为"未分类"</summary>
        public static string Normalize(string? category) => string.IsNullOrWhiteSpace(category) ? Unspecified : category;

        /// <summary>是否属于所选分类：选大类时包含它下面的全部小类</summary>
        public static bool IsIn(string? category, string selected)
        {
            var name = Normalize(category);
            return name == selected || name.StartsWith(selected + Separator, StringComparison.Ordinal);
        }
    }
}