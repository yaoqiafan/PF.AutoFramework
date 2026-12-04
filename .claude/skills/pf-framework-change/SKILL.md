---
name: pf-framework-change
description: 在 PF.AutoFramework 框架仓库里改框架本身（PF.Core / PF.Infrastructure / PF.Services / 模块 / Application.Base / UI 基础设施 / 安装脚本）时的流程与红线：七层依赖方向、公开 API 兼容性判断、默认行为不变、改完要同步的地方（Demo、VS 扩展模板、AGENTS.md、README、pf- 规范、发布说明草稿）、跨仓库联调、编码与文件约定。仅框架仓库使用；业务项目改自己的代码用其他 pf- 规范。
argument-hint: "[要改的功能 / 问题]"
---

# 修改框架本身

> 只属于框架仓库（目录里有 `.framework-only` 标记，不打进 `PF.AutoFramework.AgentSkills`）。发版另见 `/pf-release`，审查用 `/pf-review`（含 H 组框架专属检查）。

## 红线
- **依赖方向只能向下**（见 `AGENTS.md` 七层架构）：`PF.Core` 零外部依赖；`PF.Infrastructure` 零 Prism 依赖（Prism 桥接只在 `App.xaml.cs` / `PFApplicationBase`）；模块之间不互相引用。
- **已发布的公开 API 不删、不改签名、不改语义**：业务项目按 NuGet 版本升级，破坏会让现场项目升级时编译失败或行为悄悄变化。确需破坏时先和用户确认，走大版本或保留旧成员标 `[Obsolete("改用 …")]`。
- **默认行为不变**：新能力默认关闭 / 默认值等于旧行为（如"减速比默认 1""未配置时行为不变"）。必须改默认行为的，发布说明写进 `[行为变更]` 并说明项目侧怎么处理。
- **不新增测试项目**；验证靠编译 + Demo Shell 仿真运行 + 日志。
- **跨仓库改动先联调再发包**（托盘、VS 扩展、业务项目）：本地开发模式两边都测通，才交给 `/pf-release`。
- 不提交、不推送、不发包，除非用户要求。

## 1. 动手前
1. 确认改动落在哪一层、哪个包；跨包时列出每个包各改什么。
2. 找出公开面影响：`grep` 被改类型 / 成员在框架内、Demo（`PF.WorkStation.AutoOcr*`）、VS 扩展模板（`..\PF.AutoFramework.VsExtension\PF.AutoFramework.VsExtension\ProjectTemplates\`）里的用法；业务项目手里有的再问用户。
3. 判断兼容性等级（决定后面的版本号）：
   | 改动 | 等级 |
   |---|---|
   | 修 bug、内部重构、日志 | 补丁 |
   | 加接口成员（有默认实现）、加类 / 重载 / 可选参数、加配置项（默认旧行为） | 次版本 |
   | 接口加无默认实现的成员、删改公开成员、改默认行为 | 需用户确认；破坏性的走大版本 |
   接口加成员优先给默认实现（C# 默认接口方法），否则业务项目里的实现类全部编译失败。
4. 改动涉及现场数据（数据库表结构、参数键、配置文件格式、报警码）时，先设计老数据怎么处理：自动补列 / 迁移 / 兼容读取，不能让升级后的现场丢数据。

## 2. 写代码时
- 接口与枚举放 `PF.Core`，实现放对应层；`PF.Core` 只放契约、常量、特性、简单模型。
- 新增 XML 文档注释（`GenerateDocumentationFile` 开着，公开成员都要有 `<summary>`）。
- 报警码按 `pf-add-alarm`，新码不复用旧编号。
- 配置路径一律基于 `ConstGlobalParam.ConfigPath`，用 `=>` 属性；文件写入用 `AtomicFile`。
- 并发与状态机改动对照 `AGENTS.md`「并发安全规则」；安全门相关只能更安全，不能更宽松，改完列出需真机验证的点。
- **编码**：部分老文件是 GBK，`Edit` 可能拒绝或写坏；先确认文件编码，改 GBK 文件要保持原编码（或经用户同意整体转 UTF-8）。源码在磁盘上透明加密：读改用 Read / Edit / Grep / PowerShell，不要用 Bash / python 直接读源码。
- 包版本只在 `Directory.Packages.props`；新增第三方依赖先和用户确认（许可证、目标框架，注意 EF Core 停在 9.x、NPOI 停在 2.7.6 的原因）。

## 3. 改完要同步的地方
逐项过一遍，不适用的写"无"：
| 位置 | 什么时候要改 |
|---|---|
| Demo `PF.WorkStation.AutoOcr` / `PF.Application.Shell` | 新能力需要示范、或旧用法被替换 |
| VS 扩展模板 `ProjectTemplates\`（工站 / UI / Shell / `_SharedRoot`） | 新项目应默认带上的写法；模板里旧写法会被新项目照抄 |
| `Installer\` ↔ 模板 `_SharedRoot\Installer\` | 安装脚本两边保持同一份 |
| `Setup-LocalDev.bat` ↔ 模板 `_SharedRoot\Setup-LocalDev.bat` | 联调脚本两边一致 |
| `AGENTS.md` | 架构、服务关键细节、配置路径、「常见开发陷阱」表（新坑必加一行） |
| 各包 `README.md` | 公开用法变化 |
| `.claude/skills/pf-*` | 规范里写到的 API / 流程 / 路径变了。业务项目看不到框架源码，规范要同时给出业务项目里的对应位置；改了分发规范要升 `PF.AutoFramework.AgentSkills` |
| 发布说明草稿 | 每个改了的包，按 `[新增] / [修复] / [行为变更] / [升级须知]` 记下要点，交给 `/pf-release` 时直接用 |
模板与托盘在别的仓库：改动列出来交给用户，或用户要求时一起改，并在汇报里写明跨了哪些仓库。

## 4. 验证
1. `dotnet build -c Release`，无新增错误 / 警告（输出是中文，按"错误""警告"过滤）。
2. 启动 Demo Shell（仿真）：Splash 全部初始化成功；按改动走相关流程（初始化 → 启动 → 暂停 → 恢复 → 复位、报警触发与清除、参数修改重启后仍在）。
3. 看 `D:\PF_Logs\` 当天日志无新的 Error / 意外 Warn。
4. 涉及业务项目用法时，用一个业务项目（如 MappingShift）走本地开发模式编译运行一遍。
5. 跑 `/pf-review`（含 H 组）。
6. 需要真机才能确认的（门锁、硬件 SDK、模拟量、SECS 实连）单独列出，发布说明里标 ⚠。

## 5. 汇报
- 改了哪些包、各自的兼容性等级与建议版本号。
- 第 3 节同步清单的结果（哪些已改、哪些不适用、哪些在别的仓库待改）。
- 验证做了什么、没做什么；真机待验证项。
- 发布说明草稿。是否提交、是否发版由用户决定。
