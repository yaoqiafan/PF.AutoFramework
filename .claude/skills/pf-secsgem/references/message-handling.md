# 报文处理参考（SECS 模组层）

以 Demo `PF.WorkStation.AutoOcr\Mechanisms\WSSecsGemModule.cs` 为蓝本。业务项目用 VS 扩展模板生成的 `SecsGemMechanismBase`（扩展仓库 `PF.AutoFramework.VsExtension\...\Mechanisms\SeceGemBase\SecsGemMechanismBase.cs`），结构相同。

## 关键类型速查

| 类型 | 位置 | 要点 |
|---|---|---|
| `ISecsGemManager` | `PF.Core.Interfaces.SecsGem` | `ConnectAsync` / `DisconnectAsync` / `SendMessageAsync` / `WaitSendMessageAsync(msg, sysHex)` / `IsConnected` / `ParamsManager` / `CommandManager` / `MessageUpdater` / `MessageReceived` |
| `SecsGemMessage` | `PF.Core.Entities.SecsGem.Message` | `Stream` / `Function`（int）/ `WBit` / `SystemBytes`（`List<byte>`）/ `RootNode` / `IsIncoming`（只影响日志方向箭头） |
| `SecsGemNodeMessage` | 同上 | `DataType` / `Data`（大端序字节）/ `SubNode` / `TypedValue`（解析出的值）/ `IsVariableNode` + `VariableCode`（模板变量占位） |
| `DataType` | `PF.Core.Enums` | `LIST` `Binary` `Boolean` `ASCII` `JIS8` `CHARACTER_2` `I1` `I2` `I4` `I8` `U1` `U2` `U4` `U8` `F4` `F8` |
| `SecsGemMessageTools` | `PF.Infrastructure.SecsGem.Tools` | `GenerateSystemBytes()`、`ByteArrayToHexStringWithSeparator(bytes)`、`CreateAsciiNode/CreateU4Node/CreateListNode/...` |
| `ValidateConfiguration` | `PF.Core.Entities.SecsGem.Params.ValidateParam` | `GetVID(uint)` / `SetVIDValue(uint, object)` / `GetCEID` / `GetLinkedReports` / `GetLinkedVIDs`，经 `ParamsManager.GetParam<ValidateConfiguration>(ParamType.Validate)` 取 |

## 节点构造

```csharp
new SecsGemNodeMessage(DataType.ASCII, "MDLN");
new SecsGemNodeMessage(DataType.U4, ceid);                 // 数值接受任意可 Convert 的输入，内部转大端
new SecsGemNodeMessage(DataType.Binary, new byte[] { 0x00 });
new SecsGemNodeMessage(DataType.LIST, new List<SecsGemNodeMessage> { a, b });
new SecsGemNodeMessage(DataType.LIST, 0);                  // 空列表 <L [0]>
```

读取：
- 单值数值：`Convert.ToUInt32(node.TypedValue)`（多元素数值项的 `TypedValue` 是数组）。
- 字符串：`node.TypedValue?.ToString()`。
- Binary：`node.Data`（**不要用 TypedValue**）。Demo `HandleS10F3Message` 里 `((byte[])subNodes[0].Data)[0]` 是正确写法。
- 访问 `SubNode[i]` 前先校验 `Count`，结构不对回拒绝码而不是抛异常。

## 路由与派发（照抄）

```csharp
private void SecsGemManger_MessageReceived(object? sender, SecsMessageReceivedEventArgs e)
{
    var message = e.Message;
    message.IsIncoming = true;
    _secsGemlog.Info($"收到 SecsGem 消息: {message}");
    if (message.Function % 2 == 0) return;          // 应答报文（含 Host 回的 S6F12）不进路由

    string sf = $"S{message.Stream}F{message.Function}";
    switch (sf)
    {
        case "S1F1": Dispatch(sf, HandleS1F1Message, message); break;
        // ...
        default: _secsGemlog.Warn($"未处理的 SecsGem 消息: {message}"); break;
    }
}

private void Dispatch(string sf, Func<SecsGemMessage, CancellationToken, Task> handler, SecsGemMessage message)
{
    _ = Task.Run(async () =>
    {
        try { await handler(message, default); }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _secsGemlog.Error($"处理 {sf} 消息失败（未能回复主机，主机侧将出现 T3 超时）: {ex.Message}");
        }
    });
}
```

未实现的 Primary 若 W 位为 1，Host 会 T3 超时。正式项目应考虑对未知 Stream/Function 回 S9F3/S9F5（框架当前未提供，新增时与用户确认）。

## 应答模板（Host → 设备）

```csharp
private async Task HandleS2F41Message(SecsGemMessage request, CancellationToken token = default)
{
    byte hcack;
    try
    {
        token.ThrowIfCancellationRequested();
        var root = request.RootNode;
        if (root?.SubNode == null || root.SubNode.Count != 2)
        {
            hcack = 0x03;                                   // 参数非法
        }
        else
        {
            string rcmd = root.SubNode[0].TypedValue?.ToString() ?? "";
            hcack = await ExecuteRemoteCommandAsync(rcmd, root.SubNode[1], token); // 0 接受 / 1 不存在 / 2 现在无法执行 / 3 参数非法
        }
    }
    catch (OperationCanceledException) { throw; }
    catch (Exception ex)
    {
        _secsGemlog.Error($"处理 S2F41 失败: {ex.Message}");
        hcack = 0x02;
    }

    var reply = new SecsGemMessage
    {
        Stream = 2,
        Function = 42,
        WBit = false,
        SystemBytes = request.SystemBytes,                  // 必须沿用请求的
        RootNode = new SecsGemNodeMessage(DataType.LIST, new List<SecsGemNodeMessage>
        {
            new SecsGemNodeMessage(DataType.Binary, new byte[] { hcack }),
            new SecsGemNodeMessage(DataType.LIST, 0),
        }),
    };
    _secsGemlog.Info($"发送 SecsGem 消息: {reply}");
    await _secsGemManger.SendMessageAsync(reply);
}
```

要点：结论先算出来，**只在一个出口发应答**，避免异常分支漏回或回两次。

## 主动上报模板（设备 → Host）

```csharp
public async Task<bool> ReportEventAsync(uint ceid, CancellationToken token = default)
{
    if (!_secsGemManger.IsConnected) { _secsGemlog.Warn($"SECS 未连接，跳过事件 {ceid}"); return false; }

    var msg = CreateS6F11(ceid);                            // WBit = true
    msg.SystemBytes = SecsGemMessageTools.GenerateSystemBytes();
    string key = SecsGemMessageTools.ByteArrayToHexStringWithSeparator(msg.SystemBytes.ToArray());

    var (ok, reply) = await _secsGemManger.WaitSendMessageAsync(msg, key);   // 默认 5s，失败返回 (false, null)
    if (!ok) { _secsGemlog.Warn($"S6F11 CEID={ceid} 未收到 S6F12"); return false; }

    var ackc6 = reply.RootNode?.Data is { Length: > 0 } d ? d[0] : (byte)0xFF;
    return ackc6 == 0x00;
}
```

只发不等：`await _secsGemManger.SendMessageAsync(msg)`（未连接会抛 `InvalidOperationException`）。

上报前更新变量：

```csharp
var cfg = _secsGemManger.ParamsManager.GetParam<ValidateConfiguration>(ParamType.Validate);
cfg.SetVIDValue(2001u, lotId);       // 按 VID 的 DataType 自动转换，返回 false 表示转换失败/不存在
```

## 用命令库模板发送

```csharp
var cmd = await _secsGemManger.CommandManager.GetCommandAsync("上报批次开始");  // 按命令 Name 查
if (cmd?.Message == null) return;
var msg = SFCommand.FromJson(cmd.ToJson()).Message;       // 克隆，缓存实例不能改
_secsGemManger.MessageUpdater.UpdateVariableNodesWithVIDValues(msg);   // 填 IsVariableNode 节点
msg.SystemBytes = SecsGemMessageTools.GenerateSystemBytes();
```

同一 SxFy 可以有多条命令，按 S/F 查用 `CommandManager.IncentiveCommands.FindCommands(...)`。

## Demo 中已知的"不要照抄"之处
（来自 2026-11 审计，见记忆 project_audit_deferred_issues，修复前以本文规则为准）
- `GenerateSystemBytes` 自建计数器从 1 起 → 用框架 `SecsGemMessageTools.GenerateSystemBytes()`。
- S2F41 一律回 HCACK=0 且不执行。
- S1F2 / S1F14 的 MDLN、SOFTREV 写死 → 应取自系统参数。
- S7F3 忽略报文里的 PPID。
- 报表定义（S2F33）与事件链接（S2F35）只在内存，重启丢失。
