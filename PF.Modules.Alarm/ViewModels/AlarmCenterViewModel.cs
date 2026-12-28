using PF.Core.Constants;
using PF.Core.Enums;
using PF.Core.Interfaces.Alarm;
using PF.Core.Models;
using PF.Modules.Alarm.History;
using PF.UI.Infrastructure.PrismBase;
using PF.UI.Shared.Data;
using Prism.Commands;
using Prism.Navigation.Regions;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace PF.Modules.Alarm.ViewModels
{
    /// <summary>
    /// 报警中心 ViewModel。
    /// 负责活跃报警集合维护、历史查询、SOP看板联动以及复位命令。
    /// 遵守架构规范：不在 ViewModel 中直接写 EF Core 查询，所有 DB 操作委托给 IAlarmService。
    /// 报警通知通过 Prism EventAggregator 接收（ThreadOption.UIThread 保证线程安全）。
    /// </summary>
    public class AlarmCenterViewModel : RegionViewModelBase
    {
        private readonly IAlarmService _alarmService;
        private readonly IAlarmPermissionService _alarmPermission;

        // ── 集合 ────────────────────────────────────────────────────────────

        /// <summary>当前活跃报警列表</summary>
        public ObservableCollection<AlarmRecord> ActiveAlarms { get; } = new();

        // 历史查询三层结构：全量缓存（从新到旧，图表和导出用）→ 按表头排序后的全量 → 当前页显示
        private List<AlarmRecord> _allHistoricalAlarms = new();
        private List<AlarmRecord> _sortedHistoricalAlarms = new();
        private (string Member, ListSortDirection Direction)? _historySort;

        /// <summary>当前页历史报警（DataGrid 数据源）</summary>
        public ObservableCollection<AlarmRecord> HistoricalAlarms { get; } = new();

        // ── 历史查询过滤条件 ──────────────────────────────────────────────────

        // 默认范围：近 7 天（含今天）
        private static DateTime DefaultStartDate => DateTime.Today.AddDays(-6);
        private static DateTime DefaultEndDate => DateTime.Today.AddDays(1).AddSeconds(-1);

        // 最近一次填入的默认范围，用来判断用户有没有改过时间
        private (DateTime Start, DateTime End) _appliedDefaultRange;

        private DateTime _startDate;
        /// <summary>历史查询开始时间（精确到秒）</summary>
        public DateTime StartDate
        {
            get => _startDate;
            set => SetProperty(ref _startDate, value);
        }

        private DateTime _endDate;
        /// <summary>历史查询结束时间（精确到秒，含这一秒）</summary>
        public DateTime EndDate
        {
            get => _endDate;
            set => SetProperty(ref _endDate, value);
        }

        /// <summary>最早可选时间</summary>
        public DateTime MinQueryDate { get; } = new(DateTime.Now.Year - AlarmHistoryReader.MaxYearsBack, 1, 1);
        /// <summary>等级下拉选项（全部 + 四个枚举值）</summary>
        public ObservableCollection<string> SeverityOptions { get; } =
            new() { "全部", "信息", "警告", "错误", "致命" };

        private string _selectedSeverity = "全部";
        /// <summary>选中的报警严重级别过滤条件</summary>
        public string SelectedSeverity
        {
            get => _selectedSeverity;
            set => SetProperty(ref _selectedSeverity, value);
        }

        /// <summary>分类下拉选项（查询后从结果中提取）</summary>
        public ObservableCollection<string> AvailableCategories { get; } = new() { "全部" };

        private string _selectedCategory = "全部";
        /// <summary>选中的报警分类过滤条件</summary>
        public string SelectedCategory
        {
            get => _selectedCategory;
            set => SetProperty(ref _selectedCategory, value);
        }

        /// <summary>来源下拉选项（查询后从结果中提取）</summary>
        public ObservableCollection<string> AvailableSources { get; } = new() { "全部" };

        private string _selectedSource = "全部";
        /// <summary>选中的报警来源过滤条件</summary>
        public string SelectedSource
        {
            get => _selectedSource;
            set => SetProperty(ref _selectedSource, value);
        }

        private string? _queryErrorCode;
        /// <summary>报警代码模糊查询关键字</summary>
        public string? QueryErrorCode
        {
            get => _queryErrorCode;
            set => SetProperty(ref _queryErrorCode, value);
        }

        private string? _queryDescription;
        /// <summary>报警描述模糊查询关键字</summary>
        public string? QueryDescription
        {
            get => _queryDescription;
            set => SetProperty(ref _queryDescription, value);
        }

        // ── 分页 ─────────────────────────────────────────────────────────────

        private int _historyPageSize = 50;
        /// <summary>历史查询每页条数</summary>
        public int HistoryPageSize
        {
            get => _historyPageSize;
            set
            {
                if (SetProperty(ref _historyPageSize, value))
                    RecalculateHistoryPagination();
            }
        }

        private int _historyPageIndex = 1;
        /// <summary>历史查询当前页码</summary>
        public int HistoryPageIndex
        {
            get => _historyPageIndex;
            set => SetProperty(ref _historyPageIndex, value);
        }

        private int _historyMaxPageCount = 1;
        /// <summary>历史查询最大页数</summary>
        public int HistoryMaxPageCount
        {
            get => _historyMaxPageCount;
            set => SetProperty(ref _historyMaxPageCount, value);
        }

        /// <summary>历史分页更新命令</summary>
        public DelegateCommand<FunctionEventArgs<int>> HistoryPageUpdatedCmd { get; }

        // ── 状态 ─────────────────────────────────────────────────────────────

        private bool _isQuerying;
        /// <summary>是否正在执行历史查询</summary>
        public bool IsQuerying
        {
            get => _isQuerying;
            set => SetProperty(ref _isQuerying, value);
        }

        private bool _isExporting;
        /// <summary>是否正在导出报表</summary>
        public bool IsExporting
        {
            get => _isExporting;
            set => SetProperty(ref _isExporting, value);
        }

        private bool _isChartMode;
        /// <summary>历史报警区显示统计图表（false 为明细表格）</summary>
        public bool IsChartMode
        {
            get => _isChartMode;
            set
            {
                if (!SetProperty(ref _isChartMode, value)) return;
                if (ChartSource != null) UpdateHistoryStatusMessage();
                if (value) LeaveRankDetail();
            }
        }

        private AlarmChartSource? _chartSource;
        /// <summary>统计图表的数据：最近一次查询的全部结果</summary>
        public AlarmChartSource? ChartSource
        {
            get => _chartSource;
            private set => SetProperty(ref _chartSource, value);
        }

        private string _historyStatusMessage = "";
        /// <summary>历史查询状态提示文本</summary>
        public string HistoryStatusMessage
        {
            get => _historyStatusMessage;
            set => SetProperty(ref _historyStatusMessage, value);
        }

        // ── 活跃报警概况 ─────────────────────────────────────────────────────

        // 只在本页显示期间走，用来刷新"已持续"
        private readonly DispatcherTimer _clockTimer;

        private DateTime _now = DateTime.Now;
        /// <summary>当前时间，每秒更新，用来计算活跃报警已持续多久</summary>
        public DateTime Now
        {
            get => _now;
            private set => SetProperty(ref _now, value);
        }

        /// <summary>活跃报警卡片标题，带各等级数量</summary>
        public string ActiveAlarmsHeader => ActiveAlarms.Count == 0
            ? "活跃报警"
            : $"活跃报警（{string.Join(" · ", ActiveAlarms.GroupBy(r => r.Severity).OrderByDescending(g => g.Key).Select(g => $"{g.First().SeverityDisplay} {g.Count()}"))}）";

        // ── 选中的报警（联动 SOP 看板） ─────────────────────────────────────

        private const int RecurrenceDays = 30;

        private string _recurrenceText = "";
        /// <summary>选中的报警是 30 天内第几次发生、上次是什么时候；没有选中或还没查到时为空</summary>
        public string RecurrenceText
        {
            get => _recurrenceText;
            private set => SetProperty(ref _recurrenceText, value);
        }

        private AlarmRecord? _selectedAlarm;
        /// <summary>获取或设置选中的报警记录</summary>
        public AlarmRecord? SelectedAlarm
        {
            get => _selectedAlarm;
            set
            {
                if (SetProperty(ref _selectedAlarm, value))
                {
                    RaisePropertyChanged(nameof(SelectedSolution));
                    RaisePropertyChanged(nameof(HasSelectedAlarm));
                    ClearSelectedCommand.RaiseCanExecuteChanged();
                    _ = LoadRecurrenceAsync(value);
                }
            }
        }

        /// <summary>当前选中报警的 SOP 排故文本（直接绑定到 SOP 看板）</summary>
        public string SelectedSolution =>
            _selectedAlarm?.Solution ?? "← 请在左侧报警列表中选择一条报警，\n此处将显示对应的排故 SOP 指导方案。";

        /// <summary>是否有选中的活跃报警（控制"清除选中"按钮可用性）</summary>
        public bool HasSelectedAlarm => _selectedAlarm?.IsActive == true;

        // ── 命令 ─────────────────────────────────────────────────────────────

        /// <summary>清除所有报警命令</summary>
        public DelegateCommand ClearAllCommand            { get; }
        /// <summary>查询历史报警命令</summary>
        public DelegateCommand QueryHistoryCommand        { get; }
        /// <summary>按当前筛选条件导出全部历史报警到 Excel 的命令</summary>
        public DelegateCommand ExportHistoryCommand       { get; }
        /// <summary>点击图表排行中的一项：按该报警筛选并切回明细</summary>
        public DelegateCommand<AlarmRankItem> ShowRankDetailCommand { get; }
        /// <summary>保存统计图表图片的命令</summary>
        public DelegateCommand SaveChartImageCommand { get; }
        /// <summary>打开日志查询页，显示该报警触发时间前后的日志</summary>
        public DelegateCommand<AlarmRecord> ShowLogsCommand { get; }
        /// <summary>清除历史查询筛选条件命令</summary>
        public DelegateCommand ClearHistoryFiltersCommand { get; }
        /// <summary>清除选中报警命令</summary>
        public DelegateCommand ClearSelectedCommand       { get; }
        /// <summary>从卡片内直接清除单条报警（CommandParameter 传入 AlarmRecord）</summary>
        public DelegateCommand<AlarmRecord> ClearSingleAlarmCommand { get; }
        /// <summary>
        /// 系统复位命令：发布 SystemResetRequestedEvent，由 Shell 桥接到 IMasterController.RequestSystemResetAsync()。
        /// 与"确认/清除"的区别：本命令触发全线硬件复位+状态机跳转，不仅仅是清除报警记录。
        /// </summary>
        public DelegateCommand SystemResetCommand         { get; }

        // ── 构造 ─────────────────────────────────────────────────────────────

        /// <summary>初始化报警中心 ViewModel</summary>
        public AlarmCenterViewModel(IAlarmService alarmService, IAlarmPermissionService alarmPermission) : base()
        {
            _alarmService = alarmService;
            _alarmPermission = alarmPermission;
            ApplyDefaultRange();

            ClearAllCommand            = new DelegateCommand(OnClearAll);
            QueryHistoryCommand        = new DelegateCommand(async () => await OnQueryHistoryAsync(), CanAccessHistory)
                .ObservesProperty(() => IsQuerying).ObservesProperty(() => IsExporting);
            ExportHistoryCommand       = new DelegateCommand(async () => await OnExportHistoryAsync(), CanAccessHistory)
                .ObservesProperty(() => IsQuerying).ObservesProperty(() => IsExporting);
            SaveChartImageCommand      = new DelegateCommand(OnSaveChartImage);
            ShowRankDetailCommand      = new DelegateCommand<AlarmRankItem>(OnShowRankDetail);
            ShowLogsCommand            = new DelegateCommand<AlarmRecord>(OnShowLogs);
            ClearHistoryFiltersCommand = new DelegateCommand(OnClearHistoryFilters);
            ClearSelectedCommand       = new DelegateCommand(OnClearSelected, CanClearSelected);
            ClearSingleAlarmCommand    = new DelegateCommand<AlarmRecord>(OnClearSingle, CanClearSingle);
            SystemResetCommand         = new DelegateCommand(OnSystemReset);

            // 登录用户切换或清除等级配置变化时，刷新清除按钮的可用状态（事件可能来自后台线程）
            _alarmPermission.PermissionChanged += (_, _) =>
                System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
                {
                    ClearSelectedCommand.RaiseCanExecuteChanged();
                    ClearSingleAlarmCommand.RaiseCanExecuteChanged();
                });
            HistoryPageUpdatedCmd      = new DelegateCommand<FunctionEventArgs<int>>(OnHistoryPageUpdated);

            EventAggregator.GetEvent<AlarmTriggeredEvent>()
                .Subscribe(OnAlarmTriggered, ThreadOption.UIThread, keepSubscriberReferenceAlive: true);
            EventAggregator.GetEvent<AlarmClearedEvent>()
                .Subscribe(OnAlarmCleared, ThreadOption.UIThread, keepSubscriberReferenceAlive: true);

            foreach (var record in _alarmService.ActiveAlarms)
                ActiveAlarms.Add(record);
            ActiveAlarms.CollectionChanged += (_, _) => RaisePropertyChanged(nameof(ActiveAlarmsHeader));

            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clockTimer.Tick += (_, _) => Now = DateTime.Now;
        }

        // ── 导航生命周期 ──────────────────────────────────────────────────────

        /// <summary>允许重复导航至本视图</summary>
        public override bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>本实例依赖 IsNavigationTarget 复用，必须保留在 Region 中才可能被匹配到。</summary>
        public override bool KeepAlive => true;

        /// <summary>进入页面：开始计时并自动查询。正在翻看后面的页时不查，以免丢掉翻到的位置</summary>
        public override void OnNavigatedTo(NavigationContext navigationContext)
        {
            base.OnNavigatedTo(navigationContext);
            Now = DateTime.Now;
            _clockTimer.Start();
            if (HistoryPageIndex == 1 && CanAccessHistory()) _ = OnQueryHistoryAsync();
        }

        /// <summary>离开页面：实例常驻，停掉计时</summary>
        public override void OnNavigatedFrom(NavigationContext navigationContext)
        {
            _clockTimer.Stop();
            base.OnNavigatedFrom(navigationContext);
        }

        // ── EventAggregator 回调（已在 UI 线程） ──────────────────────────────

        private void OnAlarmTriggered(AlarmRecord record)
        {
            var existing = ActiveAlarms.FirstOrDefault(
                r => r.Source == record.Source && r.ErrorCode == record.ErrorCode);
            if (existing != null) ActiveAlarms.Remove(existing);
            ActiveAlarms.Insert(0, record);
        }

        private void OnAlarmCleared(AlarmRecord record)
        {
            var existing = ActiveAlarms.FirstOrDefault(
                r => r.Source == record.Source && r.ErrorCode == record.ErrorCode);
            if (existing != null) ActiveAlarms.Remove(existing);
        }

        // ── 命令实现 ──────────────────────────────────────────────────────────

        // 清除/复位均按当前登录用户等级与报警码配置的清除等级判定，程序自动清除不经过这里

        private void OnClearAll()
        {
            // 只清确认框里列出的这一批：确认期间新来的报警操作员还没看过，不能一起清掉
            var records = ActiveAlarms.ToList();
            var allowed = records.Where(_alarmPermission.CanClear).ToList();
            int skipped = records.Count - allowed.Count, cleared = 0;
            if (allowed.Count > 0)
            {
                if (!ConfirmClear(allowed)) return;
                foreach (var record in allowed.Where(_alarmPermission.CanClear))
                {
                    ClearAndLog(record);
                    cleared++;
                }
                skipped = records.Count - cleared;
            }

            if (skipped > 0)
            {
                MessageService.ShowMessage(
                    $"已清除 {cleared} 条报警，另有 {skipped} 条报警因当前用户（{_alarmPermission.CurrentUserLevel.ToDisplayName()}）权限不足未清除。\n" +
                    "请登录更高权限账号后再处理。",
                    "权限不足", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
        }

        private void OnShowLogs(AlarmRecord record)
        {
            if (record == null) return;
            if (!UserService.HasPagePermission(NavigationConstants.Views.LogManagementView))
            {
                MessageService.ShowMessage("当前用户没有日志查询页面的权限。", "权限不足",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            RegionManager.RequestNavigate(NavigationConstants.Regions.SoftwareViewRegion, NavigationConstants.Views.LogManagementView,
                result =>
                {
                    if (!result.Success) LogService?.Error($"打开日志查询页失败：{result.Exception?.Message}", "UI", result.Exception);
                },
                new NavigationParameters
                {
                    { NavigationConstants.Parameters.LogAroundTime, record.TriggerTime },
                    { NavigationConstants.Parameters.ReturnView, NavigationConstants.Views.AlarmCenterView },
                });
        }

        private void OnClearSelected()
        {
            if (_selectedAlarm == null) return;
            ClearWithPermission(_selectedAlarm);
        }

        private bool CanClearSelected() => HasSelectedAlarm && _alarmPermission.CanClear(_selectedAlarm!);

        private void OnClearSingle(AlarmRecord record)
        {
            if (record != null) ClearWithPermission(record);
        }

        private bool CanClearSingle(AlarmRecord record) => record != null && _alarmPermission.CanClear(record);

        /// <summary>
        /// 清除前确认。人工清除会发出硬件复位请求，主控对处于报警态的来源工站执行复位，机构可能动作，
        /// 所以要列出来源并提醒确认现场安全。
        /// </summary>
        private bool ConfirmClear(IReadOnlyList<AlarmRecord> records)
        {
            const int maxSources = 8;
            var sources = records.Select(r => r.Source).Distinct().ToList();
            var sourceText = string.Join("、", sources.Take(maxSources)) + (sources.Count > maxSources ? $" 等 {sources.Count} 个" : string.Empty);
            var target = records.Count == 1 ? $"清除报警「{records[0].Message}」" : $"清除 {records.Count} 条报警";

            bool confirmed = false;
            MessageService.ShowMessage(
                $"{target}\n来源：{sourceText}\n\n" +
                "来源工站如果处于报警状态，清除后会执行复位，轴和气缸可能动作。\n请确认设备周围安全，是否继续？",
                "清除报警", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning,
                result => confirmed = result == ButtonResult.Yes);
            return confirmed;
        }

        private void ClearWithPermission(AlarmRecord record)
        {
            // 执行前再校验一次：按钮状态刷新与用户切换之间可能有时间差，确认框打开期间也可能换了用户
            if (CheckClearPermission(record) && ConfirmClear(new[] { record }) && CheckClearPermission(record))
                ClearAndLog(record);
        }

        private bool CheckClearPermission(AlarmRecord record)
        {
            if (!_alarmPermission.CanClear(record))
            {
                MessageService.ShowMessage(
                    $"清除报警「{record.Message}」需要「{_alarmPermission.GetRequiredLevel(record.ErrorCode).ToDisplayName()}」及以上权限，" +
                    $"当前用户为「{_alarmPermission.CurrentUserLevel.ToDisplayName()}」。",
                    "权限不足", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return false;
            }
            return true;
        }

        private void ClearAndLog(AlarmRecord record)
        {
            LogService.Info(
                $"[报警处理] 用户[{CurrentUserName}] 清除报警 | 报警：{record.Message} | 代码：{record.ErrorCode} | 来源：{record.Source}",
                "操作日志");
            _alarmService.ClearAlarm(record.Source, record.ErrorCode);
        }

        private void OnSystemReset()
        {
            // 复位会清除全部活跃报警：在界面先拦截，避免发布事件后其它报警弹窗被连带关闭；主控侧还有一道同样的检查
            if (!_alarmPermission.CanReset(out var required))
            {
                MessageService.ShowMessage(
                    $"复位被拒绝：当前存在需要「{required.ToDisplayName()}」及以上权限才能清除的报警，" +
                    $"当前用户为「{_alarmPermission.CurrentUserLevel.ToDisplayName()}」。",
                    "权限不足", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

            EventAggregator.GetEvent<SystemResetRequestedEvent>().Publish();
        }

        private void OnClearHistoryFilters()
        {
            ApplyDefaultRange();
            SelectedSeverity = "全部";
            SelectedCategory = "全部";
            SelectedSource   = "全部";
            QueryErrorCode   = null;
            QueryDescription = null;
        }

        private bool CanAccessHistory() => !IsQuerying && !IsExporting;

        private void ApplyDefaultRange()
        {
            StartDate = DefaultStartDate;
            EndDate   = DefaultEndDate;
            _appliedDefaultRange = (StartDate, EndDate);
        }

        private AlarmHistoryFilter BuildHistoryFilter()
        {
            // 本页实例常驻：程序连续运行跨天后，没改过的默认范围要跟到今天，否则查不到新一天的报警
            if ((StartDate, EndDate) == _appliedDefaultRange && EndDate < DefaultEndDate)
                ApplyDefaultRange();

            AlarmSeverity? severity = SelectedSeverity switch
            {
                "信息" => AlarmSeverity.Information,
                "警告" => AlarmSeverity.Warning,
                "错误" => AlarmSeverity.Error,
                "致命" => AlarmSeverity.Fatal,
                _     => null
            };

            return new AlarmHistoryFilter(
                StartTime:          StartDate,
                EndTime:            EndDate,
                Severity:           severity,
                Category:           SelectedCategory == "全部" ? null : SelectedCategory,
                Source:             SelectedSource   == "全部" ? null : SelectedSource,
                ErrorCode:          string.IsNullOrWhiteSpace(QueryErrorCode)   ? null : QueryErrorCode,
                DescriptionKeyword: string.IsNullOrWhiteSpace(QueryDescription) ? null : QueryDescription);
        }

        /// <summary>按当前条件查询并刷新表格，返回本次使用的条件；失败返回 null（原因已写到状态栏）</summary>
        private async Task<AlarmHistoryFilter?> OnQueryHistoryAsync()
        {
            IsQuerying = true;
            HistoryStatusMessage = "查询中...";

            try
            {
                var filter = BuildHistoryFilter();

                // SQLite 的异步接口实际是同步执行，放到后台线程，避免数据多时界面卡住
                var result = await Task.Run(() => AlarmHistoryReader.ReadAllAsync(_alarmService, filter));
                _allHistoricalAlarms = result.Records;
                RefreshFilterDropdowns(result);
                ApplyHistorySort();
                RecalculateHistoryPagination();
                ChartSource = new AlarmChartSource(_allHistoricalAlarms, filter.StartTime, filter.EndTime, DescribeFilter(filter));
                return filter;
            }
            catch (Exception ex)
            {
                // 此前无 catch：查询异常（库文件被占用、年度分表缺失等）冒到全局处理器弹"系统错误"
                HistoryStatusMessage = $"查询失败：{ex.Message}";
                LogService?.Error($"[报警中心] 历史报警查询失败：{ex.Message}", LogCategories.Alarm, ex);
                return null;
            }
            finally
            {
                IsQuerying = false;
                RunPendingQuery();
            }
        }

        /// <summary>查询选中的报警 30 天内是第几次发生，只作参考，失败时不显示</summary>
        private async Task LoadRecurrenceAsync(AlarmRecord? alarm)
        {
            RecurrenceText = "";
            if (alarm == null) return;
            try
            {
                var (count, lastTime) = await Task.Run(() => AlarmHistoryReader.ReadPreviousAsync(_alarmService, alarm, RecurrenceDays));
                if (!ReferenceEquals(alarm, _selectedAlarm)) return; // 查询期间又选了别的报警
                RecurrenceText = lastTime == null
                    ? $"{RecurrenceDays} 天内首次发生"
                    : $"{RecurrenceDays} 天内第 {count + 1} 次，上次 {lastTime:yyyy-MM-dd HH:mm:ss}";
            }
            catch (Exception ex)
            {
                LogService?.Warn($"[报警中心] 查询报警发生次数失败：{ex.Message}", LogCategories.Alarm);
            }
        }

        /// <summary>时间以外的筛选条件，写在导出的图片上</summary>
        private string DescribeFilter(AlarmHistoryFilter filter)
        {
            var parts = new List<string>();
            if (filter.Severity != null)           parts.Add($"等级：{SelectedSeverity}");
            if (filter.Category != null)           parts.Add($"分类：{filter.Category}");
            if (filter.Source != null)             parts.Add($"来源：{filter.Source}");
            if (filter.ErrorCode != null)          parts.Add($"代码：{filter.ErrorCode}");
            if (filter.DescriptionKeyword != null) parts.Add($"描述：{filter.DescriptionKeyword}");
            return string.Join("  ", parts);
        }

        private void OnSaveChartImage()
        {
            if (ChartSource is not { Records.Count: > 0 } source) return;
            try
            {
                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title    = "导出异常统计图片",
                    Filter   = "PNG 图片 (*.png)|*.png",
                    FileName = $"异常统计_{source.StartTime:yyyyMMdd}-{source.EndTime:yyyyMMdd}_{DateTime.Now:yyyyMMddHHmmss}.png"
                };
                if (dialog.ShowDialog() != true) return;

                File.WriteAllBytes(dialog.FileName, AlarmChartPainter.ToPng(AlarmChartPainter.RenderForExport(source)));

                LogService?.Info($"[报警中心] 用户[{CurrentUserName}] 导出异常统计图片：{dialog.FileName}", "操作日志");
                MessageService.ShowMessage($"图片已保存：\n{dialog.FileName}", "导出图片",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                LogService?.Error($"[报警中心] 导出异常统计图片失败：{ex.Message}", LogCategories.Alarm, ex);
                MessageService.ShowMessage($"导出失败：{ex.Message}", "导出图片",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }

        // 从排行点进明细时临时加的代码 / 来源条件，以及加之前的值；回到图表时还原，否则条件留着，排行只剩这一条
        private (string? Code, string Source, string? OldCode, string OldSource)? _rankDetail;
        private bool _queryAgain;

        private void OnShowRankDetail(AlarmRankItem item)
        {
            if (item == null || !QueryHistoryCommand.CanExecute()) return;
            var (oldCode, oldSource) = (QueryErrorCode, SelectedSource);
            QueryErrorCode = item.ErrorCode;
            if (AvailableSources.Contains(item.Source)) SelectedSource = item.Source;
            _rankDetail = (QueryErrorCode, SelectedSource, oldCode, oldSource);
            IsChartMode = false;
            QueryHistoryCommand.Execute();
        }

        /// <summary>从明细回到图表：还原点排行之前的条件并重新查询。期间用户自己改过代码或来源的，按用户的条件</summary>
        private void LeaveRankDetail()
        {
            if (_rankDetail is not { } detail) return;
            _rankDetail = null;
            if (QueryErrorCode != detail.Code || SelectedSource != detail.Source) return;

            QueryErrorCode = detail.OldCode;
            SelectedSource = detail.OldSource;
            _queryAgain = true;
            RunPendingQuery();
        }

        /// <summary>上一次查询或导出还没结束时先记下，结束后再查</summary>
        private void RunPendingQuery()
        {
            if (!_queryAgain || !CanAccessHistory()) return;
            _queryAgain = false;
            QueryHistoryCommand.Execute();
        }

        /// <summary>导出前先按当前条件重新查询，保证报表和表格显示的是同一批数据</summary>
        private async Task OnExportHistoryAsync()
        {
            IsExporting = true;
            try
            {
                var filter = await OnQueryHistoryAsync();
                if (filter == null)
                {
                    MessageService.ShowMessage($"导出失败，{HistoryStatusMessage}", "导出报表",
                        System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                    return;
                }

                var records = _allHistoricalAlarms;
                if (records.Count == 0)
                {
                    MessageService.ShowMessage("当前筛选条件下没有历史报警，未生成报表。", "导出报表",
                        System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
                    return;
                }

                var dialog = new Microsoft.Win32.SaveFileDialog
                {
                    Title    = "导出异常报表",
                    Filter   = "Excel 文件 (*.xlsx)|*.xlsx",
                    FileName = $"异常报表_{filter.StartTime:yyyyMMdd}-{filter.EndTime:yyyyMMdd}_{DateTime.Now:yyyyMMddHHmmss}.xlsx"
                };
                if (dialog.ShowDialog() != true) return;

                HistoryStatusMessage = $"正在导出 {records.Count} 条...";
                var chart = AlarmChartPainter.RenderForExport(
                    new AlarmChartSource(records, filter.StartTime, filter.EndTime, DescribeFilter(filter)));
                await Task.Run(() => AlarmReportExporter.Export(records, chart, dialog.FileName));

                LogService?.Info($"[报警中心] 用户[{CurrentUserName}] 导出异常报表 {records.Count} 条：{dialog.FileName}", "操作日志");
                MessageService.ShowMessage($"已导出 {records.Count} 条报警：\n{dialog.FileName}", "导出报表",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                LogService?.Error($"[报警中心] 导出异常报表失败：{ex.Message}", LogCategories.Alarm, ex);
                var hint = ex is IOException or UnauthorizedAccessException
                    ? "\n请确认同名文件没有在 Excel 中打开，且该目录可以写入。"
                    : string.Empty;
                MessageService.ShowMessage($"导出失败：{ex.Message}{hint}", "导出报表",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
            finally
            {
                IsExporting = false;
                RunPendingQuery();
                if (HistoryStatusMessage.StartsWith("正在导出", StringComparison.Ordinal)) UpdateHistoryStatusMessage();
            }
        }

        // ── 排序 ─────────────────────────────────────────────────────────────

        /// <summary>按表头对全部查询结果排序（不只是当前页），回到第一页；重新查询后保持这个排序</summary>
        public void SortHistory(string member, ListSortDirection direction)
        {
            _historySort = (member, direction);
            ApplyHistorySort();
            RecalculateHistoryPagination();
        }

        private void ApplyHistorySort()
        {
            if (_historySort is not { } sort)
            {
                _sortedHistoricalAlarms = _allHistoricalAlarms;
                return;
            }

            Func<AlarmRecord, object?> key = sort.Member switch
            {
                nameof(AlarmRecord.Severity)  => r => r.Severity,
                nameof(AlarmRecord.Category)  => r => r.Category,
                nameof(AlarmRecord.ErrorCode) => r => r.ErrorCode,
                nameof(AlarmRecord.Source)    => r => r.Source,
                nameof(AlarmRecord.Message)   => r => r.Message,
                nameof(AlarmRecord.ClearTime) => r => r.ClearTime,
                _                             => r => r.TriggerTime
            };

            // 稳定排序：值相同的仍按触发时间从新到旧
            _sortedHistoricalAlarms = (sort.Direction == ListSortDirection.Ascending
                ? _allHistoricalAlarms.OrderBy(key)
                : _allHistoricalAlarms.OrderByDescending(key)).ToList();
        }

        // ── 分页方法 ──────────────────────────────────────────────────────────

        private void OnHistoryPageUpdated(FunctionEventArgs<int> e)
        {
            HistoryPageIndex = e.Info;
            ApplyHistoryPage(e.Info);
            UpdateHistoryStatusMessage();
        }

        private void RecalculateHistoryPagination()
        {
            int total = _allHistoricalAlarms.Count;
            HistoryMaxPageCount = Math.Max(1, (int)Math.Ceiling((double)total / HistoryPageSize));
            HistoryPageIndex    = 1;
            ApplyHistoryPage(1);
            UpdateHistoryStatusMessage();
        }

        private void ApplyHistoryPage(int pageIndex)
        {
            var page = _sortedHistoricalAlarms
                .Skip((pageIndex - 1) * HistoryPageSize)
                .Take(HistoryPageSize);

            HistoricalAlarms.Clear();
            foreach (var r in page)
                HistoricalAlarms.Add(r);
        }

        private void UpdateHistoryStatusMessage()
        {
            int total = _allHistoricalAlarms.Count;
            if (total == 0)
            {
                HistoryStatusMessage = "无记录";
                return;
            }
            if (IsChartMode)
            {
                HistoryStatusMessage = $"共 {total} 条";
                return;
            }
            int start = (_historyPageIndex - 1) * _historyPageSize + 1;
            int end   = Math.Min(_historyPageIndex * _historyPageSize, total);
            HistoryStatusMessage = $"共 {total} 条，显示第 {start}–{end} 条";
        }

        private void RefreshFilterDropdowns(AlarmHistoryResult result)
        {
            var currentCategory = SelectedCategory;
            var currentSource   = SelectedSource;

            FillOptions(AvailableCategories, result.Categories, currentCategory);
            FillOptions(AvailableSources,    result.Sources,    currentSource);

            SelectedCategory = currentCategory;
            SelectedSource   = currentSource;
        }

        /// <summary>只增不减：缩短时间范围后，之前出现过的选项仍然保留</summary>
        private static void FillOptions(ObservableCollection<string> options, IReadOnlyList<string> names, string current)
        {
            var all = options.Concat(names).Append(current).Where(n => n != "全部").Distinct().OrderBy(n => n).ToList();
            options.Clear();
            options.Add("全部");
            foreach (var name in all) options.Add(name);
        }
        // ── 清理 ─────────────────────────────────────────────────────────────

        /// <summary>销毁 ViewModel 并取消事件订阅</summary>
        public override void Destroy()
        {
            _clockTimer.Stop();
            EventAggregator.GetEvent<AlarmTriggeredEvent>().Unsubscribe(OnAlarmTriggered);
            EventAggregator.GetEvent<AlarmClearedEvent>().Unsubscribe(OnAlarmCleared);
            base.Destroy();
        }
    }
}
