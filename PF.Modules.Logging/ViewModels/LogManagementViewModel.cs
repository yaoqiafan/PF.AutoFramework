using Microsoft.Win32;
using PF.Infrastructure.Logging;
using PF.UI.Infrastructure.PrismBase;
using PF.Core.Constants;
using PF.Core.Entities.Logging;
using PF.Core.Enums;
using PF.Core.Interfaces.Logging;
using PF.UI.Shared.Data;
using Prism.Commands;
using Prism.Navigation.Regions;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using PF.UI.Infrastructure.Dialog.Basic;

namespace PF.Modules.Logging.ViewModels
{
    /// <summary>日志管理 ViewModel</summary>
    public class LogManagementViewModel : RegionViewModelBase
    {
        private readonly ILogService _logService;
        private readonly CategoryLogger _uiLogger;

        /// <summary>全量原始数据缓存（从磁盘加载后不再变动）</summary>
        private List<LogEntry> _allLogs = new();

        /// <summary>经过筛选后的数据（分页的数据来源）</summary>
        private List<LogEntry> _filteredLogs = new();

        /// <summary>初始化日志管理 ViewModel</summary>
        public LogManagementViewModel(ILogService logService, IMessageService messageService)
        {
            _logService = logService ?? throw new ArgumentNullException(nameof(logService));
            _uiLogger = CategoryLoggerFactory.UI(_logService);

            ExportLogsCommand = new DelegateCommand(ExportLogs);
            CopySelectedCommand = new DelegateCommand<IList>(CopySelected);
            ExportSelectedCommand = new DelegateCommand<IList>(ExportSelected);
            QueryHistoryCommand = new DelegateCommand(async () => await QueryHistory());
            QuickRangeCommand = new DelegateCommand<string>(async minutes => await QueryQuickRange(minutes));
            ShowAroundCommand = new DelegateCommand<LogEntry>(async entry => await ShowAroundEntry(entry));
            ExitAroundCommand = new DelegateCommand(ExitAround);
            ClearCategoryFilterCommand = new DelegateCommand(() => CheckCategories(Array.Empty<string>()));

            _selectedFilterLevel = AllLevels;
            _startDate = DateTime.Today;
            _endDate = EndOfToday;
        }

        #region 数据集合

        /// <summary>当前页显示的日志列表（绑定到 DataGrid）</summary>
        public ObservableCollection<LogEntry> DataList { get; } = new();

        #endregion

        #region 分页属性

        private int _pageSize = 200;
        /// <summary>每页显示条数</summary>
        public int PageSize
        {
            get => _pageSize;
            set
            {
                int safe = value < 1 ? 1 : value;
                if (SetProperty(ref _pageSize, safe))
                    RecalculatePagination();
            }
        }

        private int _pageIndex = 1;
        /// <summary>当前页码</summary>
        public int PageIndex
        {
            get => _pageIndex;
            set => SetProperty(ref _pageIndex, value);
        }

        private int _maxPageCount = 1;
        /// <summary>总页数</summary>
        public int MaxPageCount
        {
            get => _maxPageCount;
            set => SetProperty(ref _maxPageCount, value);
        }

        /// <summary>翻页命令</summary>
        public DelegateCommand<FunctionEventArgs<int>> PageUpdatedCmd => new(PageUpdated);

        // 前后日志不分页，否则目标正好在页边时，它前面或后面的日志会在另一页
        private int EffectivePageSize => IsAroundMode ? int.MaxValue : PageSize;

        private void RecalculatePagination()
        {
            int pages = (int)Math.Ceiling(_filteredLogs.Count / (double)EffectivePageSize);
            MaxPageCount = pages > 0 ? pages : 1;
            PageUpdated(new FunctionEventArgs<int>(1));
        }

        private void PageUpdated(FunctionEventArgs<int> info)
        {
            int target = info.Info;
            if (target < 1) target = 1;
            if (target > MaxPageCount) target = MaxPageCount;

            PageIndex = target;
            DataList.Clear();
            foreach (var item in _filteredLogs.Skip((PageIndex - 1) * EffectivePageSize).Take(EffectivePageSize))
                DataList.Add(item);

            UpdateStatusMessage();
        }

        #endregion

        #region 查询/筛选属性

        private static DateTime EndOfToday => DateTime.Today.AddDays(1).AddSeconds(-1);

        private DateTime _startDate;
        /// <summary>开始时间（精确到秒）</summary>
        public DateTime StartDate
        {
            get => _startDate;
            set => SetProperty(ref _startDate, value);
        }

        private DateTime _endDate;
        /// <summary>结束时间（精确到秒，含这一秒）</summary>
        public DateTime EndDate
        {
            get => _endDate;
            set => SetProperty(ref _endDate, value);
        }

        private string _queryKeyword;
        /// <summary>关键词搜索</summary>
        public string QueryKeyword
        {
            get => _queryKeyword;
            set
            {
                if (SetProperty(ref _queryKeyword, value))
                    ApplyFilterAndPaginate();
            }
        }

        private const string AllLevels = "全部";

        // 选项文字 → 判断条件。排查时多半要"某级别及以上"，单看一种级别的放在后面
        private static readonly (string Text, Func<LogLevel, bool> Match)[] LevelFilters =
        {
            (AllLevels, _ => true),
            ("Info 及以上", l => l >= LogLevel.Info),
            ("Warn 及以上", l => l >= LogLevel.Warn),
            ("Error 及以上", l => l >= LogLevel.Error),
            ("仅 Debug", l => l == LogLevel.Debug),
            ("仅 Info", l => l == LogLevel.Info),
            ("仅 Success", l => l == LogLevel.Success),
            ("仅 Warn", l => l == LogLevel.Warn),
            ("仅 Error", l => l == LogLevel.Error),
            ("仅 Fatal", l => l == LogLevel.Fatal),
        };

        /// <summary>日志级别过滤选项</summary>
        public IReadOnlyList<string> FilterLevels { get; } = LevelFilters.Select(f => f.Text).ToArray();

        private string _selectedFilterLevel;
        /// <summary>选中的过滤级别</summary>
        public string SelectedFilterLevel
        {
            get => _selectedFilterLevel;
            set
            {
                if (SetProperty(ref _selectedFilterLevel, value))
                    ApplyFilterAndPaginate();
            }
        }

        /// <summary>分类过滤选项，可多选；一个都不勾表示全部。查到过的分类一直保留</summary>
        public ObservableCollection<LogCategoryOption> FilterCategories { get; } = new();

        /// <summary>分类筛选按钮上的文字</summary>
        public string CategoryFilterText
        {
            get
            {
                var names = CheckedCategories();
                return names.Count switch { 0 => "全部", 1 => LogCategories.GetDisplayName(names.First()), _ => $"已选 {names.Count} 类" };
            }
        }

        private HashSet<string> CheckedCategories() =>
            FilterCategories.Where(c => c.IsChecked).Select(c => c.Name).ToHashSet();

        /// <summary>只勾选指定的分类，合并成一次筛选。</summary>
        private void CheckCategories(ICollection<string> names)
        {
            _suspendFilter = true;
            foreach (var option in FilterCategories) option.IsChecked = names.Contains(option.Name);
            _suspendFilter = false;
            OnCategoryChecked();
        }

        private void OnCategoryChecked()
        {
            if (_suspendFilter) return;
            RaisePropertyChanged(nameof(CategoryFilterText));
            ApplyFilterAndPaginate();
        }

        /// <summary>内置分类按固定顺序在前，项目自定义的按名称排在后面</summary>
        private static int CompareCategory(string a, string b)
        {
            var order = LogCategories.GetBuiltInCategories();
            int ia = Array.IndexOf(order, a), ib = Array.IndexOf(order, b);
            if (ia < 0) ia = order.Length;
            if (ib < 0) ib = order.Length;
            return ia != ib ? ia.CompareTo(ib) : string.CompareOrdinal(a, b);
        }

        private void AddCategoryOptions(IEnumerable<LogEntry> logs)
        {
            var known = FilterCategories.Select(c => c.Name).ToHashSet();
            foreach (var name in logs.Select(l => l.Category).Where(c => !string.IsNullOrEmpty(c)).Distinct().Where(known.Add).ToList())
            {
                int index = FilterCategories.TakeWhile(c => CompareCategory(c.Name, name) < 0).Count();
                FilterCategories.Insert(index, new LogCategoryOption(name, OnCategoryChecked));
            }
        }

        #endregion

        #region 前后日志

        private const int AroundMinutes = 1;

        /// <summary>进入"前后日志"之前的查询条件与结果，用来原样返回</summary>
        private sealed record Snapshot(DateTime Start, DateTime End, string Level, string Keyword,
            HashSet<string> Categories, List<LogEntry> Logs, int Page, LogEntry Entry);

        private Snapshot? _snapshot;
        private string? _returnView;

        private string? _aroundTitle;
        /// <summary>正在看某条日志（或某个时间）的前后日志时的提示；平时为 null</summary>
        public string? AroundTitle
        {
            get => _aroundTitle;
            private set
            {
                if (SetProperty(ref _aroundTitle, value)) RaisePropertyChanged(nameof(IsAroundMode));
            }
        }

        /// <summary>是否正在看前后日志</summary>
        public bool IsAroundMode => AroundTitle != null;

        private string _exitAroundText = string.Empty;
        /// <summary>返回按钮文字</summary>
        public string ExitAroundText
        {
            get => _exitAroundText;
            private set => SetProperty(ref _exitAroundText, value);
        }

        private LogEntry? _selectedLog;
        /// <summary>选中的日志（多选时为第一条）</summary>
        public LogEntry? SelectedLog
        {
            get => _selectedLog;
            set => SetProperty(ref _selectedLog, value);
        }

        /// <summary>需要把某条日志滚动到可见位置时触发（UI 线程）</summary>
        public event Action<LogEntry>? ScrollRequested;

        /// <summary>带着时间参数打开本页时（如从异常中心跳转），直接显示那个时间前后的日志</summary>
        public override async void OnNavigatedTo(NavigationContext navigationContext)
        {
            base.OnNavigatedTo(navigationContext);
            var parameters = navigationContext?.Parameters;
            if (parameters == null || !parameters.TryGetValue(NavigationConstants.Parameters.LogAroundTime, out DateTime time)) return;

            parameters.TryGetValue(NavigationConstants.Parameters.ReturnView, out _returnView);
            ExitAroundText = "返回上一页";
            await ShowAround(time, null);
        }

        private async Task ShowAroundEntry(LogEntry entry)
        {
            if (entry == null || IsQuerying) return;
            // 在前后日志里继续往前后看时，仍然返回最初的结果
            if (!IsAroundMode)
            {
                _snapshot = new Snapshot(StartDate, EndDate, SelectedFilterLevel, QueryKeyword, CheckedCategories(), _allLogs, PageIndex, entry);
                ExitAroundText = "返回原结果";
            }
            await ShowAround(entry.Timestamp, entry);
        }

        /// <summary>不带任何筛选条件，显示某个时间前后的全部日志，并定位到那条日志（没有指定时定位到最接近的一条）。</summary>
        private async Task ShowAround(DateTime time, LogEntry? entry)
        {
            SetFilters(AllLevels, string.Empty, Array.Empty<string>());
            StartDate = TrimToSecond(time.AddMinutes(-AroundMinutes));
            EndDate = TrimToSecond(time.AddMinutes(AroundMinutes));
            AroundTitle = $"{time:yyyy-MM-dd HH:mm:ss} 前后 {AroundMinutes} 分钟的全部日志";
            await LoadLogs();

            var target = entry == null ? null : _allLogs.FirstOrDefault(l =>
                l.Timestamp == entry.Timestamp && l.Level == entry.Level && l.Category == entry.Category && l.Message == entry.Message);
            target ??= _allLogs.MinBy(l => (l.Timestamp - time).Duration());
            if (target != null) GoTo(target);
        }

        private void ExitAround()
        {
            if (IsQuerying) return;
            if (_snapshot is not { } s)
            {
                if (!string.IsNullOrEmpty(_returnView))
                    RegionManager.RequestNavigate(NavigationConstants.Regions.SoftwareViewRegion, _returnView);
                return;
            }

            LeaveAroundMode();
            StartDate = s.Start;
            EndDate = s.End;
            _allLogs = s.Logs;
            SetFilters(s.Level, s.Keyword, s.Categories);
            PageUpdated(new FunctionEventArgs<int>(s.Page));
            GoTo(s.Entry);
        }

        private void LeaveAroundMode()
        {
            _snapshot = null;
            AroundTitle = null;
        }

        /// <summary>一次改多个筛选条件，只筛选一遍。</summary>
        private void SetFilters(string level, string keyword, ICollection<string> categories)
        {
            _suspendFilter = true;
            SelectedFilterLevel = level;
            QueryKeyword = keyword;
            _suspendFilter = false;
            CheckCategories(categories);
        }

        /// <summary>翻到日志所在的页，选中并滚动到它。</summary>
        private void GoTo(LogEntry entry)
        {
            int index = _filteredLogs.IndexOf(entry);
            if (index < 0) return;
            PageUpdated(new FunctionEventArgs<int>(index / EffectivePageSize + 1));
            SelectedLog = entry;
            ScrollRequested?.Invoke(entry);
        }

        private static DateTime TrimToSecond(DateTime time) => time.AddTicks(-(time.Ticks % TimeSpan.TicksPerSecond));

        #endregion

        #region 状态属性

        private bool _isQuerying;
        /// <summary>是否正在从磁盘读取</summary>
        public bool IsQuerying
        {
            get => _isQuerying;
            set => SetProperty(ref _isQuerying, value);
        }

        private string _queryStatusMessage;
        /// <summary>底部状态栏文字</summary>
        public string QueryStatusMessage
        {
            get => _queryStatusMessage;
            set => SetProperty(ref _queryStatusMessage, value);
        }

        #endregion

        #region 命令

        /// <summary>导出日志命令</summary>
        public DelegateCommand ExportLogsCommand { get; }
        /// <summary>复制选中日志命令（参数为 DataGrid.SelectedItems）</summary>
        public DelegateCommand<IList> CopySelectedCommand { get; }
        /// <summary>导出选中日志命令（参数为 DataGrid.SelectedItems）</summary>
        public DelegateCommand<IList> ExportSelectedCommand { get; }
        /// <summary>查询历史日志命令</summary>
        public DelegateCommand QueryHistoryCommand { get; }
        /// <summary>快捷时间范围命令，参数为最近多少分钟；点击后直接查询</summary>
        public DelegateCommand<string> QuickRangeCommand { get; }
        /// <summary>查看某条日志前后的全部日志</summary>
        public DelegateCommand<LogEntry> ShowAroundCommand { get; }
        /// <summary>退出前后日志，返回之前的结果或来源页面</summary>
        public DelegateCommand ExitAroundCommand { get; }
        /// <summary>取消分类勾选，显示全部分类</summary>
        public DelegateCommand ClearCategoryFilterCommand { get; }

        #endregion

        #region 方法

        private bool _suspendFilter;

        private void ApplyFilterAndPaginate()
        {
            if (_suspendFilter) return;
            var level = LevelFilters.FirstOrDefault(f => f.Text == SelectedFilterLevel).Match ?? (_ => true);
            var categories = CheckedCategories();
            _filteredLogs = _allLogs.Where(l => level(l.Level)
                && (categories.Count == 0 || categories.Contains(l.Category))
                && MatchKeyword(l)).ToList();
            RecalculatePagination();
        }

        private bool MatchKeyword(LogEntry entry)
        {
            if (!string.IsNullOrEmpty(QueryKeyword))
            {
                bool msgMatch = entry.Message?.Contains(QueryKeyword, StringComparison.OrdinalIgnoreCase) ?? false;
                bool catMatch = LogCategories.GetDisplayName(entry.Category).Contains(QueryKeyword, StringComparison.OrdinalIgnoreCase)
                    || (entry.Category?.Contains(QueryKeyword, StringComparison.OrdinalIgnoreCase) ?? false);
                return msgMatch || catMatch;
            }

            return true;
        }

        private void UpdateStatusMessage()
        {
            if (_allLogs.Count == 0)
            {
                QueryStatusMessage = "暂无数据，请先点击「从磁盘读取」";
                return;
            }

            string filterHint = _filteredLogs.Count < _allLogs.Count
                ? $"已筛选 {_filteredLogs.Count} / 共 {_allLogs.Count} 条"
                : $"共 {_allLogs.Count} 条";

            QueryStatusMessage = $"{filterHint}，第 {PageIndex} / {MaxPageCount} 页";
        }

        private async Task QueryHistory()
        {
            if (IsQuerying) return;
            if (StartDate > EndDate)
            {
                MessageService.ShowMessage("开始时间不能晚于结束时间。", "提示");
                return;
            }
            LeaveAroundMode();
            await LoadLogs();
        }

        private async Task QueryQuickRange(string minutes)
        {
            if (IsQuerying || !int.TryParse(minutes, out int value)) return;
            var now = DateTime.Now;
            StartDate = TrimToSecond(now.AddMinutes(-value));
            EndDate = TrimToSecond(now);
            await QueryHistory();
        }

        /// <summary>按当前时间范围从磁盘读取，等级 / 分类 / 关键字条件保持不变。</summary>
        private async Task LoadLogs()
        {
            IsQuerying = true;
            QueryStatusMessage = "正在扫描文件...";
            // 换新列表而不是清空：旧列表可能还留在 _snapshot 里等着返回
            _allLogs = new();
            _filteredLogs = new();
            DataList.Clear();

            try
            {
                var queryParams = new LogQueryParams
                {
                    StartTime = StartDate,
                    EndTime = EndDate.AddSeconds(1).AddTicks(-1),
                    Keyword = null,     // 全量取回，内存二次筛选
                    MaxResults = null,  // 无上限
                    OrderByDescending = true
                };

                var results = await Task.Run(() => _logService.QueryHistoricalLogs(queryParams));

                if (results != null && results.Any())
                {
                    _allLogs = results;

                    AddCategoryOptions(results);
                    ApplyFilterAndPaginate();
                }
                else
                {
                    RecalculatePagination();
                    QueryStatusMessage = "这段时间没有日志（超过保留天数的日志会自动删除）";
                }
            }
            catch (Exception ex)
            {
                QueryStatusMessage = $"查询出错: {ex.Message}";
                _uiLogger.Error("历史日志查询失败", ex);
            }
            finally
            {
                IsQuerying = false;
            }
        }

        private void ExportLogs()
        {
            if (!_filteredLogs.Any())
            {
                MessageService.ShowMessage("当前列表中没有数据可供导出。", "提示");
                return;
            }

            ExportToFile(_filteredLogs, "Log_Export");
        }

        private void ExportSelected(IList selectedItems)
        {
            var logs = GetSelectedLogs(selectedItems);
            if (logs.Count == 0)
            {
                MessageService.ShowMessage("请先选中要导出的日志。", "提示");
                return;
            }

            ExportToFile(logs, "Log_Selected");
        }

        private void CopySelected(IList selectedItems)
        {
            var logs = GetSelectedLogs(selectedItems);
            if (logs.Count == 0)
                return;

            var sb = new StringBuilder();
            foreach (var log in logs)
            {
                sb.Append($"[{log.Timestamp:yyyy-MM-dd HH:mm:ss.fff}] [{log.Level}]");
                if (!string.IsNullOrEmpty(log.Category))
                    sb.Append($" [{LogCategories.GetDisplayName(log.Category)}]");
                sb.Append(' ').AppendLine(log.Message);
            }

            try
            {
                Clipboard.SetText(sb.ToString());
            }
            catch (Exception ex)
            {
                // 剪贴板被其他进程占用时 SetText 会抛 COMException
                MessageService.ShowMessage($"复制失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// SelectedItems 的顺序是用户点选的先后顺序，这里按当前页的显示顺序重新排列，
        /// 保证复制/导出出来的内容和界面上看到的上下顺序一致。
        /// </summary>
        private List<LogEntry> GetSelectedLogs(IList selectedItems)
        {
            if (selectedItems == null || selectedItems.Count == 0)
                return new List<LogEntry>();

            var selected = new HashSet<LogEntry>(selectedItems.OfType<LogEntry>());
            return DataList.Where(selected.Contains).ToList();
        }

        private void ExportToFile(IReadOnlyCollection<LogEntry> logs, string filePrefix)
        {
            var saveDialog = new SaveFileDialog
            {
                Filter = "CSV 文件 (*.csv)|*.csv|文本文件 (*.txt)|*.txt",
                FileName = $"{filePrefix}_{DateTime.Now:yyyyMMdd_HHmmss}",
                DefaultExt = ".csv"
            };

            if (saveDialog.ShowDialog() == true)
            {
                try
                {
                    var sb = new StringBuilder();
                    sb.AppendLine("时间,等级,分类,内容");

                    foreach (var log in logs)
                    {
                        string safeMsg = log.Message?.Replace("\"", "\"\"").Replace("\r", " ").Replace("\n", " ");
                        sb.AppendLine($"{log.Timestamp:yyyy-MM-dd HH:mm:ss.fff},{log.Level},{LogCategories.GetDisplayName(log.Category)},\"{safeMsg}\"");
                    }

                    File.WriteAllText(saveDialog.FileName, sb.ToString(), Encoding.UTF8);
                    _uiLogger.Info($"用户导出了 {logs.Count} 条日志到 {saveDialog.FileName}");
                    MessageService.ShowMessage($"导出成功！共 {logs.Count} 条\n路径: {saveDialog.FileName}",
                        "成功", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
                {
                    MessageService.ShowMessage($"导出失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        #endregion
    }

    /// <summary>日志分类的一个勾选项</summary>
    public class LogCategoryOption : BindableBase
    {
        private readonly Action _checkedChanged;

        /// <summary>初始化勾选项</summary>
        public LogCategoryOption(string name, Action checkedChanged)
        {
            Name = name;
            _checkedChanged = checkedChanged;
        }

        /// <summary>分类名</summary>
        public string Name { get; }

        /// <summary>界面显示名</summary>
        public string DisplayName => LogCategories.GetDisplayName(Name);

        private bool _isChecked;
        /// <summary>是否勾选</summary>
        public bool IsChecked
        {
            get => _isChecked;
            set
            {
                if (SetProperty(ref _isChecked, value)) _checkedChanged();
            }
        }
    }
}
