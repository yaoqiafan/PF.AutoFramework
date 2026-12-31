# AGENTS.md

本文件是 AI 编码助手（opencode / Claude Code 等）在本仓库工作时的指导文档。CLAUDE.md 通过 `@AGENTS.md` 导入此文件，单一数据源、勿在两处重复维护。

## 项目定位

**PF.AutoFramework** 是面向工业自动化控制（半导体制造、多工位流水线 OCR 检测）的 .NET 8 / .NET 10 双目标 WPF 企业框架。内置 Demo 工站 `PF.WorkStation.AutoOcr` 展示双工位五站流水线 + SECS/GEM 协议完整实现。

---

## 专项开发规范（按需阅读）

动手前先完整阅读对应文件，遵守其中的红线并按"完成前自查"逐项核对。文件采用 Agent Skills 格式（Claude Code 会自动加载，也可用 `/名称` 调用）；不支持 skill 的助手直接按路径读取即可。新增规范只在 `.claude/skills/` 下维护一份，并在此表加一行。

**分发**：`pf-` 前缀的规范（目录里有 `.framework-only` 标记的除外，如 `pf-release` / `pf-framework-change`，只属于本仓库）由 NuGet 包 `PF.AutoFramework.AgentSkills`（`PF.AutoFramework.AgentSkills\`，随 Meta 传递）在业务项目编译时同步到其仓库根目录 `.claude\skills\`；规范内容一改就要升该包版本并重发 Meta（见 `/pf-release`）。规范是写给业务项目用的，引用框架源码路径时要同时给出业务项目里的对应位置。

| 涉及内容 | 规范文件 |
|---|---|
| SECS/GEM（SECS 模组、SxFy 报文处理与主动上报、VID/CEID/ReportID/CommandID、命令库、本机通道 6800、SECS 服务 / 托盘） | `.claude/skills/pf-secsgem/SKILL.md`（细节按需读同目录 `references/`） |
| 新建 / 大改工站、模组、主控（步序、同步信号、DI 注册、调试页） | `.claude/skills/pf-new-station/SKILL.md`（代码骨架见 `references/templates.md`） |
| 新项目起步总流程（项目身份、Config.xlsx、硬件工厂、是否用 SECS、安全门、替换模板示例、仿真验证、打包交付） | `.claude/skills/pf-new-project/SKILL.md` |
| 新硬件设备（BaseDevice 钩子、仿真、健康检查与报警、工厂注册、通讯复用、参数视图、调试页、厂商 SDK） | `.claude/skills/pf-new-device/SKILL.md` |
| 新增 / 修改报警码（[AlarmInfo]、编号稳定性、等级与清除等级、各层触发方式、人工 vs 自动清除） | `.claude/skills/pf-add-alarm/SKILL.md` |
| 参数、配方与持久化（存哪、IParamService 读写坑、POCO 注册、配方字段、记忆参数、AtomicFile） | `.claude/skills/pf-params/SKILL.md` |
| 新增界面页面（菜单特性、页面权限、VM 生命周期、跨线程、文案样式） | `.claude/skills/pf-ui-page/SKILL.md` |
| 业务项目升级框架版本（读发布说明、包版本、模板文件对齐、现场备份迁移） | `.claude/skills/pf-upgrade/SKILL.md` |
| 现场 / 运行问题排查（日志与配置位置、症状对照、诊断材料） | `.claude/skills/pf-troubleshoot/SKILL.md` |
| 审查改动是否符合框架约束（review / 自查） | `.claude/skills/pf-review/SKILL.md` |
| 修改框架本身（依赖方向、公开 API 兼容性、默认行为、改完要同步的 Demo / 模板 / 文档 / 规范、验证；仅框架仓库） | `.claude/skills/pf-framework-change/SKILL.md` |
| 框架 NuGet 发版（升版本号、PackageReleaseNotes、Meta、打包；仅在用户要求发版时） | `.claude/skills/pf-release/SKILL.md` |

---

## 构建命令

```powershell
dotnet restore
dotnet build -c Release --no-restore
dotnet pack  -c Release --no-build -o nupkg   # 打包为 NuGet

publish-only.bat   # Clean → Restore → Build → Pack（三步自动化）
push-only.bat      # 推送 nupkg 到私有 BaGet 服务器 https://nuget.powerfocus.com.cn:8443/api/v2/package（API Key 从环境变量 PF_NUGET_API_KEY 读取，不要写进脚本；同一个包有新旧两个版本时只自动推最新的）
```

无单元测试项目，运行验证依赖 Shell 启动 + Debug/Logging 模块。

---

## 七层单向架构

```
/00. Global Config    — Directory.Build.props / Common.props / Directory.Packages.props
/01. Foundation       — PF.Core（82 个公开接口，零外部依赖）/ PF.Infrastructure（硬件/模组/工站基类）
/02. UI               — PF.UI.Controls / PF.UI.Infrastructure / PF.UI.Resources / PF.UI.Shared
/03. Data             — PF.Data（EF Core + Repository）/ PF.SecsGem.DataBase
/04. Tools/Services   — PF.CommonTools / PF.Services（8 个服务实现）/ PF.Vision.Halcon / PF.Vision.VisionMaster（+ net48 独立进程 PF.VisionMaster.Worker）
/05. Modules          — Alarm / Debug / Identity / Logging / Parameter / ProductionRecord / SecsGem（可选：Halcon / VisionMaster 调试页）
/06. Application      — PF.Application.Shell（WPF 入口，全量 DI 注册）
/07. Workstation      — PF.WorkStation.AutoOcr + AutoOcr.UI（完整 Demo）
/08. External         — PF.SecsGem.Service（Windows 后台服务）
/09. MetaPackage      — PF.AutoFramework.Meta（NuGet 元包）
```

**关键约束**：`PF.Infrastructure` 零 Prism 依赖，Prism EventAggregator 桥接在 `App.xaml.cs` 中完成。上层只能依赖下层。

---

## 核心设计模式

### 三层硬件抽象（模板方法模式）

```
BaseMotionCard    ← 厂商 SDK 封装，21 个抽象成员（4 属性 + 17 方法）+ 3 个 BaseDevice 钩子
    ↓ AttachToCard()
BaseAxisDevice    ← 代理到 ParentCard，子类只需提供 AxisIndex / Param
BaseIODevice      ← 代理到 ParentCard，WaitInputAsync 以 20ms 轮询，泛型枚举重载；同时是 IAnalogCarrier（可做模拟量设备的父设备）
CardAnalogIODevice← 模拟量（AI/AO），父设备类型 IAnalogCarrier（板卡或 IO 模块），经 AnalogCard 落到板卡的 IAnalogCard 原语
```

- **IO 仿真镜像与输入屏蔽**（`IIOSignalOverrideService`，PF.Services `IOSignalOverrideService`，状态按 DeviceId + 端口存在服务里，硬件热重载不丢）：`BaseIODevice.ReadInput` 先问服务。读输入顺序：屏蔽（强制亮 / 强制灭 / 按输出推断，真机仿真都生效）→ 仿真时：IO 调试页手动值 → 联动规则（输出变化后延时跟随，`!` 取反）→ 仿真默认值 → `false`。仿真下 `ReadOutput` 读回写入值；`WaitInputAsync` 对配了规则 / 默认值的端口真实轮询，其余仍立即满足。规则与默认值来自 `IIOSignalConfig`（Config.xlsx「IO点位」表 仿真默认 / 联动输出 / 联动延时(ms) 三列由 ConfigGen 生成 `CostParam\IoSignalConfig.cs`，App 里 `RegisterSingleton<IIOSignalConfig, IoSignalConfig>()`），`PFApplicationBase` 在加载硬件前应用。屏蔽在 IO 调试页右键设置（硬件调试页权限 + 调试操作守卫），存 `{ConfigPath}\IO\InputOverrides.json`、**重启后保留**，有屏蔽时常驻 Warning 报警 `HW_IO_OVR_001`（49301）；安全门监控输入与安全钥匙拒绝屏蔽。设计稿 `DOC/IO仿真与输入屏蔽设计稿.md`

- **模拟量**：业务只依赖 `IAnalogIOController`（读写**工程值**）。传感器型号差异全部放在通道表 `AnalogChannelConfig`（`ConnectionParameters["Channels"]` JSON），**不按型号建类**。换算/限幅/仿真集中在 `AnalogChannelEngine`（普通类，卡类设备与将来的扫描型通讯设备共用）。同步读契约上**不得阻塞**（卡类直调 SDK、通讯类读扫描缓存），写有同步+异步两版，AO 越限**拒绝写出返回 false**。通讯类数据源接口 `IAnalogScanSource` 已预留，尚无实现

- **BaseDevice**：3 次重试连接（间隔 2s），`ConnectAsync` / `DisconnectAsync` 互斥（连接中重复调用等前一次结束，不并发进 `InternalConnectAsync`），健康监控循环（默认 1000ms，仿真模式 ×5），抽象钩子 `InternalConnectAsync` / `InternalDisconnectAsync` / `InternalResetAsync`
- **受监控资源**（`IMonitoredResource` / `MonitoredResourceBase`，`PF.Infrastructure.Monitoring`）：非硬件（外部进程、服务、通讯链路）也能报警、参与复位，语义与 `BaseDevice` 对齐（抑制只拦轮询、`UpdateAutoClearableHealth` 防抖消警）。两种接入只选一种：模组 `RegisterResource()`（随工站停、复位时恢复）或 `IMonitoredResourceRegistry` 全局登记（只报警不停线，Source = `ResourceId`，人工清除后调资源 `ResetAsync`，桥接在 `PFApplicationBase` 的 `HardwareResetRequestedEvent` 订阅里）。`ResetAsync` 约定：无报警立即返回 true，有报警等恢复完成。设计稿 `DOC/受监控资源与跨模组编排设计稿.md`
- **BaseMechanism**：聚合多硬件与资源，`RegisterHardwareDevice()` / `RegisterResource()` 自动订阅报警聚合 + 批量复位，内置 `WaitAxisMoveDoneAsync`（50ms 轮询，30s 超时）/ `EnsurePointsExist<TEnum>(IAxis)`（点表自动补全 + 持久化）/ `EnsureAnalogChannelsAsync<TIn,TOut>(IAnalogIOController)`（模拟量通道表按枚举补全 + 持久化）/ `CheckReady()`（防呆保护）
- **例程**（`MachineRoutine` / `IRoutineRunner`，`PF.Infrastructure.Routines` / `PF.Services.Routines`）：生产之外、多个模组配合动作的流程（标定、样本采集、换型、维护动作）。例程是编排层，可以引用多个模组；模组之间不为协同动作互相引用。`IRoutineRunner.RunAsync` 同一时刻只跑一个，执行前向主控 `TryAcquireOccupancyAsync` 申请占用（只允许 Idle / Uninitialized / InitAlarm，判断在主控状态锁内）：占用期间主控拒绝初始化 / 启动 / 恢复 / 复位（含人工清除报警的单工站复位）；停止、暂停、急停、安全门 / 光栅、主控进入报警时收回占用（例程收到取消，执行器调 `OnAbortAsync` 停轴）。`RequiresDoorLock`（默认 true）走与启动相同的"先锁后验"，结束后等轴停稳再解锁。调试页调执行器即可，不要自己判整机状态，也不用自己做进度界面：「系统调试 → 资源与例程」页（仅超级用户）显示当前例程、进度、门锁、最近 50 条执行记录（只存内存）并可中止，左列列出全部受监控资源（模组上挂的 + 全局登记的），「设备模组调试」页顶部状态栏显示当前模组的设备与资源。示例 Demo `DetectionStandbyCheckRoutine`。设计稿 `DOC/受监控资源与跨模组编排设计稿.md` §5、`DOC/调试观察页设计稿.md`
- **StationBase\<T\>**：8 状态机（Stateless）+ `SemaphoreSlim(1,1)` 状态锁 + `CancellationTokenSource _runCts` 取消式暂停，子类实现 `ProcessNormalLoopAsync` / `ProcessDryRunLoopAsync`
- **BaseMasterController**：编排所有 `IStation`，并行初始化（最大并发度 4），初始化超时 120s，复位超时 30s，防撕裂守卫（子站意外跌落 Uninitialized 时全局报警）

### 8 状态机（所有工站 + 主控共用）

```
Uninitialized ──(Initialize)──► Initializing ──(InitializeDone)──► Idle
                                      │(Error)                        │(Start)
                                   InitAlarm                        Running
                                      │(Reset)               (Pause)↕ ↕(Resume)
                                   Resetting ◄──(Reset)──── RunAlarm  Paused
                                      ├──(ResetDone)──────────────── Idle
                                      └──(ResetDoneUninitialized)── Uninitialized
```

触发器（10 个）：`Initialize` / `InitializeDone` / `Start` / `Pause` / `Resume` / `Stop` / `Error` / `Reset` / `ResetDone` / `ResetDoneUninitialized`

> **关键**：触发 `Start` / `Resume` 必须用 `await FireAsync()`，确保旧任务彻底终止后才启动新任务。

### 自动发现特性

| 特性 | 作用目标 | 消费者 |
|------|----------|--------|
| `[ModuleNavigation]` | 侧边栏菜单项（ViewName/Title/GroupName/Icon/Order） | `NavigationMenuService` |
| `[MechanismUI]` | 调试面板自动注册 | `MechanismDebugViewModel` |
| `[StationUI]` | 工站调试面板自动注册 | `StationDebugViewModel` |
| `[AlarmInfo]` | 报警码元数据（反射扫描） | `AlarmDictionaryService` |
| `[ParamView]` | 参数视图路由 | `ParameterModule` |

> **关键约束**：特性中的 `ViewName` 必须与 `RegisterForNavigation` 的 key 完全一致，否则导航失败。

---

## PF.Core 主要接口（共 82 个公开接口，下列为常用部分；零外部依赖）

**硬件设备**：`IHardwareDevice` / `IMotionCard` / `IAttachedDevice` / `IAxis` / `IIOController` / `ILightController` / `IBarcodeScan` / `IIntelligentCamera` / `IHardwareManagerService`

**IO 仿真与屏蔽**：`IIOSignalOverrideService` / `IIOSignalHost`（设备侧挂接点）/ `IIOSignalConfig` / `IIOSignalBuilder` / `IIODeviceSignalBuilder`（`PF.Core.Interfaces.Device.Hardware.IO.Basic`）

**模拟量**：`IAnalogIOController`（业务接口）/ `IAnalogCard`（板卡通道原语）/ `IAnalogCarrier`（宿主：板卡或 IO 模块）/ `IAnalogScanSource`（通讯类数据源，预留）

**机构 & 工站**：`IMechanism` / `IStation` / `IMasterController`

**服务**：`IParamService` / `ILogService` / `IAlarmService` / `IAlarmDictionaryService` / `IAlarmEventPublisher` / `IUserService` / `IProductionDataService` / `IRecipeService<T>` / `ITowerLightService` / `ITowerLightDoWriter` / `IAppTimerService` / `IStationSyncService` / `ISpeechService` / `IMonitoredResourceRegistry` / `IRoutineRunner`

**受监控资源**：`IMonitoredResource`（`PF.Core.Interfaces.Monitoring`）

**例程与主控占用**：`IMachineRoutine` / `IRoutineContext` / `IRoutineRunner`（`PF.Core.Interfaces.Routines`）/ `IMasterOccupancy`（`PF.Core.Interfaces.Station`）

**数据**：`IEntity` / `IGenericRepository<T>` / `IDataBase` / `IParamRepository`

**通信**：`IServer` / `IClient` / `IClientConnection`

**SECS/GEM**：`ISecsGemManager` / `ICommandManager` / `ISFCommand` / `ISecsGemDataBase` / `IParams` / `IinternalClient` / `ISecsGemMessageUpdater`

**关键枚举**：
- `MachineState`（8 个）/ `MachineTrigger`（10 个）/ `OperationMode`（Normal / DryRun）
- `HardwareCategory`（General / Axis / IOController / Camera / Robot / Scanner / Instrument / MotionCard / LightController / FrameGrabber / AuxEncoder / AnalogIO）
- `UserLevel`（Null=-1 / Operator=0 / Engineer=1 / Administrator=2 / SuperUser=3）

---

## Shell 启动序列（App.xaml.cs）

1. `RunningInstance()` — 全局互斥锁，单实例保护
2. `CreateShell()` → `PerformInitializationAsync()` — 加载配置，Splash 进度驱动硬件初始化
3. `RegisterTypes()` — 全量 DI 注册（~450 行）：

   **标准工厂由框架自动注册**：`PFApplicationBase` 先注册框架的（硬件 15 种 `PF.Infrastructure.Hardware.StandardHardwareFactories`、通讯 6 种 `PF.Infrastructure.Communication.StandardCommunicationFactories`），再执行项目的 `RegisterHardwareFactories` / `RegisterCommunicationFactories`（virtual，默认空），**同名以项目的为准**。名称只在 `PF.Core.Constants.HardwareKeys` / `CommunicationKeys` 定义，工厂、参数视图、`DefaultParameters` 都引用常量；名称不一定等于类名，已发布的值不能改（现场库里存的就是它）。驱动新增连接参数时在标准工厂里读取，项目升级即生效。注册必须写 lambda，不要写方法组（会提前加载厂商 DLL，没装 SDK 包的项目启动失败）

   **硬件工厂**（常用）：
   - `LTDMCMotionCard` — 雷赛运动控制卡（`CardIndex`）
   - `EtherCatAxis` — EtherCAT 伺服轴（`AxisIndex` / `AxisParam` JSON）
   - `EtherCatIO` — EtherCAT 数字 IO（`InPutCount` / `OutPutCount`）
   - `HKBarcodeScan` — 海康条码扫描仪（`IP` / `TiggerPort` / `UserPort` / `TimeOutMs`）
   - `KeyenceIntelligentCamera` — 基恩士 OCR 相机（`IP` / `TiggerPort` / `TimeOutms`）
   - `CTS_LightController` — CTS 三色灯（`COM` 串口）。旧键拼错成 `CTS_LightControoller`，已订正且不保留兼容；现场老配置的 `ImplementationClassName` 必须同步改，否则该设备实例化不出来
   - `HikComLightController` — 海康串口光源控制器（`CommInstanceId` 指向一条 `SerialPort` 通讯实例）
   - `HikFrameGrabberCard` — 海康图像采集卡（`SerialNumber` / `Index`）
   - `HikLineScanCamera` — 海康线阵相机（`SerialNumber` / `Index` / `ImageNodeNum`；`ParentDeviceId` 指向采集卡则走采集卡链路，留空为 GigE/USB 直连）
   - `EtherCatAnalogIO` — 模拟量模块（`NodeId` 留空 = 板卡本体 AD/DA / `Channels` 通道表 JSON；`ParentDeviceId` 指向运动控制卡 = 单独使用，指向 IO 模块 = 随其分组）。Demo 配了 `AIO_UnderIO`（挂 `IO_Collectorll`）与 `AIO_Standalone`（挂 `LTDMC_Card_0`）两条仿真示例。雷赛卡的 `IAnalogCard` 实现（`LTMDCMotionCard.Analog.cs`）按 SDK 声明注释映射，**尚未上机验证**

   **机构**（7 个，DryIoc 多键注册）：`WS1FeedingModel` / `WS2FeedingModel` / `WSDetectionModule` / `WS1MaterialPullingModule` / `WS2MaterialPullingModule` / `WSDataModule` / `WSSecsGemModule`

   **工站**（5 个）：`WS1FeedingStation` / `WS2FeedingStation` / `WSDetectionStation` / `WS1MaterialPullingStation` / `WS2MaterialPullingStation`

   **单例服务**：`ILogService` / `IParamService` / `IHardwareManagerService` / `IAlarmService` / `IAlarmDictionaryService` / `IAlarmEventPublisher` / `IProductionDataService` / `IUserService` / `IAppTimerService` / `IStationSyncService` / `IHardwareInputMonitor` / `ITowerLightService` / `ISpeechService`（`SpeechService`，PF.CommonTools）/ `IRoutineRunner`（`RoutineRunner`，PF.Application.Base 注册）/ `IIOSignalOverrideService`（`IOSignalOverrideService`，PF.Application.Base 注册；Demo 的规则在 `PF.WorkStation.AutoOcr\CostParam\IoSignalConfig.cs`）/ `IMasterController`（`AutoOCRMachineController`）/ `IRecipeService<OCRRecipeParam>`

4. `ConfigureModuleCatalog()` — 8 个 Prism 模块：`AlarmModule` / `LoggingModule` / `ParameterModule` / `IdentityModule` / `DebugModule` / `AutoOcrUIModule` / `SecsGemModule` / `ProductionRecordModule`

5. `OnInitialized()` — 仅附加调试器时静默登录 SuperUser（`AutoLoginSuperUser` 虚属性，默认 `Debugger.IsAttached`；直接运行 exe 为操作员），Prism EventAggregator 桥接，启动 `AppTimerService`，注册日常定时任务（磁盘告警 08:00 / 图片清理 08:00）

**界面风格**（公共参数「界面外观 → 界面风格」，`CommonSettings.UIStyle`：微浮雕 `Emboss` 默认 / 扁平 `Flat`，与深浅主题独立，共四种外观）：启动时 `PFApplicationBase.ApplyConfiguration` 与公共参数保存都走 `AppearanceSettings.Apply`（风格 → 主题 → 品牌主色 → 密度）；公共参数保存后或点标题栏右上角的风格按钮立即切换，从按钮处扩散。颜色差异全在控件库色板里，页面用 `DynamicResource` 即自动跟随；排版差异用 `{Binding IsFlat, Source={x:Static tools:ThemeManager.State}}` 触发器（主窗口标题栏 / 状态栏 / 导航头），报警弹窗扁平排版是 `AlarmDetailFlatLayout`（弹出时定下，开着时切换不变）。不要给 `SideMenu` 自己写 `Style`，否则它不再跟随风格

**品牌主色与界面密度**（公共参数「界面外观」组的「品牌主色」`CommonSettings.AccentColor` / 「界面密度」`UIDensity`，控件库 3.3.0 起）：主色存 `#RRGGBB`，空或写错都按默认绿色；只换强调色，状态色和报警等级色不变，页面引用 `PrimaryBrush` 等主题画刷即自动跟随。密度分紧凑 28 / 标准 30（默认）/ 触摸 44，页面里写死的 `Height` 不跟随，要跟随用 `{DynamicResource DefaultControlHeight}`；放控件的行用 `Height="Auto"` + `MinHeight`，不要写死，否则触摸密度下会被裁

**公共参数分组**（`CommonSettings` 的 `[Category]`）：基本信息 / 界面外观 / 运行与权限 / 日志 / 资源监控 / 登录动画 / 启动屏。新增参数放进对应组、序号接在组内最后；页面默认管理员可进，标 `[RequiredLevel(UserLevel.SuperUser)]` 的参数只对超级用户显示（`LevelPropertyGrid` 筛选），涉及安全、追溯、品牌的参数要标；属性名就是 `user.config` 的键，不要改。文档里按「组 → 名称」引用，不写序号

**自动降权**（`IdleMonitorService`，公共参数「运行与权限 → 无操作自动降权时间」，保存即生效，最短 10 秒）：降为操作员时关闭其他页面、保留首页（上面可能有等操作员处理的遮罩），并用 `PFDialogBaseWindow.TryCloseAll()` 关掉普通弹窗（按取消处理，`CanCloseDialog` 不再询问；报警弹窗保留）。弹窗里有不能中断的操作时重写 `PFDialogViewModelBase.IsWorking`，会等它做完再关

**分批骨架屏**（`PF.UI.Infrastructure.Controls.StagedSkeletonPanel`）：控件库的 `SkeletonPanel` 在骨架结束时一次性生成内容，重表格 / 属性面板会让动画停顿；这个控件在骨架下面分批生成再淡入。只放 DataGrid、PropertyGrid 这类自带滚动和行虚拟化的内容，示例见公共参数页

**资源占用显示**（导航栏底部）：`SystemResourceMonitor`（PF.Application.Base，`MainWindowViewModelBase.SystemResource`）每 2 秒采 CPU / 内存、30 秒采一次本地磁盘空间（CPU / 内存横条并列本程序占用，每个盘一个圆环，悬停看明细），≥ 80% 变黄、≥ 90% 变红。用独立定时器，不要并进 `PollDeviceStatuses` 轮询。开关是公共参数「资源监控 → 显示资源占用」。超限监控（`ResourceThresholdWatcher`，参数在公共参数「资源监控」组，与显示开关无关）：整机 CPU（近 10 秒平均）/ 内存连续超过阈值（默认 90%、30 秒）时写 Warn 日志并发布 `ResourceThresholdEvent`（`PF.UI.Infrastructure.PrismBase`，后台线程；载体 `PF.Core.Models.ResourceThresholdInfo`），低于阈值 5% 时再发一次恢复；不停机，要停机 / 暂停上料由订阅方决定。「资源超限时报警」默认关，打开后产生 `SYS_RES_001/002`（49401 / 49402，警告级），恢复自动清除

**Prism 事件桥接**（解耦 Infrastructure 与 Prism）：
```
HardwareResetRequestedEvent → BaseMasterController.OnHardwareResetRequested()
SystemResetRequestedEvent   → IMasterController.RequestSystemResetAsync()
MasterStateChanged (event)  → MachineStateChangedEvent
ReinitializationRequired    → ReinitializeRequiredEvent
```

---

## 服务层关键细节

| 服务 | 关键特性 |
|------|---------|
| **HardwareManagerService** | `RegisterFactory(className, factory)` 注册，`LoadAndInitializeAsync()` 拓扑排序（父卡优先），`SetGlobalSimulationModeAsync()` 原子切换仿真模式，需配合 `ReloadAllAsync()` 热重载生效 |
| **ParamService** | `RegisterParamType<TEntity, TModel>()` 显式类型映射（注意泛型顺序：实体在前、模型在后）；值未变更跳过写库；`ParamChanged` 事件携带审计信息（旧值/新值/用户/时间）；泛型约束 `where T : class`，不可直接用值类型 |
| **AlarmService** | 复合键 `(Source, ErrorCode)` 幂等触发；`Channel<PersistJob>`（容量 10000）异步持久化；按年动态路由表 `AlarmRecord_{Year}`（含 `RuntimeMessage` 列，老表自动补列）。**`ClearAlarm` = 人工清除，会发硬件复位请求**（主控对同名报警态工站执行局部复位）；程序自动清除（自恢复、门关闭等）必须用 `ClearAlarmAutomatically`，否则会在无人操作时触发工站复位动作 |
| **AlarmDictionaryService / AlarmPermissionService** | 报警文案只来自代码 `[AlarmInfo]`（已取消数据库扩展报警码合并加载）；清除等级 `ClearLevel`（命名参数，默认 Operator）首次写入 `AlarmDefinitions` 表后以数据库为准，在「权限管控 → 异常权限配置」修改；人为清除/复位按当前用户等级判定，复位需 ≥ 活跃报警中最高等级，程序自动清除不受控 |
| **LogService** | 内存循环缓冲 1000 条；`Channel` 异步文件写入；每个分类一个目录（`D:\PF_Logs\<分类>\`），30 天自动清理。设备 / 模组 / 工站 / 主控基类的 `_logger` 自带默认分类（`WithCategory`，设备为 Hardware，模组 / 工站 / 主控为 Process），子类直接用它写日志，不要自己再存一份 `ILogService`（会落到 System）；分类只有 8 个（流程 Process / 硬件 Hardware / 视觉 Vision / 通讯 Communication / SecsGem / 交互 Operation / 报警 Alarm / 系统 System），旧名称由 `LogCategories.Normalize` 归并，不要再新增内置分类；分类与等级怎么选见 `PF.Modules.Logging\README.md`。报警日志等级跟随报警自身等级，不要再对报警另记 Fatal。Debug 始终写文件、日志查询页可查；底部实时日志默认不显示 Debug（公共参数「日志 → 底部日志显示调试信息」`CommonSettings.ShowDebugLog` → `ILogService.ShowDebugInUI`），打开后仍受 `log_config.json` 各分类 `MinLevel` 限制。日志查询页可用导航参数 `NavigationConstants.Parameters.LogAroundTime` 直接定位到某个时间前后 1 分钟（异常中心右键「查看当时日志」）；跨天运行时零点后的日志仍写在启动那天命名的文件里，不要只按文件名日期找 |
| **StationSyncService** | 命名信号量跨工站协同：`WaitAsync(name, token)` / `Release(name)` / `ResetSingleSignal(name, initialCount)` |
| **SpeechService**（PF.CommonTools） | System.Speech（SAPI5，离线）；`Speak(text, priority, source)` 入队立即返回、`SpeakAsync` 等这一句结束，全局串行，`High` 插队并打断当前普通播报；`source` 由调用方显式传入（工站名等），只进播报记录（内存 200 条 + `RecordUpdated`）；`SaveToWaveFileAsync` 用独立合成器出 WAV，不占扬声器；无语音包时 `IsAvailable=false` 全部空操作；语音/音量/语速/静音/常用语存 `speech_config.json`（防抖 500ms），调试页「语音播报调试」仅超级用户。实测打断时 System.Speech 把 `OperationCanceledException` 放进 `e.Error` 而不置 `Cancelled` |
| **ProductionDataService** | 泛型 `RecordAsync<TData>()` POCO → JSON 非阻塞写入；`DataRecorded` 事件实时订阅；支持 Excel（NPOI）/ CSV 导出 |
| **VisionMaster**（PF.Vision.VisionMaster，可选包，不进 Meta） | Shell `RegisterVisionServices` 里 `containerRegistry.AddVisionMaster(默认配置)` 注册 `IVisionMasterManager` 并后台预加载；`Get(name)` 得到 `IVisionMasterService`（= `IVisionService` + `IMonitoredResource`）。一个方案 = 一个 net48 x64 worker 进程（命名管道 + 共享内存传图），**整机最多一个非仿真实例**（SDK 限制）。两种取图：程序传图（图像源保存为 SDK / 本地图像模式）/ VisionMaster 自己取图（相机模式软触发），每次执行按保存模式校验。结果带 `FailureKind`（取图失败 / 算法失败 / 超时 / 未就绪 / 请求不合法），只有取图失败、超时报警，算法失败交给工站。`EnsureStartedAsync` 幂等；执行请求从不顺带启动；只有查询类请求自动重试一次。worker 意外退出后台重启并自动消警；复位按报警原因恢复，需重启的会等方案重新加载完。配置 `{ConfigPath}\VisionMaster\VisionMasterSettings.json`，每实例单独仿真（不跟硬件全局仿真）。调试页在可选模块 `PF.Modules.VisionMaster`（Shell `AddModule<VisionMasterModule>()`，「系统调试 → VisionMaster 调试」，仅超级用户）：启动 / 重启实例、编辑配置（`ApplySettingsAsync` 保存即生效，同名实例就地重启、对象不变）、本地图片传图或软触发执行、结果表格与图形叠加。设计稿 `DOC/VisionMaster集成设计稿.md`、`DOC/调试观察页设计稿.md` §6 |

---

## 配置路径与项目隔离

配置根目录 `D:\PFConfig\PFAutoFrameWork\`（`ConstGlobalParam.ConfigRoot`），实际配置全部落在**项目子目录** `{ConfigRoot}\{ProjectName}\`（`ConstGlobalParam.ConfigPath`）下。

```
D:\PFConfig\PFAutoFrameWork\
├─ PF.Application.Shell\        ← 项目 A（= 入口程序集名）
│   ├─ SystemParamsCollection.db / ProductionHistory.db / AlarmHistory.db / SecsGemConfig.db
│   ├─ user.config / timer_schedule.json / log_config.json / speech_config.json / SecsGem*.xlsx
│   └─ Recipe\ AxisPoints\ DataMemory\ Vision\ StationMemoryParam\
└─ ProjectB.Shell\              ← 项目 B
```

**为什么要隔离**：`AppParamDbContext.EnsureDefaultParametersCreatedAsync` 会删除"不在本项目默认参数集里"的参数行（废弃参数清理，系统/硬件/通讯三张表；用户表只补不删，删除逐条记 Warn 日志）。同机换项目运行时，A 的参数在 B 眼里全是废弃行，三张表会被整批清空。`Recipe\` / `AxisPoints\` / `user.config` 同样存在同名互相覆盖问题。

**项目名来源**：
- 主程序：`PFApplicationBase.ProjectName` 虚属性，默认取入口程序集名，在**实例构造函数**中调用 `ConstGlobalParam.Initialize()`（必须早于任何触碰 `ConfigPath` 的代码）
- `PF.SecsGem.Service`：独立进程，从自身 `appsettings.json` 的 `ProjectName` 键读取，该键由 `Build-Installer.ps1` 在构建安装包时注入
- 安装器解析顺序（`Build-Installer.ps1` 第 1c 节）：`installer.conf` 的 `PROJECT_NAME` → **主程序源码里 `override string ProjectName => "xxx"` 的字面量** → `MAIN_EXE` 去掉 `.exe`。重写了 `ProjectName` 的项目**无需**再改 `installer.conf`；若两者都填且不一致，构建期直接失败并指出两边的值

**关键约束**：
- `ConstGlobalParam.ConfigPath` 未初始化时**直接抛 `InvalidOperationException`**，不回退根目录——漏调 `Initialize` 的宿主必须在首次运行时暴露
- 因此**禁止**在静态字段初始化器中捕获 `ConfigPath`（会先于 `Initialize` 求值抛 `TypeInitializationException`），必须写成 `=>` 表达式属性
- 项目若重写 `ProjectName`，必须同步设置 `installer.conf` 的 `PROJECT_NAME`，否则服务指向另一个目录的 `SecsGemConfig.db`（启动时 `VerifySecsServiceProjectBinding` 会弹窗告警）
- **不用 SECS/GEM 的项目**：在 App 中重写 `protected override bool UsesSecsGemService => false;`（`PFApplicationBase`，默认 `true`）。关闭后跳过 SECS/GEM 的 DI 注册与 `SecsGemConfig.db` 创建、跳过服务绑定校验，并拦下命名空间以 `PF.Modules.SecsGem.` 开头的模块（`ConfigureModuleCatalog` 里仍写着 `AddModule` 也不会加载）。**必须关**：绑定校验解析的是 SCM 中实际注册的 ImagePath，而服务全机唯一，一机多项目时只要有任一项目装过该服务，不用 SECS 的项目启动也会弹告警，并建议"接管服务"——照做就抢走了别人正在用的服务
- SECS 服务名固定为 `SecsGemService`，**不按项目区分**：本机通道端口 6800 在 `Worker.LocationServer` 与 `InternalClient` 两端硬编码，HSMS 被动端口也只有一个，全机只能有一个实例真正工作；按项目注册多个 `start= auto` 服务只会让它们开机争抢 6800。一机多项目时服务归属最后安装的项目，主程序启动时解析 SCM 中**实际注册**的 `ImagePath`（而非本项目安装目录）来校验归属
- **独立 SECS 服务（PF SecsGem 托盘仓库，2.1.0 起）自己保存链路配置** `{ConfigRoot}\SecsGemService\link.json`，主程序接入 6800 时握手并下发，`InternalClient` 写进本地 SystemConfigs，SECS 调试页系统参数只读（`LinkConfigManagedByService`）；它的 `ProjectName` 只是首次迁移来源，`VerifySecsServiceProjectBinding` 见到 link.json 即跳过。本机通道帧定义只在 `PF.Core.Constants.SecsGemLocalChannel`，新帧必须是"[命令][JSON][0x0A]"（旧端逐字节丢弃才能越过），**不要加二进制长度头**。下面两条描述的是框架内的旧服务副本
- 服务读不到 `ProjectName` 时**拒绝启动**并写 EventLog + `D:\PF_Logs\SecsGem\Service\startup-error.log`（不回退根目录：各设备 `SecsGemConfig.db` 内容不同，回退会让服务用空库与 Host 建链，外部看是"正常运行"）
- 老版本升级必须先执行 `Installer\Migrate-Config.ps1`，详见 `Installer\现场升级迁移说明.md`

**4 个独立 SQLite 库**（均位于项目子目录下）：

| 文件 | DbContext | 用途 |
|------|-----------|------|
| `SystemParamsCollection.db` | `AppParamDbContext` | 参数、用户凭证、硬件配置、通讯配置（JSON 字段） |
| `ProductionHistory.db` | `ProductionDbContext` | 生产数据记录（按 RecordType 索引） |
| `AlarmHistory.db` | `AlarmDbContext` | 报警历史（年度分表 `AlarmRecord_{YYYY}`，`AlarmModelCacheKeyFactory` 驱动 EF Core 模型缓存） |
| `SecsGemConfig.db` | `SecsGemDbContext` | SECS/GEM 配置（主程序 + Windows 服务共享同一文件） |

**日志路径**（与配置路径无关，不按项目隔离）：主程序 `D:\PF_Logs\`（`LogConfiguration.CreateDefault`）| SECS/GEM 服务 `D:\PF_Logs\SecsGem\Service\`（报文日志在其下 `Protocol\`）

---

## Demo 工站（AutoOCR）

**5 个工站 + 7 个模组，双工位流水线**：

| 工站 | 步序数 | 核心功能 |
|------|--------|---------|
| `WS1FeedingStation` | 44 步 | 批次验证 → 配方加载 → 晶圆盒检测 → 层位扫描 → 逐层取料 |
| `WS2FeedingStation` | 44 步 | 工位二对称实现 |
| `WSDetectionStation` | 28 步 | `Task.WhenAny` 双工位竞争 → 龙门运动 → OCR 拍照 → 数据比对 |
| `WS1MaterialPullingStation` | 40 步 | 取料 → 条码扫描 → 送检 → 回料 |
| `WS2MaterialPullingStation` | 40 步 | 工位二对称实现 |

**工站间同步信号**（`IStationSyncService` 命名信号量，枚举 `WorkstationSignals`）：
工位1/2 各含：启动按钮按下 / 允许拉料 / 拉料完成 / 允许退料 / 退料完成 / 允许检测 / 检测完成 / 人工下料完成 / 拉料复位完成，加上`检测模组复位完成`，共 19 个信号。

**主控**：`AutoOCRMachineController` 继承 `BaseMasterController`，协调五站七模组联动，内含安全门监控（`IHardwareInputMonitor`）+ 参数变更触发重初始化检测。

---

## NuGet 配置

两个包源（`nuget.config`）：`nuget.org`（公共）+ 私有 BaGet `https://nuget.powerfocus.com.cn:8443/v3/index.json`（源名 `PowerFocus_NuGet`；端口 8443，443 不通）。
**所有包版本在 `Directory.Packages.props` 中央管理，各 `.csproj` 不得指定版本号。**

**框架自身包的版本**（2026-11-19 起）：除 `PF.Vendor.*` 外全部框架包统一为 **2.0.0**（框架大版本），各包 `<Version>` 仍写在自己的 `.csproj`。
`PackageReleaseNotes` 只记录 2.0.0 起的变更；2.0.0 之前的记录在各项目目录下的 `历史版本记录.md`（不打进包）。
之后某个包有改动只升它自己的补丁 / 次版本号；再做全框架不兼容升级时统一升主版本。Meta 元包每次子包升级后都要跟着重发。
Meta 有两类目标（2.7.0 起）：`net8.0-windows` / `net10.0-windows` 带全部子包，`net8.0` / `net10.0` 只带核心包（Core / Data / SecsGem.DataBase / Infrastructure / Services），业务项目的工站工程也能直接引用，整个业务仓库只需声明 Meta 一个框架版本。

核心版本：Prism 9.0.537（其容器实现 `DryIoc.dll` 5.4.3 由 Prism.DryIoc 传递引入，无需显式声明）/ EF Core 9.0.18（net8）· 10.0.16（net10）/ Stateless 5.20.1 / log4net 3.6.0 / NPOI 2.7.6 / Microsoft.Extensions.* 与 System.Drawing.Common、System.IO.Ports、System.IO.Hashing、System.ServiceProcess.ServiceController 10.0.10（net8）· 10.0.16（net10）。按目标框架分版本由 `Directory.Packages.props` 顶部的 `PFEfCoreVersion` / `PFRuntimePackageVersion` 两个属性控制

两处版本天花板（升级时注意）：
- **net8 目标的 EF Core 停在 9.x**：10.0.x 起 lib 仅 `net10.0`，只有 net10 目标用 EF 10。EF 10.0.16 要求 Microsoft.Extensions.* ≥ 10.0.16，所以 net10 一侧的运行时包一起升；net8 一侧保持原版本，nupkg 的 net8 依赖组不变，业务项目里固定的 10.0.10 不会触发 NU1109 降级错误。
- **NPOI 停在 2.7.6**：2.8.0 起二进制包改用 OSMF EULA（年营收 ≥ 1 万美元的商业用户需按月付维护费，且须在 csproj 显式写 `AcceptNPOIOSMFLicense=true`），2.7.6 是最后的纯 Apache-2.0 稳定版。

图表库 ScottPlot.WPF 5.1.59（MIT，带入 SkiaSharp / OpenTK）只由 `PF.Modules.Alarm` 引用（异常中心「统计图表」），随 Meta 传递到业务项目；编译时的 NU1701（`SkiaSharp.Views.WPF 3.119.0`）来自这个依赖，net8 / net10 下实测可用，已在 `Directory.Build.props` 的 `NoWarn` 里屏蔽（业务项目要各自屏蔽）。界面图表颜色取主题画刷、微浮雕风格下柱子带浮雕效果；导出的 PNG / Excel 固定浅色纯色。

全局编译配置（`Directory.Build.props`）：`net8.0;net10.0` 双目标 / `Nullable=enable` / `ImplicitUsings=enable` / 抑制 ~30 个 CS8xxx + CA1416 告警。WPF 项目额外继承 `Common.Desktop.props`（`net8.0-windows;net10.0-windows` / `UseWPF=true`）。

**目标框架选择**（`PFDotNet`，定义在 `Directory.Build.props`，取值校验在 `Directory.Build.targets`）：
- `all`（默认）：两个目标都编译，`dotnet pack` 出的 nupkg 同时带 `lib\net8.0*` 与 `lib\net10.0*`，业务项目按自己的 TFM 自动选
- `dotnet build -p:PFDotNet=8` / `-p:PFDotNet=10`：只编一个目标（日常调试省时间；多目标 exe 发布必须选一个）。先用单目标编过再编 `all` 时 `dotnet build` 会自动重新还原，**VS 不会**：VS 生成报 NETSDK1005"资产文件没有 net8.0 的目标"时，先在仓库根目录 `dotnet restore`（不带 PFDotNet）再生成
- 安装包脚本按 `installer.conf` 的 `APP_DOTNET_VERSION`（8 / 10）传 `-p:PFDotNet`，与安装时检查的运行时一致
- 不跟随的项目：`PF.VisionMaster.Worker`（net48）、`PF.Vendor.*`（固定 `net8.0`：只搬运厂商 DLL 进 `lib\net8.0\`，net10 消费方照样选用；跟随双目标会多出一个不含 DLL 的空 `lib\net10.0\`）、`PF.AutoFramework.AgentSkills`（无代码）
- 代码里两边行为不同的地方用 `#if NET10_0_OR_GREATER`（现有一处：`PFApplicationBase.ApplyConfiguration` 的 `ServicePointManager`，net10 起 SYSLIB0014）
- 编译 net10 目标需要 .NET 10 SDK 以及支持它的 VS 版本（VS 2026）

---

## 新建工站的最小步骤

> 下面是摘要；完整流程、红线和代码骨架以 `.claude/skills/pf-new-station/` 为准。

1. 继承 `BaseMechanism`，实现 `InternalInitializeAsync` / `InternalStopAsync`，构造函数签名 `(string name, IHardwareManagerService, IParamService, ILogService)`；在 `InternalInitializeAsync` 中延迟解析设备（禁止在构造函数中调用 `GetDevice`）
2. 继承 `StationBase<T>`：
   - **必须**实现 `ProcessNormalLoopAsync`（正常循环）和 `ProcessDryRunLoopAsync`（空跑循环），均以 `while (!token.IsCancellationRequested)` 驱动
   - **推荐**重写 `OnInitializeAsync(token)` 和 `OnResetAsync(token)` 钩子（**不要**重写 `ExecuteInitializeAsync` / `ExecuteResetAsync`，**不要**在钩子内调用 `Fire`）
   - **推荐**重写 `GetMechanisms()` 返回 `IEnumerable<BaseMechanism>`，框架自动注入 `PauseCheckAsync`
   - **可选**重写 `OnPhysicalStopAsync()` 切断危险源
3. 继承 `BaseMasterController`，在构造函数中注册 `IStationSyncService` 信号量，重写 `OnAfterResetSuccess()` 重置信号量
4. 在 `App.xaml.cs` `RegisterTypes()` 中：注册硬件工厂 → 注册机构（DryIoc ServiceKey）→ 注册工站（Singleton）→ 注册主控
5. 在 `ConfigureModuleCatalog()` 中添加 UI 模块
6. 在 UI 模块中 `RegisterForNavigation<View, ViewModel>(key)` 注册视图，key 必须与 `[MechanismUI]` / `[StationUI]` 特性中的 `ViewName` 完全一致

---

## 并发安全规则

- 状态机转换：`SemaphoreSlim(1,1)` 保护所有 `Fire()` / `FireAsync()` 调用
- 工站循环暂停：`CancellationTokenSource _runCts` 取消式暂停，`CancelAndAwaitOldTaskAsync` 确保旧任务彻底终止
- 报警原子性：`Volatile.Write` + `Interlocked.Exchange` 防撕裂
- 主控硬件输入门：`SemaphoreSlim _hardwareOpGate` 非阻塞 `WaitAsync(0)` 防止并发硬件操作
- 安全门门锁：由 `BaseMasterController` 按主控状态统一驱动，**工站不参与**。`IsDoorLockState`（默认 Initializing / Running，Resetting 不锁）；`Fire(Initialize/Start/Resume)` 在状态锁内先 `GetOpenArmedDoors` 检查、再 `SetLockPermit(true)`、再 Fire；离开上锁状态后后台等所有 `IAxis` 停稳再撤销许可，超时（`DoorUnlockHaltTimeout` 5s）保持上锁并报 `HW_SAFE_005`；`_doorLockGeneration` 代次号防旧解锁任务解开新锁。锁输出 = (许可 || 预上锁) && `IsEnabled` && `!IsMuted`，例程声明 `RequiresDoorLock` 时，申请占用走同一套"先锁后验"并持有上锁许可，持锁期间主控状态迁移不触发延迟解锁，释放占用时才等轴停稳解锁。工站用 `SetSafetyDoorEnabled(false)` 开"允许开门"窗口、**用 `await ArmSafetyDoorAsync(...)` 关窗口**（返回 false 停在原步序重等）。Safety 线程由 `PFApplicationBase` 常驻启动，无许可时 Safety 组不触发。锁定监控型开关（`SignalValidOnlyWhenLocked`，信号 = 门已关且已锁）"先锁后验"：`Initialize/Start/ResumeAllAsync` 在状态锁外先 `PreLockAndVerifyAsync` 等 `LockSettleMs`（默认 500ms）再查门；解锁期间不扫描、快照 `IsActive` 为 null，开门报警在下一次确认通过时补发恢复事件清除
- 安全门屏蔽：实际屏蔽 = 屏蔽参数（`MuteParamKey`）|| 屏蔽输入（安全钥匙等，`IPanelIoConfig.SafetyBypassInputs`，门用 `BypassInputName` 按名称引用，多门可共用）。屏蔽输入由 Safety 线程每周期读：进入屏蔽须稳定 `DebounceMs`、退出立即生效并重新布防；读失败/仿真按未屏蔽；**运行中拧钥匙立即生效**（门立即解锁、不检测），每次变化记 Warn。两种屏蔽分开存，监控把实际值回写 `Config.IsMuted`；`SafetyDoorState.IsMuted` 是实际值，来源看 `MuteSource`
- DbContext：Scoped 注册（每请求一个），工厂层 `ConcurrentDictionary` 缓存配置

---

## 常见开发陷阱

| 问题 | 原因 | 解决 |
|------|------|------|
| Start 后旧任务仍在运行 | 用了同步 `Fire()` 触发 Running | **必须用 `await FireAsync()`** |
| 轴报警、碰限位后动作仍返回成功 | 自己轮询 `MoveDone` 就当到位；它只说明轴停了，设备报警要等健康检查（约 1 秒）才上报。超时取消时按 `WhenAny` 先结束的任务判断结果也会误报 | 用 `WaitAxisMoveDoneAsync` / `MoveToPointAndWaitAsync`；必须自己轮询时（边动边看卡料），停下后先判超时，再调 `CheckAxisArrivedAsync(axis)` |
| 轴不动，日志"已拒绝绝对定位 / 回零 / 点动…" | 下发前检查没过：速度、加减速、回零参数不是大于 0 的有限数，减速比非法，或目标超出软限位（仿真下只有软限位和无效目标会拒绝，其余只提示） | 按日志补参数。软限位默认不启用，不勾「软限位启用」就不检查；启用后点动途中越界不会自动停，要靠硬限位 |
| 机构初始化取不到设备 | 构造函数调用了 `GetDevice` | 在 `InternalInitializeAsync` 延迟解析 |
| 外部进程 / 服务出故障，报警列表里没有 | 资源既没 `RegisterResource` 到模组、也没在 `IMonitoredResourceRegistry` 登记，报警只写日志 | 工站离不开它就挂模组，否则全局登记；两处都挂会报两条 |
| 带视觉方案等慢资源的工站复位 / 初始化报超时 | 资源有报警时 `ResetAsync` 要等恢复完成，超过主控 `ResetTimeout`（默认 30 s，单工站复位同样用它）/ `InitializeTimeout`（120 s） | 在主控子类重写这两个超时，按资源实际恢复时间留余量 |
| VisionMaster 出故障（worker 崩溃、相机离线、执行超时）报警列表里没有 | 方案实例既没在模组里 `RegisterResource`，也没在 `IMonitoredResourceRegistry` 登记，报警只写日志 | 用到它的模组 `InternalInitializeAsync` 里 `RegisterResource(instance)` + `await instance.EnsureStartedAsync(token)`（示例见 Demo `WSDetectionModule`） |
| VisionMaster 第二个方案实例取不到（"整机只能运行一个 worker"） | SDK 限制：同一时间只能有一个程序 / 进程使用 VisionMaster SDK，配置里第二个非仿真实例被拒绝 | 把流程合并进同一个方案；仿真实例不受限 |
| VisionMaster 启动报 VM_WORKER_001"无法加载 VisionMaster SDK" | 本机没装 VisionMaster 运行时，或版本 / 位数与 worker 编译所用（仓库 `DLL\VisionMaster\`，4.4.3）不一致 | 装对应版本运行时；现场版本不同时用现场的三个 VM 库重新编译 worker。worker 日志在 `D:\PF_Logs\Vision\VisionMasterWorker\` |
| VisionMaster 执行一直返回 InvalidRequest"需要程序传图 / 不能传图" | 请求带不带图与方案里图像源**保存时**的取图方式不符（SDK / 本地图像模式要传图，相机模式不能传图） | 改请求，或在 VisionMaster 里改图像源模式后重新保存方案，再点「重启实例」（worker 里已加载的方案不会跟着磁盘文件变） |
| 发布 / 安装包里缺 `VisionWorker\` 目录 | worker 由 `PF.Vision.VisionMaster` 包的 targets 在编译 / 发布时复制，手工拷 exe 时漏了 | 整个输出目录一起发布；`dotnet publish` 也会带上 |
| 点初始化 / 启动 / 复位没反应，日志"例程「…」正在运行，拒绝…" | 有例程占用着主控（标定、采样等调试流程） | 等例程结束，或在「系统调试 → 资源与例程」/ 发起例程的页面点中止，或按停止、急停（这些永远放行并收回占用） |
| 「资源与例程」页 / 模组状态栏里看不到某个资源 | 资源没 `RegisterResource` 到模组、也没在 `IMonitoredResourceRegistry` 登记；或模组还没初始化（资源在 `InternalInitializeAsync` 里才注册） | 按"受监控资源"两种接入选一种；先初始化模组 |
| VisionMaster 调试页「配置…」打开后只能看不能保存 | 整机在运行 / 初始化 / 复位中，或有例程占用 | 停机（待机 / 未初始化 / 报警）且无例程时再改；保存后有改动的实例立即重启、重新加载方案 |
| 例程被停止 / 开门后轴还在动，或例程结束后还在跑 | 例程把 `OperationCanceledException` 吞掉了，或模组方法没把 token 传下去；`OnAbortAsync` 没停轴 | 例程与模组里 `catch (OperationCanceledException) { throw; }`；`OnAbortAsync` 里调用到的模组 `StopAsync()` |
| 调试页跨模组流程运行中有人点了初始化 / 启动，两边抢轴 | 流程写在调试页 / 静态类里，自己检查一次整机状态就开跑，期间没有占用主控 | 改成继承 `MachineRoutine`，经 `IRoutineRunner.RunAsync` 执行 |
| 设备没出来，日志"实现类 'xxx' 不存在，已跳过" | 配置里的「实现类」写错，或项目自己的设备没注册工厂 | 日志会给出最接近的名称和全部可用名称；标准名称见 `HardwareKeys` / `CommunicationKeys` |
| 升级框架后多出一台以前没有的设备 | 配置里早就有这台设备，只是项目没注册工厂被跳过；现在标准工厂自动注册，启用状态的就会创建 | 不需要的在硬件参数里取消启用 |
| 新增参数视图后保存，实现类被改成另一款设备 | 两个实现类共用了同一个视图类型，`ViewFactory` 按视图类型反查映射器 | 每个实现类用独立的视图类型（可继承，见 `KeyenceIVCameraParamView`） |
| 设备掉线/限位不报警 | 机构 `InitializeAsync` 会抑制其设备的健康监控，成功后保持抑制，等工站回零后 `ResumeHealthMonitoring()` | 工站流程回零完成后调用 `ResumeHealthMonitoring()`；重写 `GetMechanisms()` 后 `ExecuteInitializeAsync` 结束时框架会兜底恢复。调试页手动初始化模组用 `InitializeStandaloneAsync()` |
| 自定义 POCO 参数保存成功、重启后没了 | 没 `RegisterParamType` 注册，落到系统参数表，且不在项目默认参数集里，启动清理删掉了（日志有"参数类型…未注册"和"[参数清理]"） | `RegisterParamType<实体, 模型>()` 注册到合适的表，或把它写进 `GetSystemDefaults()` |
| 工站在空跑/某模式下一启动就报"业务循环意外结束" | 该模式的 `ProcessXxxLoopAsync` 直接 `return` 了 | 实现循环；暂不支持的模式也要 `await Task.Delay(Timeout.Infinite, token)` 等待取消，而不是返回 |
| 写 JSON 配置/数据文件断电后损坏、被空数据覆盖 | 直接 `File.WriteAllText` 覆盖 | 用 `PF.Infrastructure.Persistence.AtomicFile.WriteAllText`；读失败先 `AtomicFile.BackupCorrupt` 再按默认值继续 |
| 初始化/复位失败但报警列表为空 | 进报警时没带真实报警码（无码 Error 是 CascadeAlarm，被主控过滤） | 钩子里直接抛异常即可（基类按 `StationInitFailed`/`StationResetFailed` 带异常信息上报）；自行触发用 `RaiseAlarm(code, message)` |
| 启动后主窗口加载菜单时抛异常，提示找不到资源 `images/png/N.png` | 只把 `PF.UI.Resources` 升到 3.0.0（已删除 1.png～11.png），框架包还是老版本 | 框架包一起升：图标已移到 `PF.UI.Infrastructure`，旧 `GroupIcon` 地址自动转换；新代码写 `/PF.UI.Infrastructure;component/Images/MenuGroup/N.png` |
| View 导航失败 | key 不匹配 | 检查特性 ViewName 与 `RegisterForNavigation` key |
| 海康 SDK 读码器（`MvCodeReaderBarcodeScan`）有图没码，厂商软件却稳定，连续快点触发反而有码 | 读码器一次触发输出多帧，默认收到首帧就返回，带码的后续帧被丢弃 | 硬件参数「多帧等待(ms)」（`FrameCollectMs`，工厂里赋给同名属性，默认 0）设为大于 0，到时取条码最多的一帧（不合并不去重）；先看 Hardware 日志逐帧的「收到帧…距触发 N ms」确定时长 |
| 想看扫码失败时的图像 / 开了异常图保存却没有图 | 默认关闭；驱动只知道"一个码都没读到"，个数不符要业务自己判断 | 硬件参数「异常图保存」（`ImageSaveMode` 等 4 个键，工厂里 `ImageSave = BarcodeImageSaveOptions.FromParameters(...)`，目前只有海康 SDK 版扫码枪）；个数不符时调 `BaseBarcodeScan.SaveLastScanImages(原因)`。图在 `D:\PF_Logs\BarcodeImages\项目名\扫码枪名\日期`，磁盘剩余不足 5GB 时暂停保存 |
| 仿真模式切换未生效 | 仅改配置未重载 | 切换后调用 `ReloadAllAsync()` |
| 信号量死锁 | ResetAll 时线程未停 | 先 `StopAllAsync()` 再 `ResetAllAsync()` |
| 点表丢失 | 未调用 EnsurePointsExist | `InternalInitializeAsync` 末尾调用 `EnsurePointsExist<TEnum>(axis)` |
| `IParamService` 参数读取返回 null | 直接用值类型泛型参数 | 封装为 POCO 类（泛型约束 `where T : class`） |
| 工站抽象方法找不到 | API 已更新 | `ProcessLoopAsync` → `ProcessNormalLoopAsync` / `ProcessDryRunLoopAsync` |
| 启动抛 `TypeInitializationException` | 静态字段初始化器捕获了 `ConfigPath` | 改成 `=>` 表达式属性，延迟到 `Initialize` 之后求值 |
| `ConfigPath` 抛"尚未初始化" | 宿主没继承 `PFApplicationBase`（工具、测试宿主） | 显式调用 `ConstGlobalParam.Initialize(项目名)` |
| 换项目后参数全没了 | 老布局未迁移，或两个项目共用了同一个配置目录 | 执行 `Installer\Migrate-Config.ps1`，确认各项目 `ProjectName` 不同 |
| SECS 调试页系统参数保存被拦"由 SECS 服务管理" | 接的是独立服务（2.1.0 起），链路配置以服务下发为准，本地改了下次接入会被覆盖 | 到 PF SecsGem 托盘「管理界面 → 链路配置」修改 |
| SecsGem 服务起不来 | `appsettings.json` 缺 `ProjectName` 键 | 看 `D:\PF_Logs\SecsGem\Service\startup-error.log`，补键后重启服务 |
| 重写了 `ExecuteInitializeAsync` 手动调 `Fire` | 应重写钩子不是入口 | 改为重写 `OnInitializeAsync` / `OnResetAsync`，基类自动管理状态机 |
| 复位后状态机不前进 | 在 `OnResetAsync` 里调了 `ResetAlarm()` / `Fire` | `OnResetAsync` 内只做硬件动作，基类自动路由 `ResetDone` / `ResetDoneUninitialized` |
| 暂停后循环无法被打断 | 使用了不存在的 `_pauseEvent` | 暂停是 CancellationToken 取消式，循环用 `while (!token.IsCancellationRequested)` |
| `GetMechanisms` 编译报错 | 返回类型是 `IEnumerable<BaseMechanism>` 非接口 | 改为 `IEnumerable<BaseMechanism>`，只能返回 `BaseMechanism` 子类 |
| `StationSyncService.Reset` 不存在 | API 已更新 | 用 `ResetSingleSignal` / `ResetScope` / `ResetAll` |
| 界面复位按钮绕过了报警清除权限 | 直接调了 `IMasterController.ResetAllAsync()`（不做权限检查，供程序内部用） | 界面入口改调 `RequestSystemResetAsync()` 或发布 `SystemResetRequestedEvent` |
| 改了 `[AlarmInfo(ClearLevel = ...)]` 现场等级没变 | 清除等级只在首次写库时取特性值，之后以数据库为准 | 到「异常权限配置」页面修改，或对选中项「恢复默认」 |
| 配了门锁输出但门从不上锁 | 主控没把 `IHardwareInputMonitor` / `IHardwareManagerService` 传给 `base(...)` | 构造函数末尾补传两个参数 |
| 暂停后恢复运行，某扇门不上锁 | 工站 `OnPhysicalPauseAsync` 里调了 `SetSafetyDoorEnabled(false)` | 删掉，暂停解锁由主控按状态处理 |
| 初始化中开门不停机 | 子类重写 `OnHardwareInputReceived` 对 SafeDoor 自行 `PauseAll()`（Initializing 下无效） | 交给基类，或改调 `HandleSafetyBreach(code)` |
| 工站开门窗口结束后门没关好，轴却先动了 | 用同步 `SetSafetyDoorEnabled(true)` 关窗口，锁定监控型门要等稳定时间才能确认 | 改为 `if (!await ArmSafetyDoorAsync(name, token)) break;` |
| 锁定监控型门永远拒绝启动 | 没配门锁输出，信号永远不可信 | `SignalValidOnlyWhenLocked` 必须配 `LockOutputPorts`（ConfigGen 校验会拦） |
| 屏蔽输入线一断，绑定的安全门全部不检测 | 屏蔽输入配成常闭生效（`activeWhenOn: false`，信号 OFF 即屏蔽） | 改常开生效；确需常闭的现场知悉风险（启动日志有 Warn，ConfigGen 生成代码带警告注释） |
| 配了安全钥匙但拧了不屏蔽 | 名称对不上 / 端口与安全门信号点重复 / 绑在非 Safety 组，监控按"不绑定"处理 | 看启动日志的 Error；ConfigGen 会在生成前拦下这几类错误 |
| 安全门的门锁 / 锁定监控 / 屏蔽源参数配不进去，或配了不生效 | 项目 `PanelIoConfig.cs` 里还留着老的本地 `HardwareInputConfig` 实现类，没有框架后来加的构造参数，接口默认值恒为 null / false | 删掉本地类，用 PF.Core 的 `HardwareInputConfig`（构造参数相同）；ConfigGen 项目用新版扩展重新生成 |
| 仿真模式下门禁检查/门锁不生效 | Monitor 在仿真下跳过 Safety 扫描与门禁检查 | 属预期，门锁行为需在真机验证 |
| 仿真下初始化总在"气缸到位 / 料盒到位"这类读输入的地方超时 | 仿真 IO 没配联动规则 / 仿真默认值的输入恒为 false | 在 Config.xlsx「IO点位」填 联动输出 / 仿真默认 后重新生成 `IoSignalConfig.cs`，并确认 App 里注册了 `IIOSignalConfig`；临时可在 IO 调试页点输入手动切换 |
| 真机某个感应器读数不对 / 一直亮，但线路正常 | 该输入被屏蔽了（重启后保留），报警列表有 `HW_IO_OVR_001`，启动日志逐条列出 | IO 调试页红框端口右键「恢复正常」，或点「全部恢复」 |
| IO 调试页右键安全门 / 急停输入提示不能屏蔽 | 安全门监控输入和安全钥匙一律拒绝，否则监控会被覆盖值骗过 | 用安全门屏蔽参数或安全钥匙 |
| IO 调试页手动改门锁输出被写回（日志"门锁输出与期望不一致，重新写出"） | 锁输出由 Monitor 每 500ms 对账 | 调试页点「门锁手动接管」（`TrySetLockManualOverride`，仅无上锁许可时允许；离开页面、预上锁、取得许可时自动收回）。页面按 `GetDoorLockOutputs()` 自动识别，无门锁的项目/板卡不显示 |
| 模拟量挂到 IO 模块下后读数全是通讯失败 | 挂 IO 模块**不继承节点号**，`NodeId` 仍按模拟量设备自己的配置 | 在模拟量设备参数里单独填 `NodeId`（留空 = 板卡本体 AD/DA） |
| 模拟量设备报"所在板卡不支持模拟量" | 父设备（或 IO 模块所在的板卡）没实现 `IAnalogCard` | 检查 `ParentDeviceId`；自定义板卡需实现 `IAnalogCard` + `IAnalogCarrier`（`AnalogCard => this`） |
| AO 写出返回 false、硬件没动 | 值超出通道 `OutputMin/OutputMax`，按设计拒绝写出（不截断），日志有"已拒绝写出" | 调整业务计算或通道限幅 |
| 停机后比例阀等 AO 仍保持输出 | 框架不自动写安全值 | 在机构 `InternalStopAsync` / 工站 `OnPhysicalStopAsync` 里显式 `await ApplySafeOutputsAsync()`；掉线保障在模块硬件上配置 |
| 自己实现的模拟量设备卡 UI | 在同步读里做了网络/串口 I/O | 同步读契约上不得阻塞：通讯类设备用后台扫描维护缓存，同步读只读缓存 |
| 想用 ImageSharp 处理图片，或让 NPOI 处理外部来源的图片（尤其 TIFF） | ImageSharp 2.1.11（NPOI 2.7.6 带入）有 5 条已知漏洞，2.x 无修复版；`Directory.Packages.props` 按"只插本机相机 PNG"的用法评估后用 `NuGetAuditSuppress` 屏蔽了告警 | 先撤掉屏蔽重新评估（理由逐条写在 `Directory.Packages.props`）；修复版 3.2+ 改用 Six Labors Split License，且 NPOI 2.7.6 按 2.x 编译 |
| `dotnet publish` Shell / SecsGem 服务报"必须指定目标框架"（NETSDK1129） | 框架仓库的 exe 是 net8 + net10 双目标，带 `-r` 发布时不能自动选 | 加 `-p:PFDotNet=8` 或 `-p:PFDotNet=10`（安装包脚本已按 `APP_DOTNET_VERSION` 自动传） |
| net10 下某个页面一打开就崩，`XamlParseException` 指向资源字典 | .NET 10 起 DynamicResource 资源类型用错（如要 `Color` 给了 `SolidColorBrush`）由记日志改为抛异常，net8 下同一处只是静默回退 | 改资源定义或引用处的类型；新页面要在 net10 下打开过一次 |
| 自写硬件 ParamViewMapper 后担心冲掉其他连接参数 | Mapper 提取时只写自己视图里的键 | 无需处理：`CommonChangeParamDialogViewModel` 确认时统一补回"原来有、提取结果没有"的键（`AxisParam` / `Channels` 等）。Mapper 只要对自己编辑的键**总是写出**（空也写空串）即可 |
