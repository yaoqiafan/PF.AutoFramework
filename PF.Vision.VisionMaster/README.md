# PF.Vision.VisionMaster

海康 VisionMaster 视觉引擎接入（Layer 04，net8.0，零 WPF 依赖）。设计见 `DOC/VisionMaster集成设计稿.md`。

## 结构

```
主程序（net8）                                   worker（net48 x64，独立进程）
IVisionMasterManager ── VisionMasterInstance ── 命名管道（一行一条 JSON） ── PF.VisionMaster.Worker.exe
                         （IVisionService +       共享内存（图像像素）            └─ VisionMaster SDK（VM.Core 等，目标机安装）
                          IMonitoredResource）
```

- 一个方案 = 一个 worker 进程。**整机只能有一个程序 / 进程使用 VisionMaster SDK**，配置里最多一个非仿真实例。
- worker 崩溃不影响主程序：后台自动重启并重新加载方案。主程序退出时先让 worker 释放方案再退出（直接结束进程会弄坏 VisionMasterServer 状态）。
- worker 随本包分发：编译 / 发布时复制到输出目录的 `VisionWorker\`。VisionMaster 自己的库不随包，目标机须安装 VisionMaster 运行时并授权。

## 接入

1. Shell 的 `RegisterVisionServices`：

```csharp
containerRegistry.AddVisionMaster(() => new VisionMasterSettings
{
    Instances = { new VisionMasterInstanceSettings { Name = "主方案", SolutionPath = "主方案.sol", IsSimulated = true } }
});
```

   配置文件 `{ConfigPath}\VisionMaster\VisionMasterSettings.json` 存在时以文件为准，上面的默认值只用来生成文件。相对 `SolutionPath` 按 `{ConfigPath}\Vision\VisionMaster\` 解析。

2. 用到它的模组（`InternalInitializeAsync`）：

```csharp
_vision = _manager.Get("主方案");
RegisterResource(_vision);                         // 不挂的话出故障只写日志，报警列表里没有
if (!await _vision.EnsureStartedAsync(token)) return false;
```

3. 主控：方案加载可能要几分钟，复位 / 初始化可能要等它，按实际加载时间重写 `ResetTimeout` / `InitializeTimeout`。

## 执行

```csharp
// 程序传图（方案里图像源保存为 SDK 或本地图像模式）
var r = await _vision.RunAsync(new VisionMasterRequest
{
    ProcedureName = "读码",
    Image = VisionImage.FromLineScanFrame(frame),   // 或自己组 Mono8 / Rgb8Packed / Jpeg
    OutputModules = new[] { "条码识别1" },
    Timeout = TimeSpan.FromSeconds(5),
});

// VisionMaster 自己取图（图像源保存为相机模式，执行时软触发）：不带 Image
// 超时要大于「相机软触发超时 + 算法耗时」

if (r.Success)
    foreach (var c in r.ToRecords("条码识别1.CodeStr", "条码识别1.Rect"))
        Use(c.Get<string>("CodeStr"), c.Get<VisionRect>("Rect"));
else
    switch (r.FailureKind) { /* AlgorithmFailed 由工站处理；ImageAcquireFailed / Timeout 已报警 */ }
```

输出键为 `模块名.输出名`，值一律是数组：int / float / string / `VisionRect`（ROIBOX、RECT）/ `VisionPoint`（POINT）/ `VisionPoint[][]`（pointset）/ `VisionCircle`（CIRCLE，圆心 + 半径）/ `VisionLine`（LINE，起止点）/ `VisionAnnulus`（ROIANNULUS）；图像只取 `OutputImages` 点名的。FIXTURE、ELLIPSE 等其它类型暂不采集。

## 报警（`VisionMasterAlarmCodes`，编号 492xx）

| 码 | 何时 | 清除 |
|---|---|---|
| VM_WORKER_001 | worker 启动失败（含本机未装运行时） | 人工复位（重启 worker） |
| VM_LOAD_001 | 方案加载失败（文件、密码、授权、模块、超时） | 人工复位 |
| VM_WORKER_002 / 004 | worker 意外退出 / 管道断开 | 后台重启成功后自动 |
| VM_WORKER_003 | 协议版本不一致 | 重新部署后人工复位（工程师） |
| VM_CAM_001 | 相机同时被框架硬件和 VisionMaster 使用 | 改配置后人工复位（工程师） |
| VM_RUN_001 | 执行超时（worker 卡住） | 复位时等后台重启完成 |
| VM_CAM_002 | 相机取图失败（相机模式） | 下次取图成功自动 / 人工复位只清报警 |
| VM_CAM_003 | 相机离线（SDK 事件） | 重连上自动 / 人工复位只清报警 |
| VM_LIC_001 | 加密狗 / 授权异常 | 状态恢复后自动；复位要状态已恢复 |
| VM_SVC_001 | VisionMaster 服务 / 代理进程崩溃 | 人工复位（重启 worker） |

## 仿真

实例 `IsSimulated = true`：不启动 worker，不需要运行时；执行返回 `SimulatedProcedures` 里该流程的配置（`RequiresImage` 可模拟取图方式，用来暴露传错图的调用）。不跟随硬件全局仿真开关。

## 运行中改配置

`IVisionMasterManager.LoadSettings()` 读当前配置文件，`ApplySettingsAsync(settings)` 保存并立即生效（调试页 `PF.Modules.VisionMaster` 的「配置…」就是调它）：

- 先校验（名称为空 / 重复、超过一个非仿真实例、非仿真没填方案路径），不通过不写文件、返回失败原因。
- 没改动的实例不动；改动的**同名实例就地重启**，对象不变，模组手里拿着的引用继续有效；新增的创建，删掉的关闭。
- 改名按"删旧建新"处理：按旧名取过实例的模组拿到的是已关闭的旧对象。
- 先关删除的、再应用改成仿真的、最后才是非仿真的，同一时刻不会有两个 worker。
- 完成后发 `InstancesChanged`。调用方自己负责判断整机状态（调试页只在待机 / 未初始化 / 报警且无例程时允许保存）。

`IMonitoredResource.StatusText` 返回"仿真 / 未启动 / 启动中 N% / 就绪 / 故障"，「资源与例程」页与模组调试页状态栏显示它。

## 排查

- worker 日志：`D:\PF_Logs\Vision\VisionMasterWorker\yyyyMMdd_HH.log`（每次执行的分段耗时 FrameMs / FeedMs / ClearMs / RunMs / CheckMs / CollectMs，RunMs 对照 VisionMaster 软件里的耗时）。
- 主程序日志分类 `Vision`（`D:\PF_Logs\Vision\`）。现场的 `log_config.json` 若是旧版生成、没有 `Vision` 分类，这些日志会落进 `System`。
- 现场版本与 4.4.3 不同时，用现场安装目录的 `VM.Core.dll` / `VM.PlatformSDKCS.dll` / `ImageSourceModuleCs.dll` 替换仓库 `DLL\VisionMaster\` 后重新编译 worker。
