using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows.Data;

namespace PF.UI.Infrastructure.Converters
{
    /// <summary>
    /// 通讯状态（ClientStatus / ServerStatus / FileTransferStatus 或其名称字符串）→ 中文。
    /// 不认识的值原样显示。
    /// </summary>
    public class CommunicationStatusTextConverter : IValueConverter
    {
        private static readonly Dictionary<string, string> Texts = new(StringComparer.OrdinalIgnoreCase)
        {
            ["None"] = "未启动",
            ["Stopped"] = "已停止",
            ["Starting"] = "启动中",
            ["Running"] = "运行中",
            ["Stopping"] = "停止中",
            ["Connecting"] = "连接中",
            ["Connected"] = "已连接",
            ["Disconnecting"] = "断开中",
            ["Disconnected"] = "已断开",
            ["Transferring"] = "传输中",
            ["Listening"] = "监听中",
            ["Reconnecting"] = "重连中",
            ["WaitingForPeer"] = "等待对端",
            ["Degraded"] = "部分异常",
            ["Error"] = "异常",
            ["Faulted"] = "异常",
        };

        /// <summary>状态转中文</summary>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var name = value?.ToString() ?? string.Empty;
            return Texts.TryGetValue(name, out var text) ? text : name;
        }

        /// <summary>单向转换，不支持反向</summary>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
    }
}