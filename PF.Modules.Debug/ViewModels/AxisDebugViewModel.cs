using PF.Core.Constants;
using PF.Core.Entities.Hardware;
using PF.Core.Entities.Identity;
using PF.Core.Interfaces.Configuration;
using PF.Core.Interfaces.Device.Hardware.Motor.Basic;
using PF.Infrastructure.Hardware;
using PF.Infrastructure.Hardware.Motor.Basic;
using PF.Modules.Debug.Dialogs;
using PF.Modules.Debug.Models;
using PF.UI.Infrastructure.PrismBase;
using Prism.Commands;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace PF.Modules.Debug.ViewModels
{
    /// <summary>轴调试 ViewModel</summary>
    public class AxisDebugViewModel : RegionViewModelBase
    {
        private IAxis _axis;
        private BaseDevice _baseDevice;
        private DispatcherTimer _pollingTimer;
        private CancellationTokenSource _cts;
        private bool _isJogging;
        private readonly IParamService _paramService;

        /// <summary>初始化轴调试 ViewModel</summary>
        public AxisDebugViewModel( IParamService paramService)
        {
            _paramService= paramService;
            // 初始化默认的运动参数
            AbsVelocity = 50.0;
            RelVelocity = 50.0;
            JogVelocity = 10.0;
            RelativeDistance = 10.0;

            InitializeCommands();

            // 定时器初始化：50ms 刷新一次界面
            _pollingTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(50)
            };
            _pollingTimer.Tick += OnPollingTimerTick;
        }

        #region 【Prism 导航生命周期】

        /// <summary>导航守卫：要求轴必须在安全位置才允许进入调试界面。</summary>
        protected override IEnumerable<NavigationGuard> GetNavigationGuards(NavigationContext? context = null)
        {
            var axis = context?.Parameters.ContainsKey("Device") == true
                ? context.Parameters.GetValue<IAxis>("Device")
                : null;
            if (axis == null) yield break;
            var axisDevice = axis as BaseAxisDevice;
            if (axisDevice == null) yield break;
            yield return new NavigationGuard(
                // 读不到位置（如轴已断线）时放行，否则进不了本页去重新连接
                axisDevice.CurrentPosition == null || axisDevice.IsInSafePosition,
                $"轴 [{axisDevice.DeviceName}] 未在安全位置，无法进入调试界面");
        }

        /// <summary>导航进入时加载轴设备数据</summary>
        public override void OnNavigatedTo(NavigationContext navigationContext)
        {
            base.OnNavigatedTo(navigationContext);

            if (navigationContext.Parameters.ContainsKey("Device"))
            {
                _axis = navigationContext.Parameters.GetValue<IAxis>("Device");
                _baseDevice = _axis as BaseDevice;

                if (_baseDevice != null)
                {
                    DeviceName = _baseDevice.DeviceName;
                    DeviceDescription = $"设备类别: {_baseDevice.Category} | 模拟状态: {(_baseDevice.IsSimulated ? "是" : "否")}";
                }
                else
                {
                    DeviceName = "未知轴设备";
                    DeviceDescription = "无法获取底层设备信息";
                }

                if (_axis != null)
                {
                    // 加载该轴的点表数据
                    PointTable = new ObservableCollection<AxisPoint>(_axis.PointTable);
                    _pollingTimer.Start();

                    // 初始化默认的运动参数
                    AbsVelocity = _axis.Param.Vel;
                    RelVelocity = _axis.Param.Vel;
                    JogVelocity = _axis.Param.Vel * DefaultJogRatio;
                    RelativeDistance = 1000.0;

                }
            }
        }

        /// <summary>导航离开时停止轮询</summary>
        public override void OnNavigatedFrom(NavigationContext navigationContext)
        {
            base.OnNavigatedFrom(navigationContext);
            _pollingTimer.Stop();
            _cts?.Cancel();

            StopJogIfActive("离开页面");
        }

        /// <summary>
        /// 点动兜底停轴。点动只在按钮松开时停；按住期间按钮丢了鼠标捕获（报警弹窗、切换窗口、触摸屏抬手丢事件）
        /// 或页面被移走（空闲降权、运行中自动退出调试页——外层区域换页时内层页面收不到 OnNavigatedFrom），
        /// 松开事件不会再到达按钮，轴会一直走到限位。由按钮 LostMouseCapture、视图 Unloaded、离开导航三处调用。
        /// </summary>
        public void StopJogIfActive(string reason)
        {
            if (!_isJogging || _axis == null) return;
            _isJogging = false;
            var axis = _axis;
            LogService?.Warn($"[轴调试] {reason}时点动仍在进行，已自动停止轴 [{DeviceName}]", LogCategories.Hardware);
            _ = Task.Run(async () =>
            {
                try { await axis.StopAsync(); }
                catch (Exception ex) { LogService?.Error($"[轴调试] 自动停止点动失败：{ex.Message}", LogCategories.Hardware, ex); }
            });
        }

        #endregion

        /// <summary>点动默认速度占运行速度的比例</summary>
        private const double DefaultJogRatio = 0.6;

        #region 【设备信息与状态属性】

        private string _deviceName = "未选中轴";
        /// <summary>获取或设置设备名称</summary>
        public string DeviceName { get => _deviceName; set => SetProperty(ref _deviceName, value); }

        private string _deviceDescription = "等待设备接入...";
        /// <summary>获取或设置设备描述</summary>
        public string DeviceDescription { get => _deviceDescription; set => SetProperty(ref _deviceDescription, value); }

        private double _currentPosition;
        /// <summary>获取或设置当前位置</summary>
        /// <remarks>
        /// 必须是 double：「示教」把它直接写进点位。此前是 int，小数部分被截掉，
        /// 以毫米为单位的项目示教 12.7 存成 12，差 0.7mm。
        /// </remarks>
        public double CurrentPosition { get => _currentPosition; set => SetProperty(ref _currentPosition, value); }

        private bool _isMoving;
        /// <summary>获取或设置是否运动中</summary>
        public bool IsMoving { get => _isMoving; set => SetProperty(ref _isMoving, value); }

        private bool _isEnabled;
        /// <summary>获取或设置是否使能</summary>
        public bool IsEnabled { get => _isEnabled; set => SetProperty(ref _isEnabled, value); }

        private bool _isPositiveLimit;
        /// <summary>获取或设置正限位状态</summary>
        public bool IsPositiveLimit { get => _isPositiveLimit; set => SetProperty(ref _isPositiveLimit, value); }

        private bool _isNegativeLimit;
        /// <summary>获取或设置负限位状态</summary>
        public bool IsNegativeLimit { get => _isNegativeLimit; set => SetProperty(ref _isNegativeLimit, value); }

        private bool _isConnected;
        /// <summary>获取或设置是否已连接</summary>
        public bool IsConnected { get => _isConnected; set => SetProperty(ref _isConnected, value); }

        private bool _isAlarm;
        /// <summary>获取或设置是否报警</summary>
        public bool IsAlarm { get => _isAlarm; set => SetProperty(ref _isAlarm, value); }

        private bool _isORG;

        /// <summary>获取或设置是否在原点</summary>
        public bool IsORG { get => _isORG; set => SetProperty(ref _isORG, value); }

        private bool _isHoming;

        /// <summary>获取或设置是否正在回原点</summary>
        public bool IsHoming { get => _isHoming; set => SetProperty(ref _isHoming, value); }


        #endregion

        #region 【运动输入参数属性】

        private double _targetPosition;
        /// <summary>获取或设置目标位置</summary>
        public double TargetPosition { get => _targetPosition; set => SetProperty(ref _targetPosition, value); }

        private double _absVelocity;
        /// <summary>获取或设置绝对运动速度</summary>
        public double AbsVelocity { get => _absVelocity; set => SetProperty(ref _absVelocity, value); }

        private double _relativeDistance;
        /// <summary>获取或设置相对运动距离</summary>
        public double RelativeDistance { get => _relativeDistance; set => SetProperty(ref _relativeDistance, value); }

        private double _relVelocity;
        /// <summary>获取或设置相对运动速度</summary>
        public double RelVelocity { get => _relVelocity; set => SetProperty(ref _relVelocity, value); }

        private double _jogVelocity;
        /// <summary>获取或设置点动速度</summary>
        public double JogVelocity { get => _jogVelocity; set => SetProperty(ref _jogVelocity, value); }

        #endregion

        #region 【点表管理属性】

        private ObservableCollection<AxisPoint> _pointTable = new ObservableCollection<AxisPoint>();
        /// <summary>获取或设置点位表</summary>
        public ObservableCollection<AxisPoint> PointTable
        {
            get => _pointTable;
            set => SetProperty(ref _pointTable, value);
        }

        private AxisPoint _selectedPoint;
        /// <summary>获取或设置选中的点位</summary>
        public AxisPoint SelectedPoint
        {
            get => _selectedPoint;
            set => SetProperty(ref _selectedPoint, value);
        }

        #endregion

        #region 【控制命令定义】

        // 基础控制命令
        /// <summary>显示轴参数对话框</summary>
        public DelegateCommand ShowAxisParamDialog { get; private set; }

        /// <summary>连接命令</summary>
        public DelegateCommand ConnectCommand { get; private set; }
        /// <summary>断开连接命令</summary>
        public DelegateCommand DisconnectCommand { get; private set; }
        /// <summary>使能命令</summary>
        public DelegateCommand EnableCommand { get; private set; }
        /// <summary>去使能命令</summary>
        public DelegateCommand DisableCommand { get; private set; }
        /// <summary>回原点命令</summary>
        public DelegateCommand HomeCommand { get; private set; }
        /// <summary>停止命令</summary>
        public DelegateCommand StopCommand { get; private set; }
        /// <summary>复位命令</summary>
        public DelegateCommand ResetCommand { get; private set; }
        /// <summary>绝对运动命令</summary>
        public DelegateCommand MoveAbsoluteCommand { get; private set; }
        /// <summary>相对运动命令</summary>
        public DelegateCommand MoveRelativeCommand { get; private set; }
        /// <summary>正向点动命令</summary>
        public DelegateCommand JogPositiveCommand { get; private set; }
        /// <summary>反向点动命令</summary>
        public DelegateCommand JogNegativeCommand { get; private set; }
        /// <summary>轴停止命令</summary>
        public DelegateCommand AxisStop { get; private set; }
        /// <summary>点动按钮失去鼠标捕获时的兜底停轴命令（仅在点动中才停）</summary>
        public DelegateCommand JogCaptureLostCommand { get; private set; }
        /// <summary>模拟硬件报警命令</summary>
        public DelegateCommand SimulateAlarmCommand { get; private set; }

        // 点表控制命令
        /// <summary>添加点位命令</summary>
        public DelegateCommand AddPointCommand { get; private set; }
        /// <summary>删除点位命令</summary>
        public DelegateCommand DeletePointCommand { get; private set; }
        /// <summary>保存点位命令</summary>
        public DelegateCommand SavePointsCommand { get; private set; }
        /// <summary>走到点位命令</summary>
        public DelegateCommand GoToPointCommand { get; private set; }

        private void InitializeCommands()
        {
            // ===== 基础硬件命令 =====
            ShowAxisParamDialog = new DelegateCommand(() =>
            {
                // 保存成功后参数立即替换到运行中的轴上（速度、软限位、回零参数），工站下一次运动就用新值
                if (_axis == null || !Allowed("修改轴参数")) return;
                var param = new DialogParameters { { "Data", _axis.Param } };
                DialogService.ShowDialog(nameof(AxisParamDialog), param, ValueChangeCallBack);
            });


            // 运动 / 使能 / 连接类命令统一过机台状态守卫：运行中这根轴归工站线程控制。
            // 停止类命令（StopCommand / AxisStop）不过守卫，任何时候都必须能停。
            ConnectCommand = new DelegateCommand(async () => { if (_baseDevice != null && Allowed("连接轴")) await _baseDevice.ConnectAsync(CancellationToken.None); });
            DisconnectCommand = new DelegateCommand(async () => { if (_baseDevice != null && Allowed("断开轴")) await _baseDevice.DisconnectAsync(); });
            EnableCommand = new DelegateCommand(async () => { if (_axis != null && Allowed("使能轴")) await _axis.EnableAsync(); });
            DisableCommand = new DelegateCommand(async () => { if (_axis != null && Allowed("去使能轴")) await _axis.DisableAsync(); });
            HomeCommand = new DelegateCommand(async () => { if (_axis != null && Allowed("回原点")) ShowIfRejected(await _axis.HomeAsync(CancellationToken.None)); });
            StopCommand = new DelegateCommand(async () =>
            {
                _cts?.Cancel();
                _isJogging = false;
                if (_axis != null) await _axis.StopAsync();
            });
            ResetCommand = new DelegateCommand(async () => { if (_baseDevice != null && Allowed("复位轴")) await _baseDevice.ResetAsync(CancellationToken.None); });

            MoveAbsoluteCommand = new DelegateCommand(async () =>
            {
                if (_axis == null || !Allowed("运动轴")) return;
                RefreshCancellationToken();
                ShowIfRejected(await _axis.MoveAbsoluteAsync(TargetPosition, AbsVelocity, DebugRate(_axis.Param?.Acc, AbsVelocity), DebugRate(_axis.Param?.Dec, AbsVelocity), 0.08, _cts.Token));
            });

            MoveRelativeCommand = new DelegateCommand(async () =>
            {
                if (_axis == null || !Allowed("运动轴")) return;
                RefreshCancellationToken();
                ShowIfRejected(await _axis.MoveRelativeAsync(RelativeDistance, RelVelocity, DebugRate(_axis.Param?.Acc, RelVelocity), DebugRate(_axis.Param?.Dec, RelVelocity), 0.08, _cts.Token));
            });

            JogPositiveCommand = new DelegateCommand(async () => await StartJogAsync(true));
            JogNegativeCommand = new DelegateCommand(async () => await StartJogAsync(false));
            AxisStop = new DelegateCommand(async () =>
            {
                _isJogging = false;
                if (_axis != null) await _axis.StopAsync();
            });
            JogCaptureLostCommand = new DelegateCommand(() => StopJogIfActive("点动按钮失去鼠标捕获"));
            SimulateAlarmCommand = new DelegateCommand(() =>
            {
                _baseDevice?.SimulateAlarm(AlarmCodes.Hardware.ServoError, "调试页面手动模拟伺服报警");
            });
            // ===== 点表管理命令 =====
            AddPointCommand = new DelegateCommand(() =>
            {
                if (_axis == null) return;
                if (SelectedPoint != null)
                {
                    SelectedPoint.TargetPosition = CurrentPosition;
                    _axis.AddOrUpdatePoint(SelectedPoint);
                }
            });

            DeletePointCommand = new DelegateCommand(() =>
            {
                if (_axis == null || SelectedPoint == null) return;
                var name = SelectedPoint.Name;
                PointTable.Remove(SelectedPoint);
                _axis.DeletePoint(name);
                SelectedPoint = null;
            });

            SavePointsCommand = new DelegateCommand(() =>
            {
                if (_axis == null) return;
                foreach (var p in PointTable) _axis.AddOrUpdatePoint(p);
                _axis.SavePointTable();
            });

            GoToPointCommand = new DelegateCommand(async () =>
            {
                if (_axis == null || SelectedPoint == null || !Allowed("运动轴")) return;
                RefreshCancellationToken();
                ShowIfRejected(await _axis.MoveToPointAsync(SelectedPoint.Name, _cts.Token));
            });
        }

        /// <summary>先保存，保存成功才让新参数在轴上生效：避免界面报失败、轴却已经在用新参数。</summary>
        private async void ValueChangeCallBack(IDialogResult result)
        {
            if (result.Result != ButtonResult.Yes) return;
            var axis = _axis;
            try
            {
                var paramItem = result.Parameters.GetValue<AxisParam>("CallBackParamItem");
                if (axis == null || paramItem == null) return;

                var config = await _paramService.GetParamAsync<HardwareConfig>(axis.DeviceId);
                string error = null;
                if (config == null) error = $"不存在的设备：{axis.DeviceId}";
                else if (!config.ConnectionParameters.ContainsKey("AxisParam")) error = "设备配置里没有找到 AxisParam 节点";
                else
                {
                    config.ConnectionParameters["AxisParam"] = JsonSerializer.Serialize(paramItem);
                    // 写库失败时返回 false 而不是抛异常
                    if (!await _paramService.SetParamAsync<HardwareConfig>(config.DeviceId, config)) error = "写入参数库失败，详见日志";
                }

                if (error == null) axis.Param = paramItem;
                else ShowSaveFailed(error);
            }
            catch (Exception ex)
            {
                LogService?.Error($"[轴调试] 保存轴参数失败：{ex.Message}", LogCategories.Hardware, ex);
                ShowSaveFailed(ex.Message);
            }
        }

        private void ShowSaveFailed(string reason)
            => MessageService.ShowMessage($"轴参数保存失败，仍使用原来的参数：\n{reason}", "保存失败", MessageBoxButton.OK, MessageBoxImage.Error);

        private bool Allowed(string action) => DebugOperationGuard.EnsureHardwareOperationAllowed(MessageService, action);

        /// <summary>
        /// 按下点动按钮开始连续运动，松开（AxisStop）停止。
        /// 记下点动状态，供离开页面时兜底停轴：点动是"按住才走"的语义，人已经不在这个页面上，轴不能继续走。
        /// </summary>
        private async Task StartJogAsync(bool positive)
        {
            if (_axis == null || !DebugOperationGuard.EnsureJogAllowed(MessageService, "点动轴")) return;
            _isJogging = true;
            if (await _axis.JogAsync(JogVelocity, positive, DebugRate(_axis.Param?.Acc, JogVelocity), DebugRate(_axis.Param?.Dec, JogVelocity))) return;
            _isJogging = false;
            ShowIfRejected(false);
        }

        /// <summary>
        /// 调试运动用的加（减）速度：优先用轴参数。没填，或小到 1 秒内加不到（停不下）本次速度时，用速度的 5 倍——
        /// 点动松手后要能很快停住，不能受填错的减速度影响。
        /// </summary>
        private static double DebugRate(double? configured, double velocity)
            => configured is { } rate && rate >= velocity && double.IsFinite(rate) && rate > 0 ? rate : velocity * 5;

        /// <summary>指令被拒绝（参数无效、超出软限位、板卡返回失败）时提示；此前只写日志，看起来像按钮没反应。</summary>
        private void ShowIfRejected(bool accepted)
        {
            if (accepted) return;
            MessageService.ShowMessage($"轴 [{DeviceName}] 没有执行本次运动。\n请检查速度、加减速、软限位和轴状态，具体原因见硬件日志。",
                "运动未执行", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        private void RefreshCancellationToken()
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
        }

        #endregion

        #region 【定时器轮询更新】

        private void OnPollingTimerTick(object sender, EventArgs e)
        {
            if (_axis == null) return;
            var axisio = _axis.AxisIOStatus;
            IsConnected = _axis.IsConnected;
            CurrentPosition = _axis.CurrentPosition ?? 0;
            IsMoving = axisio?.Moving ?? false;
            IsEnabled = axisio?.SVO ?? false;
            IsPositiveLimit = axisio?.PEL ?? false;
            IsNegativeLimit = axisio?.MEL ?? false;
            IsORG = axisio?.ORG ?? false;
            IsHoming = axisio?.Homing ?? false;
            IsAlarm = axisio?.ALM ?? false;
        }

        #endregion
    }
}