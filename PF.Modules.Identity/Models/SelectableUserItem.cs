using PF.Core.Entities.Identity;
using PF.Core.Enums;
using PF.UI.Infrastructure.Navigation;
using Prism.Mvvm;

namespace PF.Modules.Identity.Models
{
    /// <summary>
    /// 权限管理页的账号项：勾选状态 + 编辑状态，不污染 UserInfo 领域实体（避免被
    /// JsonSerializer 一起序列化进参数库）。编辑直接写到 <see cref="User"/>，原值留在这里供撤销和判断改名。
    /// </summary>
    public class SelectableUserItem : BindableBase
    {
        private List<string> _originalViews = new();

        /// <summary>底层用户实体</summary>
        public UserInfo User { get; }

        private bool _isSelected;
        /// <summary>是否已勾选（批量删除用）</summary>
        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        private bool _canSelect;
        /// <summary>是否允许勾选：仅权限等级严格低于当前登录用户时才可选中（同级/更高级不可选，含用户自己）</summary>
        public bool CanSelect
        {
            get => _canSelect;
            set { if (SetProperty(ref _canSelect, value)) RaisePropertyChanged(nameof(CanDelete)); }
        }

        /// <summary>初始化实例</summary>
        public SelectableUserItem(UserInfo user, bool canSelect) : this(user, canSelect, false) { }

        /// <summary>初始化实例；<paramref name="isNew"/> 表示还没保存过的新账号</summary>
        public SelectableUserItem(UserInfo user, bool canSelect, bool isNew)
        {
            User = user;
            _canSelect = canSelect;
            IsNew = isNew;
            TakeSnapshot();
        }

        /// <summary>还没保存过的新账号</summary>
        public bool IsNew { get; private set; }

        /// <summary>已保存的用户名。用户名是存储主键，改名、删除都要按它找旧记录</summary>
        public string OriginalUserName { get; private set; } = string.Empty;

        /// <summary>已保存的权限等级</summary>
        public UserLevel OriginalLevel { get; private set; }

        private string _originalPassword = string.Empty;

        /// <summary>用户名</summary>
        public string UserName
        {
            get => User.UserName;
            set { if (User.UserName != value) { User.UserName = value ?? string.Empty; RaiseEdited(nameof(UserName)); } }
        }

        /// <summary>密码</summary>
        public string Password
        {
            get => User.Password;
            set { if (User.Password != value) { User.Password = value ?? string.Empty; RaiseEdited(nameof(Password)); } }
        }

        /// <summary>权限等级。改等级时可访问页面换成新等级的默认值，改回原等级则恢复原来的页面</summary>
        public UserLevel Level
        {
            get => User.Root;
            set
            {
                if (User.Root == value) return;
                User.Root = value;
                User.AccessibleViews = !IsNew && value == OriginalLevel
                    ? _originalViews.ToList()
                    : PermissionHelper.GetDefaultAccessibleViews(value);
                RaiseEdited(nameof(Level));
                RaisePagesChanged();
            }
        }

        /// <summary>是否当前登录的账号</summary>
        public bool IsCurrent { get; init; }

        /// <summary>页面分组，由视图模型给出，用于卡片上的授权统计</summary>
        public IReadOnlyList<PagePermissionGroup> Groups { get; init; } = Array.Empty<PagePermissionGroup>();

        /// <summary>各分组的授权情况</summary>
        public IReadOnlyList<PageGroupStat> GroupStats => Groups
            .Select(g => new PageGroupStat(g.Title, g.Pages.Count(p => HasPage(p.ViewName)), g.Pages.Count)).ToList();

        /// <summary>可访问页面数量，如「可访问 13 / 18 页」</summary>
        public string PageCountText
        {
            get
            {
                var pages = Groups.SelectMany(g => g.Pages).ToList();
                return $"可访问 {pages.Count(p => HasPage(p.ViewName))} / {pages.Count} 页";
            }
        }

        /// <summary>有没有这个页面的权限</summary>
        public bool HasPage(string viewName) => User.AccessibleViews?.Contains(viewName) == true;

        /// <summary>授权 / 取消授权一个页面</summary>
        public void SetPage(string viewName, bool authorized)
        {
            if (HasPage(viewName) == authorized) return;
            var views = User.AccessibleViews?.Where(v => v != viewName).ToList() ?? new List<string>();
            if (authorized) views.Add(viewName);
            SetPages(views);
        }

        /// <summary>换成另一组页面</summary>
        public void SetPages(List<string> views)
        {
            User.AccessibleViews = views;
            RaisePagesChanged();
        }

        /// <summary>页面权限有没有改过（不看顺序）</summary>
        public bool IsPagesModified => !_originalViews.ToHashSet().SetEquals(User.AccessibleViews ?? new List<string>());

        private void RaisePagesChanged()
        {
            RaisePropertyChanged(nameof(GroupStats));
            RaisePropertyChanged(nameof(PageCountText));
            RaiseEdited(nameof(IsPagesModified));
        }
        /// <summary>有没保存的修改（新账号一直为 true，直到保存）</summary>
        public bool IsModified => IsNew || User.UserName != OriginalUserName || User.Password != _originalPassword || User.Root != OriginalLevel || IsPagesModified;

        /// <summary>能否撤销修改（新账号没有可恢复的原值，不要时直接删除）</summary>
        public bool CanRevert => IsModified && !IsNew;

        /// <summary>能否删除：等级低于自己的账号，或还没保存的新账号</summary>
        public bool CanDelete => IsNew || CanSelect;

        /// <summary>保存成功后调用：把当前值记为原值</summary>
        public void AcceptChanges()
        {
            IsNew = false;
            TakeSnapshot();
            RaisePropertyChanged(string.Empty);
        }

        /// <summary>放弃修改，恢复到上次保存的值</summary>
        public void RevertChanges()
        {
            if (IsNew) return;
            User.UserName = OriginalUserName;
            User.Password = _originalPassword;
            User.Root = OriginalLevel;
            User.AccessibleViews = _originalViews.ToList();
            RaisePropertyChanged(string.Empty);
        }

        private void TakeSnapshot()
        {
            OriginalUserName = User.UserName;
            _originalPassword = User.Password;
            OriginalLevel = User.Root;
            _originalViews = User.AccessibleViews?.ToList() ?? new List<string>();
        }

        private void RaiseEdited(string propertyName)
        {
            RaisePropertyChanged(propertyName);
            RaisePropertyChanged(nameof(IsModified));
            RaisePropertyChanged(nameof(CanRevert));
        }
    }
}
