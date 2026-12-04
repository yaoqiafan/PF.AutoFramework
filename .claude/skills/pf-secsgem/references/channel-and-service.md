# 本机通道 / SECS 服务 / 托盘参考

## 仓库分工

| 内容 | 位置 | 以谁为准 |
|---|---|---|
| 本机通道帧常量、握手结构 | 框架 `PF.Core\Constants\SecsGemLocalChannel.cs` | **唯一定义**，两端共用 |
| 主程序侧客户端 | 框架 `PF.Infrastructure\SecsGem\Incentive\Client\InternalClient.cs` | 框架 |
| 编解码 | 框架 `PF.Infrastructure\SecsGem\Tools\SecsGemMessageProcessor.cs` / `SecsGemMessageTools.cs` | 框架 |
| Windows 服务（HSMS、6800 监听、link.json） | 托盘仓库 `..\PF.SecsGem.Tray\PF.SecsGem.Service` | **托盘仓库**；框架内 `PF.SecsGem.Service` 是旧副本 |
| 托盘 / 管理管道 `\\.\pipe\PF.SecsGem.Manage` | 托盘仓库 `PF.SecsGem.Tray` / `PF.SecsGem.Contracts` | 托盘仓库（约束见其 `AGENTS.md`） |

改托盘仓库前先读它的 `AGENTS.md`。

## 本机通道帧（127.0.0.1:6800，单连接）

| 命令字节 | 方向 | 格式 |
|---|---|---|
| `0x00` 报文帧 | 双向 | `[0x00][长度 4 字节大端][SECS 报文]` |
| `0x02` Host 状态帧 | 服务→主程序 | `[0x02][状态 1 字节]` |
| `0x03` 握手帧 | 双向 | `[0x03][SecsGemLocalHello JSON][0x0A]` |
| `0x04` 链路配置帧 | 服务→主程序 | `[0x04][SecsGemSystemParam JSON][0x0A]` |

- 新帧一律文本帧，用 `SecsGemLocalChannel.BuildTextFrame` 组包（JSON 只含可打印 ASCII，旧端逐字节丢弃可安全越过）。**不要加二进制长度头**：长度首字节 0x00 会被旧端当成报文帧，吞掉后续报文。
- 版本：只加帧类型 / 加 JSON 字段 → 不升 `ProtocolVersion`；改变既有帧含义 → 加一，并按需提高 `MinCompatibleVersion`。
- 接入时序（服务侧）：握手 → 链路配置 → Host 状态 → 开 HSMS。主程序等握手 `HelloTimeout`（2s），超时判为旧版服务（`SecsGemServiceHandshake.Legacy`）。
- 新增帧必须同时验证：新主程序↔旧服务、旧主程序↔新服务两种组合都不出错。

## 主程序侧行为（InternalClient）
- `AutoReconnect = true`、间隔 3000ms；主动 `Close` 才终止重连。
- 首连失败返回 false（机构初始化如实报警），后台继续重连；处理循环与连接状态无关。
- `SendMessage`：未连接抛异常；SystemBytes 为空时自动生成；**发出的请求不进应答缓存**（否则等待会取到请求本身）。
- `WaitForReplyAsync(key, 5000)`：10ms 轮询应答缓存，超时抛 `TimeoutException`（`SecsGemManger.WaitSendMessageAsync` 捕获后返回 `(false, null)`）。
- 应答缓存有留存期清理，没人等的应答不会永久堆积。

## 服务与项目的关系
- 服务名固定 `SecsGemService`，**全机唯一**（6800 和 HSMS 被动端口都只有一个）。不要按项目注册多个服务。
- 独立服务（2.1.0+）链路配置存 `D:\PFConfig\PFAutoFrameWork\SecsGemService\link.json`；`appsettings.json` 的 `ProjectName` 只是首次迁移来源。存在 link.json 时主程序跳过 `VerifySecsServiceProjectBinding`。
- 没有链路配置时服务不开 HSMS 监听（不用默认值建链）。
- 安装 / 升级服务只能由超级用户在托盘「管理界面 → 操作」完成；**不要**给安装包或托盘加命令行安装入口。

## 发布与联调
1. 框架改 `PF.Core` / `PF.Infrastructure` 中 SECS 相关代码 → 托盘仓库跑 `Setup-LocalDev.bat` 切到源码引用联调。
2. 联调覆盖：握手、链路配置下发写库、Host 收发、新旧版本交叉组合。
3. 通过后再升包版本发 NuGet（只升改动的包 + Meta），托盘删 `local-dev.props` 回 NuGet 模式，`-p:PFLocalDev=false` 打包。
4. 本机已装服务会占 6800：联调前需用户以管理员 `net stop SecsGemService`（本会话终端通常没有管理员权限，请用户执行）。
