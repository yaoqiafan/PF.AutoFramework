# VisionMaster 视觉引擎集成设计稿

> 状态：第二稿（2026-12-08），**未开始写代码**。第二稿把整体结构从"引擎池 + 设备外壳"改为"服务 + 受监控资源"（§5），
> 依赖框架新增的受监控资源与例程，见 `DOC/受监控资源与跨模组编排设计稿.md`。
> 来源：WinForms 仓库 `PF.AutoFramework_Winform` 的 `PFAutoFramework.Vision.VisionMaster` / `PFAutoFramework.Vision.Contracts` / `PF.VisionWorker`（v1.2.32），
> 那边已在现场使用，本稿是把它按 WPF 框架的约定移植过来。
>
> 标有 **【待上机核实】** 的地方涉及 VisionMaster SDK 中现有代码没用到的接口，接口名和行为必须在装有 VisionMaster 的机器上确认后才能定稿。

---

## 1. 背景与目标

框架目前只有 HALCON 一套视觉引擎（`PF.Vision.Halcon` + `PF.Modules.Halcon`）。部分项目的视觉由视觉工程师在海康 VisionMaster 里做方案（`.sol`），
程序只负责加载方案、送图或触发、取结果。WinForms 框架已经有一套成熟实现，本稿把它集成进 WPF 框架。

**目标**

1. VisionMaster 是一个**视觉服务**：业务代码按实例名从服务拿到方案实例，执行流程、拿结果，和用 HALCON 服务的方式一致。
2. 支持两种取图方式：程序传图、VisionMaster 自己取图（第一期只做软触发）。
3. 能报警、能随工站复位恢复（通过框架新增的受监控资源），有仿真，开发电脑没装 VisionMaster 也能跑通工站流程。
4. 不受硬件热重载影响，只有真正需要时才重新加载方案（大方案加载可能几分钟）。
5. 与 HALCON 共用一套面向业务的接口（`IVisionService`），并为以后两种引擎通用的视觉标定定好分工（§10）。

**第一期不做**：硬触发（§4.3）、视觉标定（§10）、把轴坐标写进方案（控制量输入）、多方案按配方切换。

---

## 2. 已确定的事项

| 事项 | 结论 |
|---|---|
| 进程结构 | 沿用 WinForms：VisionMaster 4.2 SDK 只支持 .NET Framework，SDK 放在独立的 **net48 x64 worker 进程**，主程序通过命名管道通信，图像走共享内存 |
| 取图方式 | 程序传图 + VisionMaster 自己取图都保留；后者第一期只做**软触发**，硬触发在协议里预留 |
| 相机归属 | **一台相机只归一方**（框架或 VisionMaster），只做配置检查，不做来回切换 |
| 方案数量 | 一台机器通常 1 个方案 |
| 整体结构 | **做成服务，每个方案实例实现框架新增的 `IMonitoredResource`**（§5）。第一稿的"引擎池 + 设备外壳"作废：只用程序传图时它根本不是设备，放在硬件配置里概念别扭 |
| 配置位置 | 不进硬件配置表；存 `IParamService`，在 VisionMaster 页面编辑（§5.5） |
| 图像类型 | 在 PF.Core 新增与视觉库无关的 `VisionImage`（§6.2） |
| WinForms 版 | 长期并存、各自维护；协议加版本号，不跨仓库引用 |
| 视觉标定 | 第一期不做；分工见 §10：框架负责数据、求解、流程，引擎只负责"在图上找 Mark 点" |

---

## 3. 沿用 WinForms 的部分

下面这些是现场实测踩坑后定下的，**原样移植**，改动前先看原代码注释：

- **worker 端 `VisionMasterHost`**
  - 换方案用 `CloseSolution`，**不用** `Dispose`（会销毁与 VisionMasterServer 的连接句柄，下一次 Load 报 `IMVS_EC_INVALID_HANDLE`）；`Dispose` 只在进程退出时调用。
  - 喂图按图像源**方案保存时的模式**选路径，且该模式**只在第一次读取时可信**（运行时改过后读回的是假值），必须加载后立即读出缓存。
    SDK 模式用 `SetImageData` 并按图像源配置的像素格式转换；本地图像模式写临时 BMP 再 `AddInputImageByPath`；不要用 `SetImagePath` 喂原始 JPEG（ICC 配置文件报 0xE0000510）。
  - 取图像输出时立即 `Marshal.Copy` 成托管数组（SDK 缓冲区下一次执行会被覆盖）。
  - 采集输出"能采多少采多少"：单个输出失败只记日志跳过；`ROIBOX` / `RECT` 数组元素可能为 null，先过滤。
  - 退出时先释放 `VmSolution` 再结束进程（强杀会弄坏 VisionMasterServer 状态，报 0xE0000700）。
  - 只引用 `VM.Core`、`VM.PlatformSDKCS`、`ImageSourceModuleCs` 三个库（`Private=False`，目标机从 GAC 加载），**不要引用具体算法模块的程序集**。
- **通信**：一行一条 UTF-8 JSON，一问一答，带请求序号校验；图像优先走共享内存（默认 2 个槽、每槽 64MB），放不下时退回 JSON + Base64。
- **自愈**：worker 崩溃后重启并重新加载上一次成功加载的方案；worker 监视主程序进程号，主程序退出它也退出。
- **首帧预热**：方案加载后第一次执行先空跑一遍，结果丢弃。
- **分段耗时**：解析 / 取图 / 喂图 / 执行 / 采集 / 打包分别计时，用来区分慢在链路还是算法。
- **结果格式**：控制量输出的键是"模块名.输出名"，每个值都包成数组；`ToRecords()` 按下标组装成"一个目标一条记录"。

---

## 4. 两种取图方式

### 4.1 方式 A：程序传图

方案里图像源保存为 **SDK 模式或本地图像模式**。业务把图放进请求，指定要喂给哪个图像源模块。
适合：一张图给多种算法用、图要先经过框架处理、线扫拼图、用存档图复现问题、仿真。

### 4.2 方式 B：VisionMaster 自己取图（软触发）

方案里图像源保存为**相机模式**，相机在方案里配置。业务发执行请求时**不带图**，流程执行时由 VisionMaster 自己采图、计算、返回结果。
这仍然是一问一答，现有协议够用；改动只是 worker 不再对相机模式报错，请求不带图时直接执行流程。

- 曝光、增益等相机参数归方案管；程序要改时通过 VisionMaster 的全局相机参数接口 **【待上机核实】**，第一期不提供。
- 原图在 VisionMaster 里，需要存档或显示时，在请求的 `OutputImages` 里点名图像源模块输出的图（现有能力）。
- 请求的超时要覆盖曝光和采图时间，使用请求自带的 `Timeout`（WinForms 版忽略了它，统一用全局超时，此处改正）。

### 4.3 方式 B 的硬触发（第一期不做，协议预留）

相机由外部 IO、编码器或 PLC 触发，流程一直等触发，结果到来的时间不由主程序决定。需要：

- worker 主动推送结果的通道（现协议只能主程序问、worker 答）；
- 给工站的"等下一次结果（带超时）"接口；
- worker 自动重启后重新进入等触发状态。

第一期只在协议里预留：消息信封加 `Kind` 字段（`Response` / `Event`），旧端只认 `Response`。

### 4.4 每次执行的校验

worker 在加载方案后立即读出每个流程中各图像源模块保存时的模式，缓存起来（新命令 `DescribeSolution`，§7.2 中同时返回给主程序，调试页显示）。每次执行时核对：

| 图像源保存的模式 | 请求带了图 | 请求没带图 |
|---|---|---|
| SDK / 本地图像 | 正常喂图 | **拒绝**："流程 X 的图像源 Y 需要程序传图" |
| 相机 | **拒绝**："图像源 Y 由 VisionMaster 自己取图，不能传图" | 正常执行 |

### 4.5 相机归属检查

一台相机只能由框架或 VisionMaster 中的一方打开（海康 MV 相机独占访问）。

- 实例配置里声明本方案用到的相机序列号（`CameraSerials`，逗号分隔，可空）。
- 实例启动时与框架硬件配置中的相机类设备（线阵相机等，按序列号）比对，重复就报警并拒绝启动，提示改配置。
- 从方案里自动读出相机序列号 **【待上机核实】**；能读到的话改为自动比对，`CameraSerials` 只作补充。

---

## 5. 整体结构：服务 + 受监控资源

### 5.1 为什么做成服务

| 方案 | 结论 |
|---|---|
| 做成硬件设备（第一稿） | 现成能力最全，但只用程序传图时它就是个算法引擎，出现在硬件配置、硬件调试树里和轴、IO 并列，概念别扭；而且 `ReloadAllAsync` 会释放全部设备（保存通讯配置、切换仿真都会触发），必须再加一层引擎池才能不重启 worker |
| 做成模组（MappingShift `VisionDeviceModule` 的「软件设备」做法） | 检测模组要用它就得引用它，变成模组引用模组；MappingShift 为此还要绕开按名字注册匹配不上的问题（`MotionControl/README.md:300`）；模组也没有报警入口 |
| **做成服务 + 受监控资源（采用）** | 概念清楚，和 HALCON 一样是服务；不受硬件重载影响，不需要引擎池和"断开不杀进程"这类特殊约定；报警和复位由框架新增的 `IMonitoredResource` 提供（`DOC/受监控资源与跨模组编排设计稿.md`） |

代价：仿真开关和配置界面不能沿用硬件那一套，要自己做（§5.5、§11）。

### 5.2 分层

```
业务模组 ──构造注入 IVisionMasterManager──► manager.Get("主方案")
                                              │
                                              ▼
                     VisionMasterInstance（一个方案 = 一个 worker 进程）
                        实现 IVisionMasterService（→ IVisionService）+ IMonitoredResource
                        模组在 InternalInitializeAsync 里 RegisterResource(instance)
                                              │  命名管道 + 共享内存
                                              ▼
                     PF.VisionMaster.Worker.exe（net48 x64）── VisionMaster SDK
```

### 5.3 管理服务 `IVisionMasterManager`（DI 单例）

- 按配置（§5.5）创建全部实例，按实例名索引：`Get(name)`、`Instances`。
- 跟随程序生命周期：程序退出时逐个按规矩关闭（先发 Shutdown 让 worker 释放 `VmSolution`），挂在 `PFApplicationBase` 的退出流程上；兜底是 worker 自己监视主程序进程号。
- 配置改了（方案路径、密码等）只重启**受影响的那个实例**。
- 第一期不设实例数量上限（通常 1 个方案）。

### 5.4 方案实例 `VisionMasterInstance`

继承 `MonitoredResourceBase`，实现 `IVisionMasterService`。

| 动作 | 行为 |
|---|---|
| 预加载 | 程序启动后在后台启动 worker、加载方案（配置项 `PreloadOnStartup`，默认开），避免第一次初始化工站时等几分钟 |
| `EnsureStartedAsync` | **幂等**：worker 活着、方案没变就立即返回；否则启动并加载（预加载还没完成就等它）。模组在 `InternalInitializeAsync` 里调用，所以整机初始化可以随便重复 |
| 执行请求 | 实例未就绪时直接返回失败（不在执行请求里偷偷启动 worker） |
| `ResetAsync`（人工复位） | **没有报警就什么都不做**；有报警才杀掉 worker、重新拉起、重新加载方案，**等加载完成才返回**，复位成功后工站可直接启动。这可能要几分钟，用 VisionMaster 的项目必须调大主控 `ResetTimeout`（见下方"超时约束"） |
| `RestartAsync` | 无条件重启，只给 VisionMaster 页面的"重启引擎"按钮用（工程师权限） |
| 健康检查 | 只在**就绪状态**下检查（启动中、重新加载中不检查，避免在初始化中途误报）；只看 worker 进程是否存活、管道是否连着，**不发 Ping**（执行一次可能要几秒，期间占着管道，Ping 会排队或超时）。另订阅 worker 进程退出事件，进程一退出立即报警（事件型，初始化期间的抑制也不拦） |
| 资源标识 | `ResourceId = "VisionMaster.{实例名}"`，作为报警的 Source |

**超时约束**（主控默认：初始化 120 秒、复位 30 秒，均可在主控子类重写）：

- 初始化：正常情况下预加载早已完成，`EnsureStartedAsync` 立即返回；只有预加载没完成或失败时才在初始化里等，要求 `LoadTimeoutMs` < `InitializeTimeout`。
- 复位：有报警时要重启并重新加载，要求 `LoadTimeoutMs` + worker 启动时间 < `ResetTimeout`。
- 所以用 VisionMaster 的项目，按方案实际加载时间（看日志里的加载耗时）设置 `LoadTimeoutMs`，并在主控里重写 `InitializeTimeout` / `ResetTimeout` 留出余量。
  管理服务启动时若发现 `LoadTimeoutMs` ≥ 主控的两个超时（通过 `IMasterController` 读出，需框架把这两个值公开为只读属性，实现时定），写 Warn 日志提示。

工站怎么接：用到它的检测模组在 `InternalInitializeAsync` 里 `RegisterResource(instance)` 并 `await instance.EnsureStartedAsync(token)`。
这样 VisionMaster 出故障时该工站进报警；人工复位时框架调实例的 `ResetAsync` 自动恢复，与设备的处理方式一致。
没有被任何模组注册、又想要报警的实例（例如只给调试页用），改为在全局登记表登记（受监控资源稿 §2.3 挂法二），只报警不停线。

### 5.5 配置与仿真

配置存 `IParamService`（POCO `VisionMasterSettings`，内含实例列表；按 `pf-params` 注册类型，避免被启动时的废弃参数清理删掉），
在 VisionMaster 页面（§11）编辑，修改有审计记录，跟着项目配置目录隔离。WinForms 版的 `D:\PFConfig\ExeFile\VisionMaster.json` 不再使用。

每个实例：

| 字段 | 含义 | 默认 |
|---|---|---|
| `Name` | 实例名，业务代码用它取实例 | 必填 |
| `SolutionPath` | 方案文件完整路径；相对路径按 `ConstGlobalParam.VisionPath\VisionMaster\` 解析 | 必填 |
| `SolutionPassword` | 方案密码 | 空 |
| `IsSimulated` | 仿真 | false |
| `PreloadOnStartup` | 程序启动后后台预加载 | true |
| `CameraSerials` | 本方案用到的相机序列号（§4.5） | 空 |
| `LoadTimeoutMs` | 加载方案超时 | 180000 |
| `RequestTimeoutMs` | 请求没有自带超时时使用 | 30000 |
| `UseFrameChannel` / `FrameSlotCount` / `FrameSlotBytes` | 共享内存传图开关和容量 | true / 2 / 64MB |
| `WarmupFirstRun` | 首帧预热 | true |
| `ShowWorkerWindow` | 调试时显示 worker 控制台 | false |
| `SimulatedOutputs` | 仿真时返回的结果（JSON，按流程名给出控制量输出和取图方式） | 空 |

**仿真**：

- 不启动 worker，不需要 VisionMaster 运行时和授权；`EnsureStartedAsync` 立即成功。
- `ExecuteAsync` 返回成功；控制量输出取 `SimulatedOutputs` 中该流程的配置，没配就返回空字典；不返回图像。
- 仍按 §4.4 校验请求是否带图（以 `SimulatedOutputs` 里声明的取图方式为准，没声明就不校验），让工站流程里的错误调用在开发电脑上就能暴露。
- 硬件的"全局仿真"开关只改硬件配置（`HardwareManagerService.SetGlobalSimulationModeAsync` 逐条改 `HardwareConfig.IsSimulated`），**不影响**这里；VisionMaster 页面提供"全部实例仿真"开关，两者各管各的（已定，§15）。开发电脑切仿真时要记得两边都切。

### 5.6 报警码（按 `pf-add-alarm` 分配编号）

| 报警 | 触发 | 清除 |
|---|---|---|
| worker 启动失败 / 连接超时 | 启动时 | 人工复位（重启 worker） |
| 方案加载失败 | 启动、复位时 | 人工复位 |
| worker 意外退出 | 进程退出事件 | 后台自动重启并重新加载成功后自动消警（`MonitoredResourceBase.ClearAlarmAutomatically`） |
| 协议版本不一致 | Ping 时（§7.3） | 人工（需要换 worker） |
| 相机归属冲突 | 启动时（§4.5） | 改配置后人工复位 |
| 管道断开（进程还在） | 就绪状态下的健康检查 | 同"worker 意外退出" |
| **执行超时**（worker 卡住） | 一次执行超过请求超时（2026-12-08 已定：报警） | 本次执行返回失败，后台重启 worker、重新加载方案；人工复位时等重启完成（与 §5.4 复位语义一致） |
| **相机取图失败**（方式 B） | 执行后 worker 检查图像源模块的取图状态 **【待上机核实】** 能否读到；取图失败就报警（2026-12-08 已定） | 下一次取图成功后**自动消警**；人工复位只清报警、不重启 worker（相机由 VisionMaster 自己重连） |

执行失败（算法没找到目标等）**不报警**，作为失败结果返回，由工站决定怎么处理。
为了让工站分清原因，执行结果带上失败类型（`VisionMasterFailureKind`：`None` / `ImageAcquireFailed` / `AlgorithmFailed` / `Timeout` / `NotReady` / `InvalidRequest`），
取图失败、超时同时也报警，算法失败只返回。

实例既没有被模组 `RegisterResource`、也没有全局登记时，以上报警**只写日志**，不会出现在报警列表里。

---

## 6. 接口

### 6.1 沿用 `PF.Core.Interfaces.Vision.IVisionService`

只关心"执行、拿结果"的业务代码面向 `IVisionService`，后面是 HALCON 还是 VisionMaster 都一样。VisionMaster 的实现：

| 成员 | 行为 |
|---|---|
| `ExecuteAsync` | 执行一个流程；请求可以是 `VisionRequest` 或派生的 `VisionMasterRequest` |
| `ExecutePipelineAsync` | 抛 `NotSupportedException`（流程在方案里编排，不用框架的 JSON 管线） |
| `GetAvailableProcedures` | 方案里的流程名（`DescribeSolution` 能否列出全部流程 **【待上机核实】**，不能的话返回已用过的流程名） |
| `LoadProcedureAsync` / `UnloadProcedureAsync` | 只做登记，流程随方案一起加载 |
| `ProcedureExecuted` | 每次执行后触发 |
| `ProcedureDirectoryChanged` | 方案重新加载后触发，参数为方案路径 |

VisionMaster 专用接口（PF.Vision.VisionMaster 包内）：

```csharp
public interface IVisionMasterService : IVisionService
{
    Task<SolutionInfo> DescribeSolutionAsync(CancellationToken token = default);     // 流程、图像源及其保存模式
    Task<string[]> ListModulesAsync(string procedureName, CancellationToken token = default);
    Task<VisionIoInfo[]> ListOutputsAsync(string procedureName, string moduleName, CancellationToken token = default);
    string SolutionPath { get; }
    bool IsReady { get; }                                                              // worker 在、方案已加载（仿真时恒为 true）
    Task<bool> EnsureStartedAsync(CancellationToken token = default);                  // 幂等，见 §5.4
}

public interface IVisionMasterManager
{
    IVisionMasterService Get(string name);             // 找不到抛异常，提示去 VisionMaster 页面配置
    IReadOnlyList<IVisionMasterService> Instances { get; }
}
```

实例同时实现 `PF.Core.Interfaces.Monitoring.IMonitoredResource`，模组拿到后 `RegisterResource((IMonitoredResource)instance)`；
为免强转，`IVisionMasterService` 直接继承 `IMonitoredResource` 也可以，实现时定。

请求：`PF.Core.Interfaces.Vision.VisionRequest` 没有 sealed，派生一个：

```csharp
public sealed class VisionMasterRequest : VisionRequest
{
    public string? ImageSourceModule { get; init; }          // 程序传图时喂给哪个图像源；不传图留空
    public VisionImage? Image { get; init; }                 // 程序传图时的图像
    public IReadOnlyList<string> OutputModules { get; init; } = [];   // 要采集哪些模块的输出
    public IReadOnlyList<string> OutputImages { get; init; } = [];    // 额外取回的图像输出："模块名.输出名"
}
```

- 直接传基类 `VisionRequest` 时：`IconicInputs` 里取第一个 `VisionImage`，键作为图像源模块名；`IconicFilePaths` 在主程序侧解码成 `VisionImage` 再送；`ControlInputs` 第一期忽略并记 Warn 日志。
- 结果的 `IconicOutputs` 里是 `VisionImage`（托管数组，**不需要释放**）。`IVisionResult` 的注释现在写的是"装箱 HObject"，要改为"值的类型由引擎决定"。

### 6.2 PF.Core 新增 `VisionImage`

```csharp
namespace PF.Core.Entities.Vision;

/// 与具体视觉库无关的图像：只有像素数据。
public sealed class VisionImage
{
    public int Width { get; init; }
    public int Height { get; init; }
    public ImagePixelFormat PixelFormat { get; init; }   // 复用 PF.Core.Enums.Hardware.Vision.ImagePixelFormat
    public byte[] Data { get; init; } = [];

    public static VisionImage FromLineScanFrame(LineScanFrame frame);   // 字段一一对应，不拷贝像素
}
```

- 不新建像素格式枚举，直接用已有的 `ImagePixelFormat`。
- VisionMaster 只接受 8 位灰度和 RGB24：`Mono8`、`Rgb8Packed` 直接送；`Jpeg` 在主程序侧解码；`Mono10/12/16`、Bayer 第一期**拒绝**并给出明确提示，不偷偷转换。
- 属于 PF.Core 公开 API 的新增，向后兼容（次版本）。HALCON 以后也可以接收这个类型，本稿不涉及。

---

## 7. 通信协议

### 7.1 与 WinForms 版的关系

- 协议文件（命令、请求/应答信封、共享内存传图）从 WinForms 复制一份后**各自维护**，不跨仓库引用。
- 在 WPF 仓库内，协议源码通过链接编译同时进入客户端（net8）和 worker（net48），不再单独出一个 netstandard2.0 包。
- worker 改名为 `PF.VisionMaster.Worker.exe`，管道名前缀改为 `PF.VisionMaster.`，避免和 WinForms 的 worker 混淆。

### 7.2 命令

| 命令 | 变化 |
|---|---|
| `Ping` | 应答增加协议版本号、worker 版本、SDK 版本 |
| `LoadSolution` / `CloseSolution` / `ListModules` / `ListOutputs` / `Shutdown` | 沿用 |
| `Run` | 请求不带图时直接执行（方式 B）；按 §4.4 校验 |
| `DescribeSolution`（新增） | 返回流程列表、各流程的图像源模块及保存模式；加载方案后主程序立即调用一次 |

输出采集新增 `POINT` / `pointset` 两类（像素坐标点），为以后的标定找点留好（§10）。`FIXTURE` 等其它复合类型第一期仍跳过。

### 7.3 版本校验

信封增加 `ProtocolVersion`（从 1 开始）和 `Kind`（`Response`；`Event` 留给硬触发）。连接后 Ping 时比对，不一致就拒绝连接并报警，
提示"worker 与主程序版本不一致，请重新部署"。

---

## 8. 客户端要修的问题

WinForms 版客户端 `VisionMasterEngine` 移植时要改：

| 问题 | 现状 | 改法 |
|---|---|---|
| 并发调用占线程池 | `lock` 里 `Task.Run` 再阻塞 `Wait(timeout)` | 改为 `SemaphoreSlim` 异步排队 + 异步读写 |
| 超时后应答错位 | 超时后后台 `ReadLine` 仍挂着，下一条请求会读到上一条的应答 | 超时或取消后，后台把这条应答读完丢弃，读完前新请求排队；超过加载超时仍没读到才重启 worker |
| 执行请求被自动重试 | 传输出错就重启 worker、重新加载方案（可能几分钟）再重跑一遍，工站长时间卡住 | 只有 `Ping` / `LoadSolution` / `Describe` / `List*` 自动重试；`Run` 出错直接返回失败（超时同时报警，§5.6），后台重启 worker |
| 取消不起作用 | 请求发出后 `CancellationToken` 无效 | 取消时立即返回 `OperationCanceledException`，按"读完丢弃"处理 |
| 请求超时被忽略 | 统一用全局 `RequestTimeoutMs` | 优先用 `VisionRequest.Timeout` |
| worker 日志位置 | 写在 exe 目录（装在 Program Files 下没有写权限） | 写到 `D:\PF_Logs\Vision\VisionMasterWorker\`，按小时滚动，保留 30 天，与框架日志一致 |

---

## 9. 包、项目与部署

| 项目 | 层 | 目标框架 | 依赖 | 打包 |
|---|---|---|---|---|
| `PF.Vision.VisionMaster` | 04 | net8.0-windows（不用 WPF） | PF.Core、PF.Infrastructure（`MonitoredResourceBase`） | 出包，**不进 Meta**（与 HALCON 一样按需引用） |
| `PF.VisionMaster.Worker` | 独立进程 | net48 x64 | 协议源码、Newtonsoft.Json、VisionMaster 3 个库 | 不单独出包，编译产物打进 `PF.Vision.VisionMaster` |
| `PF.Modules.VisionMaster` | 05 | net8.0-windows | PF.Vision.VisionMaster、PF.UI.Infrastructure | 出包，不进 Meta |

- **worker 跟着 NuGet 包分发**：`PF.Vision.VisionMaster.nupkg` 内带 worker 的全部文件，加一个 `build\PF.Vision.VisionMaster.targets`，
  在业务项目编译和发布时把它们复制到输出目录的 `VisionWorker\`。业务项目不再需要手动同步 worker（WinForms 版发布说明里反复提醒的问题）。
  发布（`dotnet publish`）时是否随之复制、安装包是否带上，要在 Demo 上实际打一次安装包确认。
- worker 查找顺序：配置的完整路径 → 主程序目录 `VisionWorker\` → 主程序目录。
- 目标机须安装 VisionMaster 运行时并完成授权（含 VisionMasterServer 服务），安装包不负责，包说明里写明，与 `PF.Vendor.Halcon` 的说明一致。
- 注册：Shell 里调一个扩展方法（如 `RegisterVisionMaster(containerRegistry)`），注册 `IVisionMasterManager` 单例、配置参数类型和启动预加载；
  界面模块在 `ConfigureModuleCatalog` 里加。不用 VisionMaster 的项目不引用这两个包，什么都不用关。

---

## 10. 视觉标定的分工（以后的方向，第一期不实现）

HALCON 和 VisionMaster 共用一套标定。原则：**标定的数据、计算、流程、存储都由框架统一做，视觉引擎只负责"在图上找到 Mark 点、给出像素坐标"。**
不采用"框架只给接口、项目各自实现"：那样每个项目都要自己写求解、误差、存储、过期判断，结果不统一；换引擎时标定也要整套重做。

| 谁负责 | 内容 |
|---|---|
| PF.Core | 标定结果的数据结构（变换矩阵、标定误差、标定时间和人、对应的相机和轴）；像素 ↔ 机械坐标换算接口；找 Mark 点接口 `IMarkLocator`（给一张图或触发一次，返回像素坐标） |
| 框架实现层（PF.Infrastructure 或单独的标定包） | 用 C# 求解：N 点仿射 / 相似变换、旋转中心、手眼平移（纯数学，不依赖 HALCON）；标定流程写成**例程**（`MachineRoutine`，见受监控资源与跨模组编排稿 §5）：轴走到第 N 个点 → 取像素坐标 → 记下数据 → 求解 → 检查误差，运动模组和找点器互不引用，执行期间主控被占用、不能被别人启动；存储、过期判断、标定页面 |
| 视觉引擎 | 只实现 `IMarkLocator`：HALCON 用形状匹配或 .hdev 过程；VisionMaster 执行一个流程，读它的 `POINT` 输出 |
| 业务项目 | 只做配置：用哪个找点器（流程 / 过程、输出键）、走哪些点、相机装在轴上还是固定安装 |

例外：

- **镜头畸变、相机内参**（标定板）依赖具体视觉库，框架只定义扩展接口，由引擎实现。
- **VisionMaster 方案里自带的标定、坐标转换模块**约定**不用于定位换算**，方案只输出像素坐标，换算由框架做，保证标定结果只有一份。
  现场确实要用时按例外处理：框架把输出当作已换算好的坐标直接使用，不再二次换算。

因此第一期 VisionMaster 只需要能取回 `POINT` / `pointset`（§7.2）；把轴坐标写进方案（控制量输入）在这个分工下不需要。

---

## 11. 调试页 `PF.Modules.VisionMaster`

把 WinForms 的 `VisionFrm` 改写成 WPF 页面，作为侧边栏功能页（`[ModuleNavigation]`，按 `pf-ui-page` 注册页面权限，工程师及以上）：

- 实例配置：增删实例、编辑 §5.5 的字段、"全部实例仿真"开关；保存后只重启改动了的实例。
- 方案信息：路径、加载状态、协议 / worker / SDK 版本、各流程的图像源及其取图方式（来自 `DescribeSolution`）。
- 执行：选流程；程序传图时可以导入本地图片，或从框架的相机设备取一帧；勾选要采集的模块和要取回的图像输出。
- 结果：控制量表格、图像上叠加矩形框和点、分段耗时。
- 操作：重启引擎（实例 `RestartAsync`，需工程师权限；整机运行中禁用）。
- 使用业务在用的同一个实例，**不另开进程**；"试其它方案"时临时创建一个不登记到管理服务的实例，离开页面时关闭。
- 图像显示用 WPF `Image` + `Canvas` 叠加，不依赖 HALCON 控件。按 `pf-ui-page` 规范处理权限、生命周期和跨线程。

---

## 12. 分期

| 期 | 内容 |
|---|---|
| 零（前置） | 受监控资源第一期：`IMonitoredResource`、`MonitoredResourceBase`、`BaseMechanism.RegisterResource`、全局登记表与清除桥接（见另一份设计稿 §7） |
| 一 | PF.Core：`VisionImage`、`IVisionResult` 注释修订；协议（版本号、`Kind`、`DescribeSolution`、`POINT` 采集）；worker 移植 + 方式 B 软触发 + 日志位置；客户端移植并修复 §8；管理服务与方案实例（预加载、幂等启动、仿真、报警、健康检查、复位、相机归属检查）；配置参数类型；worker 随包分发；Demo 中加一个仿真实例，并在检测模组里示范 `RegisterResource` |
| 二 | VisionMaster 页面 `PF.Modules.VisionMaster`（含实例配置）；`pf-new-device` 规范补 VisionMaster 一节；AGENTS.md、各包 README |
| 三 | 硬触发（worker 推送 + 等结果接口） |
| 另行设计 | 视觉标定（§10），HALCON 与 VisionMaster 一起做 |

---

## 13. 改完要同步的地方（按 `pf-framework-change`）

| 位置 | 内容 |
|---|---|
| Demo `PF.Application.Shell` | 调注册扩展方法；默认配一个仿真实例，示范检测模组里 `RegisterResource` + `EnsureStartedAsync` + 执行 |
| VS 扩展模板 | 不默认带上（可选能力）；在 Shell 模板里留一段注释说明怎么启用 |
| `Installer\` | 确认 `VisionWorker\` 会被打进安装包；如不会，安装脚本补一项（两边 `Installer\` 同步） |
| `AGENTS.md` | 分层表、单例服务列表、常见陷阱（相机归属；实例要在模组里 `RegisterResource` 才会让工站报警；`ResetAsync` 没报警时不重启；复位报超时 → 主控 `ResetTimeout` 没按方案加载时间调大） |
| `.claude/skills/pf-new-device` / `pf-new-station` | VisionMaster 的接入方式；改了要升 `PF.AutoFramework.AgentSkills` |
| 发布说明 | PF.Core（次版本）；新包首发说明运行时与授权要求 |

---

## 14. 待上机核实

| 项 | 用途 |
|---|---|
| 相机模式下 `VmProcedure.Run()` 是否同步完成"触发采图 + 计算" | 方式 B 软触发能否一问一答 |
| 能否列出方案中全部流程 | `GetAvailableProcedures` / `DescribeSolution` |
| 能否从方案读出所用相机的序列号、相机连接状态 | 相机归属自动检查、健康检查 |
| 执行后能否读到图像源模块"这次取图是否成功"（模块状态码或结果字段） | 方式 B 相机取图失败报警、失败类型区分 |
| `POINT` / `pointset` 输出的取值接口 | 标定找点 |
| 全局相机参数（曝光、增益）的读写接口 | 以后程序改曝光 |
| 流程连续运行、结果回调的接口 | 第三期硬触发 |
| 同一台机器同时运行多个 worker 时 VisionMasterServer 是否有连接数或授权限制 | 管理服务是否要限制实例数量、页面能否临时多开 |

---

## 15. 待定问题

1. ~~仿真是否跟随硬件全局仿真开关~~：**各管各的**（2026-12-08 已定）。VisionMaster 只用自己页面上的仿真开关，框架硬件管理不改。