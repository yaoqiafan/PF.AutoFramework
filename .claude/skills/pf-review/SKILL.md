---
name: pf-review
description: 按 PF.AutoFramework 的框架约束审查改动：状态机与钩子、取消令牌、同步信号、报警与清除、设备生命周期、DI 注册与导航 key、参数持久化、配置路径、安全门、SECS/GEM、生成文件与包版本。用户要求 review / 检查 / 自查 PF 项目代码，或其他 pf- 规范的"完成前自查"要求时加载。只报告问题，不擅自修改。
argument-hint: "[范围：文件 / 目录 / 提交区间，默认当前未提交改动]"
---

# PF 框架约束审查

> 源文件只在框架仓库 `.claude/skills/pf-review/` 维护；业务项目里的这份由 NuGet 包 `PF.AutoFramework.AgentSkills` 编译时同步，**不要在业务项目里修改**。
>
> 本审查只查**框架特有的约束与陷阱**（通用 C# 风格不在范围内）。发现问题列出来，**不擅自改代码**；用户要求修复再改。

## 1. 确定范围
- 默认：`git diff HEAD` + 未跟踪文件；用户给了文件 / 目录 / 提交区间就按给的。
- 按改动内容挑相关章节（第 3 节），涉及哪类就**先读对应专项规范的红线**：工站 / 模组 / 主控 → `pf-new-station`；设备 → `pf-new-device`；报警 → `pf-add-alarm`；SECS → `pf-secsgem`；参数 / 配方 / 持久化 → `pf-params`；界面页面 → `pf-ui-page`；新项目配置 → `pf-new-project`；包版本升级 → `pf-upgrade`。
- 只看 diff 不够时读完整文件（如钩子里调了什么、注册与 key 是否成对）。

## 2. 输出格式
按严重程度排序，每条：
```
[严重|一般|建议] 文件:行号 — 问题
  原因：违反哪条约束 / 会导致什么现场后果
  建议：怎么改（一两行）
```
- **严重**：会导致停机不安全、状态机卡死、数据丢失、启动崩溃、报警丢失或误复位。
- **一般**：功能错误但不危险、现场难排查。
- **建议**：风格 / 可维护性，最多列 5 条。
- 拿不准的标"需确认"并说明要确认什么，不当成结论。没有问题就明确说"未发现框架约束问题"，并说明查了哪些章节。

## 3. 检查项

### A. 工站 / 主控状态机
- [ ] 重写了 `ExecuteInitializeAsync` / `ExecuteResetAsync`（应重写 `OnInitializeAsync` / `OnResetAsync`）
- [ ] 钩子里调 `Fire` / `RaiseAlarm` / `ResetAlarm`（钩子内失败只抛异常）
- [ ] 触发 `Start` / `Resume` 用了同步 `Fire()`（必须 `await FireAsync()`）
- [ ] `ProcessNormalLoopAsync` / `ProcessDryRunLoopAsync` 会 `return` 或抛 `NotImplementedException`（不支持的模式也要 `await Task.Delay(Timeout.Infinite, token)`）
- [ ] 循环不是 `while (!token.IsCancellationRequested)`；出现 `_pauseEvent` 之类自造暂停
- [ ] 异常步序 < 100000，或错误步没有 `RaiseAlarm`、没有 `default` 分支兜底未定义步序
- [ ] `GetMechanisms()` 返回类型 / 内容不对；回零后没 `ResumeHealthMonitoring()`
- [ ] 工站暂停钩子里调 `SetSafetyDoorEnabled(false)`；关开门窗口用同步 `SetSafetyDoorEnabled(true)` 而不是 `await ArmSafetyDoorAsync(...)` 并判断返回值
- [ ] 主控构造没把 `IHardwareInputMonitor`、`IHardwareManagerService` 传给 `base(...)`
- [ ] 子类自己处理 SafeDoor 输入并 `PauseAll()`（应交给基类或 `HandleSafetyBreach`）

### B. 取消与异步
- [ ] 业务 / 机构 / 设备的异步方法没接 `CancellationToken`，或拿到了却没往下传（`Task.Delay`、`WaitAsync`、运动等待）
- [ ] `catch (Exception)` 吞掉了 `OperationCanceledException`（应先 `catch (OperationCanceledException) { throw; }`）
- [ ] `async void`（事件处理器以外）；`.Result` / `.Wait()` / `GetAwaiter().GetResult()` 阻塞（尤其 UI 线程与同步读接口）
- [ ] 后台 `Task.Run` / 火并忘的任务没有 try-catch 记日志
- [ ] 订阅事件只 `+=` 不先 `-=`（重连 / 重复初始化会挂多份）；页面 VM 订阅静态事件不在 `Destroy` 退订

### C. 同步信号（`IStationSyncService`）
- [ ] 在工站里 `Register` 信号（只能在主控构造函数）；重复注册
- [ ] `WaitAsync` / `Release` 的 scope 与注册时不一致；带 scope 的信号用了基类 `WaitSyncAsync`（它只认 global）
- [ ] 复位后没重置信号（主控 `OnAfterResetSuccess`、初始化钩子 `ResetScope`）；`ResetAll` 前没先停工站
- [ ] 一个信号有多个等待者却按单次 `Release` 设计

### D. 报警
- [ ] 裸字符串报警码 / 未登记 `[AlarmInfo]` 的码 / 报警码放在动态加载的模块程序集
- [ ] 改了已发布报警码的字符串或 MessageID 含义
- [ ] 程序自动恢复用了 `ClearAlarm`（应 `ClearAlarmAutomatically`，否则会无人操作时复位工站）
- [ ] 界面复位按钮直接调 `ResetAllAsync()`（应 `RequestSystemResetAsync()`）
- [ ] 无码报警（`TriggerAlarm()` 无参）当作真实报警用
- [ ] 模组里直接触发报警而不是返回 `MechResult.Fail`

### E. 机构与设备
- [ ] 构造函数里 `GetDevice` / 连接硬件 / 调 SDK
- [ ] 取到设备没 `RegisterHardwareDevice`；有轴没 `EnsurePointsExist<TEnum>`；有模拟量没 `EnsureAnalogChannelsAsync`
- [ ] 停机路径没切断危险源（`InternalStopAsync` / `OnPhysicalStopAsync`），AO 没 `ApplySafeOutputsAsync()`
- [ ] 设备自写重试循环 / 连接锁；`InternalConnectAsync` 吞异常却返回 true
- [ ] `UpdateAutoClearableHealth` 第一个参数传成"已连接"；锁存型故障用了自动消警
- [ ] 同步读接口里做网络 / 串口 I/O；收发没串行化
- [ ] 网口 / 串口设备自开 Socket / SerialPort 而不复用通讯实例；手拷原生 DLL 而不用 `PF.Vendor.*`
- [ ] 调试页手动初始化模组用了 `InitializeAsync()`（应 `InitializeStandaloneAsync()`）
- [ ] 模组为了协同动作直接调另一个模组的运动方法（应放进工站或例程；只读数据、调数据 / SECS 这类服务型模组不算）
- [ ] 调试页 / 静态类里跑多步跨模组流程，自己判一次整机状态就开跑（应继承 `MachineRoutine`、经 `IRoutineRunner.RunAsync` 执行，运行期间主控被占用）；例程 `OnAbortAsync` 没停轴，或例程里吞了 `OperationCanceledException`

### F. 注册、导航、配置
- [ ] `[MechanismUI]` / `[StationUI]` / `[HardwareUI]` / `[ModuleNavigation]` 的 ViewName 与 `RegisterForNavigation` key 不一致
- [ ] 新机构 / 工站没注册、没带 serviceKey、不在 `InitializeMechanismsAsync` 名单；删除时三处没删干净
- [ ] 硬件工厂 key ≠ 配置「实现类」≠ 参数映射器 `ImplementationClassName`
- [ ] 自定义 POCO 参数没 `RegisterParamType<实体, 模型>()`（泛型顺序实体在前）或不在默认参数集（重启后被清理）
- [ ] 值类型参数用 `GetParamAsync<int>(name, 默认值)` 指望回退（参数缺失时返回 0，应读 `int?`）；新系统参数没填默认值
- [ ] 改名 / 删除现场在用的参数或配方字段；配方新字段没加进 `DeepClone`
- [ ] 新页面没 `DefaultPermissions.RegisterViews`（只有超级用户看得到）；页面 VM 的 `Destroy` 没停定时器 / 退订事件；`IsNavigationTarget` 与 `KeepAlive` 不一致
- [ ] 静态字段初始化器里用了 `ConstGlobalParam.ConfigPath`（应 `=>` 属性）；硬编码 `D:\PFConfig\...` 路径
- [ ] JSON 配置 / 数据文件用 `File.WriteAllText` 直接覆盖（应 `AtomicFile.WriteAllText`）
- [ ] `ProjectName` 被删、改成非字面量或与别的项目重名
- [ ] 手改了 Config.xlsx 生成的文件（文件头"由 Config.xlsx 生成，请勿手改"）
- [ ] csproj 里写了包版本号（版本只在 `Directory.Packages.props`）

### G. SECS/GEM（有改动才查，细节按 `pf-secsgem` 红线）
- [ ] 初始化顺序不是 参数 → 依赖 → 先 `-=` 再 `+=` 订阅 → 连接
- [ ] W 位报文有分支没应答 / 应答 SystemBytes 不对；处理放在接收线程同步执行
- [ ] 命令模板没克隆就改；`SendMessageAsync` 断线时未处理异常
- [ ] `UsesSecsGemService=false` 时仍注册 / 解析依赖 `ISecsGemManager` 的机构或 VM
- [ ] 新增本机通道帧没遵循"[命令][JSON][0x0A]"、加了二进制长度头

### H. 框架仓库专属（只在框架仓库审查时查，流程见 `pf-framework-change`）
- [ ] 上层依赖下层之外的方向；`PF.Infrastructure` 引入 Prism；`PF.Core` 引入外部依赖
- [ ] 改了包内容却没升 `<Version>` / 没写 `PackageReleaseNotes`；子包升号 Meta 没跟（发版按 `/pf-release`）
- [ ] 改了 `.claude/skills/pf-*` 规范却没升 `PF.AutoFramework.AgentSkills` 版本
- [ ] 删改了已发布的公开成员 / 接口加了无默认实现的成员 / 改了默认行为却没写进发布说明
- [ ] Demo、VS 扩展模板、`AGENTS.md` 陷阱表、相关 pf- 规范没跟着改
- [ ] 修改了 GBK 编码的老文件导致乱码

## 4. 收尾
- 汇总：严重 / 一般 / 建议各几条，查了哪些章节、哪些因无相关改动跳过。
- 需要真机才能验证的点（门锁、安全钥匙、模拟量、设备实连）单独列出。
- 用户要求修复时按条修，修完对改过的地方重新按本清单过一遍。
