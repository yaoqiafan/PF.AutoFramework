# PF.Modules.Logging

PF.AutoFramework 日志查看 Prism 模块（当前 v1.0.2），以插件 DLL 方式加载。提供两个视图：一个嵌在 Shell 常驻区域的实时滚动条，一个可导航的历史查询页。

## 两个视图

| 视图 | 挂载方式 | 说明 |
|---|---|---|
| `LogListView`（`LogListViewModel`） | `RegionManager.RegisterViewWithRegion(LoggingListRegion, ...)`，模块 `OnInitialized` 时直接挂进区域，非导航页 | 实时滚动列表，订阅 `ILogService.OnLogAdded` 事件，新日志追加即刷新 |
| `LogManagementView`（`LogManagementViewModel`） | 侧边栏导航页（`NavigationConstants.Views.LogManagementView`） | 按时间范围（精确到秒，另有「最近 10 分钟 / 1 小时」）、级别（「某级别及以上」或只看某级别）、分类（可多选）、关键词查询历史日志，分页展示，支持导出；右键「查看前后 1 分钟日志」不带筛选地显示该条前后的全部日志，可返回原结果 |

历史查询走 `ILogService.QueryHistoricalLogs(LogQueryParams)`，底层直接扫描按小时滚动的日志文件，不经数据库。文件名里的日期是程序启动那天，跨天运行时零点后的日志仍写在这个文件里，查询时已处理。

从其他页面打开并直接定位到某个时间：导航到 `NavigationConstants.Views.LogManagementView`，参数带 `NavigationConstants.Parameters.LogAroundTime`（`DateTime`）和可选的 `ReturnView`（返回按钮跳回的视图名）。异常中心右键「查看当时日志」就是这样实现的。

## 日志分类（`LogCategories`）

| 分类 | 内容 | 谁自动归类 |
|---|---|---|
| `Process` 流程 | 工站步序、模组动作、整机状态、同步信号、例程 | `StationBase` / `BaseMechanism` / `BaseMasterController` 子类、`StationSyncService`、`RoutineRunner` |
| `Hardware` 硬件 | 设备连接、读写、参数 | `BaseDevice` 子类、硬件相关服务 |
| `Vision` 视觉 | 方案执行、取图与算法 | 视觉服务 |
| `Communication` 通讯 | TCP / 串口 / Modbus 等通讯实例 | 通讯服务 |
| `SecsGem` | 与 Host 的通讯 | SECS 服务与模组 |
| `Operation` 交互 | 谁在什么时候做了什么：按钮操作、登录、改参数 | 界面操作记录、用户管理 |
| `Alarm` 报警 | 报警触发、清除、报警字典与清除权限 | 报警服务 |
| `System` 系统 | 启动、参数、配方、数据库、定时任务，以及没写分类的日志 | 其余服务 |

旧名称继续可用，写日志和查旧日志时自动归并（`LogCategories.Normalize`）：`Database` / `Recipe` / `Custom` / `Default` → 系统，`UI` / `操作日志` → 交互。日志查询页显示中文名，目录和文件用英文名。

基类注入的 `_logger` 已带默认分类（`logger.WithCategory(LogCategories.Xxx)`，`PF.Infrastructure.Logging`），子类直接写 `_logger.Info("…")` 即归入上表；要归到别的分类就显式传 `category`。自己持有 `ILogService` 字段的类不会自动归类，没写分类的进 `System`，可同样用 `WithCategory` 包一层。也可运行时用 `ILogService.AddCategory(category, minLevel, fileNamePrefix)` 追加分类。

## 等级怎么选

| 等级 | 用于 |
|---|---|
| `Fatal` | 程序或设备不能继续（如无法切入报警状态、致命级报警） |
| `Error` | 功能失败，需要处理 |
| `Warn` | 异常但能继续：重试、读码失败、断线重连、被拒绝的操作、开门 / 急停输入 |
| `Info` / `Success` | 状态变化、正常流程的关键节点；正常的取消也用 Info |
| `Debug` | 排查细节：逐个注册、挂载、报文、信号量收放 |

同一个报警只有两条高等级日志：设备 / 资源自己记一条 Error（带异常），报警服务按报警自身等级记一条（Alarm 分类）；模组、工站的转发记 Debug。

## 日志文件位置

`D:\PF_Logs\<分类>\<前缀>_yyyy-MM-dd.log`，前缀等于分类名，日期是程序启动那天；SECS/GEM 在 `D:\PF_Logs\SecsGem\Main\`。没有登记的分类写在 System 文件里，但保留自己的分类名。默认保留 **30 天**。日志路径与 `D:\PFConfig\PFAutoFrameWork\` 下的配置路径隔离机制无关，所有项目共用同一根目录。
## 接入步骤

### 1. 注册日志服务（App.xaml.cs）

```csharp
// 推荐使用扩展方法（PF.Services 提供，PFApplicationBase 默认已调用）
containerRegistry.AddLogging();
```

### 2. 在业务代码中注入使用

```csharp
public class FeedStation : StationBase<FeedMechanism>
{
    public FeedStation(ILogService logger, ...) : base("送料工站", logger) { }

    protected override async Task OnInitializeAsync(CancellationToken token)
    {
        _logger?.Info("送料工站开始初始化");   // 基类的 _logger，自动归入 Process
        await Mechanism.InitializeAsync(token);
        _logger?.Info("送料工站初始化完成");
    }
}
```

注意：各级别方法只接受**普通字符串**，不支持 `{Placeholder}` 结构化模板，拼接消息需自行 `$"..."` 或 `string.Format`。

```csharp
_log.Info($"取料完成，位置：{position}");
_log.Warn($"传感器未检测到物料，重试第 {retryCount} 次");
_log.Error("轴运动超时", exception: ex);
_log.Debug($"IO 状态：{ioState}");
```

### 3. 分类日志器（推荐，避免每次手写 category 字符串）

`PF.Infrastructure.Logging.CategoryLoggerFactory` 按内置分类预置了一批工厂方法（`System` / `Database` / `UI` / ...），返回的 `CategoryLogger` 自动带上对应分类：

```csharp
private readonly CategoryLogger _log = CategoryLoggerFactory.System(logService);
_log.Info("送料工站开始初始化");
```

## 实时日志 UI 绑定

`LogListView` 已在模块初始化时自动订阅 `ILogService.OnLogAdded` 事件并挂入区域，消费项目无需额外配置；新日志条目实时插入列表顶部（按时间倒序）。实时列表不按日期过滤，只显示内存中最近的日志，跨天也会持续刷新；查历史请用 `LogManagementView`。勾选「自动滚动」时始终停在顶部最新一条，往下滚动自动取消跟随（此时新日志不会挤走正在看的内容），滚回顶部或重新勾选即恢复跟随。

实时列表默认不显示 Debug（公共参数「日志 → 底部日志显示调试信息」，默认关闭，对应 `ILogService.ShowDebugInUI`）；打开后各分类仍按 `log_config.json` 的 `MinLevel` 过滤。Debug 始终写入文件，在 `LogManagementView` 里可以查到。
