# PF.Modules.VisionMaster

PF.AutoFramework 的 VisionMaster 调试 Prism 模块（Layer 05，可选，不进 Meta）。依赖 `PF.Vision.VisionMaster`（服务层，见其 README）。

## 接入

```csharp
// RegisterVisionServices
containerRegistry.AddVisionMaster(默认配置);
// ConfigureModuleCatalog
moduleCatalog.AddModule<VisionMasterModule>();
```

侧边栏「系统调试 → VisionMaster 调试」，工程师及以上可见；运行 / 初始化 / 复位期间对非超级用户锁定（`RegisterProtectedViews`）。

## 页面

- **实例**：选实例、看状态（就绪 / 启动中 N% / 故障）和当前报警；「启动」「重启实例」（在 VisionMaster 软件里改完方案保存后点它重新加载）、「刷新方案信息」。
- **配置…**：增删实例、编辑字段（`PropertyGrid`），「保存并应用」调 `IVisionMasterManager.ApplySettingsAsync`，有改动的实例立即重启。整机不在待机 / 未初始化 / 报警，或有例程运行时，对话框只读。仿真结果表 `SimulatedProcedures` 不在这里编辑，原样保留。
- **执行**：选流程；图像源按方案保存时的模式显示。程序传图（SDK / 本地图像模式）时打开图片或文件夹（bmp / png / jpg / tif，主程序解码成 Mono8 / RGB 传入），上一张 / 下一张可自动执行；相机模式下执行就是软触发。可勾选采集模块、取回图像；单次执行或连续执行（统计次数、成功率、平均 / 最大耗时，遇到超时 / 未就绪 / 请求不合法自动停下）。
- **结果**：成功 / 失败类型 / 耗时 / 分段耗时 / 模块错误；结果表格；矩形框、点、点集、圆、直线、圆环叠加在图上，选中一行只高亮它的图形，IMAGE 行显示该图。

用的就是业务在用的同一个实例（整机只能一个 worker），所以运行中操作要超级用户确认，确认后写 Warn 操作日志。
