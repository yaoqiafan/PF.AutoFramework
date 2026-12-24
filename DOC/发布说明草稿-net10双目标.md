# 发布说明草稿：net8 / net10 双目标

> 分支 `feature/net10-multitarget`（579bd63、a7ac9f5、ef0328a 及之后的 pf-upgrade 规范修改）。发版时交给 `/pf-release`，逐包写进 `PackageReleaseNotes` 后删除本文件。
> 私有源现状（2026-12-21 查）：Meta 2.4.0、PF.Core 2.3.0、PF.Services 2.2.0（已含 e417a0e 复位修复）、AgentSkills 1.0.1 均已发布，所以本次要升新版本号。

## 建议版本号

新增 `lib\net10.0*` 属于新增能力、net8 一侧依赖组除 log4net（3.6.0）和界面库（3.1.0）外不变 → 各包**升次版本**。

| 包 | 当前 | 建议 | 说明 |
|---|---|---|---|
| PF.Core | 2.3.0 | 2.4.0 | 仅加目标框架 |
| PF.Infrastructure | 2.2.0 | 2.3.0 | 同上 |
| PF.Services | 2.2.0 | 2.3.0 | 同上 |
| PF.CommonTools / PF.Data / PF.SecsGem.DataBase | 2.0.0 | 2.1.0 | 同上 |
| PF.UI.Infrastructure | 2.0.0 | 2.1.0 | 另：界面库升到 3.1.0，菜单分组图标移入本包 |
| PF.Modules.Alarm / Identity / Logging / Parameter / Production | 2.0.0 | 2.1.0 | 同上 |
| PF.Modules.Debug | 2.2.0 | 2.3.0 | 同上 |
| PF.Modules.SecsGem | 2.0.1 | 2.1.0 | 同上 |
| PF.Modules.Halcon | 2.0.0 | 2.1.0 | 另：System.Drawing.Common 只在 net8 依赖组 |
| PF.Vision.Halcon / PF.Vision.VisionMaster / PF.Modules.VisionMaster | 2.0.0 | 2.1.0 | 同上（VisionMaster 两个不进 Meta，单独发） |
| PF.Application.Base | 2.1.0 | 2.2.0 | 另：net10 不设 ServicePointManager |
| PF.AutoFramework.AgentSkills | 1.0.1 | 1.0.2 | pf-upgrade 补"切到 .NET 10"一节 |
| PF.AutoFramework.Meta | 2.4.0 | 2.5.0 | 依赖全部更新，本身也双目标 |
| PF.Vendor.Halcon / PF.Vendor.Infrastructure | — | **不升** | csproj 只是把目标框架固定为 net8.0，打出来的包内容不变 |

框架已改为引用 `PF.UI.Resources` 3.1.0（net8 / net10 双目标）。⚠ 3.1.0 还没发布到 nuget.org，必须先发三个 PF.UI 包，再推送 / 发布框架，否则别的机器还原不了。

## 通用条目（每个升版本的代码包都写）

```
[新增]
- 同时提供 net8.0 与 net10.0（WPF 包为 net8.0-windows / net10.0-windows）两套程序集，业务项目按自己的目标框架自动选用。
  net8 依赖组除 log4net 升到 3.6.0、界面库升到 3.1.0 外与上一版相同；net10 依赖组用 EF Core 10.0.16、Microsoft.Extensions.* 10.0.16。

[升级须知]
- .NET 8 项目升框架包版本号，并把项目 Directory.Packages.props 里固定的 log4net 一起改为 3.6.0（留在 3.3.2 会报 NU1109 降级错误）、PF.UI.Resources 改为 3.1.0。
- 想切到 .NET 10 的项目按 pf-upgrade 规范第 9 节做，与升框架分两次提交。现场机器需装 .NET 10 桌面运行时。
```

## 各包附加条目

- **PF.UI.Infrastructure**
  ```
  [依赖]
  - PF.UI.Resources 2.2.0 → 3.1.0（PF.UI.Controls / PF.UI.Shared 同为 3.1.0，必须一起升）。主题、按钮、输入框等外观有变化，见 PF.UI.Resources 3.0.0 发布说明。
  [变更]
  - 菜单分组图标 1.png～11.png 移到本包 Images/MenuGroup/（PF.UI.Resources 3.0.0 已删除）；项目 GroupIcon 写的旧地址自动转换，不用改。
  [新增]
  - ThemedLogo 附加属性：透明底单色 LOGO 在深色主题下自动换成亮绿色，切换主题即时更新（PF.Modules.Identity 登录页已使用）。
  [升级须知]
  - 项目的 PF.UI.Resources 要与框架包一起升到 3.1.0。只升 PF.UI.Resources、不升框架，主窗口加载菜单图标会抛异常。
  - 项目自己的 PropertyGrid 设了 ShowSortButton=False 的，搜索栏现在会显示出来，要隐藏另加 ShowSearchBar=False。
  - 用了 DateTimeSelectorCardHorizontalStyle 的页面（含按 Demo 抄的生产记录页）：3.0.0 起最小宽度由约 563 px 变为约 681 px，
    放在 600 px 固定列里会裁掉结束时间的日历按钮。把该列改为 Width="Auto"；放不下的改用 DateTimeSelectorLegacyCardHorizontalStyle（旧外观）。
  - 用到 Chip / PopupWindow / pf:NotifyIcon / NullableToVisibilityConverter 等已删除内容的，按 PF.UI 发布说明替换。
  ```
- **PF.Application.Base**（主题切换）
  ```
  [变更]
  - 主窗口切换主题改用控件库的 ThemeTransition / ThemeManager：只替换色板字典，不重载整套样式；系统关闭动画或远程桌面下直接切换。
  - PFApplicationBase.UpdateSkin 签名不变；Violet 现在按浅色处理（控件库没有这套色板）。
  ```
- **PF.Application.Base**（启动屏参数）
  ```
  [新增]
  - 公共参数新增「D.启动屏参数」：窗口样式、背景浓度、浅色 / 深色 LOGO 图片路径，以及入场 / 扫光 / 流光 / 状态过渡 / 退场五个动画开关。默认值与控件库一致，重启软件后生效。
  - LOGO 图片不存在或损坏时用默认 LOGO 并记 Warn 日志，不影响启动。
  - 主窗口标题栏 LOGO 跟随主题：深色下为亮绿色，与启动屏一致；项目自己设置过 UIIcon 的不受影响。
  [变更]
  - 「启用加载界面详细日志」从系统参数移到该分组，配置键 EnableDetailedLog 不变，现场已保存的值照常生效。
  ```
- **PF.Application.Base / PF.UI.Infrastructure / 各界面模块**（界面库 3.0 用法对齐）
  ```
  [新增]
  - ScaledImage.Path 附加属性（PF.UI.Infrastructure）：大图后台解码、最宽 1920 像素、结果缓存。主显界面产品图、报警详情配图已使用，
    点「主显界面」不再因大图解码卡顿。项目 ProductImagePath / 报警 ImagePath 的写法不变。
  [变更]
  - 状态栏的设备状态、报警状态与设备条目改用控件库 StatusCapsule 胶囊；DeviceStatusItem 用法不变，StatusBrush 仍决定圆点与文字颜色。
  - 侧边菜单改用控件库 3.1 样式：分组标题为微立体卡片，展开 / 收起有动画，选中块滑动切换，当前页所在分组加深；主窗口不再自带分组头模板。
  - 主窗口标题栏改为与菜单卡片一致的渐变底色和底部投影；软件名去掉灰底，LOGO 加微立体效果，徽章增加 UI（控件库）版本；最大化后窗口边线恢复可见，没有最大化时四角边线不再被 Win11 圆角切断。
  - 底部状态栏与标题栏统一质感，高度 35 → 40，设备状态胶囊不再被上下裁掉。
  - 控件库 3.1 的性能改进随之生效：选项多的下拉框打开快很多（虚拟化）、图标按需读取、启动时不再多载入一份主题、表格增删列和行号更新更快。
  - [行为变更] 下拉框宽度按看得见的项计算，滚动到更长的文字时会变宽，要固定设 pf:DropDownElement.ConsistentWidth=True；代码里取屏幕外下拉项的容器会得到 null。
  - [行为变更] 表格单元格的字体改为跟随 DataGrid；项目用同名键覆盖过控件库资源的，库内部现在也会用覆盖后的。
  - 页面写死的颜色改为主题色，修正多处引用了不存在的颜色键；深色日志面板、实色按钮、状态灯保持原样。
  - 表格、列表没有数据时显示"暂无数据"。
  [修复]
  - 主窗口没有标题，任务管理器里显示为无名程序；现取公共参数的软件名（项目自己设过 Title 的不覆盖）。
  ```
- **界面层次、字体与加载占位**（PF.UI.Infrastructure / PF.Application.Base / 各界面模块）
  ```
  [行为变更]
  - 浅色主题由近白改为淡橄榄绿，深色主题拉开底色 / 面板 / 边框的明度（色值见 PF.UI.Resources 3.1.0 发布说明）。项目里写死白底的页面会显得突兀，改用 RegionBrush。
  - 参数、报警历史、日志查询、生产记录、窗体权限页读取数据时改为骨架屏（200 ms 内完成则不显示）；保存时仍为遮罩，表格保持可见。
  - 点侧边菜单后等涟漪和选中块动画播完（0.3 秒）再切页，上述表格页和异常权限页打开时先显示骨架 0.3 秒再生成表格，点菜单时动画不再停顿；连点只打开最后一个。关闭系统动画或远程桌面时点菜单不等待。
  - 表格默认行高 36 → 40（自己写了 RowHeight 的不变）。
  [变更]
  - 只有边框没有底色的面板补上 RegionBrush / SecondaryRegionBrush，边框保留；不再拿 BorderBrush 当底色。
  - 调试页状态文字改为中文，常规按钮统一为普通样式，红色只用于停止、急停、删除。
  - 底部日志列表加大行间距。
  [新增]
  - MachineStateTextConverter（工站状态 / 运行模式 → 中文）、CommunicationStatusTextConverter（通讯状态 → 中文）。
  [修复]
  - 基恩士相机调试页报警颜色写反（正常显示红、报警显示绿）。
  ```
- **字体**：Shell 由思源宋体改为思源黑体（PF.UI.Fonts.SourceHan 1.0.3）。业务项目字体在自己的 App.xaml 里，不会自动变；要换时改包引用和 App.xaml 的字体字典。
- **PF.Infrastructure / PF.Services / PF.Modules.Logging**：log4net 3.3.2 → 3.6.0，修复 8 条中危公告（NU1902），日志格式、文件名与滚动规则不变。
- **PF.Modules.Debug / PF.Modules.Halcon / PF.Modules.Parameter**：参数网格补 ShowSearchBar=False，搜索栏保持隐藏。

- **PF.UI.Infrastructure / PF.Modules.Alarm / Debug / Parameter / SecsGem / Identity / Halcon / VisionMaster**：弹窗改版
  ```
  [变更]
  - 弹窗外壳有了底色和标题栏渐变，标题 30 → 20 号字；去掉最小化按钮（弹窗是模态的，最小化后像死机）。
  - 按钮统一：确定在左、取消在右，取消不再是黄色。参数弹窗原来是取消在左，左右对调了。
  - 提示弹窗用主题图标；「是(Y) / 否(N)」改为「是 / 否」（字母键本来就不起作用）。只有「确定」时回车和 Esc 可关闭，有「取消」时 Esc 等于取消；需要选择的弹窗回车不会确认，防止扫码枪误触发。
  - 输入弹窗打开即可输入，回车 = 确定，Esc = 取消。
  - 报警弹窗重新排版：等级色块（图标、内容、「异常复位」位置不变）+ 来源信息 + 排故指导三张卡片，边框、标题栏和报警内容用等级实色，下方卡片跟随深浅主题并按等级染色；高度随内容变化，正文 18 号、报警内容 24 号。 配图框与排故文字等高，配图自动裁掉透明留白、不再撑高窗口，弹窗内容最高 640。
   - ScaledImage 新增附加属性 TrimTransparent（默认 false）：显示前裁掉图片四周的透明留白。
  - 参数弹窗：参数行 18 号字、输入框加高，长名称（单位、可选值）不再截断；参数修改弹窗的名称、描述、类别、类型改为只读说明卡片，宽度固定；除轴参数保留搜索外，不再显示排序和搜索栏。
  - SECS、网络摄像机页面的系统原生消息框改为框架弹窗。
  - 异常中心、HALCON 视觉调试、SECS/GEM 调试页统一为同一套卡片、按钮、字号，去掉表情符号图标和写死的颜色；异常中心历史表格修复选中行高亮被等级底色盖住，等级改用徽章显示。
  - 登录弹窗改为左侧品牌区 + 右侧表单，输入框带图标和占位提示，错误信息有底色；「资源与例程」页图标由表情符号改为矢量图标。
  - [行为变更]「资源与例程」「VisionMaster 调试」页改为仅超级用户可用；登记为 SuperUser 等级的页面对其他账号一律拒绝，账号里已保存的旧授权不再生效（DefaultPermissions.IsSuperUserOnlyView）。
  - [修复]「窗体权限更改」列出了当前账号自己没有权限的页面：改为只列自己有权限的，仅超级用户可用的页面不再出现；页面开着时切换账号会重新筛选；保存时不再丢掉未列出的原有授权。
  - [修复] 注销或换成低权限账号后，原账号打开的页面仍留在界面上可以继续操作：新账号没有该页面权限（或设备运行中该页面锁定）时自动回到运行界面，未保存的修改会丢弃；无操作超时降级后也回到运行界面（原来留空白）。
  - 新增公共页面样式 PF.UI.Infrastructure/Styles/PageStyles.xaml（Page.Card / Page.Section / Page.Button / Page.PrimaryButton / Page.DangerButton / Page.Tag），业务页面可合并使用。
  - 新增附加属性 PF.UI.Infrastructure.Controls.ButtonIcon.Kind：按钮加矢量图标（颜色、大小跟随按钮文字；只要图标时写 Content=""）。框架与 Demo 各页面的表情符号图标已全部换成矢量图标；UserLevelToDisplayConverter 的 icon 参数、LogLevelToSymbolConverter、MessageDialogViewModel.IconText 保留不变，框架自身不再使用。
  - 新增页头图标控件 PF.UI.Infrastructure.Controls.PageIcon（44×44 主题淡色圆角底 + 文字色图标）；框架与 Demo 的调试页面页头统一使用。
   - 按钮颜色按操作分类统一（连接主题色、启动绿、断开橙、复位蓝、停止红、模拟报警与删除红虚线、其余灰），框架与 Demo 全部调试页、异常中心、参数、生产记录、SECS 页面已对齐；PageStyles 新增 Page.SuccessButton / WarningButton / InfoButton / DashedDangerButton。
  [新增]
  - PFDialogViewModelBase.CanResize（默认 true，行为不变）：重写为 false 时弹窗不能拉伸 / 最大化。
  - Dialog/DialogStyles.xaml：Dialog.Footer / Dialog.PrimaryButton / Dialog.DefaultButton / Dialog.PropertyGrid（弹窗参数表），业务弹窗内容里可直接用 DynamicResource 引用。
  [升级须知]
  - 业务弹窗若自己没设底色，现在会显示 RegionBrush（原来是透明 / 黑底）。
  ```

- **PF.Application.Base**
  ```
  [行为变更]
  - net10 目标不再设置 ServicePointManager.SecurityProtocol（.NET 10 起 SYSLIB0014 过时，只影响已过时的 WebRequest 系列，框架不用）。net8 行为不变。
    项目若自己用 WebRequest / WebClient 访问 HTTPS，切 net10 时改用 HttpClient。
  ```
- **PF.Modules.Halcon**
  ```
  - net10 依赖组不再含 System.Drawing.Common（WindowsDesktop 共享框架已自带，重复引用报 NU1510）。
  ```
- **PF.AutoFramework.AgentSkills**
  ```
  v1.0.2 — 规范补充（配合框架 Meta 2.5.0）
  [变更]
  - pf-upgrade：新增"把项目从 .NET 8 切到 .NET 10"：前提、新老项目各改哪些文件、NETSDK1005 / NU1605 / SYSLIB0014 / XamlParseException 处理、验证与回滚。
  ```
- **PF.AutoFramework.Meta**
  ```
  v2.5.0 — net8 / net10 双目标
  - 全部子包升到双目标版本（列出各子包版本）。net8 项目直接升级；切 net10 见 pf-upgrade 第 9 节。
  - 已知漏洞告警：NPOI 2.7.6 带入的 SixLabors.ImageSharp 2.1.11 有 5 条公告，按框架用法评估后屏蔽（理由见框架仓库 Directory.Packages.props）；
    项目若经 NPOI / ImageSharp 处理外部来源图片（尤其 TIFF），自行重新评估。
  ```

## 发版前还要做（⚠）

- VS 扩展：向导实际新建 .NET 8 / .NET 10 项目各一个，编译 + 启动（模板里 Meta 版本要回写为 2.5.0：`Sync-TemplateVersions.bat`）。
- 安装包：`APP_DOTNET_VERSION=10` 打一次包，在只装 .NET 10 桌面运行时的机器上安装运行。
- 一个业务项目（MappingShift）本地联调切 net10 编译运行一遍，验证 pf-upgrade 第 9 节的步骤。
- 分支合回 main 后再发。
