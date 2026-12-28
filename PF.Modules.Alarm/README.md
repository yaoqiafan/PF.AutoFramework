# PF.Modules.Alarm

PF.AutoFramework 报警管理 Prism 模块（当前 v1.0.7），以插件 DLL 方式加载，无需在 Shell 中显式引用类型。提供统一的报警中心视图：活跃报警看板、历史查询、SOP 排故面板三者合一。

## 功能视图

只有一个导航入口 `AlarmCenterView`（`AlarmCenterViewModel`），内部整合：

- **活跃报警列表**：绑定 `IAlarmService.ActiveAlarms`，实时订阅 `AlarmTriggeredEvent` / `AlarmClearedEvent` 增量更新；每条显示已持续多久，卡片标题显示各等级数量
- **历史查询**：按时间段 / 等级 / 分类 / 来源 / 错误码 / 描述关键词过滤，分页展示。默认近 7 天，进入页面自动查询；时间范围可跨年（最多往前 10 年），条数不设上限。点表头对全部结果排序，不只是当前页
- **导出报表**：按当前筛选条件重新查询并导出全部页到 Excel（`.xlsx`），「报警明细」逐条列出，「报警统计」按报警代码 + 来源汇总次数，「分类统计」「来源统计」「等级统计」分别汇总次数和占比，「统计图表」为趋势图和完整排行
- **统计图表**：历史报警可切换为图表（ScottPlot），报警次数趋势按天显示（两天以内按小时），一屏最多一个月，更长的范围用滚动条或滚轮横移；排行可按类别、来源、等级（点击展开具体报警）或按报警显示，点击具体报警查看明细；可导出 PNG（导出图不能横移，超过 400 天时趋势按月合并）。导出的图固定浅色，不随界面主题变化
- **报警分类**：取 `[AlarmInfo]` 的 `category`，写成 `大类/小类`（如 `流程异常/执行器`），没有小类只写大类。按大类筛选时包含它的全部小类。历史库不存分类、查询时按报警码取，所以改分类后旧记录自动按新分类显示；报警码本身不能改
- **SOP 排故面板**：选中一条报警后，右侧联动显示该报警字典里预置的排故指导文本（`SelectedSolution`），未选中时显示提示占位文案；同时显示报警配图（悬停看大图）和 30 天内第几次发生、上次时间
- **清除操作**：清除单条选中报警、清除全部活跃报警。按当前登录用户等级与报警码的清除等级判定：单条权限不足时按钮置灰；「确认全部」只清有权限的，跳过的条数弹窗提示。清除会发出硬件复位请求，来源工站处于报警状态时执行复位、机构可能动作，所以清除前弹确认框列出来源
- **系统复位**：`SystemResetCommand` 发布 `SystemResetRequestedEvent`，由 Shell 桥接到 `IMasterController.RequestSystemResetAsync()`——是全线硬件复位+状态机跳转，不只是清掉报警记录。复位会清除全部活跃报警，所以要求当前用户等级 ≥ 活跃报警中最高的清除等级，不足时提示并拒绝（报警弹窗的「异常复位」、物理复位按钮同样受控）

清除等级在「权限管控 → 异常权限配置」页面配置（管理员及以上，不能越级），程序自动清除的报警（安全门关闭、硬件自恢复等）不受管控。

另有一个报警弹窗对话框 `PFAlarmBaseWindow`（承载 `AlarmDetailCardView`）：报警触发时弹出，展示详情大图（`DecodePixelHeight=900` 限制解码尺寸，避免大图撑爆内存）。

## 接入步骤

### 1. 定义报警码（`AlarmInfoAttribute` 标注在常量字段上，不是类上）

所有报警码必须集中定义在 `PF.Core.Constants.AlarmCodes`（或项目自己的对应静态类）里，作为 `const string` 字段，字段上标 `[AlarmInfo]`：

```csharp
public static class AlarmCodes
{
    public static class Hardware
    {
        /// <summary>送料超时</summary>
        [AlarmInfo(
            category:    "工艺异常",
            message:     "送料超时",
            messageEn:   "Feed timeout",
            severity:    AlarmSeverity.Error,
            solution:    "1. 检查料仓是否有料;\n2. 检查取料轴是否卡滞;\n3. 复位后重试;",
            messageID:   50100,
            messageIDHex:"Feed timeout",
            ClearLevel = UserLevel.Engineer)]   // 可选：手动清除/复位所需最低等级，不写默认 Operator
        public const string FeedTimeout = "HW_FEED_001";
    }
}
```

业务代码严禁硬编码错误码字符串，一律引用 `AlarmCodes.*` 常量。`AlarmDictionaryService` 启动时反射扫描全部程序集，把这些常量字段收集进报警字典。

`ClearLevel` 只是**首次写入数据库的默认值**：启动时同步到 `AlarmHistory.db` 的 `AlarmDefinitions` 表，此后以数据库为准，改代码不会覆盖现场已配置的等级（需要时在配置页对选中项「恢复默认」）。报警文案（描述/分类/SOP 等）则每次启动按代码刷新；数据库不能再新增或覆盖报警码。

### 2. 注册报警服务（App.xaml.cs，`PFApplicationBase` 默认已注册，通常无需手写）

```csharp
containerRegistry.RegisterSingleton<IAlarmService, AlarmService>();
containerRegistry.RegisterSingleton<IAlarmDictionaryService, AlarmDictionaryService>();
containerRegistry.RegisterSingleton<IAlarmEventPublisher, AlarmEventPublisher>();
```

### 3. 触发 / 清除报警

```csharp
// 工站或机构内注入 IAlarmService
// 以 (source, errorCode) 复合键幂等：同一复合键重复触发会被跳过，不重复落盘
bool firstTime = _alarmService.TriggerAlarm("FeedStation", AlarmCodes.Hardware.FeedTimeout);

// 携带运行时消息（覆盖字典里的静态描述，不持久化到历史）
_alarmService.TriggerAlarm("FeedStation", AlarmCodes.Hardware.FeedTimeout, $"X轴位置偏差 {delta}mm");

// 清除同一来源下的单条报警
_alarmService.ClearAlarm("FeedStation", AlarmCodes.Hardware.FeedTimeout);

// 清除该来源下的所有活跃报警（如复位成功后）
_alarmService.ClearAlarm("FeedStation");

// 一键清除全部活跃报警（关联【复位】按钮）
_alarmService.ClearAllActiveAlarms();
```

`errorCode` 不在字典中时会自动生成一条通用兜底记录，故障不会被静默吞掉。

### 4. 历史查询（自动按年度分表路由）

```csharp
var records = await _alarmService.QueryHistoricalAlarmsAsync(
    year: 0,                       // 0 = 当前年
    startTime: DateTime.Today,
    severity: AlarmSeverity.Error,
    source: "FeedStation",
    pageSize: 500,
    page: 0);
```

## SOP 内容存放位置

排故指导文本**不是**外部 Markdown 文件，而是直接写在 `AlarmInfoAttribute` 的 `solution` 参数里，随字典一起反射加载，`AlarmCenterView` 选中报警后直接绑定展示。
