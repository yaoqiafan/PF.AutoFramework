using PF.Core.Entities.Hardware;
using PF.Core.Interfaces.Device.Mechanisms;
using PF.Core.Interfaces.Routines;
using PF.Core.Models;
using PF.WorkStation.AutoOcr.Routines;
using PF.UI.Infrastructure.PrismBase;
using PF.Workstation.AutoOcr.CostParam;
using PF.WorkStation.AutoOcr.Mechanisms;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace PF.WorkStation.AutoOcr.UI.ViewModels.Mechanisms
{
    /// <summary>
    /// WSDetectionModuleDebugViewModel
    /// </summary>
    public class WSDetectionModuleDebugViewModel : RegionViewModelBase
    {
        private readonly WSDetectionModule? _detectionModule;
        /// <summary>
        /// 获取或设置 DetectionModule
        /// </summary>

        public WSDetectionModule? DetectionModule => _detectionModule;

        private DispatcherTimer _monitorTimer;

        private string _debugMessage = "就绪";
        /// <summary>
        /// 成员
        /// </summary>
        public string DebugMessage
        {
            get => _debugMessage;
            set => SetProperty(ref _debugMessage, value);
        }

        private int _targetLayer;
        /// <summary>
        /// 成员
        /// </summary>
        public int TargetLayer
        {
            get => _targetLayer;
            set => SetProperty(ref _targetLayer, value);
        }

        private string _camRec = "NONE";

        /// <summary>
        /// 获取或设置 CamRec
        /// </summary>
        public string CamRec
        {
            get => _camRec;
            set => SetProperty(ref _camRec, value);
        }


        #region 状态监控属性


        private double _xAxisPosition;
        /// <summary>
        /// 获取或设置 XAxisPosition
        /// </summary>
        public double XAxisPosition { get => _xAxisPosition; set => SetProperty(ref _xAxisPosition, value); }



        private double _yAxisPosition;
        /// <summary>
        /// 获取或设置 YAxisPosition
        /// </summary>
        public double YAxisPosition { get => _yAxisPosition; set => SetProperty(ref _yAxisPosition, value); }

        private double _zAxisPosition;
        /// <summary>
        /// 获取或设置 ZAxisPosition
        /// </summary>
        public double ZAxisPosition { get => _zAxisPosition; set => SetProperty(ref _zAxisPosition, value); }


        private bool _xAxisHasAlarm;
        /// <summary>
        /// 获取或设置 XAxisHasAlarm
        /// </summary>
        public bool XAxisHasAlarm { get => _xAxisHasAlarm; set => SetProperty(ref _xAxisHasAlarm, value); }


        private bool _yAxisHasAlarm;
        /// <summary>
        /// 获取或设置 YAxisHasAlarm
        /// </summary>
        public bool YAxisHasAlarm { get => _yAxisHasAlarm; set => SetProperty(ref _yAxisHasAlarm, value); }


        private bool _zAxisHasAlarm;
        /// <summary>
        /// 获取或设置 ZAxisHasAlarm
        /// </summary>
        public bool ZAxisHasAlarm { get => _zAxisHasAlarm; set => SetProperty(ref _zAxisHasAlarm, value); }

        #endregion 状态监控属性



        #region 点位定义集合表
        /// <summary>
        /// 获取或设置 XAxisOriginalPoints
        /// </summary>

        public ObservableCollection<AxisPoint> XAxisOriginalPoints { get; set; } = new ObservableCollection<AxisPoint>();
        /// <summary>
        /// 获取或设置 YAxisOriginalPoints
        /// </summary>
        public ObservableCollection<AxisPoint> YAxisOriginalPoints { get; set; } = new ObservableCollection<AxisPoint>();
        /// <summary>
        /// 获取或设置 ZAxisOriginalPoints
        /// </summary>

        public ObservableCollection<AxisPoint> ZAxisOriginalPoints { get; set; } = new ObservableCollection<AxisPoint>();

        #endregion 点位定义集合表


        #region Commands 定义
        /// <summary>
        /// InitializeModule 命令
        /// </summary>
        public DelegateCommand InitializeModuleCommand { get; }
        /// <summary>
        /// ResetModule 命令
        /// </summary>
        public DelegateCommand ResetModuleCommand { get; }
        /// <summary>
        /// Stop 命令
        /// </summary>
        public DelegateCommand StopCommand { get; }




        //点位保存
        /// <summary>
        /// SaveXAxisPoints 命令
        /// </summary>
        public DelegateCommand SaveXAxisPointsCommand { get; }
        /// <summary>
        /// SaveYAxisPoints 命令
        /// </summary>
        public DelegateCommand SaveYAxisPointsCommand { get; }
        /// <summary>
        /// SaveZAxisPoints 命令
        /// </summary>
        public DelegateCommand SaveZAxisPointsCommand { get; }

        //工位操作
        /// <summary>
        /// MoveInitial 命令
        /// </summary>
        public DelegateCommand MoveInitialCommand { get; }
        /// <summary>
        /// MoveStation1 命令
        /// </summary>

        public DelegateCommand MoveStation1Command { get; }
        /// <summary>
        /// MoveStation2 命令
        /// </summary>

        public DelegateCommand MoveStation2Command { get; }
        /// <summary>
        /// CamTigger 命令
        /// </summary>


        public DelegateCommand CamTiggerCommand { get; }

        /// <summary>运行示范例程「检测龙门待机位自检」（经例程执行器，期间独占主控）。</summary>
        public DelegateCommand RunStandbyCheckRoutineCommand { get; }

        /// <summary>中止正在运行的例程。</summary>
        public DelegateCommand AbortRoutineCommand { get; }
        #endregion Commands 定义

        private readonly IRoutineRunner? _routineRunner;

        private string _routineStatus = "未运行";
        /// <summary>例程进度提示。</summary>
        public string RoutineStatus
        {
            get => _routineStatus;
            set => SetProperty(ref _routineStatus, value);
        }

        private bool _isRoutineRunning;
        /// <summary>本页发起的例程是否正在运行（控制按钮可用性）。</summary>
        public bool IsRoutineRunning
        {
            get => _isRoutineRunning;
            set
            {
                if (SetProperty(ref _isRoutineRunning, value))
                {
                    RunStandbyCheckRoutineCommand.RaiseCanExecuteChanged();
                    AbortRoutineCommand.RaiseCanExecuteChanged();
                }
            }
        }
        /// <summary>
        /// WSDetectionModuleDebugViewModel 构造函数
        /// </summary>


        public WSDetectionModuleDebugViewModel(IContainerProvider containerProvider)
        {
            // 依赖注入获取模组实例
            _detectionModule = containerProvider.Resolve<IMechanism>(nameof(WSDetectionModule)) as WSDetectionModule;
            // --- 绑定全局生命周期指令 ---
            InitializeModuleCommand = new DelegateCommand(async () => await ExecuteAsync(() => _detectionModule?.InitializeStandaloneAsync()));
            ResetModuleCommand = new DelegateCommand(async () => await ExecuteAsync(() => _detectionModule?.ResetAsync()));
            StopCommand = new DelegateCommand(async () => await ExecuteAsync(() => _detectionModule?.StopAsync()));


            SaveXAxisPointsCommand = new DelegateCommand(SaveXAxisPoints);
            SaveYAxisPointsCommand = new DelegateCommand(SaveYAxisPoints);
            SaveZAxisPointsCommand = new DelegateCommand(SaveZAxisPoints);

            MoveInitialCommand = new DelegateCommand(async () => await ExecuteMechResultAsync(() => _detectionModule?.MoveInitial()));
            MoveStation1Command = new DelegateCommand(async () => await ExecuteMechResultAsync(() => _detectionModule?.MoveToStation1()));
            MoveStation2Command = new DelegateCommand(async () => await ExecuteMechResultAsync(() => _detectionModule?.MoveToStation2()));
            CamTiggerCommand = new DelegateCommand(async () => await CamTiggerAsync());

            _routineRunner = containerProvider.IsRegistered<IRoutineRunner>() ? containerProvider.Resolve<IRoutineRunner>() : null;
            RunStandbyCheckRoutineCommand = new DelegateCommand(async () => await RunStandbyCheckRoutineAsync(),
                () => !IsRoutineRunning && _routineRunner != null && _detectionModule != null);
            AbortRoutineCommand = new DelegateCommand(() => _routineRunner?.AbortCurrent("调试页点击「中止例程」"),
                () => IsRoutineRunning);
            StartMonitor();

            LoadOriginalPoints();
        }





        #region 内部执行逻辑与状态更新


        private async Task ExecuteAsync(Func<Task>? action)
        {
            if (action == null) return;
            try
            {
                DebugMessage = "执行中...";
                await action.Invoke();
                DebugMessage = "执行成功";
            }
            catch (Exception ex)
            {
                DebugMessage = $"执行异常: {ex.Message}";
                MessageService.ShowMessage(ex.Message, "调试面板报错", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }


        private async Task ExecuteMechResultAsync(Func<Task<MechResult>>? action)
        {
            if (action == null) return;
            try
            {
                DebugMessage = "执行中...";
                var result = await action.Invoke();
                if (result.IsSuccess)
                {
                    DebugMessage = "执行成功";
                    MessageService.ShowMessage(DebugMessage, "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    DebugMessage = $"执行失败 [{result.ErrorCode}] {result.ErrorMessage}";
                    MessageService.ShowMessage(DebugMessage, "提示", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            catch (Exception ex)
            {
                DebugMessage = $"执行异常: {ex.Message}";
                MessageService.ShowMessage(ex.Message, "调试面板报错", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }


        private async Task CamTiggerAsync()
        {
            if (_detectionModule == null) return;
            try
            {
                DebugMessage = "触发相机";
                var camResult = await _detectionModule.CameraTigger(false);
                if (camResult.IsSuccess && !string.IsNullOrEmpty(camResult.Data.OcrText))
                {
                    DebugMessage = "相机读取成功";
                    CamRec = camResult.Data.OcrText;
                }
                else
                {
                    DebugMessage = $"相机读取失败: {camResult.ErrorMessage}";
                    CamRec = $"ERROR: {camResult.ErrorMessage}";
                }
            }
            catch (Exception ex)
            {
                DebugMessage = $"执行异常: {ex.Message}";
                MessageService.ShowMessage(ex.Message, "调试面板报错", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }



        /// <summary>
        /// 例程示范：不自己检查整机状态 —— 执行器向主控申请占用时已在状态锁内判断（只允许待机 / 未初始化 / 初始化报警），
        /// 运行期间主控拒绝初始化、启动、复位；停止、急停、开门会中止例程。
        /// </summary>
        private async Task RunStandbyCheckRoutineAsync()
        {
            if (_routineRunner == null || _detectionModule == null) return;
            IsRoutineRunning = true;
            try
            {
                // Progress 在界面线程创建，回调自动切回界面线程
                var progress = new Progress<RoutineProgress>(p =>
                    RoutineStatus = $"[{p.Current}/{p.Total}] {p.Status}");
                var result = await _routineRunner.RunAsync(new DetectionStandbyCheckRoutine(_detectionModule), progress);
                RoutineStatus = result.Outcome switch
                {
                    RoutineOutcome.Succeeded => $"完成（{result.Elapsed.TotalSeconds:0.0} s）",
                    RoutineOutcome.Refused   => $"未启动：{result.Message}",
                    RoutineOutcome.Aborted   => $"已中止：{result.Message}",
                    RoutineOutcome.Canceled  => "已取消",
                    _                        => $"失败：{result.Message}",
                };
                if (result.Outcome is RoutineOutcome.Refused or RoutineOutcome.Failed)
                    MessageService.ShowMessage(RoutineStatus, "例程", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            finally
            {
                IsRoutineRunning = false;
            }
        }

        private void StartMonitor()
        {
            _monitorTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _monitorTimer.Tick += (s, e) =>
            {
                if (_detectionModule == null || !_detectionModule.IsInitialized) return;

                // 刷新轴状态
                if (_detectionModule.ZAxis != null)
                {
                    ZAxisPosition = _detectionModule.ZAxis.CurrentPosition ?? 0;
                    ZAxisHasAlarm = _detectionModule.ZAxis.HasAlarm;
                }
                if (_detectionModule.XAxis != null)
                {
                    XAxisPosition = _detectionModule.XAxis.CurrentPosition ?? 0;
                    XAxisHasAlarm = _detectionModule.XAxis.HasAlarm;
                }
                if (_detectionModule.YAxis != null)
                {
                    YAxisPosition = _detectionModule.YAxis.CurrentPosition ?? 0;
                    YAxisHasAlarm = _detectionModule.YAxis.HasAlarm;
                }

                // 刷新 IO 状态

            };
            _monitorTimer.Start();
        }




        private void LoadOriginalPoints()
        {
            if (_detectionModule == null) return;
            if (_detectionModule.XAxis?.PointTable != null)
            {
                XAxisOriginalPoints.Clear();
                foreach (var pt in _detectionModule.XAxis.PointTable) XAxisOriginalPoints.Add(pt);
            }
            if (_detectionModule.YAxis?.PointTable != null)
            {
                YAxisOriginalPoints.Clear();
                foreach (var pt in _detectionModule.YAxis.PointTable) YAxisOriginalPoints.Add(pt);
            }

            if (_detectionModule.ZAxis?.PointTable != null)
            {
                ZAxisOriginalPoints.Clear();
                foreach (var pt in _detectionModule.ZAxis.PointTable) ZAxisOriginalPoints.Add(pt);
            }
        }




        private void SaveXAxisPoints()
        {
            if (_detectionModule == null) return;
            try
            {
                foreach (var pt in XAxisOriginalPoints) _detectionModule.XAxis.AddOrUpdatePoint(pt);
                _detectionModule.XAxis.SavePointTable();
                MessageService.ShowMessage("X轴点位保存成功！", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"X轴点位保存失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SaveYAxisPoints()
        {
            if (_detectionModule == null) return;
            try
            {
                foreach (var pt in YAxisOriginalPoints) _detectionModule.YAxis.AddOrUpdatePoint(pt);
                _detectionModule.YAxis.SavePointTable();
                MessageService.ShowMessage("Y轴点位保存成功！", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"Y轴点位保存失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SaveZAxisPoints()
        {
            if (_detectionModule == null) return;
            try
            {
                foreach (var pt in ZAxisOriginalPoints) _detectionModule.ZAxis.AddOrUpdatePoint(pt);
                _detectionModule.ZAxis.SavePointTable();
                MessageService.ShowMessage("Z轴点位保存成功！", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageService.ShowMessage($"Z轴点位保存失败: {ex.Message}", "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        #endregion 内部执行逻辑与状态更新

        /// <summary>停止轮询定时器，防止导航离开后 ViewModel 因 Tick 闭包无法被回收。</summary>
        public override void Destroy()
        {
            _monitorTimer?.Stop();
            base.Destroy();
        }
    }
}
