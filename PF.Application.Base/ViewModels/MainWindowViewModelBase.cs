using PF.Application.Base.Configuration;
using PF.Application.Base.Models;
using PF.Application.Base.Services;
using PF.Core.Constants;
using PF.Core.Entities.Identity;
using PF.Core.Enums;
using PF.Core.Interfaces.Alarm;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Identity;
using PF.Core.Interfaces.SecsGem;
using PF.Core.Interfaces.Station;
using PF.Core.Models;
using PF.UI.Controls;
using PF.UI.Infrastructure.Navigation;
using PF.UI.Infrastructure.PrismBase;
using PF.UI.Shared.Data;
using PF.UI.Shared.Tools;
using Prism.Commands;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace PF.Application.Base.ViewModels
{
    /// <summary>
    /// 主窗口 ViewModel 基类。
    /// 包含导航、权限拦截、报警联动、空闲降权、机台状态等全部框架逻辑。
    /// 子类通过重写 <see cref="PollDeviceStatuses"/> 向 <see cref="DeviceStatusItems"/> 填充项目特有硬件状态。
    /// </summary>
    public class MainWindowViewModelBase : RegionViewModelBase
    {
        #region 私有字段

        private readonly INavigationMenuService _navigationMenuService;
        private readonly IContainerProvider _containerProvider;
        private readonly CommonSettings _commonSettings;
        private readonly IAlarmService _alarmService;
        private readonly IMasterController _masterController;
        private readonly IdleMonitorService _idleMonitor;

        private CancellationTokenSource _cts;
        private Task _runningTask;
        private string _currentViewName = string.Empty;

        // 点菜单后等选中效果播完（扁平风格的滑块 250 ms）再切页的毫秒数：建页面会占住界面线程，同时进行时动画会停在半路
        private const int MenuNavigationDelayMs = 300;
        private DispatcherTimer? _pendingNavigation;

        // 子类在 PollDeviceStatuses() 中使用，Splash 后由 OnLoading 延迟解析
        /// <summary>硬件管理服务（Splash 完成后延迟解析，供子类 PollDeviceStatuses 使用）。</summary>
        protected IHardwareManagerService? HardwareManager { get; private set; }
        /// <summary>SECS/GEM 管理服务（可选，未注册时为 null）。</summary>
        protected ISecsGemManager? SecsGemManager { get; private set; }

        #endregion

        #region 公共集合

        /// <summary>侧边栏导航菜单项集合（按权限过滤后绑定到 MainWindow）。</summary>
        public ObservableCollection<NavigationItem> MenuItems { get; } = new();

        /// <summary>
        /// 状态栏设备状态列表（数据驱动，子类在 PollDeviceStatuses 中更新）
        /// </summary>
        public ObservableCollection<DeviceStatusItem> DeviceStatusItems { get; } = new();

        #endregion

        #region 构造函数

        /// <summary>注入全部依赖并初始化命令、报警联动、空闲降权订阅。</summary>
        public MainWindowViewModelBase(
            INavigationMenuService navigationMenuService,
            IContainerProvider containerProvider,
            CommonSettings commonSettings,
            IAlarmService alarmService,
            IMasterController masterController)
        {
            _navigationMenuService = navigationMenuService;
            _containerProvider = containerProvider;
            _commonSettings = commonSettings;
            _alarmService = alarmService;
            _masterController = masterController;

            _idleMonitor = new IdleMonitorService(_commonSettings.NoUseTime);
            _commonSettings.Saved += (_, _) => _idleMonitor.SetTimeout(_commonSettings.NoUseTime);

            UserService.CurrentUserChanged += OnUserChanged;
            CurrentUser = UserService.CurrentUser ?? new UserInfo { Root = UserLevel.Null, AccessibleViews = new List<string>() };

            _idleMonitor.IdleTimeout += OnIdleTimeout;
            // 主窗口创建前已登录高权限账号时收不到变更事件，这里补上计时
            if (CurrentUser.Root > UserLevel.Operator) _idleMonitor.Start();

            EventAggregator.GetEvent<AlarmTriggeredEvent>()
                .Subscribe(OnGlobalAlarmTriggered, ThreadOption.UIThread, keepSubscriberReferenceAlive: true);
            EventAggregator.GetEvent<AlarmClearedEvent>()
                .Subscribe(_ => RefreshAlarmStatus(), ThreadOption.UIThread, keepSubscriberReferenceAlive: true);

            LoadCommand = new DelegateCommand(OnLoading);
            SwitchItemCmd = new DelegateCommand<FunctionEventArgs<object>>(OnNavigated);
            ChangeExpandCmd = new DelegateCommand<string>(e =>
            {
                if (Enum.TryParse<ExpandMode>(e, out ExpandMode result))
                    Expand = result;
            });

            NavigateToAlarmCenterCmd = new DelegateCommand(() =>
            {
                CancelPendingNavigation();
                WatchRegionNavigation();
                _menuTargetView = NavigationConstants.Views.AlarmCenterView;
                _currentViewName = NavigationConstants.Views.AlarmCenterView;
                RegionManager.RequestNavigate(
                    NavigationConstants.Regions.SoftwareViewRegion,
                    NavigationConstants.Views.AlarmCenterView);
            });

            // 状态栏「当前权限」点击：弹出登录框切换账号（与侧边栏「权限获取」同一个对话框）
            ShowLoginDialogCmd = new DelegateCommand(() =>
                DialogService.ShowDialog(NavigationConstants.Dialogs.LoginView, _ => { }));

            // 状态栏条目加入时注入统一的操作执行器（子类通常在自身构造函数中 Add 条目，晚于此处订阅）
            DeviceStatusItems.CollectionChanged += (_, e) =>
            {
                if (e.NewItems == null) return;
                foreach (DeviceStatusItem item in e.NewItems)
                    item.Executor = ExecuteStatusActionAsync;
            };
        }

        #endregion

        #region 状态栏操作

        /// <summary>
        /// 状态栏条目操作的统一执行入口：权限 → 机台状态 → 二次确认 → 带超时执行 → 结果提示 → 操作日志。
        /// 子类可重写以追加项目特有的限制（如某些设备在特定工站状态下禁止重连）。
        /// </summary>
        protected virtual async Task ExecuteStatusActionAsync(DeviceStatusItem item, StatusItemAction action)
        {
            string target = item.Label.TrimEnd('：', ':', ' ');
            string title = $"{target} - {action.Header}";

            if (!UserService.IsAuthorized(action.MinUserLevel))
            {
                MessageService.ShowMessage($"“{action.Header}”需要 {action.MinUserLevel} 及以上权限。",
                    "权限不足", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var state = _masterController.CurrentState;
            if (!action.AllowWhileMachineBusy && IsMachineLocked(state))
            {
                MessageService.ShowMessage($"设备{MachineStateText}期间禁止执行“{action.Header}”，请先暂停或停止设备。",
                    "操作受限", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (!string.IsNullOrEmpty(action.ConfirmText))
            {
                var confirm = await MessageService.ShowMessageAsync($"{action.ConfirmText}\n\n确定对【{target}】执行“{action.Header}”吗？",
                    title, MessageBoxButton.YesNo, MessageBoxImage.Question);
                if (confirm != ButtonResult.Yes) return;
            }

            item.IsBusy = true;
            bool success = false;
            string? error = null;
            try
            {
                using var cts = new CancellationTokenSource(action.Timeout);
                // 放到线程池执行，避免设备 SDK 的同步阻塞卡住 UI
                success = await Task.Run(() => action.Execute(cts.Token), cts.Token);
            }
            catch (OperationCanceledException)
            {
                error = $"执行超时（{action.Timeout.TotalSeconds:F0} 秒）";
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            finally
            {
                item.IsBusy = false;
            }

            string result = success ? "成功" : $"失败{(error == null ? "" : $"：{error}")}";
            LogService?.Info($"[状态栏] 用户[{CurrentUserName}] 对 {target} 执行「{action.Header}」→ {result}（机台状态：{state}）", "操作日志");
            MessageService.ShowMessage($"{target}“{action.Header}”{result}", title, MessageBoxButton.OK,
                success ? MessageBoxImage.Information : MessageBoxImage.Error);
        }

        #endregion

        #region 用户变更

        private void OnUserChanged(object sender, UserInfo? newUser)
        {
            CurrentUser = newUser ?? new UserInfo { Root = UserLevel.Null, AccessibleViews = new List<string>() };

            if (CurrentUser.Root > UserLevel.Operator)
                _idleMonitor.Start();
            else
                _idleMonitor.Stop();

            RefreshMenu();
            EventAggregator.GetEvent<UserChangedEvent>().Publish(CurrentUser);

            if (CurrentUser.Root == UserLevel.Null)
            {
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    CancelPendingNavigation();
                    if (RegionManager.Regions.ContainsRegionWithName(NavigationConstants.Regions.SoftwareViewRegion))
                    {
                        var region = RegionManager.Regions[NavigationConstants.Regions.SoftwareViewRegion];
                        foreach (var view in region.Views.ToArray())
                            region.Remove(view);
                    }
                    SelectedMenuItem = null;
                    _currentViewName = string.Empty;
                });
                return;
            }

            LeavePageIfNotAllowed();
        }

        /// <summary>
        /// 切换账号（登录、注销）后，新账号不能停留在当前页面时回到运行界面：
        /// 没有该页面的权限，或设备运行中该页面对非超级用户锁定。
        /// </summary>
        private void LeavePageIfNotAllowed()
        {
            if (string.IsNullOrEmpty(_currentViewName)) return;

            bool locked = DefaultPermissions.IsProtectedView(_currentViewName)
                && IsMachineLocked(_machineState)
                && CurrentUser?.Root < UserLevel.SuperUser;
            if (!locked && UserService.HasPagePermission(_currentViewName)) return;

            LogService?.Info($"账号已切换为 [{CurrentUser?.UserName}]，无权停留在页面 {_currentViewName}，自动回到运行界面", LogCategories.Operation);
            System.Windows.Application.Current.Dispatcher.Invoke(ShowHomeView);
        }

        /// <summary>
        /// 关掉当前页面并回到运行界面。先移除再导航：页面的离开确认（如参数未保存提示）拦不住，
        /// 不会让新账号留在原页面上。新账号连运行界面都没有权限时留空
        /// </summary>
        private void ShowHomeView()
        {
            CancelPendingNavigation();
            _currentViewName = string.Empty;
            SelectedMenuItem = null;
            if (!RegionManager.Regions.ContainsRegionWithName(NavigationConstants.Regions.SoftwareViewRegion)) return;

            var region = RegionManager.Regions[NavigationConstants.Regions.SoftwareViewRegion];
            bool canStayHome = UserService.HasPagePermission(NavigationConstants.Views.HomeView);
            foreach (var view in region.ActiveViews.Where(v => !canStayHome || !IsHomeView(v)).ToArray())
                region.Remove(view);

            if (!canStayHome) return;
            _currentViewName = NavigationConstants.Views.HomeView;
            RegionManager.RequestNavigate(NavigationConstants.Regions.SoftwareViewRegion,
                NavigationConstants.Views.HomeView, NavigationComplete);
        }

        /// <summary>按类型名认首页，与 Prism 导航复用页面时的判断一致</summary>
        private static bool IsHomeView(object view) => view.GetType().Name == NavigationConstants.Views.HomeView;

        private void OnIdleTimeout(object? sender, EventArgs e)
        {
            LogService?.Info($"检测到无操作超时，账号 [{CurrentUser?.UserName}] 的权限自动重置为 Operator", LogCategories.Operation);
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                CancelPendingNavigation();
                if (RegionManager.Regions.ContainsRegionWithName(NavigationConstants.Regions.SoftwareViewRegion))
                {
                    var region = RegionManager.Regions[NavigationConstants.Regions.SoftwareViewRegion];
                    // 首页要留着：上面可能有等操作员处理的提示（如 OCR 比对异常），重建首页会丢掉提示，工站一直等下去
                    foreach (var view in region.Views.Where(v => !IsHomeView(v)).ToArray())
                        region.Remove(view);
                }
                SelectedMenuItem = null;
                _currentViewName = string.Empty;
            });
            UserService.ResetToOperator();
            System.Windows.Application.Current.Dispatcher.Invoke(ShowHomeView);
            System.Windows.Application.Current.Dispatcher.Invoke(CloseDialogsAfterDowngrade);
        }

        private DispatcherTimer? _closeDialogsTimer;

        /// <summary>降权后关掉高权限账号打开的弹窗（报警弹窗保留）；有弹窗正在保存或执行任务时，等它做完再关。</summary>
        private void CloseDialogsAfterDowngrade()
        {
            _closeDialogsTimer?.Stop();
            if (PFDialogBaseWindow.TryCloseAll()) return;

            _closeDialogsTimer ??= CreateCloseDialogsTimer();
            _closeDialogsTimer.Start();
        }

        private DispatcherTimer CreateCloseDialogsTimer()
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            timer.Tick += (_, _) =>
            {
                // 等待期间又登录了高权限账号，就不用关了
                if (CurrentUser?.Root > UserLevel.Operator || PFDialogBaseWindow.TryCloseAll()) timer.Stop();
            };
            return timer;
        }

        #endregion

        #region 报警联动

        private void OnGlobalAlarmTriggered(AlarmRecord record)
        {
            if (record.Severity >= AlarmSeverity.Warning)
            {
                var param = new DialogParameters
                {
                    { "Data", record },
                    { "ShowResetButton", record.Severity >= AlarmSeverity.Error }
                };
                DialogService.Show("AlarmDetailCardView", param, null, "PFAlarmBaseWindow");
            }
            RefreshAlarmStatus();
        }

        private void RefreshAlarmStatus()
        {
            var active = _alarmService.ActiveAlarms;
            ActiveAlarmCount = active.Count;
            HighestAlarmSeverity = active.Count == 0 ? null : active.Max(r => r.Severity);
        }

        #endregion

        #region 菜单

        private void RefreshMenu()
        {
            var filtered = FilterMenuForDisplay(_navigationMenuService.MenuItems);
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                MenuItems.Clear();
                foreach (var item in filtered)
                    MenuItems.Add(item);
            });
        }

        private ObservableCollection<NavigationItem> FilterMenuForDisplay(IEnumerable<NavigationItem> items)
        {
            var result = new ObservableCollection<NavigationItem>();
            if (items == null) return result;

            bool isSuperUser = CurrentUser?.Root == UserLevel.SuperUser;
            var adminViews = DefaultPermissions.GetAccessibleViews(UserLevel.Administrator);

            foreach (var item in items)
            {
                var cloned = new NavigationItem
                {
                    ViewName = item.ViewName,
                    Title = item.Title,
                    Icon = item.Icon,
                    Order = item.Order,
                    NavigationParameter = item.NavigationParameter,
                    Children = new ObservableCollection<NavigationItem>()
                };

                if (item.Children?.Any() == true)
                {
                    var filteredChildren = FilterMenuForDisplay(item.Children);
                    if (filteredChildren.Any())
                    {
                        cloned.Children = filteredChildren;
                        result.Add(cloned);
                    }
                }
                else
                {
                    bool isAdminVisible = adminViews.Contains(item.ViewName) || IsWhiteListView(item.ViewName);
                    if (isAdminVisible || isSuperUser)
                        result.Add(cloned);
                }
            }
            return result;
        }

        private bool IsWhiteListView(string viewName)
        {
            if (string.IsNullOrEmpty(viewName)) return false;
            if (NavigationConstantMapper.GetCategory(viewName) == nameof(NavigationConstants.Dialogs)) return true;
            if (viewName == NavigationConstants.Views.MainView || viewName == NavigationConstants.Views.HomeView) return true;
            return false;
        }

        #endregion

        #region 导航

        private void OnNavigated(FunctionEventArgs<object> args)
        {
            if (args?.Info is not SideMenuItem sideMenuItem) return;
            if (sideMenuItem.Tag is not NavigationItem navItem || string.IsNullOrEmpty(navItem.ViewName)) return;
            CancelPendingNavigation();

            string viewName = navItem.ViewName;
            string category = NavigationConstantMapper.GetCategory(viewName);

            if (!UserService.HasPagePermission(viewName))
            {
                LogService?.Warn($"用户 [{CurrentUser?.UserName}] 尝试访问无权限页面: {viewName}", LogCategories.Operation);
                var displayName = PermissionHelper.GetViewDisplayName(viewName);
                MessageService.ShowMessage(
                    $"您无权访问「{displayName}」页面，请联系管理员在「权限管控 → 窗体权限更改」中配置相应权限。",
                    "权限不足", MessageBoxButton.OK, MessageBoxImage.Warning);
                SelectedMenuItem = null;
                return;
            }

            if (DefaultPermissions.IsProtectedView(viewName)
                && IsMachineLocked(_machineState)
                && CurrentUser?.Root < UserLevel.SuperUser)
            {
                LogService?.Warn($"用户 [{CurrentUser?.UserName}] 在设备{MachineStateText}期间尝试访问受保护页面: {viewName}", LogCategories.Operation);
                MessageService.ShowMessage(
                    $"设备{MachineStateText}期间，参数与调试页面已锁定，请停止设备后重试。",
                    "操作受限", MessageBoxButton.OK, MessageBoxImage.Warning);
                SelectedMenuItem = null;
                return;
            }

            if (IsParameterView(viewName))
            {
                _currentViewName = viewName;
                var parameters = new NavigationParameters();
                parameters.Add("TargetParamType", viewName);
                NavigateAfterMenuAnimation(viewName, NavigationConstants.Views.ParameterView, parameters);
                return;
            }

            switch (category)
            {
                case nameof(NavigationConstants.Views):
                    _currentViewName = viewName;
                    NavigateAfterMenuAnimation(viewName, viewName);
                    break;
                case nameof(NavigationConstants.Dialogs):
                    DialogService.ShowDialog(NavigationConstants.Dialogs.LoginView, _ => { });
                    SelectedMenuItem = null;
                    break;
                default:
                    if (_containerProvider.IsRegistered<object>(viewName))
                    {
                        _currentViewName = viewName;
                        NavigateAfterMenuAnimation(viewName, viewName);
                    }
                    break;
            }
        }

        /// <summary>
        /// 等菜单动画播完再切页；期间又点了别的菜单、切换用户或设备开始运行时作废（<see cref="CancelPendingNavigation"/>）。
        /// 系统关闭动画或远程桌面时不等待。
        /// </summary>
        private void NavigateAfterMenuAnimation(string menuViewName, string targetView, NavigationParameters? parameters = null)
        {
            void Navigate()
            {
                WatchRegionNavigation();
                _menuTargetView = targetView;
                RegionManager.RequestNavigate(NavigationConstants.Regions.SoftwareViewRegion,
                    targetView, NavigationComplete, parameters ?? new NavigationParameters());
            }

            if (!AnimationAssist.IsEnabled)
            {
                Navigate();
                return;
            }

            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(MenuNavigationDelayMs) };
            timer.Tick += (_, _) =>
            {
                CancelPendingNavigation();
                // 等待期间设备可能刚好开始运行：受保护页面不再打开
                if (DefaultPermissions.IsProtectedView(menuViewName)
                    && IsMachineLocked(_machineState)
                    && CurrentUser?.Root < UserLevel.SuperUser)
                    return;
                Navigate();
            };
            _pendingNavigation = timer;
            timer.Start();
        }

        private string _menuTargetView = string.Empty;
        private bool _watchingRegion;

        /// <summary>
        /// 页面之间直接跳转（如异常中心 → 日志查询）不经过菜单：取消菜单选中，否则再点原来那一项时
        /// 菜单认为已经选中、不会切换；同时更新当前页面名，权限与运行锁定的判断才准确。
        /// </summary>
        private void WatchRegionNavigation()
        {
            if (_watchingRegion || !RegionManager.Regions.ContainsRegionWithName(NavigationConstants.Regions.SoftwareViewRegion)) return;
            _watchingRegion = true;
            RegionManager.Regions[NavigationConstants.Regions.SoftwareViewRegion].NavigationService.Navigated += (_, e) =>
            {
                string view = e.Uri.OriginalString.Split('?')[0];
                if (view == _menuTargetView) return;
                _menuTargetView = string.Empty;
                _currentViewName = view;
                SelectedMenuItem = null;
            };
        }

        private void CancelPendingNavigation()
        {
            _pendingNavigation?.Stop();
            _pendingNavigation = null;
        }

        private static bool IsParameterView(string viewName) =>
            viewName == NavigationConstants.Views.ParameterView_SystemConfigParam ||
            viewName == NavigationConstants.Views.ParameterView_UserLoginParam ||
            viewName == NavigationConstants.Views.ParameterView_HardwareParam;

        private void NavigationComplete(NavigationResult result)
        {
            if (!result.Success && result.Exception != null)
                LogService?.Error($"导航失败: {result.Exception.Message}", "System", result.Exception);
        }

        private void OnMachineLockedStateEntered()
        {
            if (CurrentUser?.Root >= UserLevel.SuperUser) return;
            if (!DefaultPermissions.IsProtectedView(_currentViewName)) return;

            _currentViewName = NavigationConstants.Views.HomeView;
            System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(() =>
            {
                CancelPendingNavigation();
                RegionManager.RequestNavigate(NavigationConstants.Regions.SoftwareViewRegion,
                    NavigationConstants.Views.HomeView, _ => { });
                SelectedMenuItem = null;
                MessageService.ShowMessage(
                    $"设备已{MachineStateText}，已自动退出参数与调试页面。",
                    "操作受限", MessageBoxButton.OK, MessageBoxImage.Warning);
            }));
        }

        #endregion

        #region 加载与轮询

        private async void OnLoading()
        {
            HardwareManager = ContainerLocator.Container.Resolve<IHardwareManagerService>();
            SecsGemManager = ContainerLocator.Container.IsRegistered<ISecsGemManager>()
                ? ContainerLocator.Container.Resolve<ISecsGemManager>()
                : null;

            RefreshMenu();

            if (CurrentUser == null || CurrentUser.Root == UserLevel.Null)
                DialogService.ShowDialog(NavigationConstants.Dialogs.LoginView, _ => { });

            try
            {
                SoftWareName = _commonSettings.SoftWareName;
                CoName = _commonSettings.COName;
            }
            catch { }

            // 版本徽章：取入口程序集版本，原样显示（与 Splash 启动屏一致）
            SoftWareVersion = Assembly.GetEntryAssembly()?.GetName()?.Version?.ToString() ?? "1.0.0";

            // .NET 运行时版本（原样显示，如 8.0.x）
            RuntimeVersion = Environment.Version.ToString();

            // 界面控件库（PF.UI.Controls）版本，三段
            UIVersion = typeof(SideMenu).Assembly.GetName().Version?.ToString(3) ?? string.Empty;

            StartPolling();
        }

        private void StartPolling()
        {
            // Loaded 可能不止触发一次，重复启动会出现两条轮询循环
            if (_runningTask != null && !_runningTask.IsCompleted) return;

            SystemResource.Watcher ??= new ResourceThresholdWatcher(_commonSettings, EventAggregator, _alarmService, LogService);
            SystemResource.Start();

            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            // 用 Task.Run 而不是 Task.Factory.StartNew：后者传入异步委托时返回 Task<Task>，
            // 外层任务在循环第一次 await 时就完成了，StopAsync 等到的并不是循环结束
            _runningTask = Task.Run(() => WorkerMethod(token), token);
        }

        /// <summary>停止设备状态轮询任务并释放 CancellationTokenSource。</summary>
        public async Task StopAsync()
        {
            SystemResource.Dispose();
            _cts?.Cancel();
            if (_runningTask != null) await _runningTask;
            _cts?.Dispose();
        }

        private async Task WorkerMethod(CancellationToken ct)
        {
            // 异常按轮次捕获：此前整个循环外一个 catch 吞掉，子类 PollDeviceStatuses 抛一次异常
            // 轮询就永久停止——时间、状态栏冻结，MachineState 不再更新，
            // 运行中自动退出参数/调试页、按机台状态拦截受保护页面也随之失效。
            string? lastError = null;
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    SysTime = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                    ShowResourceUsage = _commonSettings.ShowResourceUsage;
                    MachineState = _masterController.CurrentState;
                    PollDeviceStatuses();
                    lastError = null;
                }
                catch (Exception ex)
                {
                    // 同一异常每 500ms 重复，只在首次出现/内容变化时记一条
                    if (ex.Message != lastError)
                    {
                        lastError = ex.Message;
                        LogService?.Error($"[主窗口] 状态轮询异常：{ex.Message}", "System", ex);
                    }
                }

                try { await Task.Delay(500, ct); }
                catch (OperationCanceledException) { break; }
            }
        }

        /// <summary>
        /// 子类重写此方法以更新 DeviceStatusItems 中各项的 IsConnected。
        /// 基类默认为空实现（无状态栏硬件条目）。
        /// </summary>
        protected virtual void PollDeviceStatuses() { }

        #endregion

        #region 公共属性

        private string _softWareName = string.Empty;
        /// <summary>当前软件名称（绑定到主窗口标题栏）。</summary>
        public string SoftWareName
        {
            get => _softWareName;
            set => SetProperty(ref _softWareName, value);
        }

        private string _softWareVersion = string.Empty;
        /// <summary>
        /// 软件版本号（绑定到主窗口标题栏 V 徽章）。
        /// 取值来源于入口程序集的版本号，与 csproj 中的 &lt;Version&gt; 自动同步，
        /// 同时与 Splash 启动屏显示的版本保持一致。
        /// </summary>
        public string SoftWareVersion
        {
            get => _softWareVersion;
            set => SetProperty(ref _softWareVersion, value);
        }

        private string _uiVersion = string.Empty;
        /// <summary>界面控件库（PF.UI.Controls）版本（绑定到主窗口标题栏 UI 徽章）。</summary>
        public string UIVersion
        {
            get => _uiVersion;
            set => SetProperty(ref _uiVersion, value);
        }

        private string _runtimeVersion = string.Empty;
        /// <summary>
        /// 当前 .NET 运行时版本（绑定到主窗口标题栏 .net 徽章）。
        /// 取值来源于 <see cref="System.Environment.Version"/>，自动反映实际运行的 CLR 版本。
        /// </summary>
        public string RuntimeVersion
        {
            get => _runtimeVersion;
            set => SetProperty(ref _runtimeVersion, value);
        }

        private object _selectedMenuItem;
        /// <summary>当前选中的侧边栏菜单项。</summary>
        public object SelectedMenuItem
        {
            get => _selectedMenuItem;
            set => SetProperty(ref _selectedMenuItem, value);
        }

        private string _coName = string.Empty;
        /// <summary>公司名称（绑定到主窗口底部信息栏）。</summary>
        public string CoName
        {
            get => _coName;
            set => SetProperty(ref _coName, value);
        }

        /// <summary>
        /// 产品实物图片路径（消费项目在 Shell 层的 MainWindowViewModel 子类中重写，指向项目专属素材；
        /// 支持包 URI，如 "/项目UI程序集;component/Images/xxx.png"，也支持磁盘绝对路径）。
        /// 供框架主显界面（MainView）展示，未重写时为空。
        /// </summary>
        public virtual string ProductImagePath => string.Empty;

        /// <summary>产品/项目简介文字（子类可重写，显示在主显界面产品图片下方，可为空）。</summary>
        public virtual string ProductDescription => string.Empty;

        /// <summary>
        /// 用户使用说明书文件路径（子类可重写，指向磁盘上的 PDF/Word 等文档）。
        /// 为空或文件不存在时，主显界面的"打开说明书"按钮自动禁用。
        /// </summary>
        public virtual string UserManualPath => string.Empty;

        private string _sysTime = string.Empty;
        /// <summary>当前系统时间字符串（格式 yyyy-MM-dd HH:mm:ss，每 500ms 刷新）。</summary>
        public string SysTime
        {
            get => _sysTime;
            set => SetProperty(ref _sysTime, value);
        }

        /// <summary>本机 CPU / 内存 / 磁盘占用（导航栏底部显示）。</summary>
        public SystemResourceMonitor SystemResource { get; } = new();

        private bool _showResourceUsage;
        /// <summary>导航栏底部是否显示资源占用，跟随公共参数。</summary>
        public bool ShowResourceUsage
        {
            get => _showResourceUsage;
            set => SetProperty(ref _showResourceUsage, value);
        }

        private UserInfo _currentUser = new();
        /// <summary>当前已登录的用户信息（含权限级别和可访问视图列表）。</summary>
        public UserInfo CurrentUser
        {
            get => _currentUser;
            set => SetProperty(ref _currentUser, value);
        }

        private ExpandMode _expandMode = ExpandMode.ShowAll;
        /// <summary>侧边栏展开模式（全展开 / 全折叠 / 单展）。</summary>
        public ExpandMode Expand
        {
            get => _expandMode;
            set => SetProperty(ref _expandMode, value);
        }

        private MachineState _machineState = MachineState.Uninitialized;
        /// <summary>主控当前状态机状态（500ms 轮询更新）。</summary>
        public MachineState MachineState
        {
            get => _machineState;
            set
            {
                var previous = _machineState;
                if (SetProperty(ref _machineState, value))
                {
                    RaisePropertyChanged(nameof(MachineStateBrush));
                    RaisePropertyChanged(nameof(MachineStateText));
                    if (!IsMachineLocked(previous) && IsMachineLocked(value))
                        OnMachineLockedStateEntered();
                }
            }
        }

        private static bool IsMachineLocked(MachineState state) =>
            state == MachineState.Running || state == MachineState.Initializing || state == MachineState.Resetting;

        /// <summary>对应当前机台状态的颜色画刷（绑定到状态指示器）。</summary>
        public Brush MachineStateBrush => _machineState switch
        {
            MachineState.Running      => new SolidColorBrush(Color.FromRgb(0x02, 0xad, 0x8b)),
            MachineState.Paused       => new SolidColorBrush(Color.FromRgb(0xe9, 0xaf, 0x20)),
            MachineState.InitAlarm    => new SolidColorBrush(Color.FromRgb(0xff, 0x8f, 0x00)),
            MachineState.RunAlarm     => new SolidColorBrush(Color.FromRgb(0xdb, 0x33, 0x40)),
            MachineState.Initializing => new SolidColorBrush(Color.FromRgb(0x32, 0x6c, 0xf3)),
            MachineState.Resetting    => new SolidColorBrush(Color.FromRgb(0x00, 0xbc, 0xd4)),
            MachineState.Idle         => new SolidColorBrush(Color.FromRgb(0x32, 0x6c, 0xf3)),
            _ => new SolidColorBrush(Color.FromRgb(0x75, 0x75, 0x75))
        };

        /// <summary>当前机台状态对应的中文文本描述。</summary>
        public string MachineStateText => _machineState switch
        {
            MachineState.Uninitialized => "未初始化",
            MachineState.Initializing  => "初始化中",
            MachineState.Idle          => "待机",
            MachineState.Running       => "运行中",
            MachineState.Paused        => "已暂停",
            MachineState.InitAlarm     => "初始化报警",
            MachineState.RunAlarm      => "运行报警",
            MachineState.Resetting     => "复位中",
            _ => "未知"
        };

        private int _activeAlarmCount;
        /// <summary>当前活跃报警数量。</summary>
        public int ActiveAlarmCount
        {
            get => _activeAlarmCount;
            set
            {
                if (SetProperty(ref _activeAlarmCount, value))
                {
                    RaisePropertyChanged(nameof(HasActiveAlarms));
                    RaisePropertyChanged(nameof(AlarmStatusText));
                }
            }
        }

        /// <summary>是否存在活跃报警（用于绑定报警指示器可见性）。</summary>
        public bool HasActiveAlarms => ActiveAlarmCount > 0;

        private AlarmSeverity? _highestAlarmSeverity;
        /// <summary>当前活跃报警中最高的严重级别（无报警时为 null）。</summary>
        public AlarmSeverity? HighestAlarmSeverity
        {
            get => _highestAlarmSeverity;
            set
            {
                if (SetProperty(ref _highestAlarmSeverity, value))
                    RaisePropertyChanged(nameof(AlarmStatusBrush));
            }
        }

        /// <summary>对应最高报警严重级别的颜色画刷（绑定到报警状态指示器）。</summary>
        public Brush AlarmStatusBrush => _highestAlarmSeverity switch
        {
            AlarmSeverity.Fatal       => new SolidColorBrush(Color.FromRgb(0xdb, 0x33, 0x40)),
            AlarmSeverity.Error       => new SolidColorBrush(Color.FromRgb(0xff, 0x8f, 0x00)),
            AlarmSeverity.Warning     => new SolidColorBrush(Color.FromRgb(0xe9, 0xaf, 0x20)),
            AlarmSeverity.Information => new SolidColorBrush(Color.FromRgb(0x00, 0xbc, 0xd4)),
            _ => new SolidColorBrush(Color.FromRgb(0x75, 0x75, 0x75))
        };

        /// <summary>报警状态文本（有报警时显示数量，否则显示"正常"）。</summary>
        public string AlarmStatusText => HasActiveAlarms ? $"报警 {ActiveAlarmCount}" : "正常";

        #endregion

        #region 命令

        /// <summary>主窗口 Loaded 时触发，完成延迟资源解析并启动轮询。</summary>
        public ICommand LoadCommand { get; }
        /// <summary>侧边栏菜单项点击命令，触发 Prism 导航或权限拦截。</summary>
        public ICommand SwitchItemCmd { get; }
        /// <summary>切换侧边栏展开模式（ShowAll / HideAll / Single）。</summary>
        public ICommand ChangeExpandCmd { get; }
        /// <summary>导航至报警中心页面。</summary>
        public ICommand NavigateToAlarmCenterCmd { get; }
        /// <summary>弹出登录框（状态栏「当前权限」点击）。</summary>
        public ICommand ShowLoginDialogCmd { get; }

        #endregion
    }
}
