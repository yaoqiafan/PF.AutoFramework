---
name: pf-troubleshoot
description: PF.AutoFramework 项目的现场 / 运行问题排查：先收集哪些信息、日志与配置在哪（D:\PF_Logs 各分类、SECS 服务日志、startup-error.log、配置目录与数据库）、按症状对照原因（启动崩溃、设备不出现或连不上、掉线不报警、未定义报警、复位无效或无人操作自己复位、参数丢失、工站卡住、门锁不锁、安全钥匙无效、SECS 不通、界面卡顿）、诊断包收集。用户报告现场故障、贴日志、问"为什么…不…"时加载。
argument-hint: "[症状 / 报警码 / 日志片段]"
---

# 现场问题排查

> 源文件只在框架仓库 `.claude/skills/pf-troubleshoot/` 维护；业务项目里的这份由 NuGet 包 `PF.AutoFramework.AgentSkills` 编译时同步，**不要在业务项目里修改**。

## 红线
- **先查证据再下结论**：每个结论都要指向某行日志 / 某段代码 / 某条配置；没证据就说"需要什么信息"。
- **现场数据只读**：不删数据库"试试看"、不改现场配置；必须改时先备份 `D:\PFConfig\PFAutoFrameWork\<ProjectName>\` 并告诉用户改了什么。
- 安全相关（门锁、急停、安全钥匙）的问题，结论里写明需要真机复核，不要建议"先屏蔽掉"了事。
- 定位到框架缺陷时，写清复现条件交给框架维护者，不在项目里绕过。

## 1. 先收集
1. 发生时间（精确到分钟）、操作步骤、是否稳定复现。
2. 项目名（`App.xaml.cs` 的 `ProjectName`）、软件版本（标题栏徽章）、框架包版本（`Directory.Packages.props`）。
3. 仿真还是真机；当前登录等级。
4. 报警码与报警中心截图 / 文案；界面状态（初始化中 / 运行 / 报警态）。
5. 对应时间段的日志（见第 2 节）。

## 2. 去哪看
| 内容 | 位置 |
|---|---|
| 主程序日志 | `D:\PF_Logs\<分类>\<前缀>_yyyy-MM-dd.log`；分类：`Process` 流程（工站 / 模组 / 主控）、`Hardware` 硬件、`Vision` 视觉、`Communication` 通讯、`Operation` 交互（操作记录）、`Alarm` 报警、`System` 系统（含参数、配方、没写分类的）；老版本框架的流程日志在 `Default`（前缀 `General`）里，报警和操作在 `System` 里，另有 `Database` / `UI` / `Recipe` / `Custom` 目录。**不按项目区分**，一机多项目时注意甄别；默认保留 30 天 |
| 主程序 SECS 日志 | `D:\PF_Logs\SecsGem\Main\` |
| SECS 服务日志 | `D:\PF_Logs\SecsGem\Service\`（报文在其下 `Protocol\`）；起不来看 `startup-error.log` 与 Windows 事件查看器 |
| 配置与数据 | `D:\PFConfig\PFAutoFrameWork\<ProjectName>\`：`SystemParamsCollection.db`（参数 / 硬件 / 通讯 / 用户）、`AlarmHistory.db`（`AlarmRecord_<年>` 表）、`ProductionHistory.db`、`SecsGemConfig.db`、`StationMemoryParam\`、`Recipe\`、`AxisPoints\` |
| SECS 链路配置（托盘化服务） | `D:\PFConfig\PFAutoFrameWork\SecsGemService\link.json`；托盘「管理界面」可看实时报文、导出诊断包 |

读日志：从发生时间往前找第一条 Error / Fatal / Warn，再看它之前几秒的上下文；硬件问题同时看 `Hardware` 与 `System`。

## 3. 症状 → 常见原因
| 症状 | 先查 | 常见原因 |
|---|---|---|
| 启动即崩 / 卡 Splash | System 日志、Splash 最后一条消息 | `UnableToResolve`：不用 SECS 却还注册了 SECS 模组（见 `pf-new-project` 第 5 节）；`TypeInitializationException`：静态字段里用了 `ConfigPath`；"尚未初始化"：宿主没继承 `PFApplicationBase`；某机构 `InternalInitializeAsync` 返回 false |
| 启动弹"服务属于另一个项目" | — | 一机多项目，SECS 服务归最后安装的项目；不用 SECS 的项目没设 `UsesSecsGemService=false`。**不要照提示"接管"别人的服务** |
| 换项目 / 升级后参数全没了 | 配置目录名 | 两个项目 `ProjectName` 相同互相清空；老布局升级没跑 `Migrate-Config.ps1` |
| 参数保存后重启没了 | Database 日志"参数类型…未注册""[参数清理]" | POCO 未注册或不在默认参数集，见 `pf-params` |
| 参数读出来是 0 / false | Database 日志反序列化错误 | 系统参数没填默认值被当字符串存；值类型默认值重载陷阱，见 `pf-params` |
| 设备在硬件页不出现 | Hardware 日志 | 工厂 key 与「实现类」不一致（日志"实现类 … 不存在"会给出可用名称）；设备未启用；父设备 ID 写错 |
| 设备连不上 | Hardware 日志"第 N 次连接"、报警 `DeviceConnectFailed` | IP / 串口 / 卡号错；仍是仿真；厂商原生库缺失（`DllNotFoundException`，进程需 x64，看是否装了 `PF.Vendor.*`） |
| 设备掉线 / 限位不报警 | — | 机构初始化后健康监控被抑制，工站回零后没 `ResumeHealthMonitoring()` |
| 报警显示"未定义报警 (未知代码)" | System 日志"发现未定义报警代码" | 码没加 `[AlarmInfo]`，或报警码放在动态加载的模块程序集里 |
| 工站报警态但报警列表为空 | — | 进报警时没带码（级联报警被主控过滤）；钩子里应抛异常、循环里应 `RaiseAlarm(code, …)` |
| 点复位提示权限不足 | 「异常权限配置」页 | 活跃报警里有清除等级更高的报警；现场等级以数据库为准，改代码无效 |
| 点初始化 / 启动 / 复位没反应，清除报警后工站也不复位 | System 日志"例程「…」正在运行，拒绝…"；「系统调试 → 资源与例程」页顶部"占用" | 有例程（标定、采样等调试流程）占用主控；等它结束、在「资源与例程」页或发起页面中止，或按停止 / 急停 |
| 例程一启动就"未启动" | System 日志"[例程] …未启动" | 主控不在待机 / 未初始化 / 初始化报警；已有例程在跑；安全门没关好（同时有 DoorNotClosed 报警） |
| 无人操作时工站自己复位 | 代码里的 `ClearAlarm` 调用 | 程序自动恢复误用 `ClearAlarm`（应 `ClearAlarmAutomatically`） |
| 启动就"业务循环意外结束" | — | 某模式的 `ProcessXxxLoopAsync` 直接返回 |
| 工站停在某步不动 | 工站调试页步序描述、该步等待的信号 | 同步信号 scope 不一致；复位后信号没重置；上游没 `Release`；带 scope 的信号用了基类 `WaitSyncAsync` |
| 暂停后恢复 / 再启动，旧动作还在跑 | — | 触发 Start / Resume 用了同步 `Fire()` |
| 门从不上锁 | System 日志门锁相关 Warn | 主控构造没传输入监控与硬件管理；例程声明了 `RequiresDoorLock => false`；门被屏蔽（参数或安全钥匙，`MuteSource`）；仿真模式下不检测；`HW_SAFE_005`：轴未停稳保持上锁 |
| 锁定监控型门永远拒绝启动 | — | 没配门锁输出 |
| 恢复运行后某扇门不上锁 | — | 工站暂停钩子里调了 `SetSafetyDoorEnabled(false)` |
| 安全钥匙拧了不屏蔽 | 启动日志 Error | 名称对不上 / 端口与门信号重复 / 不在 Safety 组 |
| 门锁输出被写回（"与期望不一致，重新写出"） | — | 正常对账；调试时用 IO 调试页「门锁手动接管」 |
| 仿真初始化在"气缸到位 / 料盒到位"处超时 | — | 该输入没配联动规则 / 仿真默认值（Config.xlsx「IO点位」仿真联动列 → `IoSignalConfig.cs`）；App 没注册 `IIOSignalConfig`；临时可在 IO 调试页点击输入手动切换 |
| 真机某感应器读数和实物不符 | 报警 `HW_IO_OVR_001`、Hardware 日志"[IO屏蔽]" | 该输入被屏蔽（重启后保留）；IO 调试页红框端口右键「恢复正常」或「全部恢复」；屏蔽文件 `{配置目录}\IO\InputOverrides.json` |
| 海康 SDK 读码器有图没码，厂商软件却稳定，连续快点反而有码 | Hardware 日志每一帧的"收到帧…距触发 N ms"；`D:\PF_Logs\BarcodeImages` 的异常图（需先在硬件参数开启） | 一次触发输出多帧，首帧没码就返回了：硬件参数「多帧等待(ms)」设到大于带码帧的时间（PF.Infrastructure ≥ 2.4.0，工厂里要赋值 `FrameCollectMs` / `ImageSave`）；只有一帧且没码则查打光、曝光 |
| AO 不输出 | 日志"已拒绝写出" | 值超出通道限幅，按设计拒绝 |
| 停机后 AO 仍保持 | — | 停机路径没 `ApplySafeOutputsAsync()` |
| 界面卡顿 / 假死 | UI 日志、代码 | UI 线程上 `.Result` / `.Wait()`；同步读接口里做了通讯；后台事件直接改界面集合 |
| 内存持续增长 | — | 页面 VM 复用 / 静态事件未退订，见 `pf-ui-page` |
| SECS 不通 / T3 超时 / 收不到报文 | SECS 服务与主程序 SECS 日志、托盘实时报文 | 见 `pf-secsgem` 排查表 |

## 4. 输出
- 结论：最可能的原因 + 证据（日志行 / 代码位置 / 配置项）+ 置信度。
- 验证方法：怎么确认就是这个原因（看哪条日志、在仿真里怎么复现）。
- 处理：现场临时处置（不涉及安全屏蔽）与代码修复分开写；代码修复按对应 `pf-` 规范改，改完 `pf-review`。
- 证据不足时，列出还需要哪些文件 / 截图 / 复现步骤。

## 5. 请用户打包的诊断材料
- 发生当天及前一天：`D:\PF_Logs\` 下各分类日志；用 SECS 的加 `SecsGem\` 整个目录（托盘可直接导出诊断包）。
- `D:\PF_Logs\SecsGem\Service\startup-error.log`（如有）。
- 配置目录 `D:\PFConfig\PFAutoFrameWork\<ProjectName>\`（含数据库；先正常退出主程序再拷，避免拷到写了一半的库）。
- 软件版本、框架包版本、报警截图。
