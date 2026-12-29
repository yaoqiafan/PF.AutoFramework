using PF.Core.Constants;
using PF.Core.Entities.Identity;
using PF.Core.Enums;
using PF.Application.Base.Configuration;
using PF.UI.Controls;
using PF.UI.Infrastructure.PrismBase;
using Prism.Commands;
using System.Windows;
using System.Windows.Input;

namespace PF.Application.Base.ViewModels
{
    /// <summary>
    /// 系统公共参数页 ViewModel
    /// </summary>
    public class BaseParamsViewModel : RegionViewModelBase
    {
        private readonly CommonSettings _commonSettings;

        /// <summary>注入系统公共配置并初始化保存命令。</summary>
        public BaseParamsViewModel(CommonSettings commonSettings)
        {
            _commonSettings = commonSettings;
            if (UserService != null) UserService.CurrentUserChanged += OnCurrentUserChanged;
            SaveCommmand = new DelegateCommand<FrameworkElement>(async source =>
            {
                // 此前不论成败都提示"保存成功"（Save 内部吞掉异常），磁盘满/无写权限时用户以为改好了
                if (_commonSettings.Save())
                {
                    if (LogService != null) LogService.ShowDebugInUI = _commonSettings.ShowDebugLog;
                    // 等扩散动画放完再弹提示，否则弹窗会盖住动画
                    if (ApplyAppearance(source)) await Task.Delay(600);
                    MessageService.ShowMessage("参数保存成功！");
                }
                else
                {
                    LogService?.Error($"公共参数保存失败：{_commonSettings.LastSaveError}", LogCategories.Database);
                    MessageService.ShowMessage($"参数保存失败：{_commonSettings.LastSaveError}", "保存失败",
                        System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
                }
            });
        }

        /// <summary>
        /// 主题、界面风格、品牌主色或界面密度改过时立即切换，从保存按钮处圆形扩散（<paramref name="origin"/> 为空时直接切换）。返回是否切换过。
        /// </summary>
        private bool ApplyAppearance(FrameworkElement? origin)
        {
            if (AppearanceSettings.IsApplied(_commonSettings)) return false;

            ThemeTransition.Run(origin, () => AppearanceSettings.Apply(_commonSettings));
            return true;
        }

        /// <summary>当前系统公共参数对象（绑定到 PropertyGrid）。</summary>
        public CommonSettings Params => _commonSettings;

        /// <summary>当前用户等级，低于参数要求等级的项不显示。</summary>
        public UserLevel ViewLevel => UserService?.CurrentUser?.Root ?? UserLevel.Null;

        private void OnCurrentUserChanged(object? sender, UserInfo? user) => RaisePropertyChanged(nameof(ViewLevel));

        /// <summary>离开页面时退订用户变更。</summary>
        public override void Destroy()
        {
            if (UserService != null) UserService.CurrentUserChanged -= OnCurrentUserChanged;
            base.Destroy();
        }

        /// <summary>保存当前公共参数到 user.config 文件；命令参数传保存按钮本身，切换外观时从它那里扩散。</summary>
        public ICommand SaveCommmand { get; private set; }
    }
}
