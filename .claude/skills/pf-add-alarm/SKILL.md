---
name: pf-add-alarm
description: PF.AutoFramework 新增 / 修改报警码的规范：[AlarmInfo] 特性各参数含义、报警码字符串与数字编号（MessageID）的唯一性和稳定性、Config.xlsx「报警码」表、严重等级与清除等级（ClearLevel）、设备 / 模组 / 工站 / 服务各层怎么触发报警、人工清除与自动清除（ClearAlarmAutomatically）的区别、SECS 上报字段。新增报警、改报警文案或等级、处理"未定义报警"时加载。
argument-hint: "[报警场景描述]"
---

# 报警码

> 源文件只在框架仓库 `.claude/skills/pf-add-alarm/` 维护；业务项目里的这份由 NuGet 包 `PF.AutoFramework.AgentSkills` 编译时同步，**不要在业务项目里修改**。

## 1. 定义在哪
| 场景 | 位置 |
|---|---|
| 业务项目 | Config.xlsx「报警码」表 → VS 生成 `PF.WorkStation.<项目>\CostParam\AlarmDefinitions.cs`。**改表再生成，不手改生成文件** |
| 框架 Demo | `PF.WorkStation.AutoOcr\CostParam\AlarmCodesExtensions.cs` |
| 框架通用（硬件 / 系统 / 工站基类用） | `PF.Core` 的 `AlarmCodes.*`，框架维护者改 |

- 报警字典启动时**反射扫描已加载程序集**里带 `[AlarmInfo]` 的 `public const string`，无需注册。所以报警码要放在启动时已加载的工站业务程序集里；不要放进按目录动态加载的模块（`IsModuleProject`）——扫描时还没加载，触发时会显示"未定义报警"。
- 先查有没有可复用的码（`AlarmCodes.Hardware.*`、`AlarmCodes.System.*` 及项目已有码），语义相同就复用，不为每个调用点造一个码。

## 2. `[AlarmInfo]` 参数
```csharp
[AlarmInfo("流程异常/运动",                       // category：报警中心分组
    "工位1上料-Z轴移动到取料位失败",                  // message：中文描述（报警中心显示）
    "WS1 feed: Z move to pick failed",             // messageEn：英文，≤35 字符（SECS ALTX）
    AlarmSeverity.Error,                           // severity
    "1. 检查Z轴伺服是否报警;\n2. 检查取料位点位是否示教;\n3. 复位后重试;",   // solution：排故 SOP，逐步可操作
    50101,                                         // messageID：数字编号（SECS ALID），全项目唯一且永久不变
    "WS1 feed: Z move to pick failed",             // messageIDHex：英文文本（≤40），与 messageEn 一致即可
    "/PF.WorkStation.<项目>.UI;component/ModelImages/上料模组.png",   // imagePath：可选，出事机构的图
    ClearLevel = UserLevel.Engineer)]              // 可选，默认 Operator
public const string ZMoveFailed = "PROC_WS1F_MOT_001";
```
- **报警码字符串**（常量值）与 **MessageID** 是对外标识：报警历史、现场清除等级配置、Host 都按它们认。**发布后不改名、不复用、不挪作他用**；废弃就删掉，别改成别的含义。
- 删除或改名一个码 = 启动时数据库里这条定义被删、现场为它配置的清除等级随之丢失（启动日志逐条记录）。
- 命名：`<类别>_<模块>_<子类>_<序号>`，与同文件现有风格一致；常量名用英文 PascalCase。
- MessageID：全项目唯一，不要求连续；新增时接着最大号往后编，先 Grep 全项目确认没被占用。删除已发布的报警时，把编号和 Code 记到 Config.xlsx「报警作废编号」页，校验会拦住再次使用（需 VS 扩展支持这一页，旧版扩展会忽略它，并仍要求同组编号连续）。
- 文案写清**现象**，SOP 写**怎么查、怎么恢复**，不要只写"异常"。运行时的具体数值放运行时消息（见第 4 节），不要拼进常量文案。

## 3. 严重等级与清除等级
| Severity | 用于 |
|---|---|
| `Information` | 记录性事件，无需处理 |
| `Warning` | 设备仍可运行，建议处理（如磁盘将满、来料提示） |
| `Error` | 局部功能失常，影响生产（大多数流程 / 设备报警） |
| `Fatal` | 设备不能继续运行（急停、安全门、伺服故障） |

- 界面行为：`Warning` 及以上新报警会弹窗，`Error` 及以上的弹窗带复位按钮；标题栏颜色取活跃报警最高等级。`Information` 不弹窗。
- **等级不决定停不停机**（框架运行逻辑里没有按等级分支）：工站 `RaiseAlarm` 一律让工站进报警态；不想停机的提示不要走工站报警（见第 4 节）。
- `ClearLevel`：人工清除 / 复位该报警所需最低用户等级。**只在首次写库时取特性值**，之后以现场「权限管控 → 异常权限配置」为准——改代码不会改现场；要改现场到该页面改或「恢复默认」。复位需 ≥ 当前活跃报警中最高的清除等级。
- 安全类（急停、安全门、光幕）一般 `Fatal` + `ClearLevel` 不低于工程师，先与用户确认。

## 4. 在哪一层、怎么触发
| 层 | 写法 |
|---|---|
| 设备（`BaseDevice`） | `RaiseAlarm(code, msg)`；会自行恢复的断线类用 `UpdateAutoClearableHealth(faulted, code, msg)`，见 `pf-new-device` |
| 模组（`BaseMechanism`） | 返回 `MechResult.Fail(code, msg)`，**不自己触发**；由工站决定 |
| 受监控资源（`MonitoredResourceBase`，非硬件：外部进程、服务、通讯链路） | 与设备相同：`RaiseAlarm(code, msg)` / `UpdateAutoClearableHealth(faulted, code, msg)`。挂在模组上时随模组冒泡到工站；全局登记时 Source = `ResourceId`。框架内置码 `AlarmCodes.Resource.*`（编号 491xx） |
| 工站业务循环 | `RouteToError(错误步, 恢复步, r.ErrorCode)` → 错误步里 `RaiseAlarm(_cachedErrorCode ?? 默认码, 运行时消息)`，见 `pf-new-station` |
| 工站初始化 / 复位钩子 | **只抛异常**，基类按 `StationInitFailed` / `StationResetFailed` 带异常信息上报；钩子里不调 `RaiseAlarm` |
| 不停机的提示 / 服务层 / 非工站代码 | `IAlarmService.TriggerAlarm(source, code, runtimeMessage)`；条件恢复后 `ClearAlarmAutomatically(source, code)` |

- `TriggerAlarm` 按 `(source, code)` 幂等，重复触发不会刷屏；`source` 用稳定的名字（工站名 / 模组名 / 服务名）。
- 运行时消息写现场值："X轴位置偏差 3.52mm（允许 0.5mm）"。
- 没带码的报警（`TriggerAlarm()` 无参）是级联报警，主控会过滤——报警列表为空、只看到状态变红，就是这里漏了码。

## 5. 清除：人工 vs 自动（最容易出事）
- `IAlarmService.ClearAlarm(...)` = **人工清除**：会发硬件复位请求，主控对同名报警态的工站执行局部复位。只用于操作员点按钮的入口。
- 程序检测到条件恢复（门关上、信号回来、液位恢复）**必须用 `ClearAlarmAutomatically`**；误用 `ClearAlarm` 会在无人操作时触发工站复位动作。
- 界面复位按钮调 `IMasterController.RequestSystemResetAsync()`（做权限检查），不调 `ResetAllAsync()`。
- 设备层自动消警只撤销显示，工站仍需操作员复位才能续跑。

## 6. SECS/GEM
- `MessageID` / `MessageEn` 是给 Host 报警上报（ALID / ALTX）准备的字段；S5F1 上报本身在项目 SECS 模组里实现，按 `pf-secsgem`。已与 Host 约定的 ALID 清单变化时同步告诉用户。

## 7. 完成前自查
- [ ] 先找过可复用的现有码
- [ ] 报警码字符串、MessageID 全项目唯一；没有改动已发布码的含义
- [ ] messageEn ≤35 字符；SOP 可操作；需要时配了图片
- [ ] Severity 与 ClearLevel 合理，安全类已与用户确认
- [ ] 业务项目改的是 Config.xlsx 并已生成，未手改 `AlarmDefinitions.cs`
- [ ] 触发路径符合第 4 节；自动恢复用的是 `ClearAlarmAutomatically`
- [ ] 仿真里触发一次：报警中心显示正确文案（不是"未定义报警"），能按权限复位
