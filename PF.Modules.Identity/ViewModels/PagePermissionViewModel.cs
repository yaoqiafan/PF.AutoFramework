using PF.Core.Constants;
using PF.Core.Entities.Identity;
using PF.Infrastructure.Logging;
using PF.Core.Enums;
using PF.Core.Interfaces.Identity;
using PF.Core.Interfaces.Logging;
using PF.UI.Infrastructure.Navigation;
using PF.UI.Infrastructure.PrismBase;
using System.Collections.ObjectModel;
using System.Windows;

namespace PF.Modules.Identity.ViewModels
{
    /// <summary>页面权限管理 ViewModel</summary>
    [Obsolete("已并入权限管理页，改用 UserManagementViewModel")]
    public class PagePermissionViewModel : RegionViewModelBase
    {
        private readonly IUserService _userService;
        private readonly CategoryLogger _uiLogger;
        private readonly INavigationMenuService _navMenuService;

        private ObservableCollection<PermissionCheckItem> _permissionList;
        private ObservableCollection<UserInfo> _users;
        private UserInfo _selectedUser;
        private bool _isLoading;
        private bool _hasUnsavedDefaults;

        private readonly List<PermissionCheckItem> _allSystemViews;

        /// <summary>初始化页面权限管理 ViewModel</summary>
        public PagePermissionViewModel(
            IUserService userService,
            ILogService logService,
            INavigationMenuService navMenuService)
        {
            _userService = userService ?? throw new ArgumentNullException(nameof(userService));
            _uiLogger = CategoryLoggerFactory.UI(logService ?? throw new ArgumentNullException(nameof(logService)));
            _navMenuService = navMenuService ?? throw new ArgumentNullException(nameof(navMenuService));

            _allSystemViews = new List<PermissionCheckItem>();

            SaveCommand = new DelegateCommand(async () => await SaveConfigAsync(), CanSaveConfig)
                          .ObservesProperty(() => SelectedUser)
                          .ObservesProperty(() => IsLoading);

            ApplyDefaultPermissionsCommand = new DelegateCommand(ApplyDefaultPermissions, CanSaveConfig)
                          .ObservesProperty(() => SelectedUser)
                          .ObservesProperty(() => IsLoading);

            RefreshUsersCommand = new DelegateCommand(async () => await LoadUsersAsync());

            LoadSystemViewsFromNavigation();
            _userService.CurrentUserChanged += OnCurrentUserChanged;
            _ = LoadUsersAsync();
        }

        // 页面开着时切换账号：按新账号重新筛选用户和页面，不留下上一个账号能看到的内容
        private void OnCurrentUserChanged(object? sender, UserInfo? user)
            => Application.Current?.Dispatcher.BeginInvoke(new Action(() => _ = LoadUsersAsync()));

        /// <summary>页面移除时解绑事件</summary>
        public override void Destroy()
        {
            _userService.CurrentUserChanged -= OnCurrentUserChanged;
            base.Destroy();
        }

        /// <summary>
        /// 当前登录账号能否配置这个页面：自己有权限，且不是仅超级用户可用的页面
        /// （列表里的账号都不是超级用户，授予了也不生效，所以对谁都不显示）
        /// </summary>
        private bool CanConfigureView(string viewName)
            => _userService.HasPagePermission(viewName) && !DefaultPermissions.IsSuperUserOnlyView(viewName);

        /// <summary>保存权限配置命令</summary>
        public DelegateCommand SaveCommand { get; }
        /// <summary>刷新用户列表命令</summary>
        public DelegateCommand RefreshUsersCommand { get; }
        /// <summary>应用默认权限命令</summary>
        public DelegateCommand ApplyDefaultPermissionsCommand { get; }

        /// <summary>获取或设置是否正在加载</summary>
        public bool IsLoading
        {
            get => _isLoading;
            set { if (SetProperty(ref _isLoading, value)) RaisePropertyChanged(nameof(ShowSkeleton)); }
        }

        private bool _isProcessing;
        /// <summary>是否正在写库（保存 / 删除 / 重置）：表格保持显示，只盖一层淡遮罩拦截操作</summary>
        public bool IsProcessing
        {
            get => _isProcessing;
            private set { if (SetProperty(ref _isProcessing, value)) RaisePropertyChanged(nameof(ShowSkeleton)); }
        }

        /// <summary>是否显示骨架屏：只在读取数据时显示，写库过程中（含写完后的自动刷新）不显示</summary>
        public bool ShowSkeleton => IsLoading && !IsProcessing;

        /// <summary>
        /// 当当前选中的用户尚无持久化的 AccessibleViews 时为 true，
        /// 提示操作员当前显示的是等级默认方案，需要手动保存以生效。
        /// </summary>
        public bool HasUnsavedDefaults
        {
            get => _hasUnsavedDefaults;
            set => SetProperty(ref _hasUnsavedDefaults, value);
        }

        /// <summary>获取或设置用户列表</summary>
        public ObservableCollection<UserInfo> Users
        {
            get => _users;
            set => SetProperty(ref _users, value);
        }

        /// <summary>获取或设置选中的用户</summary>
        public UserInfo SelectedUser
        {
            get => _selectedUser;
            set
            {
                if (SetProperty(ref _selectedUser, value))
                {
                    if (value != null) LoadPermissionsForUser(value);
                    else { PermissionList = null; HasUnsavedDefaults = false; }
                }
            }
        }

        /// <summary>获取或设置权限列表</summary>
        public ObservableCollection<PermissionCheckItem> PermissionList
        {
            get => _permissionList;
            set => SetProperty(ref _permissionList, value);
        }

        private void LoadSystemViewsFromNavigation()
        {
            try
            {
                var menuItems = _navMenuService.MenuItems;
                ExtractMenuItems(menuItems);
            }
            catch (Exception ex)
            {
                _uiLogger.Error($"动态解析菜单树异常: {ex.Message}", ex);
            }
        }

        private void ExtractMenuItems(IEnumerable<NavigationItem> items)
        {
            if (items == null) return;

            foreach (var item in items)
            {
                if (item == null) continue;

                string viewName = item.ViewName;
                string description = item.Title;

                if (!string.IsNullOrEmpty(viewName) && !_allSystemViews.Any(v => v.ViewName == viewName))
                {
                    _allSystemViews.Add(new PermissionCheckItem
                    {
                        ViewName = viewName,
                        Description = !string.IsNullOrEmpty(description) ? description : viewName
                    });
                }

                if (item.Children != null && item.Children.Any())
                {
                    ExtractMenuItems(item.Children);
                }
            }
        }

        private async Task LoadUsersAsync()
        {
            IsLoading = true;
            try
            {
                var users = await _userService.GetUserListAsync();

                // 只列出等级低于自己的账号（超级用户全部可见），与「用户管理」页同一门槛。
                // 此前列出全部账号：能进本页的人可以给自己或更高等级的账号勾选任意页面，
                // 绕过等级体系拿到本不该有的页面权限
                var current = _userService.CurrentUser;
                var currentLevel = current?.Root ?? UserLevel.Null;
                var visible = users.Where(u => currentLevel == UserLevel.SuperUser || u.Root < currentLevel);
                Users = new ObservableCollection<UserInfo>(visible);

                SelectedUser = Users.FirstOrDefault();
            }
            catch (Exception ex)
            {
                _uiLogger.Error($"加载用户列表失败: {ex.Message}");
            }
            finally
            {
                IsLoading = false;
            }
        }

        private void LoadPermissionsForUser(UserInfo user)
        {
            if (user == null) return;

            // 检测该用户是否已有持久化的权限配置
            bool hasPersistedPermissions = user.AccessibleViews != null && user.AccessibleViews.Any();
            HasUnsavedDefaults = !hasPersistedPermissions;

            // 若无持久化配置则回显等级默认方案（但不自动写库，需用户点击保存）
            List<string> allowedViews = hasPersistedPermissions
                ? user.AccessibleViews
                : GetDefaultAllowedViewsByLevel(user.Root);

            // 只列出当前登录账号自己有权限的页面，看不到的页面也就无从勾选
            var displayList = _allSystemViews.Where(v => CanConfigureView(v.ViewName)).Select(v => new PermissionCheckItem
            {
                ViewName = v.ViewName,
                Description = v.Description,
                IsAuthorized = allowedViews.Contains(v.ViewName)
            }).ToList();

            PermissionList = new ObservableCollection<PermissionCheckItem>(displayList);
        }

        private List<string> GetDefaultAllowedViewsByLevel(UserLevel level)
        {
            return PermissionHelper.GetDefaultAccessibleViews(level);
        }

        private bool CanSaveConfig()
        {
            return SelectedUser != null && !IsLoading;
        }

        private void ApplyDefaultPermissions()
        {
            if (SelectedUser == null || PermissionList == null) return;

            var defaultViews = GetDefaultAllowedViewsByLevel(SelectedUser.Root);

            foreach (var item in PermissionList)
            {
                item.IsAuthorized = defaultViews.Contains(item.ViewName);
            }

            HasUnsavedDefaults = true;
            _uiLogger.Info($"已将用户 [{SelectedUser.UserName}] 的权限勾选状态重置为 {SelectedUser.Root} 等级的默认状态（尚未保存）");
        }

        private async Task SaveConfigAsync()
        {
            if (SelectedUser == null || PermissionList == null) return;

            // 列表已按等级筛选，这里是命令层的防御
            var currentLevel = _userService.CurrentUser?.Root ?? UserLevel.Null;
            if (currentLevel != UserLevel.SuperUser && SelectedUser.Root >= currentLevel)
            {
                MessageService.ShowMessage("只能修改权限等级低于自己的账号。", "操作被拒绝", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            IsProcessing = true;
            IsLoading = true;
            try
            {
                // 自己没有的页面不在列表里：不能授予别人，也不能替别人取消，保持该账号原来的状态
                //（还没保存过权限的账号按等级默认值）。仅超级用户可用的页面不写入，顺带清掉旧授权
                var original = SelectedUser.AccessibleViews?.Any() == true
                    ? SelectedUser.AccessibleViews
                    : GetDefaultAllowedViewsByLevel(SelectedUser.Root);
                var configurable = PermissionList.Where(p => CanConfigureView(p.ViewName)).ToList();
                var configurableNames = configurable.Select(p => p.ViewName).ToHashSet();
                var currentAllowed = configurable.Where(p => p.IsAuthorized).Select(p => p.ViewName)
                    .Concat(original.Where(v => !configurableNames.Contains(v) && !DefaultPermissions.IsSuperUserOnlyView(v)))
                    .Distinct()
                    .ToList();
                SelectedUser.AccessibleViews = currentAllowed;
                bool isSuccess = await _userService.SaveUserAsync(SelectedUser);

                if (isSuccess)
                {
                    HasUnsavedDefaults = false;
                    _uiLogger.Info($"用户 [{CurrentUserName}] 修改了 [{SelectedUser.UserName}] 的页面权限（{currentAllowed.Count} 个页面）并持久化到数据库");
                    LoadPermissionsForUser(SelectedUser); // 回显实际保存的结果
                    MessageService.ShowMessage(
                        $"用户 [{SelectedUser.UserName}] 权限配置已保存！",
                        "保存成功", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    MessageService.ShowMessage("保存失败，请检查数据库连接。", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                _uiLogger.Error($"保存用户权限时异常: {ex.Message}", ex);
                MessageService.ShowMessage($"保存出错: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            finally
            {
                IsLoading = false;
                IsProcessing = false;
            }
        }
    }

    /// <summary>权限检查项</summary>
    public class PermissionCheckItem : BindableBase
    {
        private bool _isAuthorized;
        /// <summary>获取或设置视图名称</summary>
        public string ViewName { get; set; }
        /// <summary>获取或设置描述</summary>
        public string Description { get; set; }
        /// <summary>获取或设置是否已授权</summary>
        public bool IsAuthorized
        {
            get => _isAuthorized;
            set => SetProperty(ref _isAuthorized, value);
        }
    }
}
