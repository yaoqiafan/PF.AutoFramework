---
name: pf-params
description: PF.AutoFramework 的参数、配方与持久化规范：数据该存哪（系统参数 E_Params / 硬件与通讯配置 / 配方 / 工站记忆参数 / 点位 / 自有 JSON 文件 / 生产记录）、IParamService 读写的坑（值类型默认值、未注册 POCO 被启动清理删除、改名丢值）、RegisterParamType、配方字段增改与 DeepClone、FlushMemory、AtomicFile、参数变更触发重新初始化。新增参数 / 配方字段 / 需要持久化的数据，或排查"参数保存后重启没了、读出来是 0"时加载。
argument-hint: "[要保存的数据描述]"
---

# 参数、配方与持久化

> 源文件只在框架仓库 `.claude/skills/pf-params/` 维护；业务项目里的这份由 NuGet 包 `PF.AutoFramework.AgentSkills` 编译时同步，**不要在业务项目里修改**。

## 1. 先定存哪
| 数据 | 存法 | 位置 |
|---|---|---|
| 工程师在参数页调的系统设置（路径、阈值、开关、屏蔽） | Config.xlsx「系统参数」→ `E_Params`（**必须填默认值和类型**） | `SystemParamsCollection.db` 系统参数表 |
| 设备 / 通讯连接参数 | Config.xlsx 硬件 / 通讯表 → `HardwareConfig` / `CommunicationConfig` | 硬件 / 通讯表 |
| 随产品切换的工艺参数 | 配方 `<项目>RecipeParam : RecipeParamBase`，经 `IRecipeService<T>` | `Recipe\` 下 JSON |
| 工站断点、计数等运行记忆 | 工站记忆参数 `MemoryParam` + `FlushMemory()` | `StationMemoryParam\<工站名>.json` |
| 轴点位 | 模组 `EnsurePointsExist<TEnum>(axis)` + 调试页示教 | `AxisPoints\` |
| 模拟量通道表 | `EnsureAnalogChannelsAsync<TIn,TOut>` | 硬件配置的 `Channels` |
| 项目自有的配置 / 数据文件 | 自定义 JSON，`AtomicFile` 读写 | `ConstGlobalParam.ConfigPath` 下自建子目录 |
| 每件产品的生产数据 | `IProductionDataService.RecordAsync<T>()` | `ProductionHistory.db` |

不要把运行期高频变化的数据（计数、断点）塞进参数表：每次写库都记审计日志、触发 `ParamChanged`。

## 2. 系统参数（`E_Params`）的坑
- **类型由默认值决定**：生成的 `[DefaultValue(...)]` 决定存储类型；Config.xlsx 里没填默认值的参数按**字符串**存，代码按 `int` / `double` / `bool` 读会反序列化失败、得到 0 / false（错误只记日志）。新增参数一律填默认值和类型。
- **值类型读取别依赖默认值重载**：`GetParamAsync<int>(name, 3)` 在参数不存在时返回 **0**，不是 3（值类型结果永远不为 null，`??` 不生效）。需要回退值时读可空类型：`await _param.GetParamAsync<int?>(name) ?? 3`。
- **改名 = 删旧建新**：启动清理会删掉"不在默认参数集里"的行，`E_Params` 成员改名后旧值丢失、新名取默认值。现场已在用的参数改名前先和用户确认，必要时写一次性迁移。
- 删除参数同理：删掉枚举成员，下次启动该行被清理（日志有"[参数清理]"逐条记录）。
- 写入：`SetParamAsync<T>` 要求引用类型；值未变化会跳过写库。界面上的修改要传 `UserInfo` 以便审计。

## 3. 自定义 POCO 参数
复杂结构（如一组工艺窗口）要在参数页显示 / 编辑时：
1. 在使用前注册到系统参数表：`paramService.RegisterParamType<SystemConfigParam, XxxPoco>();`（幂等，可放在使用它的模组构造函数里）。泛型顺序**实体在前、模型在后**。
2. 写进默认参数集：Shell `DefaultParameters.GetSystemDefaults()` 在遍历 `E_Params` 之后追加一条，`TypeFullName = typeof(XxxPoco).FullName`、`JsonValue = JsonSerializer.Serialize(new XxxPoco())`。
3. 两步缺一：未注册 → 日志警告"参数类型…未注册"；不在默认集 → **保存成功、重启后被清理**。
- 参数实体表只有系统 / 硬件 / 通讯 / 用户四张，不要自建参数实体表。
- POCO 字段增删：反序列化时缺的字段取属性初始值，多余的忽略；**字段改名会丢值**。

## 4. 读参数的时机
- 参数读取是数据库异步操作，**不要在工站循环每圈读**：初始化时读入字段，或订阅 `IParamService.ParamChanged` 更新缓存。
- 影响硬件 / 初始化结果的参数（轴参数、相机参数等）改了要重新初始化才生效：在主控里维护"需重新初始化的参数名"集合，`ParamChanged` 命中时置 `IsReinitializationRequired` 并触发 `ReinitializationRequired`（框架 Demo 主控 `_reinitTriggerParams` 是范例）。

## 5. 配方
- 字段加在 `<项目>RecipeParam`，**同时加进 `DeepClone()`**——漏了的话复制 / 另存配方时该字段丢失。
- 新字段给合理的属性初始值：老配方文件里没有这个字段，读出来就是初始值。
- 字段改名、改类型 = 老配方丢值或读失败；确需改时先和用户确认迁移方式。
- 校验规则用 DataAnnotations（`[Range]` 等），保存前 `Validate(out err)`。
- 读写都走 `IRecipeService<T>`，不直接读写 `Recipe\` 下的文件；切换配方用 `RecipeChangedAsync`，Host 按 PPID 选配方用 `RecipeParam(ppid)`。
- 工站在开始一批 / 一片前取当前配方的快照（`DeepClone`），运行中被改不影响在制品。

## 6. 工站记忆参数（断电续跑）
- 需要续跑的状态放 `StationMemoryBaseParam` 子类字段，工站改为 `StationBase<XxxMemory, XxxStep>`。
- 在关键状态变化后（取料完成、放料完成、计数变化）调 `FlushMemory()`；不要每圈都刷。
- 优雅退出写 `IsWrite=true`；启动读到 `false` 表示上次崩溃 / 断电，日志会提示核对断点步序——初始化钩子里恢复步序时异常步（≥100000）回到安全起点，见 `pf-new-station`。

## 7. 自有 JSON 文件
- 写：`PF.Infrastructure.Persistence.AtomicFile.WriteAllText(path, json)`（临时文件 + 刷盘 + 替换），**不用 `File.WriteAllText` 直接覆盖**——断电会留下空文件或半截文件。
- 读失败：先 `AtomicFile.BackupCorrupt(path)` 保留现场，再按默认值继续并记 Error 日志；不要静默用默认值覆盖原文件。
- 路径基于 `ConstGlobalParam.ConfigPath`，写成 `=>` 属性，**不要放进静态字段初始化器**（早于初始化求值会抛 `TypeInitializationException`）；不硬编码 `D:\PFConfig\...`。
- 多线程写同一文件要串行化（锁或单一写入者）。

## 8. 完成前自查
- [ ] 数据放对了地方（第 1 节）
- [ ] 新系统参数在 Config.xlsx 填了默认值与类型
- [ ] 值类型带回退读取用了可空类型
- [ ] POCO 参数既注册又在默认参数集里
- [ ] 没有改名 / 删除现场在用的参数或配方字段（或已和用户确认迁移）
- [ ] 配方新字段加进了 `DeepClone`，有初始值
- [ ] 循环里没有每圈读参数；需重新初始化的参数已登记
- [ ] 文件写入用 `AtomicFile`，路径基于 `ConfigPath` 且不在静态初始化器里
- [ ] 仿真启动两次：第二次启动后参数仍在、日志无"未注册"与意外的"[参数清理]"
