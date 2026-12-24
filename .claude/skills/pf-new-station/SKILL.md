---
name: pf-new-station
description: PF.AutoFramework 新建或大改工站 / 模组 / 主控的开发流程。凡是新增 BaseMechanism 模组、StationBase 工站、BaseMasterController 主控，给工站加步序 / 同步信号 / 调试页，或把它们注册进 App（RegisterMechanismsAndStations / InitializeMechanismsAsync）和 UI 模块时先加载。
argument-hint: "[工站/模组名与职责，如：新增工位3上下料工站，含 Z 轴 + 2 个气缸]"
---

# PF 新建工站 / 模组 / 主控

> 源文件只在框架仓库 `.claude/skills/pf-new-station/` 维护；业务项目里的这份由 NuGet 包 `PF.AutoFramework.AgentSkills` 在编译时同步，**不要在业务项目里修改**（下次编译会被覆盖），要改请提交到框架仓库。
>
> **路径约定**：下文同时给出"框架仓库（Demo）"与"业务项目（VS 扩展模板生成，`<项目>` 为项目名）"两种位置。业务项目里没有框架源码，框架类型来自 NuGet 包；需要看 Demo 写法时以本文骨架为准。

## 0. 先问清楚（缺哪项问用户，不要自己编）
1. 工站名 / 模组名（中文枚举名，进 `E_WorkStation` / `E_Mechanisms`），归属工位
2. 每个模组用到的设备：**DeviceId 必须与硬件配置一致**（轴、IO、相机…），轴的关键点位
3. 与哪些工站交互：要等的信号、要发的信号（名称、谁 Release、谁 Wait、scope）
4. 报警点：每个失败分支对应的报警码（新码按 `PROC_{站}_{类别}_{NNN}`）
5. 空跑模式要不要支持；断电续跑要不要支持（决定记忆参数和 `FlushMemory` 位置）

业务项目里可让用户先用 VS 扩展出骨架：右键工站业务项目「PF: 新建机构(Mechanism)…」/「PF: 新建工站(Station)…」（同时生成调试页，文件顶部注释列出剩余注册步骤），再按本文改。新报警码按 `pf-add-alarm`，新设备按 `pf-new-device`，写完按 `pf-review` 自查。

## 1. 文件清单

| # | 内容 | 框架仓库（Demo） | 业务项目 |
|---|---|---|---|
| 1 | 枚举：`E_Mechanisms` / `E_WorkStation` / 设备名枚举 | `PF.WorkStation.AutoOcr\CostParam\EnumParams.cs` | `PF.WorkStation.<项目>\CostParam\EnumParams.cs`、`E_WorkStation.cs`、`E_IOName.cs` |
| 2 | 报警码 `[AlarmInfo]` 常量（自动扫描，无需注册） | `...\CostParam\AlarmCodesExtensions.cs` | `...\CostParam\AlarmDefinitions.cs` |
| 3 | 模组 `XxxModule : BaseMechanism` + `[MechanismUI]` | `...\Mechanisms\` | `PF.WorkStation.<项目>\Mechanisms\` |
| 4 | 步序枚举 + 工站 `XxxStation : StationBase<TMemory, TStep>` + `[StationUI]` | `...\Stations\` | `PF.WorkStation.<项目>\Stations\` |
| 5 | 同步信号枚举 + 主控构造函数 `Register` + `OnAfterResetSuccess` | `...\Stations\AutoOCRMachineController.cs`（信号枚举在同文件） | `...\Stations\<项目>MachineController.cs`、`WorkStationSignals.cs` |
| 6 | DI 注册 + 模组初始化名单 | `PF.Application.Shell\App.xaml.cs` | `PF.Application.Shell\App.xaml.cs`（同名方法 `RegisterMechanismsAndStations` / `InitializeMechanismsAsync`） |
| 7 | 调试页 View + ViewModel + `RegisterForNavigation` | `PF.WorkStation.AutoOcr.UI\…`、`UIModule.cs` | `PF.WorkStation.<项目>.UI\Views|ViewModels\Mechanisms|WorkStations\`、`UIModule.cs` |

代码骨架见 [references/templates.md](references/templates.md)，照着填，不要从 Demo 整段复制（见第 3 节"不要照抄"）。

## 2. 红线

**模组（BaseMechanism）**
1. 构造函数签名 `(…, IHardwareManagerService, IParamService, ILogService)` 传给 `base(name, …)`；**构造函数里禁止 `GetDevice`**，一律在 `InternalInitializeAsync` 里解析，解析不到 `_logger.Error` 后 `return false`。
2. 每个设备 `RegisterHardwareDevice(device)`（报警聚合 + 批量复位）；有轴就 `EnsurePointsExist<TPointEnum>(axis)`，有模拟量就 `await EnsureAnalogChannelsAsync<TIn,TOut>(dev)`。
   模组离不开的**非硬件资源**（外部视觉进程、服务、通讯链路等实现了 `IMonitoredResource` 的对象）用 `RegisterResource(resource)`：报警同样冒泡到工站、复位时一并恢复、初始化期间同样被抑制。同一资源不要再在 `IMonitoredResourceRegistry` 全局登记（会报两条）。恢复慢的资源（复位要等几分钟）须在主控重写 `ResetTimeout` / `InitializeTimeout` 留出余量，否则复位、初始化会报超时。
   典型例子是 VisionMaster 方案实例（包 `PF.Vision.VisionMaster`）：`_vision = manager.Get("方案名"); RegisterResource(_vision); if (!await _vision.EnsureStartedAsync(token)) return false;`（`IVisionMasterManager` 构造注入；框架 Demo 的 `WSDetectionModule` 有示例）。执行结果看 `FailureKind`：`AlgorithmFailed` 由工站自己处理（不报警），取图失败、超时已经报警。
3. 对外动作方法返回 `MechResult` / `MechResult<T>`，入口 `token.ThrowIfCancellationRequested(); CheckReady();`；`catch (OperationCanceledException) { throw; }` 必须在通用 catch 之前，不能把取消吞成失败。
4. 轴运动用基类 `MoveToPointAndWaitAsync` / `MoveMultiAxesToPointsAsync` / `WaitHomeDoneAsync`（自带到位校验与暂停感知），不要自己写轮询。
5. `InternalStopAsync` 停所有运动；有 AO 的显式 `await 模拟量设备.ApplySafeOutputsAsync()`（`IAnalogIOController`，框架不自动写安全值）。
6. 重写 `IsInSafePosition`（主控/防撞判断依赖它）。
- 模组之间**不为了协同动作互相引用**（如上料模组直接调拉料模组的运动方法）：跨模组的动作放在工站里编排，或写成生产之外的**例程**。只读数据、调用数据模组 / SECS 模组这类服务型模组不在此限。现有代码不强制改。
- **例程**（标定走点、样本采集、换型、维护动作等生产之外的跨模组流程）：继承 `PF.Infrastructure.Routines.MachineRoutine`，构造函数传入用到的模组，重写 `Name`、`ExecuteAsync(context, token)`（每步把 token 传下去，`context.ReportStatus / ReportProgress` 报进度，取消异常不要吞）、`OnAbortAsync()`（停掉用到的模组：`StopAsync()`）；确定不动轴才把 `RequiresDoorLock` 重写为 false。
  调试页注入 `PF.Core.Interfaces.Routines.IRoutineRunner`，`await runner.RunAsync(new XxxRoutine(...), new Progress<RoutineProgress>(...))`，按 `result.Outcome` 提示；**不要自己检查整机状态**，执行器向主控申请占用时已在状态锁内判断，运行期间主控拒绝初始化 / 启动 / 复位，停止 / 暂停 / 急停 / 开门会中止例程。两工位镜像模组没有公共接口时，把要用的动作包成委托传进同一个例程类。框架 Demo 示例：`PF.WorkStation.AutoOcr\Routines\DetectionStandbyCheckRoutine.cs` 与检测模组调试页的「检测龙门待机位自检」。例程运行观察不用自己做：侧边栏「系统调试 → 资源与例程」（超级用户）显示当前例程、进度、门锁、最近 50 条执行记录并可中止；该页左列和「设备模组调试」页顶部状态栏还会列出模组 `RegisterHardwareDevice` / `RegisterResource` 注册的设备与资源。

**工站（StationBase）**
7. **重写钩子 `OnInitializeAsync` / `OnResetAsync`，不要重写 `ExecuteInitializeAsync` / `ExecuteResetAsync`，钩子里不调 `Fire` / `RaiseAlarm` / `TriggerAlarm`**。失败直接 `throw`（基类按 `StationInitFailed` / `StationResetFailed` 带异常消息上报，具体原因写进消息）。在钩子里调 `RaiseAlarm` 会先把状态打进报警、基类再兜底时报警快照留在槽里，下一次无关报警会带出错误的码。
8. 回零完成后调 `模组.ResumeHealthMonitoring()`；重写 `GetMechanisms()` 返回本站全部模组（类型是 `IEnumerable<BaseMechanism>`），并在构造函数末尾调 `WireMechanismAlarms()`。
9. **两个循环都必须"不返回"**：`while (!token.IsCancellationRequested)` 驱动；不支持的模式写 `await Task.Delay(Timeout.Infinite, token);`，**不要 `return`、不要 `throw new NotImplementedException()`**（启动即报"业务循环意外结束"/业务异常）。
10. 循环内所有等待都带 `token`（`WaitAsync` / `WaitIOAsync` / `WaitConditionAsync` / 模组方法），`catch (OperationCanceledException) { throw; }`。
11. 失败走"路由到异常步序"：`RouteToError(异常步, 恢复步, 报警码)` → 下一拍在异常步里 `RaiseAlarm(code, msg); _currentStep = _resumeStep; break;`。异常步序值 ≥ 100000，`default` 分支兜底 `AlarmCodes.System.UndefinedStep`。
12. 断点续跑：关键节点写 `MemoryParam.PersistedStep = (int)步; FlushMemory();`；`OnInitializeAsync` 末尾决定恢复步（异常步一律回起始步）。
13. `StationName` 全机唯一（记忆参数文件名、同步 scope、日志前缀都用它），取 `nameof(E_WorkStation.xxx)`。
14. **暂停/停止的门锁由主控统一处理**：`OnPhysicalPauseAsync` / `OnPhysicalStopAsync` 只做停运动、关危险源，**不要**调 `SetSafetyDoorEnabled(false)`。工站要开"允许开门"窗口时（`IHardwareInputMonitor.SetSafetyDoorEnabled(门名, false)`），关窗口用 `if (!await monitor.ArmSafetyDoorAsync(门名, token)) break;`，不用同步 `SetSafetyDoorEnabled(true)`。

**同步信号（IStationSyncService）**
15. 信号只在**主控构造函数**里 `Register`（重复注册会抛异常），scope 用"拥有该信号的工站名"；复位协调类信号放共用 scope（Demo 为 `"复位"`）并在 `OnAfterResetSuccess` 里 `ResetScope`。
16. **基类 `WaitSyncAsync` 只认 global scope**。信号注册在工站 scope 下时，必须直接调 `_sync.WaitAsync(name, token, scope: 所属工站名)` / `_sync.Release(name, scope: …)`，scope 写错会抛 `KeyNotFoundException` → 工站报业务异常。
17. 初始化报警复位（`CameFromInitAlarm`）时 `ResetScope(StationName)`；运行期报警复位保留信号以支持续跑。

**注册与 UI**
18. 模组、工站都用 DryIoc `RegisterMany([具体类型, 接口], 具体类型, reuse: Singleton, serviceKey: nameof(具体类型))`，**工站也要带 serviceKey**（Demo 的两个拉料工站漏了，调试页无法按 key 解析）。工站必须同时注册为 `IStation`，否则主控拿不到。
19. 新模组加进 `InitializeMechanismsAsync` 的名单（有依赖的放在被依赖模组之后）；依赖 SECS 等可选服务的模组注册与名单都包 `if (UsesSecsGemService)`。
20. `[MechanismUI(title, viewName, order)]` / `[StationUI(title, viewName, order)]` 的 `viewName` 必须与 `RegisterForNavigation<View, VM>(key)` 的 key **完全一致**（用 `nameof(View)` 两边对齐）。
21. 模组调试页的"初始化"用 `InitializeStandaloneAsync()`（不是 `InitializeAsync`，否则健康监控一直被抑制）；带 `DispatcherTimer` 的 ViewModel 在 `Destroy()` 里 `Stop()`。
22. 界面入口的复位走 `RequestSystemResetAsync()` / `SystemResetRequestedEvent`，不要直调 `ResetAllAsync()`（绕过报警清除权限）。

## 3. 现有代码里不要照抄的地方
以下是框架 Demo 的已知问题；业务项目从早期模板或 Demo 复制来的工站多半有同样写法，改到时顺手按本文收敛（先告诉用户）。
- Demo 全部 5 个工站都**重写了 `ExecuteInitializeAsync` / `ExecuteResetAsync` 并手动 `Fire`**——违反第 7 条，是待收敛的历史写法。新工站用钩子。
- `WSDetectionStation.ProcessDryRunLoopAsync` 直接 `throw new NotImplementedException()`——违反第 9 条。
- Demo 工站循环里用公开的 `TriggerAlarm(...)`；新代码用 `RaiseAlarm(...)`（Stop 期间自动抑制）。
- `WS1/WS2MaterialPullingStation` 注册未带 serviceKey——违反第 18 条。

## 4. 完成前自查
- [ ] 构造函数里没有 `GetDevice`；所有设备都 `RegisterHardwareDevice`、模组依赖的非硬件资源都 `RegisterResource`；点位 `EnsurePointsExist`
- [ ] 工站没有重写 `Execute*Async`；钩子里没有 `Fire` / `RaiseAlarm`
- [ ] 两个循环都不会返回；所有等待带 token；取消不被吞
- [ ] 每个异常步序都有处理分支并 `RaiseAlarm` 带具体码；`default` 兜底
- [ ] `GetMechanisms()` + `WireMechanismAlarms()` + 回零后 `ResumeHealthMonitoring()`
- [ ] 同步信号已在主控注册、scope 一致、复位时机正确
- [ ] DI：模组/工站都带 serviceKey 并映射到 `IMechanism` / `IStation`；模组进了初始化名单
- [ ] 特性 viewName 与导航 key 一致；调试页用 `InitializeStandaloneAsync`
- [ ] 新报警码带 `[AlarmInfo]`，文案中英文齐全
- [ ] `dotnet build -c Release` 通过；仿真模式启动 Shell，走一遍 初始化 → 启动 → 暂停/恢复 → 触发报警 → 复位 → 停止（无测试项目，不要新增）
