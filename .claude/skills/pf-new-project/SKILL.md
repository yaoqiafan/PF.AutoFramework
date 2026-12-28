---
name: pf-new-project
description: 用 PF.AutoFramework 开一个新设备项目（或接手一个刚用 VS 扩展向导生成的项目）时的总流程与核对清单：需求问清、项目身份（ProjectName / 互斥体 / 安装包 APP_ID）、Config.xlsx 配置表、硬件与通讯工厂、是否启用 SECS/GEM、安全门与三色灯、替换模板示例工站、界面、仿真验证、打包交付。新项目起步、或用户问"新项目要做哪些事 / 还缺什么配置"时加载。
argument-hint: "[项目名或需求概述]"
---

# 新项目开发流程（总纲）

> 源文件只在框架仓库 `.claude/skills/pf-new-project/` 维护；业务项目里的这份由 NuGet 包 `PF.AutoFramework.AgentSkills` 编译时同步，**不要在业务项目里修改**。
>
> 本文是总纲，细节交给专项规范：工站 / 模组 / 主控 → `pf-new-station`；新硬件 → `pf-new-device`；报警码 → `pf-add-alarm`；参数 / 配方 → `pf-params`；页面 → `pf-ui-page`；SECS/GEM → `pf-secsgem`；完成后自查 → `pf-review`；之后升级框架 → `pf-upgrade`；现场问题 → `pf-troubleshoot`。
>
> **助手点不了 VS 菜单**。下文标「VS：」的步骤（向导、生成配置代码、脚手架、打包、更新包版本…）由用户在 VS 里执行；助手负责告诉用户该点哪个命令、核对结果、改不属于生成器管的代码。

## 0. 先问清（缺哪项就问哪项，不要猜）

| # | 问题 | 影响 |
|---|---|---|
| 1 | 项目名（英文，全机唯一，如 `KLT_DualWorkstation`） | `ProjectName` = 配置目录名；向导里输入的"工站名"同时决定 `PF.WorkStation.<名>` 项目名 |
| 2 | 工位 / 工站 / 模组划分，工站间如何交接（同步信号） | 工站与信号设计，见 `pf-new-station` |
| 3 | 硬件清单：运动卡、轴、数字 IO、模拟量、相机、扫码枪、光源、三色灯、仪表；各自型号 / 通讯方式（网口、串口、EtherCAT） | 硬件工厂、通讯实例、是否需要供应商 SDK 包、是否要新写设备类（`pf-new-device`） |
| 4 | **是否对接 Host（SECS/GEM）**；对接的话要哪些报文、CEID / VID / 远程命令清单 | 决定 `UsesSecsGemService` 与第 5 节两条路径之一 |
| 5 | 面板按钮（启动 / 暂停 / 复位 / 急停）、安全门数量、**是否有门锁、是否锁定监控型开关**、是否有安全钥匙（屏蔽输入）、光幕 | Config.xlsx「面板监控点位」「安全门屏蔽输入」 |
| 6 | 三色灯 / 蜂鸣器输出点位 | Config.xlsx「三色灯」 |
| 7 | 配方：哪些参数随产品切换 | `<项目>RecipeParam` |
| 8 | 视觉：是否用 Halcon；图片保存路径与保留期 | `RegisterVisionServices` / `PF.Modules.Halcon`；`E_Params.CameraImageSavePath` 等 |
| 9 | 生产数据：要记录 / 导出哪些字段，是否上传 MES | `IProductionDataService.RecordAsync<T>` 的 POCO |
| 10 | 同一台工控机是否还装别的 PF 项目 | 项目名唯一性；装了 SECS 的项目只能有一个（服务全机唯一） |
| 11 | 界面语言、字体、开机是否直接超级用户 | `Languages\`、字体包、`AutoLoginSuperUser` |

## 1. 创建（VS）
1. VS：新建项目 →「PF AutoFramework 工站项目 (VSIX)」→ 输入工站名；已有 Config.xlsx 就在向导里导入（没有就先「导出样例表格…」拿一份）。
2. 生成结果固定：`PF.AutoFramework.slnx`、`PF.Application.Shell`、`PF.WorkStation.<名>`、`PF.WorkStation.<名>.UI`、`Installer\`、`Setup-LocalDev.bat`。Shell 名称固定，**不要改**（打包脚本、模块复制目标都按它找）。
3. `git init`，确认 `.gitattributes` 有 `*.bat text eol=crlf`（模板已带）、`.gitignore` 有 `local-dev.props` / `LocalDev.slnx`。
4. VS：右键解决方案「PF: 更新私包版本号…」把 PF 包升到私有源最新稳定版（模板钉的版本可能落后）。

## 2. 项目身份（逐项核对，缺一项都会在现场出事）
| 项 | 位置 | 要求 |
|---|---|---|
| `ProjectName` | `PF.Application.Shell\App.xaml.cs` | 模板已按工站名生成。**必须是字符串字面量、全机唯一**；删掉或与别的项目同名 → 两个项目共用配置目录，启动时互相清空参数表 |
| `AppMutexId` | 同上 | 模板生成时已是新 GUID；从别的项目复制代码时别把对方的带过来 |
| `APP_ID` / `APP_NAME` / `APP_PUBLISHER` | `Installer\installer.conf` | 向导已换新 `APP_ID`；用 VS「PF: 打包配置…」核对。`PROJECT_NAME` 留空（从源码读取） |
| 软件版本 / 公司 | 根 `Directory.Build.props` 的 `<Version>` / `<Company>` | 标题栏版本徽章与安装包版本取这里 |
| 产品图 / 简介 / 说明书 | `MainWindowViewModel` 重写 `ProductImagePath` / `ProductDescription` / `UserManualPath` | 首页显示 |

## 3. Config.xlsx（配置代码的唯一来源）
放在解决方案根，随代码提交。VS：右键解决方案「PF: 生成配置代码(Config.xlsx)」→ **先校验** → 按项生成。

| Sheet | 生成到 | 备注 |
|---|---|---|
| IO点位 | `CostParam\E_IOName.cs` | 名称即代码里的枚举成员 |
| 报警码 | `CostParam\AlarmDefinitions.cs` | 规则见 `pf-add-alarm` |
| 系统参数 | `CostParam\EnumParams.cs`（`E_Params`） | 安全门屏蔽参数键也在这里 |
| 业务枚举 | `CostParam\BusinessEnums.cs` | 设备名枚举（轴名等）放这里 |
| 工站 | `CostParam\E_WorkStation.cs` | |
| 面板监控点位 / 安全门屏蔽输入 | `CostParam\PanelIoConfig.cs` + `HardwareInputTypeExtension.cs` | 只有 `ScanGroup=Safety` 的行能配门锁 / 屏蔽输入 |
| 三色灯 | `CostParam\TowerLightDoWriterConfig.cs` | |
| IO点位 · 仿真默认 / 联动输出 / 联动延时(ms) | `CostParam\IoSignalConfig.cs` | 可选列，只填输入行：气缸到位填它跟随的阀（`!阀` 取反），物料到位类填仿真默认 亮。不填则仿真初始化会卡在读这些输入的地方。App 里 `RegisterSingleton<IIOSignalConfig, IoSignalConfig>()`（模板已带） |
| 硬件设备 / 硬件连接参数 / 通讯实例 / 通讯连接参数 / 附加命名空间 | Shell 的 `DefaultParameters.cs` | 「实现类」= 工厂 key |

- 生成文件头有"由 Config.xlsx 生成，请勿手改"。**要改这些内容就改表再生成**；助手不手改生成文件（下次生成整份覆盖，改动无声丢失）。确需临时手改时明确告诉用户并提醒回填表格。
- 生成器整份覆盖：只改了一张表就只生成那一项。
- 不在表里管的（工厂注册、机构 / 工站 / 主控、UI）才手写。

## 4. 硬件与通讯
1. 框架标准设备（`HardwareKeys` / `CommunicationKeys`）的工厂自动注册（PF.Application.Base ≥ 2.5.0），表里照名称填即可；其余「实现类」（老版本则是全部）要在 `App.xaml.cs` 有对应工厂：硬件 `RegisterHardwareFactories`，通讯 `RegisterCommunicationFactories`（先于硬件执行，硬件闭包可 `commManager.GetCommunication<T>(InstanceId)`）。模板里注释掉的扫码枪 / 相机 / 三色灯示例可直接取用。**工厂 key 与表里拼写必须一字不差**，否则该设备静默不实例化。
2. 框架没有的设备 → `pf-new-device`（VS：「PF: 新建硬件设备(Device)…」出骨架）。
3. 厂商原生库（海康 HCNetSDK 等）→ VS：「PF: 添加供应商 SDK 包引用…」装 `PF.Vendor.*`，不要手拷 DLL；进程 x64。用 Halcon → 引用 `PF.Vision.Halcon` / `PF.Modules.Halcon`，实现 `RegisterVisionServices` 并 `AddModule<HalconModule>()`。用 VisionMaster → 引用 `PF.Vision.VisionMaster` / `PF.Modules.VisionMaster`，`RegisterVisionServices` 里 `containerRegistry.AddVisionMaster(默认配置)`，`ConfigureModuleCatalog` 里 `AddModule<VisionMasterModule>()`（「系统调试 → VisionMaster 调试」页：改实例配置、导入本地图片执行、看结果叠加）；用到它的模组 `RegisterResource(instance)`。目标机须装 VisionMaster 运行时并授权，整机最多一个非仿真实例。
4. `RegisterIOMappings` 里 `RegisterInputEnum<E_InPutName>("<IO设备ID>")` 的设备 ID 要与「硬件设备」表一致（模板是 `IO_Collector`）。多块 IO 各注册一次。
5. 首次运行全部设备设为仿真（表里「仿真」列），先把流程跑通再逐台上真机。

## 5. SECS/GEM：二选一，必须明确
**A. 用 SECS/GEM**
- 保持 `UsesSecsGemService` 默认 `true`。开发机与现场都先装 **PF SecsGem 托盘安装包**（服务全机唯一、端口 6800，不随项目打包，`installer.conf` 保持 `SERVICE_COUNT=0`）。
- 链路配置（HSMS IP / 端口 / DeviceID / 超时）在托盘「管理界面 → 链路配置」改；VID / CEID / 报表 / 命令在本项目 SECS 调试页或 Excel 导入。
- 报文处理写在 `Mechanisms\<项目>SecsGemModel.cs`，按 `pf-secsgem`。
- 一机多项目：只有最后装托盘时绑定的项目能用 SECS，其余项目必须走 B。

**B. 不用 SECS/GEM**（模板默认带 SECS，以下要全部做完，漏一项启动即崩或弹告警）
1. `App.xaml.cs` 加 `protected override bool UsesSecsGemService => false;`
2. 删掉 `RegisterMechanismsAndStations` 里 `<项目>SecsGemModel` 的注册、`InitializeMechanismsAsync` 名单里的它（主窗口注入全部 `IMechanism`，留着注册就会因缺 `ISecsGemManager` 解析失败）。
3. `MainWindowViewModel`：删掉构造里 `Resolve<IMechanism>(nameof(<项目>SecsGemModel))`、两个 SECS 状态栏项及 `PollDeviceStatuses` 里的 SECS 段。
4. `UIModule.cs` 删 `<项目>SecsGemModelDebugView` 的导航注册；删除 `Mechanisms\<项目>SecsGemModel.cs`、`Mechanisms\SeceGemBase\`、对应调试 View / ViewModel、`Converters\ControlStateStatusConverter.cs`。
5. `ConfigureModuleCatalog` 的 `AddModule<SecsGemModule>()` 可删（框架也会按开关拦下）。
6. 编译通过后仿真启动一次，确认无 SECS 相关告警、配置目录下不生成 `SecsGemConfig.db`。
- 理由：不关开关时，启动会校验本机 `SecsGemService` 归属，别的项目装过服务就弹告警并建议"接管服务"，照做会抢走别人的服务。

## 6. 安全与面板
- 「面板监控点位」配好后，主控构造必须把 `IHardwareInputMonitor`、`IHardwareManagerService` 传给 `base(...)`（模板已传），否则门锁从不上锁。
- 锁定监控型开关（`信号仅上锁有效`）必须配门锁输出；工站开门窗口结束用 `await ArmSafetyDoorAsync(...)`，见 `pf-new-station`。
- 安全钥匙用常开生效；常闭生效 = 断线即屏蔽，需用户知悉。
- 三色灯：`ITowerLightDoWriterConfig` 已在模板注册；用 CTS 灯控之类设备时改走对应硬件工厂。
- 仿真模式下 Safety 扫描与门禁检查都跳过，**门锁行为只能真机验证**，交付前列入现场验证项。

## 7. 业务代码
1. 模板自带示例 `<项目>FeedingModel` / `<项目>DetectionModule` / `<项目>FeedingStation` / `<项目>DetectionStation` 及示例信号 `WorkStationSignals`、示例 IO / 参数。**按需求改名或删除重写**，不要在示例上堆业务；删的时候连同 `App.xaml.cs` 注册、初始化名单、`UIModule` 导航、调试页一起删。
2. 新模组 / 工站 / 主控信号 → `pf-new-station`（VS：「PF: 新建机构 / 工站…」出骨架）。
3. 新报警码 → `pf-add-alarm`。
4. 配方参数写 `<项目>RecipeParam`；自定义 POCO 参数必须 `RegisterParamType<实体, 模型>()` 或写进 `GetSystemDefaults()`，否则重启后被参数清理删掉。
5. 生产记录 POCO 用 `IProductionDataService.RecordAsync<T>()`。
6. 界面复位按钮调 `RequestSystemResetAsync()`，不调 `ResetAllAsync()`。
7. 每日任务（磁盘预警 / 图片清理）依赖 `E_Params.CameraImageSavePath` 等参数，不需要就从 `RegisterProjectDailyTasks` 删掉，别留着读空参数。

## 8. 界面
- 首页 `HomeView`、配方页按需改；新页面导航 key 与 `[ModuleNavigation]` 的 `ViewName` 一致。
- 文案用 `{DynamicResource App.Xxx}`，中文写进 `Languages\App.zh-CN.xaml`，其他语言在 `RegisterAppLanguages()` 注册。
- 换字体用 VS「PF: 切换界面字体…」（要同时改三处）。
- 开机默认操作员登录；确需旧行为才重写 `AutoLoginSuperUser => true`，先和用户确认。

## 9. 运行验证（仿真）
1. 编译 0 错误；F5（附加调试器会自动超级用户登录）。
2. Splash 全部机构初始化成功；主界面状态栏正常。
3. 看 `D:\PF_Logs\` 当天日志：无"参数类型…未注册"、无意外的"[参数清理]"删除、无工厂未注册导致的设备缺失。
4. `D:\PFConfig\PFAutoFrameWork\<ProjectName>\` 已生成且名字正确。
5. 调试页逐个手动初始化模组、走点位；工站初始化 → 启动 → 暂停 → 恢复 → 停止 → 复位全走一遍；故意触发一个报警确认报警页有码、能复位。
6. 不用 SECS 的确认第 5 节 B-6；用 SECS 的确认托盘里能看到本机通道已连接。

## 10. 打包交付
1. VS：「PF: 打包配置…」核对应用名、`APP_ID`、版本、RID（x64）、配置隔离显示的目录名。
2. VS：「PF: 打包生成安装包(EXE)」（一律走 NuGet 模式，联调状态也不会打进框架源码）。交付前确认用到的框架改动都已发布成 NuGet 包，否则安装包里是旧版框架。
3. 现场部署顺序：（用 SECS 时）先装 PF SecsGem 托盘 → 再装主程序。老机台从旧布局升级先跑 `Installer\Migrate-Config.ps1`。
4. 交付清单附上：真机待验证项（门锁、安全钥匙、模拟量、各设备实连）、设备 IP / 串口表、SECS 链路参数。

## 11. 完成前自查
- [ ] `ProjectName` 字面量、全机唯一；`AppMutexId`、`APP_ID` 是本项目自己的
- [ ] Config.xlsx 已校验、生成文件未被手改；表里每个实现类都有工厂
- [ ] SECS 二选一已落实（B 路径 6 项全做）
- [ ] 模板示例工站 / 模组 / 信号已替换或删干净，注册、初始化名单、导航三处一致
- [ ] 主控 `base(...)` 传了输入监控与硬件管理；门锁 / 屏蔽输入配置与现场一致
- [ ] 仿真全流程跑通，日志无参数清理 / 未注册告警
- [ ] 安装包配置核对完毕，真机验证项已列给用户
- [ ] 按 `pf-review` 过一遍
