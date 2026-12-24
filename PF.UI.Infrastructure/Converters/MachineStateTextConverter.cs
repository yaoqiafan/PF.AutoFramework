using PF.Core.Enums;
using System.Globalization;
using System.Windows.Data;

namespace PF.UI.Infrastructure.Converters
{
    /// <summary>机台 / 工站状态与运行模式转中文文本（支持 <see cref="MachineState"/>、<see cref="OperationMode"/> 及其名称字符串）</summary>
    public class MachineStateTextConverter : IValueConverter
    {
        /// <summary>转换为中文文本，无法识别的值原样返回</summary>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
            => value?.ToString() switch
            {
                nameof(MachineState.Uninitialized) => "未初始化",
                nameof(MachineState.Initializing) => "初始化中",
                nameof(MachineState.Idle) => "待机",
                nameof(MachineState.Running) => "运行中",
                nameof(MachineState.Paused) => "已暂停",
                nameof(MachineState.InitAlarm) => "初始化报警",
                nameof(MachineState.RunAlarm) => "运行报警",
                nameof(MachineState.Resetting) => "复位中",
                nameof(OperationMode.Normal) => "正常生产",
                nameof(OperationMode.DryRun) => "空跑",
                null => string.Empty,
                var other => other,
            };

        /// <summary>不支持反向转换</summary>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}