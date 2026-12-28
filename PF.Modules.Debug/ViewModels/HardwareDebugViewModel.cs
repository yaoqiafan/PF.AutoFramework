using PF.Core.Attributes;
using PF.Core.Constants;
using PF.Core.Enums;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Device.Hardware.BarcodeScan;
using PF.Core.Interfaces.Device.Hardware.Camera.IntelligentCamera;
using PF.Core.Interfaces.Device.Hardware.Camera.LineScan;
using PF.Core.Interfaces.Device.Hardware.Camera.NetworkCamera;
using PF.Core.Interfaces.Device.Hardware.Card;
using PF.Core.Interfaces.Device.Hardware.Encoder.Basic;
using PF.Core.Interfaces.Device.Hardware.IO.Analog;
using PF.Core.Interfaces.Device.Hardware.IO.Basic;
using PF.Core.Interfaces.Device.Hardware.LightController;
using PF.Core.Interfaces.Device.Hardware.Motor.Basic;
using PF.Core.Interfaces.Identity;
using PF.Modules.Debug.Models;
using PF.UI.Infrastructure.PrismBase;
using System.Collections.ObjectModel;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;

namespace PF.Modules.Debug.ViewModels
{
    /// <summary>硬件调试 ViewModel</summary>
    public class HardwareDebugViewModel : RegionViewModelBase
    {
        private readonly IHardwareManagerService _hardwareManager;
        private readonly IUserService _userService;

        /// <summary>获取硬件调试树节点列表</summary>
        public ObservableCollection<DebugTreeNode> TreeNodes { get; } = new();

        private DebugTreeNode _selectedNode;
        /// <summary>获取或设置选中的树节点</summary>
        public DebugTreeNode SelectedNode
        {
            get => _selectedNode;
            set => SetProperty(ref _selectedNode, value);
        }

        private bool _isSuperUser;
        /// <summary>当前用户是否为 SuperUser（控制全局模拟切换按钮可见性）</summary>
        public bool IsSuperUser
        {
            get => _isSuperUser;
            private set => SetProperty(ref _isSuperUser, value);
        }

        private bool _isGlobalSimulated;
        /// <summary>全局模拟模式开关状态（所有配置均为模拟时为 true）</summary>
        public bool IsGlobalSimulated
        {
            get => _isGlobalSimulated;
            set => SetProperty(ref _isGlobalSimulated, value);
        }

        private bool _isBusy;
        /// <summary>正在执行异步硬件操作（防止重复点击）</summary>
        public bool IsBusy
        {
            get => _isBusy;
            private set
            {
                SetProperty(ref _isBusy, value);
                ToggleGlobalSimulationCommand.RaiseCanExecuteChanged();
                ToggleDeviceSimulationCommand.RaiseCanExecuteChanged();
            }
        }

        /// <summary>导航到设备调试命令</summary>
        public DelegateCommand<object> NavigateToDebugCommand { get; }

        /// <summary>一键切换全局模拟模式（仅 SuperUser 可见）</summary>
        public DelegateCommand ToggleGlobalSimulationCommand { get; }

        /// <summary>切换单个设备的模拟模式</summary>
        public DelegateCommand<DebugTreeNode> ToggleDeviceSimulationCommand { get; }

        /// <summary>初始化硬件调试 ViewModel</summary>
        public HardwareDebugViewModel(IHardwareManagerService hardwareManager, IUserService userService)
        {
            _hardwareManager = hardwareManager;
            _userService = userService;

            NavigateToDebugCommand        = new DelegateCommand<object>(ExecuteNavigateToDebug);
            ToggleGlobalSimulationCommand = new DelegateCommand(async () => await ExecuteToggleGlobalAsync(), () => !IsBusy);
            ToggleDeviceSimulationCommand = new DelegateCommand<DebugTreeNode>(async node => await ExecuteToggleDeviceAsync(node), _ => !IsBusy);

            UpdateSuperUserState();
            _userService.CurrentUserChanged += (_, _) => UpdateSuperUserState();

            BuildTree();
            UpdateGlobalSimulatedState();
        }

        // ── 全局模拟切换 ──────────────────────────────────────────────────────

        private async Task ExecuteToggleGlobalAsync()
        {
            // 按钮只对超级用户可见，但命令本身此前不校验；且下面会立即改写所有活跃设备的 IsSimulated——
            // 运行中切换等于当场让 IO 读入恒为 false、安全门扫描跳过
            if (!_userService.IsAuthorized(UserLevel.SuperUser))
            {
                MessageService.ShowMessage("全局仿真切换仅限超级用户。", "权限不足", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }
            if (!DebugOperationGuard.EnsureSimulationSwitchAllowed(MessageService, "切换全局仿真模式")) return;

            IsBusy = true;
            try
            {
                bool newValue = !IsGlobalSimulated;

                // 仅持久化配置，不触发热重载；用户需手动点击重连按钮使配置生效
                await _hardwareManager.SetGlobalSimulationModeAsync(newValue);

                // SetGlobalSimulationModeAsync 只更新 HardwareConfig，不修改运行中的设备实例。
                // 同步将新状态写入所有活跃设备，树节点指示才能跟随刷新。
                foreach (var device in _hardwareManager.ActiveDevices)
                    device.IsSimulated = newValue;

                RefreshTreeNodeSimulationStates();
                UpdateGlobalSimulatedState();
            }
            finally
            {
                IsBusy = false;
            }
        }

        // ── 单设备模拟切换 ────────────────────────────────────────────────────

        private async Task ExecuteToggleDeviceAsync(DebugTreeNode node)
        {
            if (node?.Payload is not IHardwareDevice device) return;

            // ToggleButton 双向绑定已预先翻转 node.IsSimulated；被拦下时要把界面翻回去
            if (!_userService.IsAuthorized(UserLevel.Engineer))
            {
                node.IsSimulated = device.IsSimulated;
                MessageService.ShowMessage("切换设备仿真模式需要工程师及以上权限。", "权限不足", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
                return;
            }
            if (!DebugOperationGuard.EnsureSimulationSwitchAllowed(MessageService, $"切换 [{device.DeviceName}] 的仿真模式"))
            {
                node.IsSimulated = device.IsSimulated;
                return;
            }

            IsBusy = true;
            try
            {
                // ToggleButton 双向绑定已预先翻转 node.IsSimulated，此处读取即为目标值
                device.IsSimulated = node.IsSimulated;

                await device.DisconnectAsync();
                await device.ConnectAsync();

                // 持久化，使下次 ReloadAllAsync 后仍生效
                var config = _hardwareManager.GetConfig(device.DeviceId);
                if (config != null)
                {
                    config.IsSimulated = device.IsSimulated;
                    await _hardwareManager.SaveConfigAsync(config);
                }
                LogService?.Warn($"[硬件调试] 用户[{CurrentUserName}] 将设备 [{device.DeviceName}] 切换为{(device.IsSimulated ? "仿真" : "真机")}模式", "操作日志");
            }
            catch (Exception ex)
            {
                // 此前无 catch：异常直接抛给全局处理器，界面开关停在翻转后的位置，与设备实际状态不符
                LogService?.Error($"[硬件调试] 切换设备 [{device.DeviceName}] 仿真模式失败：{ex.Message}", LogCategories.Hardware, ex);
                MessageService.ShowMessage($"切换仿真模式失败：{ex.Message}", "硬件调试", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
            }
            finally
            {
                // 回写真实状态（ConnectAsync 失败或抛异常时修正 UI）
                node.IsSimulated = device.IsSimulated;
                UpdateGlobalSimulatedState();
                IsBusy = false;
            }
        }

        // ── 树构建 ────────────────────────────────────────────────────────────

        private void BuildTree()
        {
            var allDevices = _hardwareManager.ActiveDevices.ToList();

            // 树根不再等同于运动控制卡：图像采集卡同样是"下面挂子设备"的宿主
            // （线阵相机挂在采集卡下），两类宿主一起构成第一层
            var hosts = allDevices.OfType<IMotionCard>()
                .OrderBy(c => c.CardIndex)
                .Cast<IHardwareDevice>()
                .Concat(allDevices.OfType<IFrameGrabberCard>()
                    .OrderBy(c => c.DeviceName)
                    .Cast<IHardwareDevice>())
                .ToList();

            var hostIds = hosts.Select(h => h.DeviceId).ToHashSet();

            // 按 ParentDevice 分组而非 ParentCard：父设备类型由子设备自己声明
            var childMap = allDevices
                .OfType<IAttachedDevice>()
                .Where(d => d.ParentDevice != null)
                .GroupBy(d => d.ParentDevice!.DeviceId)
                .ToDictionary(g => g.Key, g => g.Cast<IHardwareDevice>().ToList());

            var attachedIds = childMap.Values
                .SelectMany(list => list)
                .Select(d => d.DeviceId)
                .ToHashSet();

            foreach (var host in hosts)
            {
                var cardNode = new DebugTreeNode
                {
                    NodeName = host is IMotionCard motionCard
                        ? $"[卡{motionCard.CardIndex}] {host.DeviceName}"
                        : $"[采集卡] {host.DeviceName}",
                    Payload  = host
                };

                AddChildNodes(cardNode, host.DeviceId, childMap);

                TreeNodes.Add(cardNode);
            }

            // 网络摄像机独立成组：与板卡/采集卡同级（点分组节点进"多台摄像机集合页"），
            // 不进下方「独立设备」——那是单设备调试页的入口，语义不同
            var networkCameras = allDevices.OfType<INetworkCamera>()
                .OrderBy(c => c.DeviceName)
                .ToList();

            if (networkCameras.Count > 0)
            {
                var groupNode = new DebugTreeNode
                {
                    NodeName = "[网络摄像机]",
                    Payload  = new NetworkCameraGroup(networkCameras)
                };
                foreach (var cam in networkCameras)
                    groupNode.Children.Add(new DebugTreeNode { NodeName = cam.DeviceName, Payload = cam });
                TreeNodes.Add(groupNode);
            }

            var orphans = allDevices
                .Where(d => !hostIds.Contains(d.DeviceId)
                         && !attachedIds.Contains(d.DeviceId)
                         && d is not INetworkCamera)      // 已进「网络摄像机」组，不再重复出现在「独立设备」
                .OrderBy(d => d.Category.ToString())
                .ThenBy(d => d.DeviceName)
                .ToList();

            if (orphans.Any())
            {
                var orphanGroup = new DebugTreeNode { NodeName = "独立设备" };
                foreach (var d in orphans)
                    orphanGroup.Children.Add(new DebugTreeNode { NodeName = d.DeviceName, Payload = d });
                TreeNodes.Add(orphanGroup);
            }
        }

        /// <summary>
        /// 递归把挂在 parentDeviceId 下的设备加为子节点，并继续下钻其自身的子设备。
        /// 挂载链可以有多层（如卡 → 轴 → 挂在该轴下的辅助编码器），只在card这一层展开一次
        /// 不够——递归下钻才能让深层挂载在树上可见。
        /// </summary>
        private static void AddChildNodes(DebugTreeNode parentNode, string parentDeviceId,
            Dictionary<string, List<IHardwareDevice>> childMap)
        {
            if (!childMap.TryGetValue(parentDeviceId, out var children)) return;

            foreach (var child in children.OrderBy(c => c.Category.ToString()).ThenBy(c => c.DeviceName))
            {
                var childNode = new DebugTreeNode { NodeName = child.DeviceName, Payload = child };
                AddChildNodes(childNode, child.DeviceId, childMap);
                parentNode.Children.Add(childNode);
            }
        }

        // ── 导航 ──────────────────────────────────────────────────────────────

        private void ExecuteNavigateToDebug(object payload)
        {
            if (payload == null) return;

            // 设备类型自带 [HardwareUI] → 用它声明的视图（项目自定义设备的调试页扩展点，
            // 与 [CommunicationUI]/[StationUI] 同一约定；统一以 "Device" 作为导航参数键）。
            // 未标注的内置设备（轴/IO/卡/相机/条码/光源）继续走下方硬编码分发，向后兼容。
            var customViewName = payload.GetType().GetCustomAttribute<HardwareUIAttribute>()?.ViewName;
            if (!string.IsNullOrEmpty(customViewName))
            {
                RegionManager.RequestNavigate(
                    NavigationConstants.Regions.DebugViewRegion,
                    customViewName,
                    new NavigationParameters { { "Device", payload } });
                return;
            }

            var parameters = new NavigationParameters();

            if (payload is IMotionCard card)
            {
                parameters.Add("Device", card);
                RegionManager.RequestNavigate(NavigationConstants.Regions.DebugViewRegion,
                    NavigationConstants.Views.CardDebugView, parameters);
            }
            else if (payload is IAxis axis)
            {
                parameters.Add("Device", axis);
                RegionManager.RequestNavigate(NavigationConstants.Regions.DebugViewRegion,
                    NavigationConstants.Views.AxisDebugView, parameters);
            }
            else if (payload is IIOController io)
            {
                parameters.Add("Device", io);
                RegionManager.RequestNavigate(NavigationConstants.Regions.DebugViewRegion,
                    NavigationConstants.Views.IODebugView, parameters);
            }
            else if (payload is IAnalogIOController analogIO)
            {
                // 内置设备类型走硬编码分发而非 [HardwareUI]：该特性 Inherited = false，标在基类上对子类无效
                parameters.Add("Device", analogIO);
                RegionManager.RequestNavigate(NavigationConstants.Regions.DebugViewRegion,
                    NavigationConstants.Views.AnalogIODebugView, parameters);
            }
            else if (payload is IBarcodeScan barcodeScan)
            {
                parameters.Add("Device", barcodeScan);
                RegionManager.RequestNavigate(NavigationConstants.Regions.DebugViewRegion,
                    NavigationConstants.Views.BarcodeScanDebugView, parameters);
            }
            else if (payload is IFrameGrabberCard frameGrabber)
            {
                parameters.Add("Device", frameGrabber);
                RegionManager.RequestNavigate(NavigationConstants.Regions.DebugViewRegion,
                    NavigationConstants.Views.FrameGrabberDebugView, parameters);
            }
            else if (payload is ILineScanCamera lineScanCamera)
            {
                parameters.Add("Device", lineScanCamera);
                RegionManager.RequestNavigate(NavigationConstants.Regions.DebugViewRegion,
                    NavigationConstants.Views.LineScanCameraDebugView, parameters);
            }
            else if (payload is IIntelligentCamera intelligentCamera)
            {
                parameters.Add("Device", intelligentCamera);
                RegionManager.RequestNavigate(NavigationConstants.Regions.DebugViewRegion,
                    NavigationConstants.Views.CameraDebugView, parameters);
            }
            else if (payload is NetworkCameraGroup networkCameraGroup)
            {
                // 点「网络摄像机」分组节点 → 参数表单页：组内全部摄像机，可改、统一保存、不自动重载
                parameters.Add("Cameras", networkCameraGroup.Cameras);
                RegionManager.RequestNavigate(NavigationConstants.Regions.DebugViewRegion,
                    NavigationConstants.Views.NetworkCameraGroupView, parameters);
            }
            else if (payload is INetworkCamera networkCamera)
            {
                // 点某台摄像机叶子节点 → 单实例页：只读参数 + 预览/抓图
                parameters.Add("Device", networkCamera);
                RegionManager.RequestNavigate(NavigationConstants.Regions.DebugViewRegion,
                    NavigationConstants.Views.NetworkCameraDebugView, parameters);
            }
            else if (payload is ILightController lightcontroller)
            {
                parameters.Add("Device", lightcontroller);
                RegionManager.RequestNavigate(NavigationConstants.Regions.DebugViewRegion,
                    NavigationConstants.Views.LightControllerDebugView , parameters);
            }
            else if (payload is IAuxEncoder auxEncoder)
            {
                parameters.Add("Device", auxEncoder);
                RegionManager.RequestNavigate(NavigationConstants.Regions.DebugViewRegion,
                    NavigationConstants.Views.AuxEncoderDebugView, parameters);
            }


        }

        // ── 辅助 ──────────────────────────────────────────────────────────────

        private void UpdateSuperUserState()
            => IsSuperUser = _userService.IsAuthorized(UserLevel.SuperUser);

        private void UpdateGlobalSimulatedState()
        {
            var configs = _hardwareManager.GetAllConfigs().ToList();
            IsGlobalSimulated = configs.Any() && configs.All(c => c.IsSimulated);
        }

        /// <summary>
        /// 将所有树节点的 IsSimulated 与其关联的设备实例同步。
        /// 在全局模式切换后调用，确保 UI 指示与设备状态一致。
        /// </summary>
        private void RefreshTreeNodeSimulationStates()
        {
            foreach (var node in TreeNodes)
                SyncNodeSimulation(node);
        }

        private static void SyncNodeSimulation(DebugTreeNode node)
        {
            if (node.Payload is IHardwareDevice device)
                node.IsSimulated = device.IsSimulated;
            foreach (var child in node.Children)
                SyncNodeSimulation(child);
        }
    }
}
