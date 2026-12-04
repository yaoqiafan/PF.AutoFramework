# 配置与数据参考

## 三类参数（`IParams`，经 `ISecsGemManager.ParamsManager`）

| `ParamType` | 运行时类型 | 来源 | 谁能改 |
|---|---|---|---|
| `System` | `SecsGemSystemParam`（IP/端口/DeviceID/MDLN/SOFTREV/T3~T8/心跳…） | `SecsGemConfig.db` 的 SystemConfigs；独立服务接入时下发覆盖 | **托盘「链路配置」**（`LinkConfigManagedByService` 时调试页只读）。代码侧只有 `ReplaceSystemParamAsync` 供 InternalClient 收配置帧时用，业务不要调 |
| `Validate` | `ValidateConfiguration`（VIDS / CEIDS / ReportIDS / CommandIDS，均为 `ConcurrentDictionary<string 描述, T>`） | 数据库 + Excel `SecsGemInformationConfig.xlsx` | SECS 调试页「参数管理」 |
| `Formula` | `FormulaConfiguration`（命令库） | 数据库 IncentiveCommands / ResponseCommands | SECS 调试页「报文命令管理」 |

- 字典键是**描述**（Description），按编号查用 `GetVID(uint)` 等重载。
- `VID.SetValue` 按 `DataType` 转换；业务一律经 `ValidateConfiguration.SetVIDValue`，不要直接赋 `Value`。
- `ReportIDEntity.LinkVID` 旧数据可能为 null，仓储层之外直接读要判空。

## 数据库（`SecsGemConfig.db`，`{ConfigRoot}\{ProjectName}\`）

UoW 唯一用法：

```csharp
using var scope = _db.BeginScope();
var repo = scope.GetRepository<VIDEntity>(SecsDbSet.VIDs);
await repo.AddAsync(entity);
await scope.SaveChangesAsync();
```

| `SecsDbSet` | 实体 |
|---|---|
| `SystemConfigs` | `SecsGemSystemEntity` |
| `VIDs` | `VIDEntity` |
| `CEIDs` | `CEIDEntity` |
| `ReportIDs` | `ReportIDEntity` |
| `CommnadIDs`（拼写如此，不要订正） | `CommandIDEntity` |
| `IncentiveCommands` | `IncentiveEntity` |
| `ResponseCommands` | `ResponseEntity` |

实体 ↔ 运行时模型用 `ToXxx()` / `ToEntity()` 扩展方法（旧名 `GetXxxFormXxx()` 已 `[Obsolete]`）。

- 库表在 `PFApplicationBase` 启动 Splash 中、**模组初始化之前**建好；不要把建表挪到模块 `OnInitialized` 里 fire-and-forget。
- 新增实体/列：改 `PF.SecsGem.DataBase` 与 `SecsGemDbContext`，同时考虑老库补列（无迁移框架，参照 AlarmService 老表补列的做法），并升 `PF.SecsGem.DataBase` 版本。

## DI（不要在项目里重复注册）

`PFApplicationBase.RegisterSecsGemServices` 已注册：`DbContextOptions<SecsGemDbContext>`、`ISecsGemDataBase`、`ICommandManager`、`SecsGemMessageProcessor`、`IParams`、`IinternalClient`、`ISecsGemMessageUpdater`、`ISecsGemManager`（均单例）。项目只注册自己的 SECS 模组（DryIoc `RegisterMany([typeof(模组), typeof(IMechanism)], ..., serviceKey: nameof(模组))`，外面包 `if (UsesSecsGemService)`）。

## UI 修改入口守卫

新增"修改 SECS 配置"的按钮时：
1. 先 `await SecsConfigSafety.EnsureCanModifyAsync(MessageService, _manager, "动作描述")`（运行/初始化/复位中非超级用户拒绝；已建链二次确认）。
2. 导入类操作加载到副本，成功后再替换并写库（`LoadValidateStagedAsync` 模式）。
3. 操作日志键加在 `PF.Modules.SecsGem\OperationLogKeysSecsGem.cs`。
