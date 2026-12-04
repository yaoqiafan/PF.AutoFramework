---
name: pf-release
description: PF.AutoFramework 框架 NuGet 包发版流程：判断哪些包要升版本、怎么升、写 PackageReleaseNotes、同步 Meta 元包、本地编译打包，以及推送前交给用户的清单。只在用户明确要求发版 / 升版本 / 打包时使用。
disable-model-invocation: true
argument-hint: "[可选：本次要发的改动或包名]"
---

# PF 框架发版

> 本文件是唯一来源（框架仓库 `.claude/skills/pf-release/`）。**推送到 BaGet 由用户本人执行**：`push-only.bat` 是交互式脚本（勾选列表、回车确认），且推送是对外发布、同版本号不可覆盖，助手不运行它、也不另写推送命令。

## 0. 前置检查（任一不满足先停下问用户）
- 工作区干净或改动已提交；当前分支是用户要发的分支。
- **跨仓库改动（框架 + 托盘 / 业务项目）已用本地开发模式联调通过**（托盘 `Setup-LocalDev.bat` → `local-dev.props`）。没联调完不发包。
- 本次要发哪些改动：用户没说清时，列出"上次发版以来各包的改动"给用户确认（见第 1 步）。

## 1. 找出要升版本的包
对每个可打包项目（`<IsPackable>true</IsPackable>` 的 csproj）：
```powershell
# 当前版本号最后一次被改的提交 = 上次发版点
git log -1 --format=%h -G"<Version>" -- PF.Core/PF.Core.csproj
# 自那以后该项目目录的改动
git diff <上面的提交>..HEAD --stat -- PF.Core/
```
- 只有代码 / 资源改动的包才升；纯注释、仅 `历史版本记录.md` 的不升。
- 能连私有源时可只读查询远端已有版本（`https://nuget.powerfocus.com.cn:8443/v3/index.json` → `PackageBaseAddress` → `{id小写}/index.json`），确认当前版本号是否已发布过；连不上就请用户在 `push-only.bat` 的对比表里看，不要猜。

## 2. 决定版本号（语义化，各包独立）
| 改动性质 | 升哪位 | 例 |
|---|---|---|
| 缺陷修复、内部实现、日志 | 补丁号 | 2.1.1 → 2.1.2 |
| 新增公开 API / 新功能，向后兼容 | 次版本号，补丁归零 | 2.1.2 → 2.2.0 |
| 删改公开 API、改变既有行为且需要项目侧改代码 | **先与用户确认**：单包升主版本还是全框架统一升主版本（2.0.0 时的做法：除 `PF.Vendor.*` 外全部统一） | — |

- 版本号只写在各自 csproj 的 `<Version>`；**`Directory.Packages.props` 只管第三方包，不写框架包版本**。
- BaGet **同版本不可覆盖**：已推送过的版本号不能复用，内容有任何变化都要升号。
- 下层包有不兼容改动（如 `PF.Core` 接口变更）时，受影响的上层包（`PF.Infrastructure`、`PF.Services`、各模块）即使源码没改也要重新编译并升补丁号发布，否则现场会混到用旧接口编出来的二进制。
- `PF.Vendor.*`（第三方 SDK 分发包）版本线独立（1.x），只在 SDK 文件变化时升。
- `PF.AutoFramework.AgentSkills`（开发规范内容包）版本线独立（1.x）：`.claude/skills/pf-*` 下除带 `.framework-only` 标记的目录（`pf-release`、`pf-framework-change`）外**任何文件有改动**都要升它（措辞修订升补丁，新增规范升次版本），并随 Meta 重发。判断改动用 `git diff <上次发版提交>..HEAD --stat -- .claude/skills/ PF.AutoFramework.AgentSkills/`。

## 3. 写 PackageReleaseNotes（每个升号的包）
新版本**插在最上面**，格式与现有条目一致：
```
v2.1.3 (2026-12-03) — 一句话标题

[修复 — 组件名]
- 现象 + 原因 + 现在的行为。现场可感知的变化写清楚。

[行为变更 — 仅影响 xxx]        ← 有就写，⚠ 标出需要上机确认 / 项目侧要改的点
- …
```
- 分节常用：`[新增 — X]` `[修复 — X]` `[变更]` `[行为变更]` `[升级须知]`；需要依赖新版本时标题里写"（需 PF.Core x.y.z）"。
- 这是 XML 内容：`<` `>` `&` 要写成 `&lt;` `&gt;` `&amp;`。
- 只记 2.0.0 起的变更；更早的在项目目录 `历史版本记录.md`（不打进包），不要往里补新内容。
- 日期用当天实际日期。

## 4. Meta 元包（`PF.AutoFramework.Meta`）
- **任何被 Meta 引用的子包升号，Meta 都要跟着升号并重发**（Meta 通过 ProjectReference 在打包时锁定子包当前版本，不重发就一直指向旧子包）。
- Meta 升号规则：子包里最高的那一级（有子包升次版本 → Meta 升次版本；只有补丁 → Meta 升补丁）。
- Meta 说明写"依赖升级：PF.Xxx a.b.c（一句话说明），其余同 上一版"。
- Meta **不包含** `PF.Modules.Halcon` / `PF.Vision.Halcon` / `PF.Vendor.*`，这些升号不影响 Meta；**包含** `PF.AutoFramework.AgentSkills`，规范包升号 Meta 也要升。

## 5. 编译打包（助手可执行）
`publish-only.bat` 末尾有 `pause`，非交互终端会卡住，助手直接跑等价命令：
```powershell
if (Test-Path nupkg) { Remove-Item nupkg -Recurse -Force }
dotnet restore
dotnet build -c Release --no-restore
dotnet pack  -c Release --no-build -o nupkg
```
- 编译必须 0 错误；新增警告要看一眼。
- 核对：`nupkg\` 里每个升号的包都在、版本号正确；`Get-ChildItem nupkg` 列给用户。
- 有条件时用 Shell（仿真模式）启动一次，确认能进主界面（无测试项目，不要新增）。

## 6. 提交
- 一次提交包含：代码（若未提交）+ 各 csproj 版本号与说明 + Meta。
- 提交信息照仓库习惯列出包与版本，例：`ModbusRtuMaster 帧间静默 T3.5；PF.Infrastructure 2.1.2 / Services / Meta 发布说明`。
- 只提交，不推送（除非用户要求）。

## 7. 交给用户（最后输出这份清单）
1. 运行 `push-only.bat`，在对比表里确认这些包是"需推送"：<列出 包名 版本>。
2. 推送成功后，需要跟进的下游：
   - 托盘仓库 `PF.SecsGem.Tray\Directory.Packages.props`（引用了 PF.Core / PF.Infrastructure 等时），并删除 `local-dev.props` 回到 NuGet 模式，`-p:PFLocalDev=false` 打包验证；
   - VS 扩展 `PF.AutoFramework.VsExtension` 项目模板里的框架包版本；
   - 各业务项目（MappingShift / KLT_DualWorkstation / KLT_SingalWorkstation 等）的 `Directory.Packages.props`。
   助手只列出，不擅自改别的仓库，除非用户要求。
3. 行为变更 / ⚠ 需上机确认的条目，提醒现场验证。
