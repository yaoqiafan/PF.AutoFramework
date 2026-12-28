using System;
using System.Collections.Generic;

namespace PF.Core.Constants
{
    /// <summary>
    /// 日志分类。实际只有 8 类：流程 / 硬件 / 视觉 / 通讯 / SecsGem / 交互 / 报警 / 系统；
    /// 其余常量是旧名称，写日志和查旧日志时由 <see cref="Normalize"/> 归到这 8 类。
    /// </summary>
    public static class LogCategories
    {
        /// <summary>流程：工站步序、模组动作、整机状态、同步信号、例程</summary>
        public const string Process = "Process";

        /// <summary>硬件：设备连接、读写、参数</summary>
        public const string Hardware = "Hardware";

        /// <summary>视觉：方案执行、取图与算法</summary>
        public const string Vision = "Vision";

        /// <summary>通讯：TCP / 串口 / Modbus 等通讯实例</summary>
        public const string Communication = "Communication";

        /// <summary>SecsGem：与 Host 的 SECS/GEM 通讯</summary>
        public const string SecsGem = "SecsGem";

        /// <summary>交互：谁在什么时候做了什么（按钮操作、登录、改参数）</summary>
        public const string Operation = "Operation";

        /// <summary>报警：触发、清除、报警字典与清除权限</summary>
        public const string Alarm = "Alarm";

        /// <summary>系统：启动、参数、配方、数据库、定时任务，以及没写分类的日志</summary>
        public const string System = "System";

        /// <summary>旧名称，归入 <see cref="System"/></summary>
        public const string Database = "Database";

        /// <summary>旧名称，归入 <see cref="System"/></summary>
        public const string Recipe = "Recipe";

        /// <summary>旧名称，归入 <see cref="System"/></summary>
        public const string Custom = "Custom";

        /// <summary>旧名称，归入 <see cref="Operation"/></summary>
        public const string UI = "UI";

        /// <summary>同 <see cref="Hardware"/>（旧拼写，保留兼容）</summary>
        public const string HaraWare = Hardware;

        private static readonly Dictionary<string, string> _displayNames = new()
        {
            [Process] = "流程",
            [Hardware] = "硬件",
            [Vision] = "视觉",
            [Communication] = "通讯",
            [SecsGem] = "SecsGem",
            [Operation] = "交互",
            [Alarm] = "报警",
            [System] = "系统",
        };

        // 旧分类名、旧代码里直接写的名称、旧日志文件前缀 → 现在的分类
        private static readonly Dictionary<string, string> _merged = new()
        {
            ["Station"] = Process,
            ["Mechanism"] = Process,
            ["Master"] = Process,
            [UI] = Operation,
            ["操作日志"] = Operation,
            ["Security"] = Operation,
            ["IdleMonitor"] = Operation,
            [Database] = System,
            [Recipe] = System,
            [Custom] = System,
            ["Default"] = System,
            ["General"] = System,
            ["Splash"] = System,
            ["Startup"] = System,
            ["Shutdown"] = System,
        };

        /// <summary>把旧分类名归到现在的分类；没写分类归入 <see cref="System"/>，不认识的名称（项目自定义）原样返回</summary>
        public static string Normalize(string? category) =>
            string.IsNullOrWhiteSpace(category) ? System : _merged.TryGetValue(category, out var target) ? target : category;

        /// <summary>分类的界面显示名；项目自定义的分类显示原名</summary>
        public static string GetDisplayName(string? category)
        {
            var name = Normalize(category);
            return _displayNames.TryGetValue(name, out var text) ? text : name;
        }

        /// <summary>
        /// 获取所有内置分类（按界面显示顺序）
        /// </summary>
        public static string[] GetBuiltInCategories() => new[]
        {
            Process, Hardware, Vision, Communication, SecsGem, Operation, Alarm, System,
        };
    }
}
