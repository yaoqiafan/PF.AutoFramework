using PF.Core.Attributes;
using PF.Core.Constants;
using PF.Core.Interfaces.Device.Mechanisms;
using PF.Modules.Debug.Models;
using PF.UI.Infrastructure.PrismBase;
using System.Collections.ObjectModel;
using System.Reflection;
using System.Windows.Threading;

namespace PF.Modules.Debug.ViewModels
{
    /// <summary>模组调试 ViewModel</summary>
    public class MechanismDebugViewModel : RegionViewModelBase
    {
        private readonly IRegionManager _regionManager;
        private readonly DispatcherTimer _pollTimer;

        /// <summary>获取模组导航条目列表</summary>
        public ObservableCollection<MechanismNavItem> NavItems { get; } = new ObservableCollection<MechanismNavItem>();

        private MechanismNavItem? _selectedItem;
        /// <summary>获取或设置选中的导航条目</summary>
        public MechanismNavItem? SelectedItem
        {
            get => _selectedItem;
            set
            {
                if (SetProperty(ref _selectedItem, value))
                {
                    RebuildParts();
                    NavigateToSelectedMechanism();
                }
            }
        }

        /// <summary>当前模组注册的设备（顶部状态栏）。</summary>
        public ObservableCollection<MechanismPartItem> Devices { get; } = new ObservableCollection<MechanismPartItem>();

        /// <summary>当前模组注册的受监控资源（顶部状态栏）。</summary>
        public ObservableCollection<MechanismPartItem> PartResources { get; } = new ObservableCollection<MechanismPartItem>();

        /// <summary>是否显示状态栏（已选中模组）。</summary>
        public bool HasSelection => _selectedItem != null;

        /// <summary>当前模组没有注册设备（显示"无"）。</summary>
        public bool NoDevices => Devices.Count == 0;

        /// <summary>当前模组没有注册资源（显示"无"）。</summary>
        public bool NoPartResources => PartResources.Count == 0;

        /// <summary>初始化模组调试 ViewModel</summary>
        public MechanismDebugViewModel(IEnumerable<IMechanism> mechanisms, IRegionManager regionManager)
        {
            _regionManager = regionManager;
            BuildNavItems(mechanisms);

            _pollTimer = new DispatcherTimer(DispatcherPriority.DataBind)
            {
                Interval = TimeSpan.FromMilliseconds(200)
            };
            _pollTimer.Tick += OnPollTick;
            _pollTimer.Start();
        }

        /// <summary>
        /// 利用反射读取每个模组的 <see cref="MechanismUIAttribute"/> 特性，并构建排序后的导航列表
        /// </summary>
        private void BuildNavItems(IEnumerable<IMechanism> mechanisms)
        {
            var items = new List<(MechanismNavItem Item, int Order)>();

            foreach (var mech in mechanisms)
            {
                string nodeName = mech.GetType().Name;
                string viewName = string.Empty;
                int order = 99;

                var attr = mech.GetType().GetCustomAttribute<MechanismUIAttribute>();
                if (attr != null)
                {
                    nodeName = attr.Title;
                    viewName = attr.MechanismViewName;
                    order = attr.Order;
                }

                var navItem = new MechanismNavItem
                {
                    Title = nodeName,
                    ViewName = viewName,
                    Mechanism = mech
                };

                items.Add((navItem, order));
            }

            foreach (var item in items.OrderBy(x => x.Order))
            {
                NavItems.Add(item.Item);
            }
        }

        /// <summary>
        /// 当选中的导航条目变化时，通过 Prism RegionManager 导航到对应的视图
        /// </summary>
        private void NavigateToSelectedMechanism()
        {
            if (_selectedItem == null || string.IsNullOrEmpty(_selectedItem.ViewName))
                return;

            _regionManager.RequestNavigate(NavigationConstants.Regions.MechanismContentRegion, _selectedItem.ViewName, result =>
            {
                if (result.Success == false)
                {
                    MessageService.ShowMessage($"导航失败: {result?.Exception?.Message}");
                }
            });
        }

        private void OnPollTick(object? sender, EventArgs e)
        {
            foreach (var item in NavItems)
            {
                item.Refresh();
            }

            // 设备 / 资源列表在模组初始化时才注册，变了就重建；状态点每 1 s 刷新（与模组列表同一定时器，隔 5 拍）
            if (_selectedItem != null && ++_partTick % 5 == 0)
            {
                if (!SameParts()) RebuildParts();
                foreach (var p in Devices) p.Refresh();
                foreach (var p in PartResources) p.Refresh();
            }
        }

        private int _partTick;

        private bool SameParts()
        {
            var mech = _selectedItem?.Mechanism;
            if (mech == null) return Devices.Count == 0 && PartResources.Count == 0;
            try
            {
                var devs = mech.RegisteredDevices;
                var res = mech.RegisteredResources;
                return devs.Count == Devices.Count && res.Count == PartResources.Count
                    && devs.Select((d, i) => ReferenceEquals(d, Devices[i].Source)).All(b => b)
                    && res.Select((r, i) => ReferenceEquals(r, PartResources[i].Source)).All(b => b);
            }
            catch { return true; }
        }

        private void RebuildParts()
        {
            Devices.Clear();
            PartResources.Clear();
            var mech = _selectedItem?.Mechanism;
            if (mech != null)
            {
                try
                {
                    foreach (var d in mech.RegisteredDevices) Devices.Add(new MechanismPartItem(d));
                    foreach (var r in mech.RegisteredResources) PartResources.Add(new MechanismPartItem(r));
                }
                catch { /* 自定义模组实现抛异常时不显示 */ }
            }
            foreach (var p in Devices) p.Refresh();
            foreach (var p in PartResources) p.Refresh();
            RaisePropertyChanged(nameof(HasSelection));
            RaisePropertyChanged(nameof(NoDevices));
            RaisePropertyChanged(nameof(NoPartResources));
        }

        /// <summary>
        /// 重写基类方法，在 ViewModel 销毁时停止定时器
        /// </summary>
        public override void Destroy()
        {
            _pollTimer.Stop();
        }
    }
}
