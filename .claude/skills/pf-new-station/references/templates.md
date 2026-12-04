# 代码骨架

占位符：`Xxx` = 英文类名，`工位3上下料` 等 = 中文枚举名。命名空间按项目调整（Demo：`PF.WorkStation.AutoOcr.*`）。

## 1. 模组

```csharp
using PF.Core.Attributes;
using PF.Core.Interfaces.Configuration;
using PF.Core.Interfaces.Device.Hardware;
using PF.Core.Interfaces.Device.Hardware.IO.Basic;
using PF.Core.Interfaces.Device.Hardware.Motor.Basic;
using PF.Core.Interfaces.Logging;
using PF.Core.Models;
using PF.Infrastructure.Mechanisms;

[MechanismUI("工位3上下料模组", nameof(XxxModuleDebugView), 10)]   // viewName 与导航 key 一致
public class XxxModule : BaseMechanism
{
    public enum ZAxisPoint { 待机位 = 0, 取料位 = 1 }

    private IAxis? _zAxis;
    private IIOController? _io;
    public IAxis? ZAxis => _zAxis;

    public XxxModule(IHardwareManagerService hw, IParamService param, ILogService logger)
        : base(E_Mechanisms.工位3上下料模组.ToString(), hw, param, logger) { }   // 构造函数里不解析设备

    public override bool IsInSafePosition => IsAxisAtPoint(_zAxis, nameof(ZAxisPoint.待机位));

    protected override async Task<bool> InternalInitializeAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        _zAxis = HardwareManagerService.GetDevice(E_AxisName.工位3Z轴.ToString()) as IAxis;
        if (_zAxis == null) { _logger.Error($"[{MechanismName}] 未找到轴 {E_AxisName.工位3Z轴}"); return false; }
        _io = HardwareManagerService.GetDevice("IO_Collectorll") as IIOController;
        if (_io == null) { _logger.Error($"[{MechanismName}] 未找到 IO 设备"); return false; }

        RegisterHardwareDevice(_zAxis as IHardwareDevice);
        RegisterHardwareDevice(_io as IHardwareDevice);
        EnsurePointsExist<ZAxisPoint>(_zAxis);

        if (!await _zAxis.ConnectAsync(token)) { _logger.Error($"[{MechanismName}] Z轴连接失败"); return false; }
        if (!await _zAxis.EnableAsync(token)) { _logger.Error($"[{MechanismName}] Z轴使能失败"); return false; }
        return true;
    }

    protected override async Task InternalStopAsync()
    {
        if (_zAxis != null) await _zAxis.StopAsync();
    }

    public async Task<MechResult> MoveZToPickAsync(CancellationToken token = default)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            CheckReady();
            if (!await MoveToPointAndWaitAsync(_zAxis, nameof(ZAxisPoint.取料位), token: token))
                return MechResult.Fail(AlarmCodesExtensions.WS3Feeding.ZMoveFailed, "Z轴移动到取料位失败");
            return MechResult.Success();
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            _logger.Error($"[{MechanismName}] {ex.Message}");
            return MechResult.Fail(AlarmCodesExtensions.WS3Feeding.ZMoveFailed, ex.Message);
        }
    }
}
```

## 2. 报警码

```csharp
public static class WS3Feeding
{
    /// <summary>Z轴移动到取料位失败</summary>
    [AlarmInfo("流程异常/运动", "工位3上下料-Z轴移动到取料位失败", "WS3 feeding: Z move to pick failed", AlarmSeverity.Error,
        "1. 检查Z轴伺服是否报警;\n2. 检查取料位点位是否示教;\n3. 复位后重试;",
        /* 数字码，与现有不重复 */ 50xxx, "WS3 feeding: Z move to pick failed")]
    public const string ZMoveFailed = "PROC_WS3F_MOT_001";
}
```
参数含义与可选的图片路径、`ClearLevel` 命名参数照报警码文件里已有条目（Demo：`AlarmCodesExtensions.cs`；业务项目：`CostParam\AlarmDefinitions.cs`）；数字码先 Grep 确认未占用。

## 3. 工站

```csharp
using PF.Core.Attributes;
using PF.Core.Constants;
using PF.Core.Interfaces.Device.Mechanisms;
using PF.Core.Interfaces.Logging;
using PF.Core.Interfaces.Sync;
using PF.Infrastructure.Mechanisms;
using PF.Infrastructure.Station.Basic;

public enum XxxStep
{
    等待启动 = 0,
    Z轴到取料位 = 10,
    完成 = 90,

    // 异常步序 ≥ 100000
    Z轴到取料位异常 = 100001,
}

[StationUI("工位3上下料工站", nameof(XxxStationDebugView), order: 10)]
public class XxxStation : StationBase<StationMemoryBaseParam, XxxStep>
{
    private readonly XxxModule? _module;
    private readonly IStationSyncService _sync;

    public XxxStation(IContainerProvider provider, IStationSyncService sync, ILogService logger)
        : base(nameof(E_WorkStation.工位3上下料工站), logger, XxxStep.等待启动)
    {
        _module = provider.Resolve<IMechanism>(nameof(XxxModule)) as XxxModule;   // 模组是单例，构造里解析可以
        _sync = sync;
        WireMechanismAlarms();
    }

    protected override IEnumerable<BaseMechanism> GetMechanisms()
    {
        if (_module != null) yield return _module;
    }

    protected override async Task OnInitializeAsync(CancellationToken token)
    {
        if (_module == null) throw new InvalidOperationException("未解析到 XxxModule");
        if (!await _module.WaitHomeDoneAsync(_module.ZAxis!, token: token))
            throw new InvalidOperationException("Z轴回零失败");          // 只 throw，不 Fire / RaiseAlarm
        // 回零后若要去待机位：调模组方法，失败同样 throw new InvalidOperationException(r.ErrorMessage)
        _module.ResumeHealthMonitoring();

        var restore = (XxxStep)MemoryParam!.PersistedStep;
        if (!Enum.IsDefined(restore) || (int)restore >= 100000) restore = XxxStep.等待启动;
        _currentStep = _resumeStep = restore;
        _sync.ResetScope(StationName);
    }

    protected override async Task OnResetAsync(CancellationToken token)
    {
        if (_module != null) await _module.ResetAsync(token);
        if (CameFromInitAlarm) _sync.ResetScope(StationName);              // 运行期报警保留信号，便于续跑
    }

    protected override async Task OnPhysicalStopAsync()
    {
        if (_module != null) await _module.StopAsync();                    // 不碰门锁
    }

    protected override async Task ProcessNormalLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            token.ThrowIfCancellationRequested();
            switch (_currentStep)
            {
                case XxxStep.等待启动:
                    CurrentStepDescription = "等待启动信号...";
                    await _sync.WaitAsync(nameof(WorkstationSignals.工位3启动按钮按下), token,
                        scope: nameof(E_WorkStation.工位3上下料工站));      // 带 scope 的信号直接调 _sync
                    _currentStep = XxxStep.Z轴到取料位;
                    break;

                case XxxStep.Z轴到取料位:
                    CurrentStepDescription = "Z轴到取料位...";
                    var r = await _module!.MoveZToPickAsync(token);
                    if (!r.IsSuccess) { RouteToError(XxxStep.Z轴到取料位异常, XxxStep.Z轴到取料位, r.ErrorCode); break; }
                    _currentStep = XxxStep.完成;
                    break;

                case XxxStep.完成:
                    MemoryParam!.PersistedStep = (int)XxxStep.等待启动;
                    FlushMemory();
                    _currentStep = XxxStep.等待启动;
                    break;

                case XxxStep.Z轴到取料位异常:
                    RaiseAlarm(_cachedErrorCode ?? AlarmCodesExtensions.WS3Feeding.ZMoveFailed, $"异常步序: {_currentStep}");
                    _cachedErrorCode = null;
                    _currentStep = _resumeStep;
                    break;

                default:
                    RaiseAlarm(AlarmCodes.System.UndefinedStep, $"未定义步序: {_currentStep}");
                    _currentStep = XxxStep.等待启动;
                    break;
            }
        }
    }

    protected override Task ProcessDryRunLoopAsync(CancellationToken token)
        => Task.Delay(Timeout.Infinite, token);                            // 暂不支持空跑：等待取消，不能 return
}
```

需要专用记忆参数时：`public class XxxMemory : StationMemoryBaseParam { … }`，工站改为 `StationBase<XxxMemory, XxxStep>`。

## 4. 主控（同步信号）

```csharp
// 枚举 WorkstationSignals 中追加信号；主控构造函数里：
_sync.Register(nameof(WorkstationSignals.工位3启动按钮按下), scope: E_WorkStation.工位3上下料工站.ToString());

// 复位协调信号放共用 scope，并在 OnAfterResetSuccess 里 _sync.ResetScope("复位");
```
新主控：继承 `BaseMasterController`，构造函数 `base(logger, hardwareEventBus, subStations, alarmService, hardwareInputMonitor, hardwareManager)`——**后两个参数必须传**，否则门锁从不上锁。

## 5. App 注册

```csharp
// RegisterMechanismsAndStations
container.RegisterMany([typeof(XxxModule), typeof(IMechanism)], typeof(XxxModule),
    reuse: DryIoc.Reuse.Singleton, serviceKey: nameof(XxxModule));
container.RegisterMany([typeof(XxxStation), typeof(IStation)], typeof(XxxStation),
    reuse: DryIoc.Reuse.Singleton, serviceKey: nameof(XxxStation));

// InitializeMechanismsAsync 名单
names.Add(nameof(XxxModule));
```
构造参数含 string 等容器解析不了的参数时改用 `RegisterDelegate` 构造实例，再 `container.RegisterMapping(typeof(IMechanism), typeof(Xxx), registeredServiceKey: nameof(Xxx), serviceKey: nameof(Xxx))`，否则调试页按 `IMechanism` 枚举不到它。

## 6. UI 模块

```csharp
containerRegistry.RegisterForNavigation<XxxModuleDebugView, XxxModuleDebugViewModel>(nameof(XxxModuleDebugView));
containerRegistry.RegisterForNavigation<XxxStationDebugView, XxxStationDebugViewModel>(nameof(XxxStationDebugView));
```

模组调试 VM（继承 `RegionViewModelBase`）：
```csharp
_module = containerProvider.Resolve<IMechanism>(nameof(XxxModule)) as XxxModule;
// ExecuteAsync 是 VM 内自写的"执行 + 异常提示"包装（照现有模组调试 VM），不是基类方法
InitializeModuleCommand = new DelegateCommand(async () => await ExecuteAsync(() => _module?.InitializeStandaloneAsync()));
public override void Destroy() { _monitorTimer?.Stop(); base.Destroy(); }
```
工站调试 VM：`containerProvider.Resolve<XxxStation>(nameof(XxxStation))`，按钮调 `ExecuteInitializeAsync` / `StartAsync` / `Pause` / `ResumeAsync` / `StopAsync` / `ExecuteResetAsync`（框架 Demo 参照 `WSDetectionStationDebugViewModel`，业务项目参照模板生成的 `<项目>DetectionStationDebugViewModel`）。
