using System.Globalization;

namespace PF.Infrastructure.Configuration
{
    /// <summary>
    /// 读取硬件 / 通讯配置的 ConnectionParameters，供设备工厂使用（框架标准工厂与项目自己的工厂通用）。
    /// 缺键或空串取默认值；填了但格式不对时抛出带键名的异常，不静默取默认值。
    /// </summary>
    public static class ConnectionParameterReader
    {
        /// <summary>读取字符串，缺键或为空时返回默认值。</summary>
        public static string? GetText(this Dictionary<string, string> parameters, string key, string? defaultValue = null)
            => parameters.TryGetValue(key, out var raw) && !string.IsNullOrWhiteSpace(raw) ? raw.Trim() : defaultValue;

        /// <summary>读取整数。</summary>
        public static int GetInt(this Dictionary<string, string> parameters, string key, int defaultValue)
        {
            var raw = parameters.GetText(key);
            if (raw == null) return defaultValue;
            if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v)) return v;
            throw new InvalidOperationException($"连接参数 {key} 的值 '{raw}' 不是整数");
        }

        /// <summary>读取浮点数（小数点固定为 "."，与系统区域设置无关）。</summary>
        public static double GetDouble(this Dictionary<string, string> parameters, string key, double defaultValue)
        {
            var raw = parameters.GetText(key);
            if (raw == null) return defaultValue;
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return v;
            throw new InvalidOperationException($"连接参数 {key} 的值 '{raw}' 不是数字");
        }

        /// <summary>读取必填参数，缺键或为空时抛出带设备 ID 与键名的异常。</summary>
        public static string GetRequired(this Dictionary<string, string> parameters, string key, string ownerId)
            => parameters.GetText(key) ?? throw new InvalidOperationException($"设备 [{ownerId}] 缺少必填连接参数 {key}");
    }
}
