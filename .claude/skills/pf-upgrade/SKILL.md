---
name: pf-upgrade
description: 业务项目升级 PF.AutoFramework 框架版本的流程：查当前与目标版本、逐包读发布说明里的行为变更和升级须知、Directory.Packages.props 里哪些包要一起升、模板派生文件（安装脚本、SECS 模组基类、Setup-LocalDev.bat）对齐、本地联调、编译修复、仿真验证、现场配置备份与迁移、回滚。升级框架包、"更新到最新框架"、跨大版本迁移时加载。
argument-hint: "[目标版本，如 Meta 2.3.0]"
---

# 业务项目升级框架

> 源文件只在框架仓库 `.claude/skills/pf-upgrade/` 维护；业务项目里的这份由 NuGet 包 `PF.AutoFramework.AgentSkills` 编译时同步，**不要在业务项目里修改**。

## 红线
- **不混用大版本**：框架 2.0.0 起除 `PF.Vendor.*` 外全部框架包统一主版本，1.x 与 2.x 不能混用。
- **先读发布说明再改版本号**：每个跨过的版本都要看，"行为变更 / 升级须知"里的项目侧改动一条不能漏。
- **不在项目里改框架行为**：框架有问题记下来交给框架维护者，不复制框架代码进项目打补丁，也不用反射绕过。
- **现场先备份**：动现场之前整目录备份 `D:\PFConfig\PFAutoFrameWork\<ProjectName>\`，有回滚方案再装。
- 版本号只改 `Directory.Packages.props`，csproj 不写版本。

## 1. 摸清现状
1. 当前版本：根 `Directory.Packages.props` 里所有 `PF.*` 的 `PackageVersion`。
2. 目标版本：VS 右键解决方案「PF: 更新私包版本号…」会列出私有源上各包最新稳定版（助手点不了菜单，请用户看后告知，或用户直接在对话框里勾选升级）。用户指定了版本就按指定的。
3. 项目是否开着联合库调试（根目录有 `local-dev.props`）：开着时编译用的是框架源码，不是包。

## 2. 读发布说明（必做）
- 升级还原后，各包说明在 `%USERPROFILE%\.nuget\packages\<包名小写>\<版本>\<包名小写>.nuspec` 的 `<releaseNotes>`；也可请用户在 VS NuGet 管理器里看。
- 从当前版本的下一个版本读到目标版本，**每个直接或间接用到的包都读**（Meta 的说明只汇总依赖升级，具体变更在各子包）。
- 摘出三类，列给用户确认：
  1. **项目侧必须改的**：`[升级须知]`、`[行为变更]`、"须 / 必须 / 需要项目…"。
  2. **依赖要求**：形如"需 PF.Core ≥ x.y.z"。
  3. **需要现场验证的**：标 ⚠、"上机确认"的条目。

## 3. 改版本号
- `PF.AutoFramework.Meta` 升到目标版本。
- **直接引用的子包也要一起升**：模板关闭了传递依赖钉版本（`CentralPackageTransitivePinningEnabled=false`），`PF.Core` / `PF.Infrastructure` / `PF.Services` / `PF.SecsGem.DataBase` / `PF.UI.Infrastructure` 等在 props 里有 `PackageVersion` 的，必须改成目标 Meta 对应的子包版本（看 Meta nuspec 的 `<dependency>`）。漏改会停在旧版本，"升级了却没修好"。
- 工站业务项目只引用 `PF.Services` 时，要有 `PF.Core` / `PF.Infrastructure` 的直接 `PackageReference` 才能吃到新版（模板已带，老项目核对）。
- 界面包（`PF.UI.Resources` / `PF.UI.Fonts.*` / `PF.UI.Controls`）在 nuget.org，版本线独立，按需升；字体包换版本注意三处一致（props、Shell csproj、`App.xaml` 字典）。
- 用到 `PF.Vendor.*` 的，按说明里的"需 Vendor ≥"升。

## 4. 对齐模板派生文件
这些文件是 VS 扩展建项目时拷进来的，框架升级后可能需要跟着改，NuGet 不会替你更新：
| 文件 | 怎么对齐 |
|---|---|
| `Installer\Build-Installer.ps1` / `Setup.iss` / `Migrate-Config.ps1` | 与框架仓库 `Installer\` 同一份，整份替换；项目差异只放 `installer.conf` |
| `Setup-LocalDev.bat` | VS「PF: 进入联合库调试…」对话框会提示同步 |
| `Mechanisms\SeceGemBase\SecsGemMechanismBase.cs` 等模板代码 | 对照最新 VS 扩展模板与发布说明里的要求改（如 2.x 的"参数 → 预加载 → 订阅 → 连接"顺序） |
| `.gitattributes` | 要有 `*.bat text eol=crlf` |
| `.gitignore` / `Directory.Build.targets` / `AGENTS.md` / `CLAUDE.md`（升到 Meta 2.3.0 起） | 规范同步：git 仓库根的 `.gitignore` 加 `**/.claude/skills/pf-*/`（解决方案在仓库子目录时规范同步在子目录下，必须带 `**/`）；`Directory.Build.targets` 末尾加联合库调试时导入 `$(PFRoot)PF.AutoFramework.AgentSkills\buildTransitive\PF.AutoFramework.AgentSkills.targets` 的 `Import`；根目录没有 `AGENTS.md` / `CLAUDE.md` 的从模板拷入，已有的把模板里的规范入口表合并进去 |
| 老项目里的 `PF.SecsGem.Service` 副本 | 2.x 起删除，改装 PF SecsGem 托盘；`installer.conf` 设 `SERVICE_COUNT=0` |
| `CostParam\PanelIoConfig.cs` 里的本地 `HardwareInputConfig` 类（PF.Core 带 `HardwareInputConfig` 的版本起） | 删掉本地类，改用 PF.Core 的 `PF.Core.Interfaces.Device.Hardware.HardwareInputConfig`（构造参数完全相同，调用处不用改）。用 ConfigGen 的项目用新版 VS 扩展重新生成即可。不删也能编译，但框架以后新增的输入参数配不进去；别的文件若同时 `using` 两边命名空间会报 CS0104 |
助手手里没有最新模板时，列出需要对齐的文件请用户提供，不凭记忆改。

## 5. 编译与修复
1. 还原 + 编译。编译错误按发布说明改；说明里没提到的破坏性变更记下来反馈给框架维护者。
2. 框架改动还没发包时，用本地联调先验证（VS「PF: 进入联合库调试…」），通过后再等正式包，**不要拿联调状态交付**。
3. 按第 2 节摘出的"项目侧必须改的"逐条落实，每条标明改了哪个文件。
4. 跑一遍 `pf-review`。

## 6. 仿真验证
- F5 启动：Splash 机构全部初始化成功，无新的告警弹窗。
- 看 `D:\PF_Logs\` 当天日志：无"参数类型…未注册"、无意外的"[参数清理]"删除行、无"未定义报警代码"。
- 工站初始化 → 启动 → 暂停 → 恢复 → 停止 → 复位走一遍；触发一个报警并复位。
- 有 SECS 的确认本机通道已连接、握手正常（托盘管理界面可看）。

## 7. 现场部署（列给用户执行）
1. 正常退出主程序（不要强杀）；用 SECS 的停 `SecsGemService`。
2. 备份 `D:\PFConfig\PFAutoFrameWork\<ProjectName>\` 整个目录。
3. 从"无项目隔离"的老版本（`PF.Application.Base` ≤ 1.0.4）升级：先以管理员运行 `Installer\Migrate-Config.ps1 -ProjectName <名> -WhatIf` 预演，再正式执行。
4. SECS 托盘化之后的版本：先装 / 升级 PF SecsGem 托盘，再装主程序。
5. 装新版主程序；按验收清单核对：参数 / 硬件 / 通讯页数据一致，配方、点表、报警历史、生产记录完整，SECS 服务运行且指向正确项目。
6. 回滚：卸载新版 → 还原备份目录 → 装旧版。

## 8. 收尾
- 提交信息写明升级前后版本，如 `框架升级 Meta 2.2.0 → 2.3.0（PF.Core 2.2.0 / PF.Infrastructure 2.1.2）`，正文列项目侧改动。
- 交给用户：现场验证项（⚠ 条目、门锁等真机项）、部署步骤、回滚方法。
