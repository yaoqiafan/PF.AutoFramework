---
name: pf-ui-page
description: PF.AutoFramework 新增界面页面（侧边栏功能页、业务看板、配置页）的规范：[ModuleNavigation] 菜单特性与 RegisterForNavigation 的 key、页面权限（DefaultPermissions.RegisterViews / RegisterProtectedViews）、RegionViewModelBase 生命周期（IsNavigationTarget / KeepAlive / Destroy 释放定时器与事件）、跨线程更新界面、异步命令与机台状态、导航防呆、多语言文案与样式。新增或改造页面、ViewModel 时加载；机构 / 工站调试页另见 pf-new-station。
argument-hint: "[页面用途]"
---

# 新增界面页面

> 源文件只在框架仓库 `.claude/skills/pf-ui-page/` 维护；业务项目里的这份由 NuGet 包 `PF.AutoFramework.AgentSkills` 编译时同步，**不要在业务项目里修改**。
>
> 机构 / 工站 / 设备调试页走 `[MechanismUI]` / `[StationUI]` / `[HardwareUI]`，不用本文的菜单特性，见 `pf-new-station` / `pf-new-device`。界面外观由用户自己看，助手不搭截图自动化；能量化的（字号、尺寸、绑定路径）自己核对。

## 1. 文件与注册（业务项目 UI 项目 `PF.WorkStation.<项目>.UI`）
1. `Views\XxxView.xaml`（`UserControl`）+ code-behind 上加菜单特性：
   ```csharp
   [ModuleNavigation(nameof(XxxView), "页面标题", GroupName = "分组名", GroupOrder = 3, Order = 1)]
   public partial class XxxView : UserControl { public XxxView() => InitializeComponent(); }
   ```
   同一分组的 `GroupOrder` 保持一致；`Icon` / `GroupIcon` 照现有页面写法。
2. `ViewModels\XxxViewModel.cs` 继承 `RegionViewModelBase`。
3. `UIModule.RegisterTypes`：`containerRegistry.RegisterForNavigation<XxxView, XxxViewModel>(nameof(XxxView));`——**key 必须与特性的 ViewName 完全一致**，统一用 `nameof(XxxView)`。
4. 菜单由 `UIModule.OnInitialized` 里的 `navMenuService.RegisterAssembly(...)` 自动扫描（模板已有），不用另外加菜单项。

## 2. 权限（不做这步，页面只有超级用户看得到）
在 `UIModule.OnInitialized` 里：
```csharp
DefaultPermissions.RegisterViews(UserLevel.Engineer, nameof(XxxView));   // 该等级及以上默认可访问
DefaultPermissions.RegisterProtectedViews(nameof(XxxView));              // 运行 / 初始化 / 复位期间对非超级用户锁定
```
- 侧边栏只显示"管理员默认可访问"的页面（加首页、对话框白名单）；没登记的页面普通用户在菜单里根本看不到。
- 能改参数、配方、硬件状态的页面一律 `RegisterProtectedViews`；纯查看页面不需要。
- 最低等级与用户确认：操作员 / 工程师 / 管理员。现场还能在「权限管控 → 权限管理」按用户调整（管理员及以上；没登记到管理员及以下等级的页面不会出现在那里）。

## 3. ViewModel 生命周期
- 默认每次导航都新建实例（`IsNavigationTarget` = false，`KeepAlive` = false），离开时调用 `Destroy()`。
- **`Destroy()` 里释放一切长生命周期的东西**：停 `DispatcherTimer`、退订服务事件（`ParamChanged`、报警事件、主控状态事件等）、退订 EventAggregator、退订静态事件（`LanguageManager.LanguageChanged`）、取消后台任务的 `CancellationTokenSource`。漏一个就是内存泄漏 + 已关页面还在后台跑。
- 要复用实例（如首页常驻）时 `IsNavigationTarget` 与 `KeepAlive` **同时**返回 true；此时离开页面不会 `Destroy`，定时器要在 `OnNavigatedFrom` 暂停、`OnNavigatedTo` 恢复。
- 构造函数只做依赖注入与轻量初始化；加载数据放 `OnNavigatedTo` 并异步执行，不阻塞导航。

## 4. 线程与异步
- 服务 / 设备 / 工站的事件多在后台线程触发：改绑定属性一般可以，**改 `ObservableCollection` 必须回 UI 线程**（`Application.Current.Dispatcher.InvokeAsync(...)`）。
- 高频状态（机台状态、IO、门状态）用 `DispatcherTimer` 定时轮询更合适（模板首页 200ms 轮询），不要每个事件都 `Invoke` 到 UI 线程。
- **不在 UI 线程上 `.Result` / `.Wait()`**；命令用异步委托，内部 `try/catch`，失败用 `IMessageService` 提示并记日志，不让异常冒出去打断界面。
- 耗时查询（报警历史、生产数据导出）放后台，界面显示忙碌状态，可取消。

## 5. 操作机台的按钮
- `CanExecute` 按 `MachineState` 判断（如复位只在 `InitAlarm` / `RunAlarm` 可用），状态变化时 `RaiseCanExecuteChanged()`。
- 复位按钮调 `IMasterController.RequestSystemResetAsync()`，**不调 `ResetAllAsync()`**（后者跳过权限检查）。
- 手动动作（点动、开关输出）只在非运行态开放，并按用户等级限制；关键操作写操作日志：`_logService.Info($"[操作] ...", "操作日志")`。
- 编辑类页面有未保存修改时，重写 `GetNavigationGuards(...)` 返回导航防呆条件，阻止直接离开。

## 6. 文案与样式
- 文案用 `{DynamicResource App.Xxx}`，键加到 Shell `Languages\App.zh-CN.xaml`（中文地板）及其他语言文件；**不能用 `StaticResource`**（切语言不刷新）。C# 里用 `LanguageManager.GetString("App.Xxx")`；绑定到 VM 字符串属性的文案要存"键"并在 `LanguageChanged` 时通知刷新。
- 颜色、字体、控件样式用 `PF.UI.Resources` 的资源（`DynamicResource`），不硬编码颜色和字体（全局字体由字体包统一）。
- **界面风格**（公共参数里的 微浮雕 / 扁平，需 PF.UI.Resources ≥ 3.2.0）：颜色用主题画刷就会自动跟随，不要在页面里写死渐变、投影或高光；确实要按风格换排版时绑定 `{Binding IsFlat, Source={x:Static tools:ThemeManager.State}}`（`xmlns:tools="clr-namespace:PF.UI.Shared.Tools;assembly=PF.UI.Shared"`）。卡片式列表项用公共样式 `Page.ListCardItem`（合并 `/PF.UI.Infrastructure;component/Styles/PageStyles.xaml`），不要自己写 ListBoxItem 模板。新页面在四种外观（深 / 浅 × 微浮雕 / 扁平）下各看一遍。
- **品牌主色与界面密度**（公共参数，需 PF.UI.Resources ≥ 3.3.0）：强调色一律引用 `PrimaryBrush` 等主题画刷，不要写死绿色，否则换主色后对不上。按钮、输入框尽量不写 `Height`；要与旁边对齐时用 `{DynamicResource DefaultControlHeight}`。放控件的行用 `Height="Auto"` 加 `MinHeight`，写死行高在触摸密度（控件高 44）下会裁掉控件。
- 图标用矢量图标，不用表情符号（表情在不同系统上显示不一致，也不跟主题变色）：单独的图标用 `pf:PackIcon`；按钮用 `icon:ButtonIcon.Kind="Play" Content="启动"`（`xmlns:icon="clr-namespace:PF.UI.Infrastructure.Controls;assembly=PF.UI.Infrastructure"`，只要图标时写 `Content=""`）。
- 页面 / 设备标题左侧的图标用 `<icon:PageIcon Kind="Lan" />`（自带主题淡色底，规格统一）；底色方框只给页头用，按钮、提示条、空白提示、表格里的图标不加。
- **按钮颜色按操作分类**，同一种操作在所有页面同色：连接 / 打开 / 初始化 / 使能 / 保存 / 查询 / 发送 / 执行 `ButtonPrimary`；启动 / 恢复 / 回零 / 触发 / 开始采集 `ButtonSuccess`；断开 / 关闭 / 注销 / 断使能 / 暂停 / 强制信号 `ButtonWarning`；复位 / 清除报警 `ButtonInfo`；停止 / 急停 / 中止 `ButtonDanger`；模拟报警 / 删除 `ButtonDashedDanger`；刷新 / 重置条件 / 清空 / 浏览 / 参数设置 / 导入导出 / 取消 `ButtonDefault`。34 高的页面工具栏用同色的 `Page.*Button`。不要在按钮上写死颜色。
- 与现有页面保持一致的布局与间距；拿不准就照模板首页 / 程式管理页的结构。

## 7. 完成前自查
- [ ] `[ModuleNavigation]` ViewName = `RegisterForNavigation` key（都用 `nameof`）
- [ ] 已 `RegisterViews` 到合适等级；会改状态的页面已 `RegisterProtectedViews`
- [ ] `Destroy` 停了定时器、退订了全部事件、取消了后台任务；复用实例时两个开关同时为 true
- [ ] 后台事件改集合已回 UI 线程；无 `.Result` / `.Wait()`
- [ ] 命令有异常处理；`CanExecute` 跟随机台状态；复位走 `RequestSystemResetAsync`
- [ ] 文案用 `DynamicResource` 且中文键已补；无硬编码颜色字体
- [ ] 用操作员 / 工程师 / 超级用户各登录一次，看菜单可见性与运行中锁定是否符合预期
