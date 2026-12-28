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
using System.IO;
using System.Linq;
using System.Threading.Tasks;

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

        // 历史查询三层结构：全量缓存 → 当前页显示
        private List<AlarmRecord> _allHistoricalAlarms = new();

        /// <summary>当前页历史报警（DataGrid 数据源）</summary>
        public ObservableCollection<AlarmRecord> HistoricalAlarms { get; } = new();

        // ── 历史查询过滤条件 ──────────────────────────────────────────────────

        // 默认范围：今年 1 月 1 日到今天结束
        private static DateTime DefaultStartDate => new(DateTime.Now.Year, 1, 1);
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
                if (SetProperty(ref _isChartMode, value) && ChartSource != null)
                    UpdateHistoryStatusMessage();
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

        // ── 选中的报警（联动 SOP 看板） ─────────────────────────────────────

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
        }

        // ── 导航生命周期 ──────────────────────────────────────────────────────

        /// <summary>允许重复导航至本视图</summary>
        public override bool IsNavigationTarget(NavigationContext navigationContext) => true;

        /// <summary>本实例依赖 IsNavigationTarget 复用，必须保留在 Region 中才可能被匹配到。</summary>
        public override bool KeepAlive => true;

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
            var (cleared, skipped) = _alarmPermission.ClearAllAuthorized();
            if (skipped > 0)
            {
                MessageService.ShowMessage(
                    $"已清除 {cleared} 条报警，另有 {skipped} 条报警因当前用户（{_alarmPermission.CurrentUserLevel.ToDisplayName()}）权限不足未清除。\n" +
                    "请登录更高权限账号后再处理。",
                    "权限不足", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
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

        /// <summary>执行前再校验一次：按钮状态刷新与用户切换之间可能有时间差</summary>
        private void ClearWithPermission(AlarmRecord record)
        {
            if (!_alarmPermission.CanClear(record))
            {
                MessageService.ShowMessage(
                    $"清除报警「{record.Message}」需要「{_alarmPermission.GetRequiredLevel(record.ErrorCode).ToDisplayName()}」及以上权限，" +
                    $"当前用户为「{_alarmPermission.CurrentUserLevel.ToDisplayName()}」。",
                    "权限不足", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }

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
                _allHistoricalAlarms = await Task.Run(() => AlarmHistoryReader.ReadAllAsync(_alarmService, filter));
                RefreshFilterDropdowns(_allHistoricalAlarms);
                RecalculateHistoryPagination();
                ChartSource = new AlarmChartSource(_allHistoricalAlarms, filter.StartTime, filter.EndTime, DescribeFilter(filter));
                return filter;
            }
            catch (Exception ex)
            {
                // 此前无 catch：查询异常（库文件被占用、年度分表缺失等）冒到全局处理器弹"系统错误"
                HistoryStatusMessage = $"查询失败：{ex.Message}";
                LogService?.Error($"[报警中心] 历史报警查询失败：{ex.Message}", "Alarm", ex);
                return null;
            }
            finally
            {
                IsQuerying = false;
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
                LogService?.Error($"[报警中心] 导出异常统计图片失败：{ex.Message}", "Alarm", ex);
                MessageService.ShowMessage($"导出失败：{ex.Message}", "导出图片",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
        }

        private void OnShowRankDetail(AlarmRankItem item)
        {
            if (item == null || !QueryHistoryCommand.CanExecute()) return;
            QueryErrorCode = item.ErrorCode;
            if (AvailableSources.Contains(item.Source)) SelectedSource = item.Source;
            IsChartMode = false;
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
                LogService?.Error($"[报警中心] 导出异常报表失败：{ex.Message}", "Alarm", ex);
                var hint = ex is IOException or UnauthorizedAccessException
                    ? "\n请确认同名文件没有在 Excel 中打开，且该目录可以写入。"
                    : string.Empty;
                MessageService.ShowMessage($"导出失败：{ex.Message}{hint}", "导出报表",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
            finally
            {
                IsExporting = false;
                if (HistoryStatusMessage.StartsWith("正在导出", StringComparison.Ordinal)) UpdateHistoryStatusMessage();
            }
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
            var page = _allHistoricalAlarms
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

        private void RefreshFilterDropdowns(IReadOnlyList<AlarmRecord> results)
        {
            var currentCategory = SelectedCategory;
            var currentSource   = SelectedSource;

            AvailableCategories.Clear();
            AvailableCategories.Add("全部");
            foreach (var cat in results.Select(r => r.Category).Where(c => !string.IsNullOrEmpty(c)).Distinct().OrderBy(c => c))
                AvailableCategories.Add(cat!);

            AvailableSources.Clear();
            AvailableSources.Add("全部");
            foreach (var src in results.Select(r => r.Source).Where(s => !string.IsNullOrEmpty(s)).Distinct().OrderBy(s => s))
                AvailableSources.Add(src!);

            SelectedCategory = AvailableCategories.Contains(currentCategory) ? currentCategory : "全部";
            SelectedSource   = AvailableSources.Contains(currentSource)      ? currentSource   : "全部";
        }

        // ── 清理 ─────────────────────────────────────────────────────────────

        /// <summary>销毁 ViewModel 并取消事件订阅</summary>
        public override void Destroy()
        {
            EventAggregator.GetEvent<AlarmTriggeredEvent>().Unsubscribe(OnAlarmTriggered);
            EventAggregator.GetEvent<AlarmClearedEvent>().Unsubscribe(OnAlarmCleared);
            base.Destroy();
        }
    }
}
