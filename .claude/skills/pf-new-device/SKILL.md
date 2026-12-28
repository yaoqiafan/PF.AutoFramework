---
name: pf-new-device
description: PF.AutoFramework 接入新硬件设备的流程：继承 BaseDevice（或 BaseAxisDevice / BaseIODevice / 模拟量）写设备类、连接 / 断开 / 复位 / 健康检查钩子、仿真、报警与自动消警、硬件工厂注册（ImplementationClassName）、Config.xlsx 硬件表、通讯实例复用（TCP / 串口 / Modbus）、参数编辑视图（ParamViewMapper）、[HardwareUI] 调试页、厂商 SDK 包。新增或改造设备驱动、接入新型号相机 / 扫码枪 / 光源 / 仪表 / 板卡时加载。
argument-hint: "[设备型号 / 通讯方式]"
---

# 新硬件设备

> 源文件只在框架仓库 `.claude/skills/pf-new-device/` 维护；业务项目里的这份由 NuGet 包 `PF.AutoFramework.AgentSkills` 编译时同步，**不要在业务项目里修改**。

## 0. 先问清
1. **型号与通讯方式**：网口（TCP 协议 / 厂商 SDK）、串口、Modbus RTU / TCP、EtherCAT（挂运动卡）、厂商 SDK + 原生 DLL。
2. **放哪一层**：多个项目会用到的通用设备 → 框架 `PF.Infrastructure\Hardware\`（框架维护者改，随包发布）；只这个项目用 → 业务项目 `PF.WorkStation.<项目>\Hardware\`。**在业务项目里不要复制一份框架设备类去改**，缺功能记下来交给框架维护者。
3. **是否已有**：先在框架现有实现类里找（见第 1 节表），有就只做配置，不写代码。
4. 能对应哪个标准接口（扫码 `IBarcodeScan`、光源 `ILightController`、智能相机 `IIntelligentCamera`、IO `IIOController`、轴 `IAxis`、模拟量 `IAnalogIOController`）。实现标准接口，机构代码才能按接口取用、换型号不改业务。
5. 设备侧错误要不要报警、哪些会自行恢复（断线）、哪些要人工复位（设备故障码）。
6. **是不是硬件**：外部软件进程、算法引擎、服务、纯通讯链路**不做成设备**（会出现在硬件配置和硬件调试树里，而且硬件热重载会把它释放重建）。这类对象实现 `PF.Core.Interfaces.Monitoring.IMonitoredResource`，通常继承 `PF.Infrastructure.Monitoring.MonitoredResourceBase`（报警、防抖自动消警、健康检查循环、按持有者抑制、复位模板，语义与 `BaseDevice` 一致）：
   - 工站离不开它 → 用它的模组 `RegisterResource(resource)`（工站停下、复位时恢复，见 `pf-new-station`）；
   - 不属于工站、只需提示 → `IMonitoredResourceRegistry.Register(resource)`（只报警不停线，报警 Source = `ResourceId`，人工清除后调它的 `ResetAsync`）。两种只选一种。
   - `ResetAsync` 约定：**没报警时立即返回 true**；有报警时等真正恢复才返回。健康检查只在就绪状态做（`IsHealthCheckActive`），启动中不查；启动失败用返回值让模组初始化失败。
   - 现成的例子：海康 VisionMaster 已做成这类资源（包 `PF.Vision.VisionMaster`，`IVisionMasterManager` / `IVisionMasterService`），**不要再写 VisionMaster 设备类**。VisionMaster 方案里用到的相机由 VisionMaster 打开，不要再在硬件表里配同一台相机（序列号重复会报 `VM_CAM_001`）。

## 1. 框架已有实现类（工厂 key = Config.xlsx「硬件设备」表「实现类」）
运动卡 `LTDMCMotionCard`；轴 `EtherCatAxis`；IO `EtherCatIO`；辅助编码器 `EtherCatAuxEncoder`；模拟量 `EtherCatAnalogIO`；扫码 `HKBarcodeScan` / `MvCodeReaderBarcodeScan` / `KeyenceBarcodeScan`；智能相机 `KeyenceIntelligentCamera` / `KeyenceIntelligent_IVCamera`；网络摄像机 `HikNetworkCamera`；光源 `CTS_LightController` / `HikComLightController`；采集卡 `HikFrameGrabberCard`；线阵相机 `HikLineScanCamera`。
通讯实例（`RegisterCommunicationFactories`）：`TcpServer` / `TcpClient` / `SerialPort` / `ModbusRtuMaster` / `ModbusTcpMaster` / `FileTransferChannel`。
以上工厂由框架自动注册（PF.Application.Base ≥ 2.5.0），项目里**不用再写**；代码里引用名称用 `PF.Core.Constants.HardwareKeys` / `CommunicationKeys`，注释里写了各自的连接参数。要改某个标准设备的创建方式，在 `App.xaml.cs` 用同名再注册一次即可覆盖。更早的版本仍需逐个在 `App.xaml.cs` 注册。

## 2. 写设备类
VS：右键工站业务项目「PF: 新建硬件设备(Device)…」出骨架（设备类 + 调试 VM / View，顶部注释列出剩余三步注册）。按骨架改，遵守：

**生命周期（`BaseDevice` 已封装，子类只写物理动作）**
- 构造函数签名 `(deviceId, deviceName, isSimulated, ILogService logger, …设备参数)`，`: base(deviceId, deviceName, isSimulated, logger)`；构造里**只存参数、设 `Category = HardwareCategory.X`**，不开连接、不调 SDK。
- `InternalConnectAsync`：建立连接，失败**返回 false 或抛异常**，不要吞掉——基类重试 3 次（间隔 2s），用尽后自动报 `DeviceConnectFailed`。不要自己写重试循环。
- `InternalDisconnectAsync`：释放连接、退订事件；要能重复调用。
- `InternalResetAsync`：清设备侧报警 / 重新握手；仿真下基类不调。
- 订阅通讯 / SDK 回调一律"先 `-=` 再 `+=`"（连接会重试、可反复连断，只加不减会挂多份回调）。
- 不要自己加连接锁：`ConnectAsync` / `DisconnectAsync` 基类已互斥。设备内部的"发一条等一条"收发需要自己的 `SemaphoreSlim(1,1)` 串行化。

**仿真**
- 仿真由基类拦截：`IsSimulated` 时不进 `InternalConnectAsync`、断开时也不调 `InternalDisconnectAsync`（按连接时的模式判断）。
- 需要虚拟状态时重写 `InternalConnectSimulatedAsync`；业务方法里 `if (IsSimulated)` 返回合理的假数据（不要返回会让流程卡死或报警的值）。
- 进程级 SDK（一个进程只能 Init 一次的）要做引用计数，且仿真连接不计数——见基类注释里的"单边错账"。
- 数字 IO（继承 `BaseIODevice`）不用自己做仿真：读写会经 `IIOSignalOverrideService`（联动规则、仿真默认值、输入屏蔽）。自己写的 IO 设备不继承 `BaseIODevice` 时，实现 `IIOSignalHost` 并在读输入时先调 `TryResolveInput`，否则屏蔽和仿真联动对它无效。

**健康检查与报警**
- 重写 `InternalCheckHealthAsync` 读设备状态（默认 1000ms，仿真 ×5，可重写 `HealthCheckIntervalMs`）；**这里不能阻塞太久**，带 token。
- 会自行恢复的（断线→重连）：`UpdateAutoClearableHealth(faulted: 未连接, code, msg)`——第一个参数是"是否故障"，传反了会连着报警、断了消警。
- 锁存型（设备故障码、过载）与事件型（超时）：`RaiseAlarm(code, msg)`，由复位清除，**不要**自动消警。
- 报警码用 `AlarmCodes.Hardware.*` 现有码，或按 `pf-add-alarm` 新增；不要写裸字符串。
- 健康检查被机构初始化抑制是正常的（工站回零后恢复），不要在设备里绕过。

**同步 / 异步**
- 业务方法提供 `async` + `CancellationToken`；同步读（如模拟量 `ReadXxx`）**不得阻塞**，通讯类设备用后台扫描维护缓存、同步读只读缓存。
- 写输出越限按设计拒绝并返回 false，不偷偷截断（模拟量同此）。

## 3. 通讯复用（网口 / 串口 / Modbus 设备优先这么做）
- 不在设备里自己 `new Socket` / `new SerialPort`：在 Config.xlsx「通讯实例」配一条（`TcpClient` / `SerialPort` / `ModbusRtuMaster` …），设备连接参数里放 `CommInstanceId`，工厂里 `commManager.GetCommunication<ISerialCommunication / IClient / …>(id)` 取出后注入设备（照 `HikComLightController`）。好处：通讯调试页能看收发、参数统一管理、Modbus 已处理帧间静默与重连。
- 设备的 `InternalConnectAsync` 负责打开这条通讯（`OpenAsync` 等），`InternalDisconnectAsync` 关闭；健康检查读通讯实例的 `Status`。
- 同一条串口 / Modbus 总线挂多台设备时，多个设备共用一个通讯实例，不要各开一个。

## 4. 注册与配置（三处，缺一处设备就静默不出现）
1. **工厂**：Shell `App.xaml.cs` 的 `RegisterHardwareFactories` 里 `hwManager.RegisterFactory("<实现类>", cfg => new Xxx(...))`。连接参数用 `cfg.ConnectionParameters.GetInt / GetDouble / GetText / GetRequired`（`PF.Infrastructure.Configuration`，≥ 2.5.0）读取：缺省取默认值，填错或必填缺失会抛出带键名的异常，别默默用 0。框架仓库里新增的标准设备写进 `StandardHardwareFactories` 与 `HardwareKeys`，用 lambda 注册。
2. **配置**：Config.xlsx「硬件设备」加行（实现类与工厂 key 逐字一致，挂板卡的填「父设备」），「硬件连接参数」补键值，VS 生成 `DefaultParameters.cs`。**连接参数键名一旦发布就别改**（现场库里存的是旧键）。
3. **调试页**：UI 项目 `UIModule` 里 `RegisterForNavigation<XxxDebugView, XxxDebugViewModel>(nameof(XxxDebugView))`，key 与类上 `[HardwareUI("XxxDebugView")]` 一致。设备实例由硬件综合调试页以导航参数 `"Device"` 传入，**不从容器解析**。

**参数编辑视图（可选，现场要在界面改连接参数时做）**：参数页按「实现类」找视图，没注册就编辑不了这台设备的连接参数。
- 写一个 `BindableBase` 的属性网格模型（`[Category]` / `[DisplayName]`）+ 继承 `ViewDataMapperBase` 的映射器：`HasSpecificMapping` 把 `HardwareConfig` 填进模型，`ExtractSpecificData` 返回新的 `HardwareConfig`，其中 `ImplementationClassName` **必须**与工厂 key 一致（否则保存后设备再也实例化不出来）。
- 映射器只写自己编辑的键、对这些键**总是写出**（空也写空串）；其余键由对话框自动补回，不用处理。
- 注册：`ViewFactory.RegisterHardwareConfigType<XxxParamView, XxxParamViewMapper>("<实现类>")`（框架在 `ParameterModule` 里注册；业务项目在 Shell 启动时注册）。

## 5. 厂商 SDK / 原生库
- 原生 DLL 走 `PF.Vendor.*` 包（VS：「PF: 添加供应商 SDK 包引用…」），不要手拷进输出目录、不要提交 DLL 到业务仓库。框架里还没有对应 Vendor 包的 SDK 交给框架维护者打包。
- 托管 SDK 封装在设备类内部，P/Invoke 声明集中一个文件；回调委托存成字段防 GC。
- 进程须 x64 的在交付说明里写明。

## 6. 机构里怎么用
- 机构在 `InternalInitializeAsync` 里 `HardwareManagerService.GetDevice(id) as IXxx` 取（不在构造函数），`RegisterHardwareDevice(...)` 纳入报警聚合与复位，见 `pf-new-station`。
- 设备 ID 用业务枚举 `.ToString()`，不写裸字符串。

## 7. 完成前自查
- [ ] 构造不连接；连接失败返回 false / 抛出，未自写重试与连接锁
- [ ] 回调先 `-=` 再 `+=`；断开退订并释放
- [ ] 仿真下能连上、业务方法返回合理值、不调 SDK
- [ ] 断线类用 `UpdateAutoClearableHealth`（第一个参数是"故障"）；锁存类用 `RaiseAlarm`；报警码已登记
- [ ] 同步读不阻塞；收发串行化
- [ ] 工厂 key = 表里实现类 = 参数映射器里的 `ImplementationClassName`；`[HardwareUI]` = 导航 key
- [ ] 网口 / 串口设备复用通讯实例，未自开 Socket / SerialPort
- [ ] 原生库走 Vendor 包
- [ ] 调试页能连 / 断 / 复位；真机待验证项已告诉用户
