# PF.AutoFramework

[![.NET](https://img.shields.io/badge/.NET-8.0%20%7C%2010.0-blue.svg)](https://dotnet.microsoft.com/)
[![WPF](https://img.shields.io/badge/UI-WPF-lightgrey.svg)]()
[![Prism](https://img.shields.io/badge/Framework-Prism%209-yellow.svg)](https://prismlibrary.com/)
[![EF Core](https://img.shields.io/badge/ORM-EF%20Core%209-green.svg)]()
[![License](https://img.shields.io/badge/License-Proprietary-red.svg)](LICENSE)

**PF.AutoFramework** 是基于 **.NET 8 / .NET 10（双目标）+ WPF + Prism 9** 的工业自动化上位机框架，面向多工位设备控制与半导体设备（SECS/GEM）对接。新项目继承 `PFApplicationBase`、实现若干钩子，即可获得硬件管理、工站状态机、报警、参数、日志、权限、视觉和 SECS/GEM 等全套基础设施。

仓库内置一个完整 Demo：`PF.WorkStation.AutoOcr`（双工位五站 OCR 检测流水线）。

## ✨ 核心特性

- **三层硬件抽象**：设备 `BaseDevice` → 模组 `BaseMechanism` → 工站 `StationBase<T>`，子类只写业务钩子
- **标准 8 状态机**：所有工站与主控共用，`BaseMasterController` 统一编排初始化、启停、暂停、复位
- **统一通讯层**：TCP、串口、Modbus RTU/TCP 主站、大文件传输通道，均实现 `ICommunication`
- **机器视觉**：Halcon（`PF.Vision.Halcon` + 调试模块）与海康 VisionMaster（`PF.Vision.VisionMaster`）两套引擎，线阵相机与采集卡全链路
- **SECS/GEM**：协议管理、独立 Windows 后台服务、专用数据库与调试面板，不用时可整体关闭
- **开箱即用的业务模块**：报警中心、身份权限、参数管理、日志查看、生产数据记录、硬件/通讯/工站综合调试
- **按项目隔离配置**：同一台机器部署多个项目，参数库与配方互不干扰
- **AI 编码助手规范**：`.claude/skills/pf-*` 随 NuGet 包分发到业务项目

每项特性的细节见 [架构说明](DOC/架构说明.md#核心特性详述)。

## 🏗️ 系统架构

<img width="2816" height="1536" alt="Architecture" src="https://github.com/user-attachments/assets/f2de5424-777f-482e-9555-fed2dfadc1f5" />

## 🚀 快速开始

```bash
git clone https://github.com/yaoqiafan/PF.AutoFramework.git
cd PF.AutoFramework
dotnet restore
```

用 Visual Studio 2022 或 JetBrains Rider 打开 `PF.AutoFramework.slnx`，把 `PF.Application.Shell` 设为启动项目，按 F5 运行。启动后可以看到深色主题主窗口（框架级 `MainView` 主显界面）、按权限过滤的左侧导航，"系统调试"下的设备 / 通讯 / 业务模组 / 工站 / 视觉调试页，以及 AutoOCR 双工位五站流水线 Demo（工位一送料 → 工位一拉料 → 检测 → 工位二送料 → 工位二拉料）。

> **HALCON DLL**：视觉项目引用 `DLL/HALCON/` 下的厂商托管 DLL（路径由 `Directory.Build.props` 的 `HalconDllDir` 指定），放好正确的运行时 DLL 后才能编译。

### 构建与打包

```bash
dotnet build -c Release --no-restore
dotnet pack  -c Release --no-build -o nupkg   # 输出到 nupkg/

publish-only.bat   # Clean → Restore → Build → Pack
push-only.bat      # 推送 nupkg 到私有 BaGet 服务器
```

- 包版本统一在 `Directory.Packages.props` 管理，各 `.csproj` 不单独写版本号
- 子项目版本在各自 `.csproj` 声明；升级子包后需重新打包 `PF.AutoFramework.Meta` 元包
- `Installer/` 提供 Inno Setup 安装包脚本（`Setup.iss` + `Build-Installer.ps1`）

## 📂 工程结构

依赖方向单向、无循环。每个项目目录下都有自己的 README。

| 层 | 项目 | 说明 |
|---|---|---|
| 基础层 | [PF.Core](PF.Core/README.md) | 接口、枚举、特性，零外部依赖 |
| | [PF.Infrastructure](PF.Infrastructure/README.md) | 硬件 / 模组 / 工站 / 主控基类，通讯实现 |
| UI 层 | [PF.UI.Infrastructure](PF.UI.Infrastructure/README.md) | ViewModel 基类、导航、权限、对话框；控件与主题来自外部包 `PF.UI.Resources` |
| 数据层 | [PF.Data](PF.Data/README.md) | EF Core + SQLite，参数与生产数据 |
| | [PF.SecsGem.DataBase](PF.SecsGem.DataBase/README.md) | SECS/GEM 专用数据库 |
| 服务层 | [PF.Services](PF.Services/README.md) | 参数、硬件、通讯、报警、日志、生产数据等服务 |
| | [PF.CommonTools](PF.CommonTools/README.md) | 枚举参数扩展、类型扫描等工具 |
| | [PF.Vision.Halcon](PF.Vision.Halcon/README.md) | Halcon HDevEngine 视觉服务（net8.0，无 WPF） |
| | [PF.Vision.VisionMaster](PF.Vision.VisionMaster/README.md) | VisionMaster 视觉服务，配套 net48 进程 `PF.VisionMaster.Worker` |
| 业务模块 | [Alarm](PF.Modules.Alarm/README.md) · [Identity](PF.Modules.Identity/README.md) · [Logging](PF.Modules.Logging/README.md) · [Parameter](PF.Modules.Parameter/README.md) · [Debug](PF.Modules.Debug/README.md) · [Halcon](PF.Modules.Halcon/README.md) · [SecsGem](PF.Modules.SecsGem/README.md) · [ProductionRecord](PF.Modules.ProductionRecord/README.md) | Prism 模块 |
| 应用入口 | [PF.Application.Base](PF.Application.Base/README.md) | `PFApplicationBase` 应用基类、主窗口、公共服务 |
| | PF.Application.Shell | Demo 入口，继承 `PFApplicationBase` |
| Demo 工站 | PF.WorkStation.AutoOcr / .UI | 双工位五站 OCR 流水线 |
| 外部服务 | PF.SecsGem.Service | SECS/GEM Windows 后台服务（独立进程） |
| 元包 | [PF.AutoFramework.Meta](PF.AutoFramework.Meta/README.md) | 一个 `PackageReference` 引入全部框架包 |
| | PF.AutoFramework.AgentSkills | AI 编码助手开发规范包 |
| 厂商 SDK | PF.Vendor.Infrastructure · PF.Vendor.Halcon | 第三方硬件 / HALCON 原生库资产 |

## 🧭 接入新项目

1. 新建 `App` 继承 `PFApplicationBase`，实现 `AppMutexId`、`CreateDefaultParameters` 等钩子；框架自带的硬件和通讯不用注册工厂，名称见 `HardwareKeys` / `CommunicationKeys`
2. 硬件：继承 `BaseMotionCard` 封装厂商 SDK，轴和 IO 继承 `BaseAxisDevice` / `BaseIODevice`
3. 模组：继承 `BaseMechanism`，在 `InternalInitializeAsync` 里取设备、写业务动作
4. 工站：继承 `StationBase<T>`，实现正常循环与空跑循环
5. 主控与 UI：继承 `BaseMasterController`，用 `[ModuleNavigation]` / `[MechanismUI]` / `[StationUI]` 挂页面

每一步的完整代码见 [开发者指南](DOC/开发者指南.md)。

## 📚 文档导航

| 想了解 | 看这里 |
|---|---|
| 分步开发教程、代码示例、最佳实践、常见坑 | [DOC/开发者指南.md](DOC/开发者指南.md) |
| 设计模式、依赖关系、启动流程、SECS/GEM 服务、已接入的硬件厂商、已知限制 | [DOC/架构说明.md](DOC/架构说明.md) |
| 各项目的主要类型一览 | [DOC/模块参考.md](DOC/模块参考.md) 与各项目 README |
| 专题设计稿（IO 仿真、VisionMaster、视觉资产包、SECS 服务独立等） | [DOC/](DOC/) |
| AI 编码助手规范 | [AGENTS.md](AGENTS.md) 与 `.claude/skills/pf-*` |
| 现场升级与配置迁移 | `Installer/现场升级迁移说明.md` |

## 🔧 技术栈

.NET 8 / .NET 10（`-p:PFDotNet=8|10` 选择，默认两个都编）· WPF · Prism 9.0.537（DryIoc）· EF Core 9.0.18（net8）/ 10.0.16（net10）+ SQLite · Stateless 5.20.1 · log4net 3.6.0 · NPOI 2.7.6 · Halcon HDevEngine · 海康 VisionMaster

完整版本表见 [架构说明](DOC/架构说明.md#技术栈)。

## ⚠️ 使用前须知

- 仅支持 Windows（`PF.Vision.Halcon` / `PF.Vision.VisionMaster` 目标 `net8.0` / `net10.0`，不依赖 WPF）
- 同一台机器部署多个项目时，`ProjectName` 必须各不相同，否则参数会被互相清空
- SECS/GEM 服务全机唯一（本机端口 6800），一机多项目时同一时刻只有一个项目的服务工作

完整列表见 [架构说明 · 已知限制](DOC/架构说明.md#已知限制)。

## 📜 版本与变更

元包当前版本 **2.3.0**。2.0.0 起的发布说明见 `PF.AutoFramework.Meta/PF.AutoFramework.Meta.csproj` 的 `PackageReleaseNotes`，2.0.0 之前见 [历史版本记录](PF.AutoFramework.Meta/历史版本记录.md)。

## 📄 版权声明

版权所有 © 聚力智能。本项目未开源，未经书面许可不得使用、复制、修改或分发，详见 [LICENSE](LICENSE)。
