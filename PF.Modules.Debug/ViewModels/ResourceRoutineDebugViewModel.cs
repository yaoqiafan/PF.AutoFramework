using PF.Core.Attributes;
using PF.Core.Enums;
using PF.Core.Interfaces.Device.Mechanisms;
using PF.Core.Interfaces.Monitoring;
using PF.Core.Interfaces.Routines;
using PF.Core.Interfaces.Station;
using PF.Modules.Debug.Models;
using PF.UI.Infrastructure.PrismBase;
using Prism.Commands;
using Prism.Ioc;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows.Threading;

namespace PF.Modules.Debug.ViewModels
{
    /// <summary>
    /// 「资源与例程」页：左列受监控资源（模组上挂的 + 全局登记的），右列例程（当前、进度、中止、最近执行记录）。
    /// 只观察，不复位（资源复位仍走报警清除 / 工站复位）。设计见 DOC/调试观察页设计稿.md §4。
    /// </summary>
    public class ResourceRoutineDebugViewModel : RegionViewModelBase
    {
        private const string GlobalOwner = "全局登记";

        private readonly IReadOnlyList<(IMechanism Mechanism, string Title)> _mechanisms;
        private readonly IMonitoredResourceRegistry? _registry;
        private readonly IRoutineRunner? _runner;
        private readonly IMasterController? _master;
        private readonly DispatcherTimer _timer;
        private RoutineRunResult? _lastSeenResult;
        private int _lastSeenResultCount = -1;

        /// <summary>构造。注册表 / 执行器 / 主控取不到时对应区域显示"未注册"。</summary>
        public ResourceRoutineDebugViewModel(IEnumerable<IMechanism> mechanisms, IContainerProvider container)
        {
            _mechanisms = mechanisms
                .Select(m => (m, m.GetType().GetCustomAttribute<MechanismUIAttribute>()?.Title ?? m.MechanismName))
                .ToList();
            _registry = TryResolve<IMonitoredResourceRegistry>(container);
            _runner = TryResolve<IRoutineRunner>(container);
            _master = TryResolve<IMasterController>(container);

            AbortCommand = new DelegateCommand(Abort, () => IsRoutineRunning);
            RefreshCommand = new DelegateCommand(() => { RebuildResources(); Tick(); });

            RebuildResources();
            Tick();

            _timer = new DispatcherTimer(DispatcherPriority.DataBind) { Interval = TimeSpan.FromMilliseconds(500) };
            _timer.Tick += (_, _) => Tick();
            _timer.Start();
        }

        // ── 顶部 ───────────────────────────────────────────────────────────

        private string _masterStateText = "未注册";
        /// <summary>主控状态。</summary>
        public string MasterStateText { get => _masterStateText; private set => SetProperty(ref _masterStateText, value); }

        private System.Windows.Media.Brush _masterStateBrush = StatusBrushes.Off;
        /// <summary>主控状态颜色。</summary>
        public System.Windows.Media.Brush MasterStateBrush { get => _masterStateBrush; private set => SetProperty(ref _masterStateBrush, value); }

        private string _occupancyText = "无";
        /// <summary>主控占用者。</summary>
        public string OccupancyText { get => _occupancyText; private set => SetProperty(ref _occupancyText, value); }

        private bool _isOccupied;
        /// <summary>主控是否被例程占用。</summary>
        public bool IsOccupied { get => _isOccupied; private set => SetProperty(ref _isOccupied, value); }

        /// <summary>资源总数。</summary>
        public int ResourceTotal => Resources.Count;

        /// <summary>报警中的资源数。</summary>
        public int ResourceAlarmCount => Resources.Count(r => r.HasAlarm);

        /// <summary>有资源在报警。</summary>
        public bool HasResourceAlarm => ResourceAlarmCount > 0;

        /// <summary>执行记录条数。</summary>
        public int RecentCount => RecentResults.Count;

        private bool _doorLockRequired;
        /// <summary>当前例程要求门锁。</summary>
        public bool DoorLockRequired { get => _doorLockRequired; private set => SetProperty(ref _doorLockRequired, value); }

        /// <summary>没有例程在跑（显示空状态）。</summary>
        public bool NoRoutineRunning => HasRunner && !_isRoutineRunning;

        /// <summary>手动刷新（重新收集资源列表）。</summary>
        public DelegateCommand RefreshCommand { get; }

        // ── 左列：资源 ─────────────────────────────────────────────────────

        /// <summary>受监控资源列表。</summary>
        public ObservableCollection<ResourceRowItem> Resources { get; } = new();

        private ResourceRowItem? _selectedResource;
        /// <summary>选中的资源（详情区）。</summary>
        public ResourceRowItem? SelectedResource
        {
            get => _selectedResource;
            set { if (SetProperty(ref _selectedResource, value)) RaisePropertyChanged(nameof(HasSelectedResource)); }
        }

        /// <summary>是否选中了资源（详情区可见）。</summary>
        public bool HasSelectedResource => _selectedResource != null;

        /// <summary>是否没有任何资源。</summary>
        public bool NoResources => Resources.Count == 0;

        /// <summary>资源汇总，如"共 3 个，1 个报警"。</summary>
        public string ResourceSummary
        {
            get
            {
                int alarm = Resources.Count(r => r.HasAlarm);
                return alarm == 0 ? $"共 {Resources.Count} 个" : $"共 {Resources.Count} 个，{alarm} 个报警";
            }
        }

        // ── 右列：例程 ─────────────────────────────────────────────────────

        /// <summary>例程执行器是否已注册。</summary>
        public bool HasRunner => _runner != null;

        /// <summary>例程执行器未注册。</summary>
        public bool NoRunner => _runner == null;

        private bool _isRoutineRunning;
        /// <summary>是否有例程在跑。</summary>
        public bool IsRoutineRunning
        {
            get => _isRoutineRunning;
            private set
            {
                if (!SetProperty(ref _isRoutineRunning, value)) return;
                AbortCommand.RaiseCanExecuteChanged();
                RaisePropertyChanged(nameof(NoRoutineRunning));
            }
        }

        private string _currentRoutineText = "无例程运行";
        /// <summary>当前例程名。</summary>
        public string CurrentRoutineText { get => _currentRoutineText; private set => SetProperty(ref _currentRoutineText, value); }

        private string _elapsedText = "";
        /// <summary>已运行时间。</summary>
        public string ElapsedText { get => _elapsedText; private set => SetProperty(ref _elapsedText, value); }

        private string _doorLockText = "";
        /// <summary>门锁说明。</summary>
        public string DoorLockText { get => _doorLockText; private set => SetProperty(ref _doorLockText, value); }

        private string _progressStatus = "";
        /// <summary>最近一次步骤提示。</summary>
        public string ProgressStatus { get => _progressStatus; private set => SetProperty(ref _progressStatus, value); }

        private string _progressText = "";
        /// <summary>进度"2/3"。</summary>
        public string ProgressText { get => _progressText; private set => SetProperty(ref _progressText, value); }

        private double _progressValue;
        /// <summary>进度条值（0~100）。</summary>
        public double ProgressValue { get => _progressValue; private set => SetProperty(ref _progressValue, value); }

        private bool _hasProgressTotal;
        /// <summary>是否上报过总数（否则进度条显示不确定状态）。</summary>
        public bool HasProgressTotal { get => _hasProgressTotal; private set => SetProperty(ref _hasProgressTotal, value); }

        /// <summary>中止当前例程（不受运行中锁定：中止是往安全方向走）。</summary>
        public DelegateCommand AbortCommand { get; }

        /// <summary>最近执行记录（新的在前，最多 50 条，只存内存）。</summary>
        public ObservableCollection<RoutineResultItem> RecentResults { get; } = new();

        /// <summary>是否没有执行记录。</summary>
        public bool NoRecentResults => RecentResults.Count == 0;

        // ── 刷新 ───────────────────────────────────────────────────────────

        private void Tick()
        {
            // 资源集合变了（热重载、模组重新初始化、全局登记 / 注销）就重建
            if (!SameResources(CollectResources())) RebuildResources();
            foreach (var r in Resources) r.Refresh();
            RaiseResourceCounts();

            if (_master != null)
            {
                try
                {
                    var state = _master.CurrentState;
                    MasterStateText = StateText(state);
                    MasterStateBrush = state switch
                    {
                        MachineState.Idle or MachineState.Running => StatusBrushes.Ok,
                        MachineState.InitAlarm or MachineState.RunAlarm => StatusBrushes.Alarm,
                        MachineState.Initializing or MachineState.Resetting or MachineState.Paused => StatusBrushes.Busy,
                        _ => StatusBrushes.Off,
                    };
                    var who = _master.OccupiedBy;
                    OccupancyText = who ?? "无";
                    IsOccupied = who != null;
                }
                catch { /* 主控实现抛异常时保持上一次显示 */ }
            }

            RefreshRoutine();
        }

        private void RefreshRoutine()
        {
            if (_runner == null) return;
            var current = _runner.CurrentRoutine;
            IsRoutineRunning = current != null;
            if (current == null)
            {
                CurrentRoutineText = "无例程运行";
                ElapsedText = DoorLockText = ProgressStatus = ProgressText = "";
                ProgressValue = 0;
                HasProgressTotal = false;
            }
            else
            {
                CurrentRoutineText = current;
                var started = _runner.CurrentStartedAt;
                ElapsedText = started is { } s ? $"{(DateTime.Now - s):mm\\:ss}" : "--:--";
                DoorLockRequired = _runner.CurrentRequiresDoorLock;
                DoorLockText = DoorLockRequired ? "要求上锁" : "不上锁";
                var p = _runner.CurrentProgress;
                ProgressStatus = p?.Status ?? "";
                HasProgressTotal = p is { Total: > 0 };
                ProgressText = p is { Total: > 0 } ? $"{p.Current}/{p.Total}" : "";
                ProgressValue = p is { Total: > 0 } ? Math.Clamp(100.0 * p.Current / p.Total, 0, 100) : 0;
            }

            var recent = _runner.RecentResults;
            var first = recent.Count > 0 ? recent[0] : null;
            if (ReferenceEquals(first, _lastSeenResult) && recent.Count == _lastSeenResultCount) return;
            _lastSeenResult = first;
            _lastSeenResultCount = recent.Count;
            RecentResults.Clear();
            foreach (var r in recent) RecentResults.Add(new RoutineResultItem(r));
            RaisePropertyChanged(nameof(NoRecentResults));
            RaisePropertyChanged(nameof(RecentCount));
        }

        private void RaiseResourceCounts()
        {
            RaisePropertyChanged(nameof(ResourceSummary));
            RaisePropertyChanged(nameof(ResourceTotal));
            RaisePropertyChanged(nameof(ResourceAlarmCount));
            RaisePropertyChanged(nameof(HasResourceAlarm));
        }

        private List<(IMonitoredResource Resource, string Owner)> CollectResources()
        {
            var list = new List<(IMonitoredResource, string)>();
            foreach (var (mech, title) in _mechanisms)
            {
                try
                {
                    foreach (var r in mech.RegisteredResources) list.Add((r, title));
                }
                catch { /* 自定义模组实现抛异常时跳过 */ }
            }
            if (_registry != null)
            {
                try
                {
                    foreach (var r in _registry.Resources) list.Add((r, GlobalOwner));
                }
                catch { }
            }
            return list;
        }

        private bool SameResources(List<(IMonitoredResource Resource, string Owner)> now)
        {
            if (now.Count != Resources.Count) return false;
            for (int i = 0; i < now.Count; i++)
            {
                if (!ReferenceEquals(now[i].Resource, Resources[i].Resource) || now[i].Owner != Resources[i].Owner) return false;
            }
            return true;
        }

        private void RebuildResources()
        {
            var selectedId = _selectedResource?.ResourceId;
            Resources.Clear();
            foreach (var (res, owner) in CollectResources())
            {
                var row = new ResourceRowItem(res, owner);
                row.Refresh();
                Resources.Add(row);
            }
            SelectedResource = selectedId == null ? null : Resources.FirstOrDefault(r => r.ResourceId == selectedId);
            RaisePropertyChanged(nameof(NoResources));
            RaiseResourceCounts();
        }

        private void Abort()
        {
            var name = _runner?.CurrentRoutine;
            if (_runner == null || name == null) return;
            try
            {
                LogService?.Warn($"[资源与例程] 用户[{CurrentUserName}] 中止例程「{name}」", "操作日志");
                _runner.AbortCurrent($"人工中止（{CurrentUserName}）");
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"中止例程失败：{ex.Message}");
            }
        }

        private static string StateText(MachineState s) => s switch
        {
            MachineState.Uninitialized => "未初始化",
            MachineState.Initializing => "初始化中",
            MachineState.Idle => "待机",
            MachineState.Running => "运行中",
            MachineState.Paused => "已暂停",
            MachineState.InitAlarm => "初始化报警",
            MachineState.RunAlarm => "运行报警",
            MachineState.Resetting => "复位中",
            _ => s.ToString(),
        };

        private static T? TryResolve<T>(IContainerProvider container) where T : class
        {
            try { return container.Resolve<T>(); }
            catch { return null; }
        }

        /// <summary>离开页面时停定时器。</summary>
        public override void Destroy()
        {
            _timer.Stop();
            base.Destroy();
        }
    }
}
