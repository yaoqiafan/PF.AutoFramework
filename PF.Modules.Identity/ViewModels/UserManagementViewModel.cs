using PF.Infrastructure.Logging;
using PF.Core.Constants;
using Microsoft.Win32;
using PF.Core.Entities.Identity;
using PF.Core.Enums;
using PF.Core.Interfaces.Identity;
using PF.Core.Interfaces.Logging;
using PF.Modules.Identity.Helpers;
using PF.Modules.Identity.Models;
using PF.UI.Infrastructure.Dialog.Basic;
using PF.UI.Infrastructure.Navigation;
using PF.UI.Infrastructure.PrismBase;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Data;

namespace PF.Modules.Identity.ViewModels
{
    /// <summary>用户管理 ViewModel</summary>
    public class UserManagementViewModel : RegionViewModelBase
    {
        private readonly IUserService    _userService;
        private readonly IMessageService _messageService;
        private readonly ILogService     _logger;

        /// <summary>
        /// 系统内置账号名（与 UserService 内的保留名单一致），批量导入时用于跳过冲突，
        /// 真正的强制拦截仍在 UserService.SaveUserAsync 内完成，这里只是提前给出校验提示。
        /// </summary>
        private static readonly HashSet<string> _reservedBuiltInNames =
            new(StringComparer.OrdinalIgnoreCase) { "Operator", "Engineer", "Administrator", "SuperUser" };

        // ── 绑定属性 ──────────────────────────────────────────────────────────

        private ObservableCollection<SelectableUserItem> _selectableUsers = new();
        /// <summary>用户列表（卡片视图 CoverView 与列表视图 DataGrid 共用同一份数据源）</summary>
        public ObservableCollection<SelectableUserItem> SelectableUsers
        {
            get => _selectableUsers;
            set
            {
                if (!SetProperty(ref _selectableUsers, value)) return;
                UsersView = CreateView(value);
                RaiseListChanged();
            }
        }

        private ICollectionView _usersView;
        /// <summary>按关键字筛选后的用户列表（页面左侧列表绑定）</summary>
        public ICollectionView UsersView
        {
            get => _usersView;
            private set => SetProperty(ref _usersView, value);
        }

        private string _keyword = string.Empty;
        /// <summary>搜索关键字，匹配用户名和等级名称</summary>
        public string Keyword
        {
            get => _keyword;
            set
            {
                if (!SetProperty(ref _keyword, value ?? string.Empty)) return;
                ApplyFilter();
            }
        }

        /// <summary>等级筛选项：全部 / 管理员 / 工程师 / 操作员</summary>
        public IReadOnlyList<LevelFilterItem> LevelFilters { get; }

        private LevelFilterItem _levelFilter;

        private void OnLevelFilterSelected(LevelFilterItem filter)
        {
            _levelFilter = filter;
            foreach (var other in LevelFilters.Where(f => f != filter)) other.IsSelected = false;
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            // 筛掉的账号同时取消勾选，免得批量删除时删掉看不见的账号
            SetSelected(SelectableUsers.Where(x => x.IsSelected && !IsMatch(x)), false);
            var keep = SelectedItem;
            UsersView.Refresh();
            SelectedItem = keep != null && IsMatch(keep) ? keep : SelectableUsers.FirstOrDefault(IsMatch);
            RaiseListChanged();
        }
        private bool IsMatch(SelectableUserItem item)
        {
            if (_levelFilter.Level is { } level && item.Level != level) return false;
            var key = Keyword.Trim();
            return key.Length == 0
                || item.UserName?.Contains(key, StringComparison.OrdinalIgnoreCase) == true
                || GetLevelText(item.Level).Contains(key, StringComparison.OrdinalIgnoreCase);
        }
        private ICollectionView CreateView(ObservableCollection<SelectableUserItem> users)
        {
            var view = new ListCollectionView(users) { Filter = o => o is SelectableUserItem item && IsMatch(item) };
            return view;
        }

        private static string GetLevelText(UserLevel level) => level switch
        {
            UserLevel.Operator => "操作员",
            UserLevel.Engineer => "工程师",
            UserLevel.Administrator => "管理员",
            UserLevel.SuperUser => "超级用户",
            _ => "未分配"
        };

        private void RaiseListChanged()
        {
            foreach (var filter in LevelFilters)
                filter.Count = SelectableUsers.Count(x => filter.Level == null || x.Level == filter.Level);
            RaisePropertyChanged(nameof(SelectedCount));
            RaisePropertyChanged(nameof(SelectAllUsers));
            BatchDeleteCommand?.RaiseCanExecuteChanged();
        }

        // ── 页面权限 ──────────────────────────────────────────────────────────

        /// <summary>当前登录用户能否修改账号和页面权限：管理员及以上，其他等级只读</summary>
        public bool CanEdit => _userService.IsAuthorized(UserLevel.Administrator);

        /// <summary>能否改选中账号的用户名和密码</summary>
        public bool CanEditAccount => CanEdit && SelectedItem != null;

        /// <summary>能否改选中账号的等级和页面权限：不能改自己的</summary>
        public bool CanEditPages => CanEditAccount && !SelectedItem!.IsCurrent;

        /// <summary>按菜单分组的页面。只列管理员默认可访问的：其余页面授予普通账号后菜单里也不显示</summary>
        public IReadOnlyList<PagePermissionGroup> PageGroups { get; }

        /// <summary>卡片视图右侧分两列显示，左列</summary>
        public IReadOnlyList<PagePermissionGroup> LeftPageGroups { get; }

        /// <summary>卡片视图右侧分两列显示，右列</summary>
        public IReadOnlyList<PagePermissionGroup> RightPageGroups { get; }

        /// <summary>对照表的行：分组行与页面行依次排列</summary>
        public IReadOnlyList<object> PageTableRows { get; }

        /// <summary>选中账号里与等级默认不同的页面</summary>
        public IReadOnlyList<PagePermissionRow> PageDiffs => PageGroups.SelectMany(g => g.Pages).Where(p => p.HasDiff).ToList();

        private static IReadOnlyList<PagePermissionGroup> BuildPageGroups(IEnumerable<NavigationItem> menu)
        {
            var allowed = DefaultPermissions.GetAccessibleViews(UserLevel.Administrator).ToHashSet();
            var seen = new HashSet<string>();
            var groups = new List<PagePermissionGroup>();
            var others = new List<PagePermissionRow>();

            foreach (var item in menu)
            {
                var pages = Flatten(item).Where(p => allowed.Contains(p.ViewName) && seen.Add(p.ViewName))
                    .Select(p => new PagePermissionRow(p.ViewName, string.IsNullOrEmpty(p.Title) ? p.ViewName : p.Title)).ToList();
                if (pages.Count == 0) continue;
                if (item.Children?.Any() == true) groups.Add(new PagePermissionGroup(item.Title, pages));
                else others.AddRange(pages);
            }
            if (others.Count > 0) groups.Add(new PagePermissionGroup("其他", others));
            return groups;
        }

        private static IEnumerable<NavigationItem> Flatten(NavigationItem item)
        {
            if (!string.IsNullOrEmpty(item.ViewName)) yield return item;
            foreach (var child in item.Children ?? new ObservableCollection<NavigationItem>())
                foreach (var page in Flatten(child)) yield return page;
        }

        /// <summary>选中账号、它的权限或登录用户变了：刷新右侧</summary>
        private void RefreshPages()
        {
            RaisePropertyChanged(nameof(CanEditAccount));
            RaisePropertyChanged(nameof(CanEditPages));
            foreach (var group in PageGroups)
            {
                foreach (var page in group.Pages) page.Bind(SelectedItem, CanEditPages, _userService.HasPagePermission(page.ViewName));
                group.Refresh();
            }
            RaisePropertyChanged(nameof(PageDiffs));
        }

        private void ApplyDefaultPermissions()
        {
            if (!CanEditPages) return;
            // 自己没有的页面不能替别人改，保持原样
            var item = SelectedItem!;
            var locked = PageGroups.SelectMany(g => g.Pages).Where(p => p.IsLocked).Select(p => p.ViewName).ToHashSet();
            item.SetPages(PermissionHelper.GetDefaultAccessibleViews(item.Level).Where(v => !locked.Contains(v))
                .Concat(locked.Where(item.HasPage)).Distinct().ToList());
        }
        private bool _isLoading;
        /// <summary>是否正在读取用户列表（驱动骨架屏）</summary>
        public bool IsLoading
        {
            get => _isLoading;
            private set => SetProperty(ref _isLoading, value);
        }

        private SelectableUserItem? _selectedItem;
        /// <summary>左侧列表选中的账号（右侧编辑区数据源）</summary>
        public SelectableUserItem? SelectedItem
        {
            get => _selectedItem;
            set
            {
                if (!SetProperty(ref _selectedItem, value)) return;
                SelectedUser = value?.User;
                RefreshPages();
            }
        }

        private SelectableUserItem? FindItem(UserInfo user) => SelectableUsers.FirstOrDefault(x => ReferenceEquals(x.User, user));

        // 每次进入页面都是新实例，记住本次运行里上次用的视图
        private static bool _lastIsCardView = true;
        private bool _isCardView = _lastIsCardView;
        /// <summary>是否为卡片视图（大卡片 + 账号详情），与 IsListView 互斥</summary>
        public bool IsCardView
        {
            get => _isCardView;
            set
            {
                if (!SetProperty(ref _isCardView, value)) return;
                _lastIsCardView = value;
                RaisePropertyChanged(nameof(IsListView));
            }
        }

        /// <summary>是否为列表视图，与 IsCardView 是同一份状态的两面（账号列表 + 等级对照表）</summary>
        public bool IsListView
        {
            get => !_isCardView;
            set => IsCardView = !value;
        }

        /// <summary>已勾选的用户数量（批量删除工具条展示 + 命令 CanExecute 依据）</summary>
        public int SelectedCount => SelectableUsers.Count(x => x.IsSelected);

        /// <summary>
        /// 全选/取消全选（仅作用于当前筛选出来、且 CanSelect=true 的行，即权限等级严格低于当前登录用户的账号）。
        /// </summary>
        public bool SelectAllUsers
        {
            get
            {
                var selectable = SelectableUsers.Where(x => x.CanSelect && IsMatch(x)).ToList();
                return selectable.Count > 0 && selectable.All(x => x.IsSelected);
            }
            set
            {
                SetSelected(SelectableUsers.Where(x => x.CanSelect && IsMatch(x)), value);
                RaiseListChanged();
            }
        }

        // 成批勾选时不逐个重算“已选 N 个”，账号多时逐个算会卡住界面
        private bool _isBatchSelecting;

        private void SetSelected(IEnumerable<SelectableUserItem> items, bool selected)
        {
            _isBatchSelecting = true;
            try { foreach (var item in items.ToList()) item.IsSelected = selected; }
            finally { _isBatchSelecting = false; }
        }

        /// <summary>读取账号放到后台线程：账号多时读库和解析要花时间，不占用界面线程</summary>
        private Task<ObservableCollection<UserInfo>> ReadUsersAsync() => Task.Run(() => _userService.GetUserListAsync());

        private UserInfo? _selectedUser;
        /// <summary>当前选中的用户（右侧编辑面板数据上下文）</summary>
        public UserInfo? SelectedUser
        {
            get => _selectedUser;
            set
            {
                if (SetProperty(ref _selectedUser, value))
                {
                    SaveCommand.RaiseCanExecuteChanged();
                    // 同步代理属性，使 ComboBox 选中值与 SelectedUser 保持一致
                    RaisePropertyChanged(nameof(EditingUserRoot));
                }
            }
        }

        /// <summary>
        /// 代理属性：绑定到权限等级 ComboBox。
        /// 当值改变时自动根据新等级重新生成默认 AccessibleViews，并通知 UI 刷新。
        /// </summary>
        public UserLevel EditingUserRoot
        {
            get => SelectedUser?.Root ?? UserLevel.Operator;
            set
            {
                if (SelectedUser == null || SelectedUser.Root == value) return;
                SelectedUser.Root            = value;
                SelectedUser.AccessibleViews = PermissionHelper.GetDefaultAccessibleViews(value);
                RaisePropertyChanged(nameof(EditingUserRoot));
                // 通知 ListToStringConverter 刷新 AccessibleViews 的中文显示
                RaisePropertyChanged(nameof(SelectedUser));
            }
        }

        /// <summary>
        /// 权限等级枚举列表（ComboBox 数据源）。
        /// 排除 Null 和 SuperUser（SuperUser 为唯一内置账号，不允许通过 UI 创建或修改）。
        /// 同时只列出小于等于当前登录用户权限的等级，防止越权提升。
        /// </summary>
        public IEnumerable<UserLevel> UserLevels =>
            Enum.GetValues(typeof(UserLevel))
                .Cast<UserLevel>()
                .Where(l => l != UserLevel.Null &&
                            l != UserLevel.SuperUser &&
                            (int)l <= (int)(_userService.CurrentUser?.Root ?? UserLevel.Null))
                .ToList();

        /// <summary>批量导入仅管理员（含 SuperUser）可用，防止操作员/工程师批量开设账号</summary>
        public bool CanImportUsers => _userService.IsAuthorized(UserLevel.Administrator);

        // ── 命令 ──────────────────────────────────────────────────────────────

        /// <summary>刷新用户列表</summary>
        public DelegateCommand LoadUsersCommand { get; }

        /// <summary>新增用户草稿（不立即持久化，需点击保存）</summary>
        public DelegateCommand AddCommand { get; }

        /// <summary>保存选中用户的修改（新增或编辑均通过此命令落盘）</summary>
        public DelegateCommand SaveCommand { get; }

        /// <summary>删除指定用户（带二次确认弹窗）</summary>
        public DelegateCommand<UserInfo> DeleteCommand { get; }

        /// <summary>从 CoverView 展开面板直接保存指定用户（CommandParameter 传入 UserInfo）</summary>
        public DelegateCommand<UserInfo> SaveUserCommand { get; }

        /// <summary>撤销选中账号未保存的修改</summary>
        public DelegateCommand RevertCommand { get; }

        /// <summary>选中账号的页面权限恢复为等级默认（不立即保存）</summary>
        public DelegateCommand ApplyDefaultPermissionsCommand { get; }

        /// <summary>导出批量导入模板</summary>
        public DelegateCommand ExportTemplateCommand { get; }

        /// <summary>批量导入用户（仅工号 + 密码，权限固定为操作员）</summary>
        public DelegateCommand ImportUsersCommand { get; }

        /// <summary>批量删除已勾选的用户（卡片视图、列表视图共用）</summary>
        public DelegateCommand BatchDeleteCommand { get; }

        // ── 构造函数 ──────────────────────────────────────────────────────────

        /// <summary>初始化用户管理 ViewModel</summary>
        public UserManagementViewModel(
            IUserService    userService,
            IMessageService messageService,
            ILogService     logger,
            INavigationMenuService navMenuService)
        {
            _userService    = userService;
            _messageService = messageService;
            _logger         = logger.WithCategory(LogCategories.Operation);

            LevelFilters = new[]
            {
                new LevelFilterItem(null, "全部", OnLevelFilterSelected),
                new LevelFilterItem(UserLevel.Administrator, "管理员", OnLevelFilterSelected),
                new LevelFilterItem(UserLevel.Engineer, "工程师", OnLevelFilterSelected),
                new LevelFilterItem(UserLevel.Operator, "操作员", OnLevelFilterSelected),
            };
            _levelFilter = LevelFilters[0];

            PageGroups = BuildPageGroups(navMenuService.MenuItems);
            PageTableRows = PageGroups.SelectMany(g => g.Pages.Prepend<object>(g)).ToList();
            var left = new List<PagePermissionGroup>();
            var right = new List<PagePermissionGroup>();
            foreach (var group in PageGroups)
            {
                // 放进较短的一列；分组标题按两行页面的高度算
                static int Height(List<PagePermissionGroup> column) => column.Sum(g => g.Pages.Count + 2);
                (Height(left) <= Height(right) ? left : right).Add(group);
            }
            LeftPageGroups = left;
            RightPageGroups = right;

            _usersView = CreateView(_selectableUsers);
            ApplyDefaultPermissionsCommand = new DelegateCommand(ApplyDefaultPermissions);
            LoadUsersCommand = new DelegateCommand(async () => await RefreshAsync());
            RevertCommand    = new DelegateCommand(() => { SelectedItem?.RevertChanges(); RaiseListChanged(); });
            AddCommand       = new DelegateCommand(ExecuteAdd, () => CanEdit);
            SaveCommand      = new DelegateCommand(
                async () => await SaveAsync(),
                () => SelectedUser != null);
            DeleteCommand    = new DelegateCommand<UserInfo>(
                async user => await DeleteAsync(user),
                user => user != null);
            SaveUserCommand  = new DelegateCommand<UserInfo>(
                async user => await SaveUserDirectAsync(user),
                user => user != null);
            ExportTemplateCommand = new DelegateCommand(ExecuteExportTemplate);
            ImportUsersCommand    = new DelegateCommand(
                async () => await ImportUsersAsync(),
                () => CanImportUsers);
            BatchDeleteCommand    = new DelegateCommand(
                async () => await BatchDeleteAsync(),
                () => SelectedCount > 0);

            _userService.CurrentUserChanged += OnCurrentUserChanged;
        }

        private void OnCurrentUserChanged(object? sender, UserInfo? user)
        {
            RaisePropertyChanged(nameof(CanImportUsers));
            RaisePropertyChanged(nameof(CanEdit));
            ImportUsersCommand.RaiseCanExecuteChanged();
            AddCommand.RaiseCanExecuteChanged();
            // 页面开着时切换账号：按新账号重新筛选，不留下上一个账号才能看到的用户
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                RaisePropertyChanged(nameof(UserLevels));
                _ = LoadUsersAsync();
            }));
        }

        /// <summary>
        /// Prism 框架生命周期钩子：Region 移除或导航离开时自动调用，解绑事件订阅以防内存泄漏。
        /// </summary>
        public override void Destroy()
        {
            _userService.CurrentUserChanged -= OnCurrentUserChanged;
            base.Destroy();
        }

        // ── Prism 导航生命周期 ────────────────────────────────────────────────

        /// <summary>
        /// 每次导航到页面时自动刷新用户列表，确保展示最新落盘数据。
        /// </summary>
        public override void OnNavigatedTo(NavigationContext navigationContext)
        {
            base.OnNavigatedTo(navigationContext);
            _ = LoadUsersAsync();
        }

        /// <summary>有没保存的账号修改时不让直接离开页面</summary>
        protected override IEnumerable<NavigationGuard> GetNavigationGuards(NavigationContext? context = null)
        {
            var names = SelectableUsers.Where(x => x.IsModified).Select(x => x.UserName).ToList();
            yield return new NavigationGuard(names.Count == 0, $"以下账号的修改还没保存，请先保存或撤销：{string.Join("、", names)}");
        }

        // ── CRUD 实现 ─────────────────────────────────────────────────────────

        /// <summary>刷新会丢掉没保存的修改，先问一句</summary>
        private async Task RefreshAsync()
        {
            if (SelectableUsers.Any(x => x.IsModified))
            {
                var answer = await _messageService.ShowMessageAsync("有账号的修改还没保存，刷新后会丢失。确定刷新？", "刷新",
                    MessageBoxButton.OKCancel, MessageBoxImage.Warning);
                if (answer != ButtonResult.OK) return;
            }
            await LoadUsersAsync();
        }

        private async Task SaveUserDirectAsync(UserInfo user)
        {
            if (user == null) return;
            SelectedUser = user;
            await SaveAsync();
        }

        private async Task LoadUsersAsync()
        {
            IsLoading = true;
            try
            {
                var selectedName = SelectedItem?.OriginalUserName;
                var list = await ReadUsersAsync();

                // 越权可见性控制：只显示权限等级 ≤ 当前登录用户的账号
                var currentLevel = _userService.CurrentUser?.Root ?? UserLevel.Null;
                var filtered = (list ?? new ObservableCollection<UserInfo>())
                    .Where(u => (int)u.Root < (int)currentLevel || u.UserId == _userService.CurrentUser?.UserId)
                    .ToList();

                // 批量删除门槛：只能勾选权限等级严格低于自己的账号（同级/更高级不可选，天然排除自己）
                var items = filtered.Select(u => CreateSelectableItem(u, CanEdit && (int)u.Root < (int)currentLevel));
                SelectableUsers = new ObservableCollection<SelectableUserItem>(items);

                SelectedItem = SelectableUsers.FirstOrDefault(x => x.OriginalUserName == selectedName && IsMatch(x))
                    ?? SelectableUsers.FirstOrDefault(IsMatch);

                _logger.Info($"[用户管理] 用户列表加载完成，共 {SelectableUsers.Count} 条（当前权限等级: {currentLevel}）。");
            }
            catch (Exception ex)
            {
                _logger.Error("[用户管理] 加载用户列表失败。", exception: ex);
                _messageService.ShowMessage(
                    "加载用户列表失败，请查看日志。",
                    "错误",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                IsLoading = false;
            }
        }

        /// <summary>创建勾选包装项，并订阅其 IsSelected 变化以联动"已选择 N 项"、全选状态与批量删除按钮</summary>
        private SelectableUserItem CreateSelectableItem(UserInfo user, bool canSelect, bool isNew = false)
        {
            var item = new SelectableUserItem(user, canSelect, isNew)
            {
                IsCurrent = !isNew && _userService.CurrentUser is { } current && ((user.UserId != null && user.UserId == current.UserId)
                    || string.Equals(user.UserName, current.UserName, StringComparison.OrdinalIgnoreCase)),
                Groups = PageGroups
            };
            item.PropertyChanged += (_, e) =>
            {
                // 空名称 = 保存或撤销后整项刷新
                if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(SelectableUserItem.IsPagesModified))
                {
                    if (ReferenceEquals(item, SelectedItem)) RefreshPages();
                    return;
                }
                if (e.PropertyName != nameof(SelectableUserItem.IsSelected) || _isBatchSelecting) return;
                RaisePropertyChanged(nameof(SelectedCount));
                RaisePropertyChanged(nameof(SelectAllUsers));
                BatchDeleteCommand.RaiseCanExecuteChanged();
            };
            return item;
        }

        private void ExecuteAdd()
        {
            if (!CanEdit) return;
            var level   = UserLevel.Operator;
            var newUser = new UserInfo
            {
                UserId          = Guid.NewGuid().ToString("N")[..8],
                UserName        = "新用户",
                Password        = "PF111",
                Root            = level,
                AccessibleViews = PermissionHelper.GetDefaultAccessibleViews(level),
            };

            // 新草稿默认 Operator，是否可勾选批量删除同样按等级比较（当前用户是 Operator 时为不可选）
            var currentLevel = _userService.CurrentUser?.Root ?? UserLevel.Null;
            Keyword = string.Empty;   // 有筛选时新账号可能不在列表里
            LevelFilters[0].IsSelected = true;
            var item = CreateSelectableItem(newUser, (int)level < (int)currentLevel, isNew: true);
            SelectableUsers.Insert(0, item);
            SelectedItem = item;
            RaiseListChanged();
            _logger.Info($"[用户管理] 已创建新用户草稿 UserId={newUser.UserId}，默认权限 {level}，请填写后点击\"保存更改\"落盘。");
        }

        private async Task SaveAsync()
        {
            if (SelectedUser == null) return;

            // 界面已按这些条件禁用，这里是命令层的防御
            var editing = FindItem(SelectedUser);
            var operatorLevel = _userService.CurrentUser?.Root ?? UserLevel.Null;
            string? denied = !CanEdit ? "只有管理员和超级用户可以修改账号。"
                : editing is { IsNew: false, IsCurrent: false } && editing.OriginalLevel >= operatorLevel ? "只能修改权限等级低于自己的账号。"
                : editing is { IsCurrent: true } && (editing.Level != editing.OriginalLevel || editing.IsPagesModified) ? "不能修改自己的等级和页面权限。"
                : null;
            if (denied != null)
            {
                _messageService.ShowMessage(denied, "操作被拒绝", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            if (string.IsNullOrWhiteSpace(SelectedUser.UserName) || string.IsNullOrEmpty(SelectedUser.Password))
            {
                _messageService.ShowMessage("用户名和密码不能为空。", "信息不完整", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // SuperUser 为系统唯一内置账号，禁止通过 UI 创建或修改为该等级
            if (SelectedUser.Root == UserLevel.SuperUser)
            {
                _logger.Warn($"[用户管理] 拒绝保存：不允许创建或修改 SuperUser 等级的自定义账号。");
                _messageService.ShowMessage(
                    "SuperUser 为系统内置唯一账号，不允许创建或修改为该权限等级。",
                    "操作被拒绝",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var currentLevel = _userService.CurrentUser?.Root ?? UserLevel.Null;
            if (SelectedUser.Root > currentLevel)
            {
                // 等级下拉框已按当前用户限制，这里是命令层的防御
                _messageService.ShowMessage("不能把账号的权限等级设置得高于当前登录用户。", "操作被拒绝",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                // 用户名是账号的存储主键，按名称 upsert：
                // ① 新名称与另一个账号相同 → 静默覆盖那个账号（两个都叫"新用户"的草稿，后存的冲掉先存的）；
                // ② 改名 → 新记录写入、旧记录仍在，旧用户名照样能登录。
                var item = FindItem(SelectedUser);
                bool isExisting = item is { IsNew: false };
                string oldName = item?.OriginalUserName ?? string.Empty;
                bool renamed = isExisting && !string.Equals(oldName, SelectedUser.UserName, StringComparison.OrdinalIgnoreCase);
                if (!isExisting || renamed)
                {
                    var all = await ReadUsersAsync();
                    if (all.Any(u => string.Equals(u.UserName, SelectedUser.UserName, StringComparison.OrdinalIgnoreCase)))
                    {
                        _messageService.ShowMessage($"用户名「{SelectedUser.UserName}」已被其他账号使用，请换一个用户名。",
                            "用户名重复", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                }

                bool pagesChanged = isExisting && item!.IsPagesModified;
                // 仅超级用户可用的页面授予了也不生效，顺带清掉以前存下的
                SelectedUser.AccessibleViews = (SelectedUser.AccessibleViews ?? new List<string>())
                    .Where(v => !DefaultPermissions.IsSuperUserOnlyView(v)).Distinct().ToList();
                var ok = await _userService.SaveUserAsync(SelectedUser);

                if (ok && pagesChanged)
                    _logger.Info($"[用户管理] 用户 [{_userService.CurrentUser?.UserName}] 修改了 [{SelectedUser.UserName}] 的页面权限（{SelectedUser.AccessibleViews.Count} 个页面）。");

                if (ok && renamed)
                {
                    var oldAccount = new UserInfo { UserName = oldName };
                    if (!await _userService.DeleteUserAsync(oldAccount))
                        _logger.Warn($"[用户管理] 账号已改名为 '{SelectedUser.UserName}'，但删除旧用户名 '{oldName}' 的记录失败，旧用户名仍可登录。");
                    else
                        _logger.Info($"[用户管理] 账号 '{oldName}' 已改名为 '{SelectedUser.UserName}'。");
                }

                if (ok)
                {
                    // 只更新这一项，不重新读取整个列表：其他账号没保存的修改要留着
                    item?.AcceptChanges();
                    RaiseListChanged();
                    _logger.Success($"[用户管理] 用户 '{SelectedUser.UserName}' 保存成功。");
                    _messageService.ShowMessage(
                        $"用户 {SelectedUser.UserName} 已保存。",
                        "成功",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }
                else
                {
                    _logger.Warn($"[用户管理] 保存用户 '{SelectedUser.UserName}' 时服务返回 false，请检查用户信息。");
                    _messageService.ShowMessage(
                        "保存失败，请检查用户名是否重复或信息是否完整。",
                        "警告",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"[用户管理] 保存用户 '{SelectedUser.UserName}' 时发生异常。", exception: ex);
                _messageService.ShowMessage(
                    $"保存时发生错误：{ex.Message}",
                    "错误",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        /// <summary>从列表移除，并选中相邻的账号</summary>
        private void RemoveItem(SelectableUserItem item)
        {
            int index = SelectableUsers.IndexOf(item);
            if (index < 0) return;
            bool wasSelected = ReferenceEquals(SelectedItem, item);
            SelectableUsers.RemoveAt(index);
            if (wasSelected) SelectedItem = SelectableUsers.Skip(index).Concat(SelectableUsers.Take(index).Reverse()).FirstOrDefault(IsMatch);
            RaiseListChanged();
        }

        private async Task DeleteAsync(UserInfo user)
        {
            if (user == null || !CanEdit) return;

            var item = FindItem(user);
            if (item is { IsNew: true })
            {
                // 还没保存，库里没有这个账号；按用户名去删会误删同名的老账号
                RemoveItem(item);
                return;
            }

            // 与批量删除同一门槛：只能删比自己等级低的账号。此前单条删除不校验，
            // 列表里能看到自己的账号，于是可以删掉正在登录的自己
            var current = _userService.CurrentUser;
            bool isSelf = current != null && (user.UserId == current.UserId
                || string.Equals(user.UserName, current.UserName, StringComparison.OrdinalIgnoreCase));
            if (isSelf || (item?.OriginalLevel ?? user.Root) >= (current?.Root ?? UserLevel.Null))
            {
                _messageService.ShowMessage(
                    isSelf ? "不能删除当前登录的账号。" : "只能删除权限等级低于自己的账号。",
                    "操作被拒绝", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 用户名可能改了还没保存，按已保存的名字删
            string name = item?.OriginalUserName ?? user.UserName;

            // 二次确认，防止误操作
            var result = await _messageService.ShowMessageAsync(
                $"确认要删除用户 {name} 吗？此操作不可撤销。",
                "删除确认",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);

            if (result != ButtonResult.OK) return;

            try
            {
                var ok = await _userService.DeleteUserAsync(new UserInfo { UserName = name });

                if (ok)
                {
                    if (item != null) RemoveItem(item);
                    _logger.Success($"[用户管理] 用户 '{name}' 已删除。");
                }
                else
                {
                    _logger.Warn($"[用户管理] 删除用户 '{name}' 时服务返回 false。");
                    _messageService.ShowMessage(
                        "删除失败，请查看日志。",
                        "错误",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"[用户管理] 删除用户 '{name}' 时发生异常。", exception: ex);
                _messageService.ShowMessage(
                    $"删除时发生错误：{ex.Message}",
                    "错误",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        // ── 批量删除 ──────────────────────────────────────────────────────────

        private async Task BatchDeleteAsync()
        {
            if (!CanEdit) return;

            // 防御性二次过滤：即便勾选框已按 CanSelect 禁用，命令层再确认一次等级门槛
            // （只能删除比自己权限等级低的账号，同级/更高级——含自己——一律排除）。
            var targets = SelectableUsers
                .Where(x => x.IsSelected && x.CanSelect)
                .ToList();

            if (targets.Count == 0) return;

            var confirmResult = await _messageService.ShowMessageAsync(
                $"确认要删除以下 {targets.Count} 个账号吗？此操作不可撤销。\n{string.Join("、", targets.Select(x => x.OriginalUserName))}",
                "批量删除确认",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);
            if (confirmResult != ButtonResult.OK) return;

            var deleted = new List<SelectableUserItem>();
            var failedNames = new List<string>();

            await _messageService.ExecuteWithWaitAsync(async () =>
            {
                foreach (var target in targets)
                {
                    string name = target.OriginalUserName;
                    try
                    {
                        // 还没保存的新账号只从列表移除；其余按已保存的用户名删
                        if (target.IsNew || await _userService.DeleteUserAsync(new UserInfo { UserName = name })) deleted.Add(target);
                        else failedNames.Add(name);
                    }
                    catch (Exception ex)
                    {
                        _logger.Error($"[用户管理] 批量删除用户 '{name}' 失败。", exception: ex);
                        failedNames.Add(name);
                    }
                }
            }, "正在批量删除用户...", "请稍候");

            // 整个集合换一次，不逐条移除
            var removed = deleted.ToHashSet();
            var current = SelectedItem;
            SelectableUsers = new ObservableCollection<SelectableUserItem>(SelectableUsers.Where(x => !removed.Contains(x)));
            SelectedItem = current != null && !removed.Contains(current) && IsMatch(current) ? current : SelectableUsers.FirstOrDefault(IsMatch);
            int successCount = deleted.Count;
            _logger.Success($"[用户管理] 批量删除完成：成功 {successCount} 条，失败 {failedNames.Count} 条。");

            var resultMessage = $"批量删除完成：成功 {successCount} 条。" +
                (failedNames.Count > 0 ? $"\n以下 {failedNames.Count} 个账号删除失败：{string.Join("、", failedNames)}" : string.Empty);
            _messageService.ShowMessage(
                resultMessage,
                "删除结果",
                MessageBoxButton.OK,
                failedNames.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);
        }

        // ── 批量导入 ──────────────────────────────────────────────────────────

        private void ExecuteExportTemplate()
        {
            var dlg = new SaveFileDialog
            {
                FileName = $"用户批量导入模板_{DateTime.Now:yyyyMMdd}",
                Filter   = "Excel 文件 (*.xlsx)|*.xlsx",
            };
            if (dlg.ShowDialog() != true) return;

            try
            {
                UserImportExcelHelper.ExportTemplate(dlg.FileName);
                _logger.Info($"[用户管理] 已导出批量导入模板: {dlg.FileName}");
                _messageService.ShowMessage(
                    $"模板已导出至：{dlg.FileName}",
                    "成功",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                _logger.Error("[用户管理] 导出批量导入模板失败。", exception: ex);
                _messageService.ShowMessage(
                    $"导出失败：{ex.Message}",
                    "错误",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private async Task ImportUsersAsync()
        {
            if (!CanImportUsers)
            {
                _logger.Warn("[用户管理] 拒绝批量导入：当前账号权限不足（需管理员及以上）。");
                return;
            }

            var dlg = new OpenFileDialog
            {
                Filter = "Excel 文件 (*.xlsx;*.xls)|*.xlsx;*.xls",
            };
            if (dlg.ShowDialog() != true) return;

            List<UserImportExcelHelper.ImportRow> rows;
            try
            {
                rows = UserImportExcelHelper.ParseImportFile(dlg.FileName);
            }
            catch (Exception ex)
            {
                _logger.Error("[用户管理] 解析批量导入文件失败。", exception: ex);
                _messageService.ShowMessage(
                    $"解析文件失败：{ex.Message}",
                    "错误",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            if (rows.Count == 0)
            {
                _messageService.ShowMessage("文件内没有可导入的数据。", "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            // 已存在账号集合：全量自定义账号（不受当前登录者可见性过滤）+ 内置保留名
            var existingNames = new HashSet<string>(
                (await ReadUsersAsync()).Select(u => u.UserName),
                StringComparer.OrdinalIgnoreCase);
            existingNames.UnionWith(_reservedBuiltInNames);

            var toImport    = new List<UserImportExcelHelper.ImportRow>();
            var seenInFile  = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var failedRows  = new List<string>();
            var skippedRows = new List<string>();

            foreach (var row in rows)
            {
                if (string.IsNullOrWhiteSpace(row.UserName) || string.IsNullOrWhiteSpace(row.Password))
                {
                    failedRows.Add($"第 {row.RowNumber} 行：工号或密码为空");
                    continue;
                }

                if (!seenInFile.Add(row.UserName))
                {
                    failedRows.Add($"第 {row.RowNumber} 行：工号 '{row.UserName}' 在文件内重复");
                    continue;
                }

                if (existingNames.Contains(row.UserName))
                {
                    skippedRows.Add($"第 {row.RowNumber} 行：工号 '{row.UserName}' 已存在，跳过（不覆盖）");
                    continue;
                }

                toImport.Add(row);
            }

            var summary = $"校验完成：可导入 {toImport.Count} 条，跳过 {skippedRows.Count} 条，失败 {failedRows.Count} 条。";
            var detailLines = failedRows.Concat(skippedRows).ToList();
            var detail = detailLines.Count > 0 ? string.Join("\n", detailLines) + "\n" : string.Empty;

            if (toImport.Count == 0)
            {
                _messageService.ShowMessage($"{summary}\n{detail}没有可导入的新账号。", "批量导入", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var confirmResult = await _messageService.ShowMessageAsync(
                $"{summary}\n{detail}是否继续导入 {toImport.Count} 个新账号（权限均为操作员）？",
                "批量导入确认",
                MessageBoxButton.OKCancel,
                MessageBoxImage.Question);
            if (confirmResult != ButtonResult.OK) return;

            int successCount = 0;
            var saveFailedNames = new List<string>();

            await _messageService.ExecuteWithWaitAsync(async () =>
            {
                foreach (var row in toImport)
                {
                    var user = new UserInfo
                    {
                        UserId          = Guid.NewGuid().ToString("N")[..8],
                        UserName        = row.UserName,
                        Password        = row.Password,
                        Root            = UserLevel.Operator,
                        AccessibleViews = PermissionHelper.GetDefaultAccessibleViews(UserLevel.Operator),
                    };

                    try
                    {
                        if (await _userService.SaveUserAsync(user)) successCount++;
                        else saveFailedNames.Add(row.UserName);
                    }
                    catch (Exception ex)
                    {
                        _logger.Error($"[用户管理] 批量导入用户 '{row.UserName}' 失败。", exception: ex);
                        saveFailedNames.Add(row.UserName);
                    }
                }
            }, "正在批量导入用户...", "请稍候");

            _logger.Success($"[用户管理] 批量导入完成：成功 {successCount} 条，失败 {saveFailedNames.Count} 条。");

            var resultMessage = $"批量导入完成：成功 {successCount} 条。" +
                (saveFailedNames.Count > 0 ? $"\n以下 {saveFailedNames.Count} 个账号写入失败：{string.Join("、", saveFailedNames)}" : string.Empty);
            _messageService.ShowMessage(
                resultMessage,
                "导入结果",
                MessageBoxButton.OK,
                saveFailedNames.Count > 0 ? MessageBoxImage.Warning : MessageBoxImage.Information);

            LoadUsersCommand.Execute();
        }
    }
}
