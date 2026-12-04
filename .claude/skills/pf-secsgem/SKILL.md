---
name: pf-secsgem
description: PF.AutoFramework 的 SECS/GEM 开发管控。凡是涉及 SECS/GEM 的改动都先加载：写或改 SECS 模组（如 WSSecsGemModule / SecsGemMechanismBase）、新增 SxFy 报文处理或主动上报（S6F11 / S5F1 等）、VID/CEID/ReportID/CommandID 配置、命令库模板、ISecsGemManager / InternalClient / 本机通道 6800 / PF.SecsGem.Service / PF SecsGem 托盘相关代码，以及排查 Host T3 超时、收不到报文、连接不上等问题。
argument-hint: "[要做的事，如：新增 S2F41 远程命令处理 / 上报 CEID 1001 / 排查 T3 超时]"
---

# PF SECS/GEM 开发管控

> 源文件只在框架仓库 `.claude/skills/pf-secsgem/` 维护；托盘仓库按路径引用，业务项目里的这份由 NuGet 包 `PF.AutoFramework.AgentSkills` 在编译时同步，**不要在业务项目里修改**（下次编译会被覆盖），要改请提交到框架仓库。
>
> **路径约定**：标"框架仓库"的路径只在框架源码里存在；业务项目的 SECS 模组是 VS 扩展模板生成的 `PF.WorkStation.<项目>\Mechanisms\<项目>SecsGemModel.cs`（继承同目录 `SeceGemBase\SecsGemMechanismBase.cs`）。在业务项目里**只改 SECS 模组与配置**；框架底层（InternalClient、帧定义等）和服务 / 托盘的问题记下来交给框架维护者，不要在业务项目里复制一份框架代码去改。

SECS/GEM 跨了**三个进程、两个仓库**，改错一处往往在现场才暴露（Host 侧 T3 超时、报文被吞、抢走别的项目的服务）。动手前先按下面的"定位"判断改动落在哪一层，再读对应参考文件。

## 1. 定位：改动落在哪一层

```
Host（EAP）
  │ HSMS（被动端口，全机唯一）
PF.SecsGem.Service（Windows 服务，全机唯一，名固定 SecsGemService）
  │ 本机通道 127.0.0.1:6800（单连接）
主程序：InternalClient → SecsGemManger(ISecsGemManager) → 项目的 SECS 模组（BaseMechanism）
```

| 要做的事 | 改哪里 | 先读 |
|---|---|---|
| 新增/修改某个 SxFy 的应答、主动上报事件/报警、远程命令 | **项目的 SECS 模组**（框架仓库 Demo：`PF.WorkStation.AutoOcr\Mechanisms\WSSecsGemModule.cs`；业务项目：`<项目>SecsGemModel.cs`） | [references/message-handling.md](references/message-handling.md) |
| VID/CEID/ReportID/CommandID、命令库模板 | 配置数据（SECS 调试页 / `SecsGemConfig.db` / Excel 导入），一般**不改代码** | [references/config-and-data.md](references/config-and-data.md) |
| 收发底层、解析、重连、握手 | 框架仓库 `PF.Infrastructure\SecsGem\`、`PF.Core\Entities\SecsGem\`（业务项目：只记录问题交框架维护者） | [references/channel-and-service.md](references/channel-and-service.md) |
| HSMS 监听、链路配置（IP/端口/DeviceID/T3…）、服务安装 | **托盘仓库** `PF.SecsGem.Tray`（与框架仓库同级目录；服务以那边为准）；现场改链路配置用托盘「管理界面 → 链路配置」 | [references/channel-and-service.md](references/channel-and-service.md) |
| 项目不用 SECS | `App` 重写 `UsesSecsGemService => false`，并把项目自己注册的 SECS 模组一起用 `if (UsesSecsGemService)` 包起来 | 本文第 3 节 |

框架仓库里的 `PF.SecsGem.Service` 是**旧副本**，服务端逻辑以托盘仓库为准；改服务先改托盘仓库，框架侧副本若还要保留需同步。

## 2. 红线（违反任一条都要停下来改）

1. **模组初始化顺序固定**：`ParamsManager.InitializationParams()` → 解析依赖 → `MessageReceived -=` 再 `+=` → 最后 `ConnectAsync()`。先连后订阅会丢掉 Host 立即发来的 S1F1；连接失败**不要退订**（InternalClient 后台每 3s 重连，连上即可应答）。
2. **`MessageReceived` 也会收到应答报文**（偶数 Function，包括 Host 对 S6F11 的 S6F12）。路由前先 `if (message.Function % 2 == 0) return;`。
3. **事件回调里不做耗时/阻塞工作**，一律 `Task.Run` 派发并兜底 catch 记日志（照 Demo 的 `Dispatch`）。异常要记成"未能回复主机，主机侧将出现 T3 超时"这类可排查的文字，**不能静默吞掉**。
4. **W 位为 1 的 Primary 必须有应答，异常分支也要回**（回拒绝码：DRACK=1、ACKC7=4、HCACK=1/2/3、ACKC10=1 等）。应答 = `Function + 1`、`WBit = false`、**`SystemBytes = request.SystemBytes`**。
5. **主动发出的 Primary 用 `SecsGemMessageTools.GenerateSystemBytes()`** 生成 SystemBytes，不要自己再写计数器（Demo 的 `WSSecsGemModule.GenerateSystemBytes` 从 1 自增，与框架随机起点的生成器可能撞号，是已知遗留问题，**新代码不要照抄**）。
6. **要等回复时，先给报文填好 SystemBytes 再算等待键**：键用 `SecsGemMessageTools.ByteArrayToHexStringWithSeparator(msg.SystemBytes.ToArray())`（空格分隔、大写）。SystemBytes 为空时 `SendMessage` 才现场生成，你事先算出的键就对不上，必然超时。
7. **`SendMessageAsync` 未连接时抛 `InvalidOperationException`**；工站流程里上报事件要么先判 `IsConnected`，要么 catch，**不能让 SECS 断线把工站打进报警**（除非业务明确要求在线才生产）。`WaitSendMessageAsync` 超时返回 `(false, null)`，必须处理。
8. **命令库模板不要原地改**：`ICommandManager.GetCommandAsync(name)` 返回的是缓存里的共享实例。发送前先克隆 `SFCommand.FromJson(cmd.ToJson()).Message`，再 `MessageUpdater.UpdateVariableNodesWithVIDValues(msg)`、再赋新的 SystemBytes（模板里存过 SystemBytes，不覆盖就每次同号）。
9. **节点数据是大端序线格式**：构造用 `new SecsGemNodeMessage(DataType.X, value)` 或 `SecsGemMessageTools.CreateXxxNode`，**不要手写 `Data = BitConverter.GetBytes(...)`**（小端）。读 Binary 用 `node.Data`，**不要用 `TypedValue`**（构造出来是 "01 FF" 字符串，解析出来是 `byte[]`，两边不一致）。
10. **本机通道帧只在 `PF.Core.Constants.SecsGemLocalChannel` 定义**；新帧必须是 `[命令][JSON][0x0A]`，**不加二进制长度头**；只加帧/加字段不升 `ProtocolVersion`。**任何程序都不要再去连 6800**（服务把新接入当主程序，会顶掉真正的主程序）。
11. **链路配置（SystemConfigs / `SecsGemSystemParam`）由服务管理**（独立服务 2.1.0 起，`LinkConfigManagedByService = true`）：主程序侧不要写代码去改它，改了下次接入会被服务下发覆盖；现场改到托盘「管理界面 → 链路配置」。
12. **数据库只用 UoW**：`using var scope = db.BeginScope(); var repo = scope.GetRepository<T>(SecsDbSet.X); … await scope.SaveChangesAsync();`，`SecsDbSet` 与实体类型必须一一对应（命令 ID 的枚举成员拼作 `CommnadIDs`，不要"顺手订正"）。
13. **运行中改 SECS 配置要过守卫**：UI 里新增修改入口时调用 `SecsConfigSafety.EnsureCanModifyAsync(...)`；导入走"先加载副本、成功再替换"（`LoadValidateStagedAsync` 的做法）。
14. **跨仓库协议改动先联调再发包**：框架 + 托盘两边用本地开发模式（托盘 `Setup-LocalDev.bat` → `local-dev.props`）联调通过后才发 NuGet，正式打包 `-p:PFLocalDev=false`。

## 3. 常见任务流程

### A. 新增一个 Host → 设备的报文处理（如 S2F41、S2F37、S5F3）
1. 读 [references/message-handling.md](references/message-handling.md) 的"应答模板"。
2. 在路由 `switch` 里加一个 `case "SxFy": Dispatch(str, HandleSxFyMessage, message); break;`。
3. 写 `HandleSxFyMessage(SecsGemMessage msg, CancellationToken token)`：先校验 `RootNode` 结构（不合法回拒绝码，不要抛），再执行业务，最后回 `SxF(y+1)`。
4. 需要碰工站/机构时，通过容器按 ServiceKey 在 `InternalInitializeAsync` 里解析好（构造函数里不解析），并对 null 做降级应答（参考 `HandleS7F19Message`）。
5. 远程命令（S2F41）真正驱动机台时，走 `IMasterController` 的公开入口，并按当前状态回 HCACK=2（现在无法执行），**不要一律回 0**（Demo 现状是一律回 0 且不执行，属待完善示例）。

### B. 设备 → Host 主动上报（事件 S6F11 / 报警 S5F1 / 自定义）
1. 先更新 VID 值：`GetParam<ValidateConfiguration>(ParamType.Validate).SetVIDValue(code, value)`（按 DataType 转换），**不要直接写 `vid.Value`**。
2. 组包后用新 SystemBytes、`WBit = true` 发送；需要确认结果就 `WaitSendMessageAsync` 并处理超时。
3. S6F11 依赖 Host 先发 S2F33/S2F35 定义报表与链接；未链接的 CEID 按标准静默不发。Demo 的定义只存在内存里，重启丢失——项目若要求断电保持需自行持久化（并写原子文件，见 `AGENTS.md` 的 `AtomicFile`）。
4. 工站里调用上报时不阻塞主流程：要么 `_ = module.TriggerDynamicEvent(...)` 并在内部兜底，要么 await 但 catch 掉 SECS 异常。

### C. 项目关闭 SECS
`protected override bool UsesSecsGemService => false;` 之外，还必须：
- 项目自己的 SECS 模组注册、`InitializeMechanismsAsync` 名单都用 `if (UsesSecsGemService)` 包起来（参照 Demo `PF.Application.Shell\App.xaml.cs`）。否则 `MainWindow` 注入 `IEnumerable<IMechanism>` 时解析失败，启动即崩。
- 构造注入 `ISecsGemManager` 的 ViewModel 改为 `IsRegistered<ISecsGemManager>()` 判断后再 Resolve。

### D. 排查
| 现象 | 先查 |
|---|---|
| Host 侧 T3 超时 | 主程序日志 SecsGem 分类里有没有"处理 SxFy 消息失败"；handler 是否有未应答分支；应答是否带了请求的 SystemBytes |
| 设备收不到 Host 报文 | 模组是否先订阅后连接；是否有别的程序连了 6800（托盘「概览」看接入方 / "被顶替"事件）；服务有无链路配置（无 link.json 不开 HSMS） |
| 等回复总超时 | 规则 6：等待键是否在 SystemBytes 赋值之后计算 |
| Host 解析出错类型/错值 | 节点是否手写了小端 `Data`；模板占位节点类型与 VID 类型不一致 |
| 主程序改了 IP/DeviceID 不生效 | 规则 11，去托盘改 |
| 报文日志 | 服务 `D:\PF_Logs\SecsGem\Service\Protocol\`；服务启动失败 `D:\PF_Logs\SecsGem\Service\startup-error.log`；托盘 `D:\PF_Logs\SecsGem\Tray\` |

## 4. 编码与文件注意
- （框架仓库）`PF.Core\Interfaces\SecsGem\ISecsGemManager.cs`、`PF.Core\Entities\SecsGem\Message\SecsGemMessage.cs` 等个别老文件是 **GBK 编码**，Edit 工具会拒绝；改这类文件前先问用户是否转 UTF-8，不要用会改变编码的方式整文件重写。
- 部分开发机上源码在磁盘上透明加密：Bash / python 读到乱码时改用 Read / Grep / Edit / PowerShell 读改源码。
- 公开 API 改动（`PF.Core` / `PF.Infrastructure` 接口、`SecsGemLocalChannel`）会影响托盘仓库和各业务项目，改前先列出受影响方给用户确认。

## 5. 完成前自查
- [ ] 每个新增 handler：结构校验 → 业务 → 应答；所有 catch 分支都回了拒绝码
- [ ] 应答用请求的 SystemBytes、`WBit=false`；主动报文用 `GenerateSystemBytes()`、需要回复的 `WBit=true`
- [ ] 没有在事件回调里同步做耗时工作；异常都有日志
- [ ] 没有原地修改 `GetCommandAsync` 返回的模板
- [ ] 没有手写小端 `Data`；读 Binary 用 `.Data`
- [ ] SECS 断线不会把工站打进报警（或业务明确要求）
- [ ] 跨仓库/协议改动已告知用户需联调后再发包
- [ ] `dotnet build -c Release` 通过（无测试项目，运行验证需 Shell 启动 + SECS 调试页收发）
