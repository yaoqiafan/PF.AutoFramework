using PF.Core.Constants;
using PF.Core.Enums;
using Prism.Mvvm;

namespace PF.Modules.Identity.Models
{
    /// <summary>
    /// 权限管理页里的一个页面。行对象只建一次，切换账号时改 <see cref="Bind"/> 的目标并刷新，
    /// 界面不用重新生成整张表。
    /// </summary>
    public class PagePermissionRow : BindableBase
    {
        private SelectableUserItem? _item;
        private bool _canEdit;
        private bool _canGrant;

        /// <summary>初始化实例</summary>
        public PagePermissionRow(string viewName, string title)
        {
            ViewName = viewName;
            Title = title;
            ByOperator = DefaultPermissions.GetAccessibleViews(UserLevel.Operator).Contains(viewName);
            ByEngineer = DefaultPermissions.GetAccessibleViews(UserLevel.Engineer).Contains(viewName);
            ByAdministrator = DefaultPermissions.GetAccessibleViews(UserLevel.Administrator).Contains(viewName);
        }

        /// <summary>页面路由名</summary>
        public string ViewName { get; }

        /// <summary>页面标题</summary>
        public string Title { get; }

        /// <summary>操作员默认能否访问</summary>
        public bool ByOperator { get; }

        /// <summary>工程师默认能否访问</summary>
        public bool ByEngineer { get; }

        /// <summary>管理员默认能否访问</summary>
        public bool ByAdministrator { get; }

        /// <summary>当前账号能否访问这个页面</summary>
        public bool IsAuthorized
        {
            get => _item?.HasPage(ViewName) == true;
            set
            {
                if (CanToggle) _item!.SetPage(ViewName, value);
                else RaisePropertyChanged();
            }
        }

        /// <summary>能否改这一项</summary>
        public bool CanToggle => _canEdit && LockReason == null;

        /// <summary>账号可以编辑，但这一项不能改（界面置灰）</summary>
        public bool IsLocked => _canEdit && LockReason != null;

        /// <summary>不能改的原因，可以改时为 null</summary>
        public string? LockReason => !_canGrant ? "您自己没有这个页面的权限，不能替别人修改"
            // 关掉后该账号登录进来就没有入口再切换用户
            : ViewName == NavigationConstants.Dialogs.LoginView && IsAuthorized ? "登录入口不能关闭"
            : null;

        /// <summary>与等级默认的差别：单独增加 / 单独取消，没有差别为空</summary>
        public string DiffText => _item == null || IsAuthorized == IsDefault(_item.Level) ? string.Empty
            : IsAuthorized ? "单独增加" : "单独取消";

        /// <summary>是否与等级默认不同</summary>
        public bool HasDiff => DiffText.Length > 0;

        /// <summary>切换到另一个账号</summary>
        /// <param name="item">账号</param>
        /// <param name="canEdit">当前登录用户能否改这个账号的页面权限</param>
        /// <param name="canGrant">当前登录用户自己有没有这个页面的权限</param>
        public void Bind(SelectableUserItem? item, bool canEdit, bool canGrant)
        {
            _item = item;
            _canEdit = canEdit;
            _canGrant = canGrant;
            RaisePropertyChanged(string.Empty);
        }

        private bool IsDefault(UserLevel level) => level switch
        {
            UserLevel.Operator => ByOperator,
            UserLevel.Engineer => ByEngineer,
            _ => ByAdministrator
        };
    }

    /// <summary>菜单分组及其页面</summary>
    public class PagePermissionGroup : BindableBase
    {
        /// <summary>初始化实例</summary>
        public PagePermissionGroup(string title, IReadOnlyList<PagePermissionRow> pages)
        {
            Title = title;
            Pages = pages;
        }

        /// <summary>分组名</summary>
        public string Title { get; }

        /// <summary>分组内的页面</summary>
        public IReadOnlyList<PagePermissionRow> Pages { get; }

        /// <summary>已授权数量，如 5/6</summary>
        public string CountText => $"{Pages.Count(p => p.IsAuthorized)}/{Pages.Count}";

        /// <summary>刷新数量</summary>
        public void Refresh() => RaisePropertyChanged(nameof(CountText));
    }

    /// <summary>卡片上一个分组的授权情况</summary>
    public record PageGroupStat(string Title, int Count, int Total)
    {
        /// <summary>已授权比例（0～1）</summary>
        public double Ratio => Total == 0 ? 0 : (double)Count / Total;

        /// <summary>数量文字</summary>
        public string Text => $"{Count}/{Total}";
    }

    /// <summary>页头的等级筛选项</summary>
    public class LevelFilterItem : BindableBase
    {
        private readonly Action<LevelFilterItem> _selected;
        private readonly string _name;
        private bool _isSelected;
        private int _count;

        /// <summary>初始化实例；<paramref name="level"/> 为 null 表示全部</summary>
        public LevelFilterItem(UserLevel? level, string name, Action<LevelFilterItem> selected)
        {
            Level = level;
            _name = name;
            _selected = selected;
            _isSelected = level == null;
        }

        /// <summary>筛选的等级，null 为全部</summary>
        public UserLevel? Level { get; }

        /// <summary>显示文字，如「工程师 3」</summary>
        public string Text => $"{_name} {_count}";

        /// <summary>该等级的账号数量</summary>
        public int Count
        {
            get => _count;
            set { if (SetProperty(ref _count, value)) RaisePropertyChanged(nameof(Text)); }
        }

        /// <summary>是否选中</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set { if (SetProperty(ref _isSelected, value) && value) _selected(this); }
        }
    }
}
