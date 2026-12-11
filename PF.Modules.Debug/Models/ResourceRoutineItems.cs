using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Monitoring;
using PF.Core.Interfaces.Routines;
using Prism.Mvvm;
using System.Windows.Media;

namespace PF.Modules.Debug.Models
{
    /// <summary>状态点颜色（与模组调试页一致）。</summary>
    internal static class StatusBrushes
    {
        public static readonly Brush Alarm = Freeze(new SolidColorBrush(Color.FromRgb(0xDB, 0x33, 0x40)));
        public static readonly Brush Ok = Freeze(new SolidColorBrush(Color.FromRgb(0x02, 0xAD, 0x8B)));
        public static readonly Brush Busy = Freeze(new SolidColorBrush(Color.FromRgb(0x32, 0x6C, 0xF3)));
        public static readonly Brush Off = Freeze(new SolidColorBrush(Color.FromRgb(0x9E, 0x9E, 0x9E)));

        private static Brush Freeze(SolidColorBrush b) { b.Freeze(); return b; }
    }

    /// <summary>「资源与例程」页左列的一行受监控资源。</summary>
    public sealed class ResourceRowItem : BindableBase
    {
        internal ResourceRowItem(IMonitoredResource resource, string owner)
        {
            Resource = resource;
            Owner = owner;
        }

        internal IMonitoredResource Resource { get; }

        /// <summary>显示名称。</summary>
        public string Name => Resource.DisplayName;

        /// <summary>资源 ID（全局登记时就是报警 Source）。</summary>
        public string ResourceId => Resource.ResourceId;

        /// <summary>归属：模组名，或"全局登记"。</summary>
        public string Owner { get; }

        /// <summary>资源类型名（详情区显示）。</summary>
        public string TypeName => Resource.GetType().Name;

        private string _statusText = "";
        /// <summary>状态文字。</summary>
        public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

        private Brush _stateBrush = StatusBrushes.Off;
        /// <summary>状态点颜色。</summary>
        public Brush StateBrush { get => _stateBrush; private set => SetProperty(ref _stateBrush, value); }

        private bool _hasAlarm;
        /// <summary>当前是否报警。</summary>
        public bool HasAlarm { get => _hasAlarm; private set => SetProperty(ref _hasAlarm, value); }

        private string _alarmText = "无";
        /// <summary>当前报警（无报警为"无"）。</summary>
        public string AlarmText { get => _alarmText; private set => SetProperty(ref _alarmText, value); }

        private string _lastAlarmText = "无";
        /// <summary>最近一次报警及时间。</summary>
        public string LastAlarmText { get => _lastAlarmText; private set => SetProperty(ref _lastAlarmText, value); }

        internal void Refresh()
        {
            bool alarm;
            string? status;
            ResourceAlarmEventArgs? last;
            DateTime? lastTime;
            try
            {
                alarm = Resource.HasAlarm;
                status = Resource.StatusText;
                last = Resource.LastAlarm;
                lastTime = Resource.LastAlarmTime;
            }
            catch
            {
                return;   // 资源实现抛异常时保持上一次显示
            }

            HasAlarm = alarm;
            StatusText = alarm ? (status is null ? "报警" : $"报警（{status}）") : status ?? "正常";
            StateBrush = alarm ? StatusBrushes.Alarm
                : status != null && (status.StartsWith("启动中") || status.Contains("加载")) ? StatusBrushes.Busy
                : status is "未启动" ? StatusBrushes.Off
                : StatusBrushes.Ok;

            string lastText = last == null ? "无" : $"{last.ErrorCode} {last.Message}";
            AlarmText = alarm ? lastText : "无";
            LastAlarmText = last == null ? "无" : $"{lastText}（{lastTime:MM-dd HH:mm:ss}{(alarm ? "" : "，已消除")}）";
        }
    }

    /// <summary>模组调试页顶部状态栏的一个设备 / 资源。</summary>
    public sealed class MechanismPartItem : BindableBase
    {
        private readonly IHardwareDevice? _device;
        private readonly IMonitoredResource? _resource;

        internal MechanismPartItem(IHardwareDevice device) { _device = device; Name = device.DeviceName; }
        internal MechanismPartItem(IMonitoredResource resource) { _resource = resource; Name = resource.DisplayName; }

        internal object Source => (object?)_device ?? _resource!;

        /// <summary>名称。</summary>
        public string Name { get; }

        private Brush _stateBrush = StatusBrushes.Off;
        /// <summary>状态点颜色。</summary>
        public Brush StateBrush { get => _stateBrush; private set => SetProperty(ref _stateBrush, value); }

        private string _toolTip = "";
        /// <summary>悬停提示（状态文字）。</summary>
        public string ToolTip { get => _toolTip; private set => SetProperty(ref _toolTip, value); }

        private string _statusText = "";
        /// <summary>简短状态（芯片右侧小字）。</summary>
        public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }

        internal void Refresh()
        {
            try
            {
                if (_device != null)
                {
                    bool alarm = _device.HasAlarm, conn = _device.IsConnected;
                    StateBrush = alarm ? StatusBrushes.Alarm : conn ? StatusBrushes.Ok : StatusBrushes.Off;
                    StatusText = (alarm ? "报警" : conn ? "已连接" : "未连接") + (_device.IsSimulated ? " · 仿真" : "");
                }
                else if (_resource != null)
                {
                    bool alarm = _resource.HasAlarm;
                    var status = _resource.StatusText;
                    StateBrush = alarm ? StatusBrushes.Alarm
                        : status != null && (status.StartsWith("启动中") || status.Contains("加载")) ? StatusBrushes.Busy
                        : status is "未启动" ? StatusBrushes.Off
                        : StatusBrushes.Ok;
                    StatusText = alarm ? "报警" : status ?? "正常";
                }
                ToolTip = $"{Name}：{StatusText}";
            }
            catch { /* 保持上一次显示 */ }
        }
    }

    /// <summary>「资源与例程」页右列的一条执行记录。</summary>
    public sealed class RoutineResultItem
    {
        internal RoutineResultItem(RoutineRunResult r)
        {
            Result = r;
            Time = r.StartedAt == default ? "" : r.StartedAt.ToString("HH:mm:ss");
            Name = r.RoutineName;
            Outcome = r.Outcome switch
            {
                RoutineOutcome.Succeeded => "成功",
                RoutineOutcome.Failed => "失败",
                RoutineOutcome.Refused => "拒绝",
                RoutineOutcome.Aborted => "中止",
                RoutineOutcome.Canceled => "取消",
                _ => r.Outcome.ToString(),
            };
            OutcomeBrush = r.Outcome switch
            {
                RoutineOutcome.Succeeded => StatusBrushes.Ok,
                RoutineOutcome.Canceled => StatusBrushes.Off,
                _ => StatusBrushes.Alarm,
            };
            Elapsed = $"{r.Elapsed.TotalSeconds:0.0}s";
            Detail = string.IsNullOrEmpty(r.ErrorCode) ? r.Message ?? "" : $"{r.ErrorCode} {r.Message}";
        }

        internal RoutineRunResult Result { get; }

        /// <summary>开始时间。</summary>
        public string Time { get; }

        /// <summary>例程名。</summary>
        public string Name { get; }

        /// <summary>结果文字。</summary>
        public string Outcome { get; }

        /// <summary>结果颜色。</summary>
        public Brush OutcomeBrush { get; }

        /// <summary>耗时。</summary>
        public string Elapsed { get; }

        /// <summary>原因 / 报警信息（成功时通常为空）。</summary>
        public string Detail { get; }

        /// <summary>是否有原因可显示。</summary>
        public bool HasDetail => !string.IsNullOrEmpty(Detail);
    }
}
