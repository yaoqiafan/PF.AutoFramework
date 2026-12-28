using PF.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;

namespace PF.Modules.Alarm.History
{
    /// <summary>图表的数据来源：一次查询的全部记录、时间范围和其余筛选条件的文字说明（没有则为空）</summary>
    public sealed record AlarmChartSource(IReadOnlyList<AlarmRecord> Records, DateTime StartTime, DateTime EndTime, string FilterText);

    /// <summary>趋势图里的一根柱子</summary>
    public sealed record AlarmTrendItem(DateTime Start, string AxisLabel, string FullLabel, int Count);

    /// <summary>排行里的一项（报警代码 + 来源）</summary>
    public sealed record AlarmRankItem(string ErrorCode, string Source, string Message, int Count);

    /// <summary>排行的归类方式</summary>
    internal enum AlarmRankMode
    {
        /// <summary>按报警分类</summary>
        Category,
        /// <summary>按来源（工站 / 模组 / 设备）</summary>
        Source,
        /// <summary>按等级</summary>
        Severity,
        /// <summary>不归类，逐个报警列出</summary>
        Alarm
    }

    /// <summary>一组报警（某个分类、来源或等级）的汇总。<paramref name="Name"/> 为完整名称，<paramref name="Label"/> 为图上显示的短名</summary>
    public sealed record AlarmGroupItem(string Name, string Label, int Count, IReadOnlyList<AlarmRankItem> Items);

    /// <summary>排行图里的一行：一组报警，或具体报警（<paramref name="IsChild"/> 表示它是某组展开后的下级）</summary>
    public sealed record AlarmRankRow(string Label, int Count, AlarmGroupItem? Group, AlarmRankItem? Item, bool IsChild, bool IsExpanded = false)
    {
        /// <summary>这一行是一组报警，可以展开</summary>
        public bool IsGroup => Group != null;
    }

    /// <summary>把历史报警汇总成图表数据</summary>
    internal static class AlarmChartData
    {
        /// <summary>两天以内按小时，其余按天；没有报警的时段也保留，显示为空</summary>
        /// <param name="source">数据来源</param>
        /// <param name="maxDays">超过这个天数改为按月。只用于导出图片（宽度固定、不能横移），界面不合并</param>
        public static (string Unit, List<AlarmTrendItem> Items) BuildTrend(AlarmChartSource source, double maxDays = double.MaxValue)
        {
            var todayEnd = DateTime.Today.AddDays(1).AddSeconds(-1);
            var end = source.EndTime < todayEnd ? source.EndTime : todayEnd;
            var start = source.StartTime < end ? source.StartTime : end;
            var days = (end - start).TotalDays;

            string unit;
            Func<DateTime, DateTime> floor, next;
            Func<DateTime, string> axis, full;
            if (days <= 2)
            {
                unit = "每小时";
                floor = t => t.Date.AddHours(t.Hour); next = t => t.AddHours(1);
                axis = t => t.Hour == 0 ? t.ToString("MM-dd") : t.ToString("HH:mm"); full = t => $"{t:MM-dd HH:mm}～{t.AddHours(1):HH:mm}";
            }
            else if (days <= maxDays)
            {
                unit = "每天";
                floor = t => t.Date; next = t => t.AddDays(1);
                axis = t => t.ToString("MM-dd"); full = t => t.ToString("yyyy-MM-dd");
            }
            else
            {
                unit = "每月";
                floor = t => new DateTime(t.Year, t.Month, 1); next = t => t.AddMonths(1);
                axis = t => t.ToString("yyyy-MM"); full = axis;
            }

            var counts = source.Records.GroupBy(r => floor(r.TriggerTime)).ToDictionary(g => g.Key, g => g.Count());
            var items = new List<AlarmTrendItem>();
            for (var t = floor(start); t <= end; t = next(t))
                items.Add(new AlarmTrendItem(t, axis(t), full(t), counts.GetValueOrDefault(t)));
            return (unit, items);
        }

        /// <summary>按报警代码 + 来源汇总次数，从多到少列出全部</summary>
        public static List<AlarmRankItem> BuildRanking(AlarmChartSource source) => BuildRanking(source.Records);

        /// <summary>来源名称，空的统一显示为"未注明"</summary>
        public static string SourceName(AlarmRecord record) => string.IsNullOrWhiteSpace(record.Source) ? "未注明" : record.Source;

        /// <summary>按分类 / 来源（次数从多到少）或等级（从高到低）汇总</summary>
        public static List<AlarmGroupItem> BuildGroups(AlarmChartSource source, AlarmRankMode mode) => mode switch
        {
            AlarmRankMode.Category => BuildCategories(source),
            AlarmRankMode.Source => source.Records
                .GroupBy(SourceName)
                .Select(g => new AlarmGroupItem(g.Key, g.Key, g.Count(), BuildRanking(g)))
                .OrderByDescending(g => g.Count)
                .ThenBy(g => g.Name, StringComparer.Ordinal)
                .ToList(),
            AlarmRankMode.Severity => source.Records
                .GroupBy(r => r.Severity)
                .OrderByDescending(g => g.Key)
                .Select(g => new AlarmGroupItem(g.First().SeverityDisplay, g.First().SeverityDisplay, g.Count(), BuildRanking(g)))
                .ToList(),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };

        private static List<AlarmGroupItem> BuildCategories(AlarmChartSource source)
        {
            var groups = source.Records.GroupBy(r => AlarmCategoryName.Normalize(r.Category)).ToList();

            // 图上只显示小类；不同大类下有同名小类时显示全名，避免分不清
            string Short(string name) => AlarmCategoryName.Minor(name) is { Length: > 0 } minor ? minor : name;
            var shared = groups.GroupBy(g => Short(g.Key)).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();

            return groups
                .Select(g => new AlarmGroupItem(
                    g.Key, shared.Contains(Short(g.Key)) ? g.Key : Short(g.Key), g.Count(), BuildRanking(g)))
                .OrderByDescending(c => c.Count)
                .ThenBy(c => c.Name, StringComparer.Ordinal)
                .ToList();
        }

        /// <summary>按报警排行的各行</summary>
        public static List<AlarmRankRow> BuildAlarmRows(IEnumerable<AlarmRankItem> ranking)
            => ranking.Select(i => new AlarmRankRow(i.Message, i.Count, null, i, false)).ToList();

        /// <summary>归类排行的各行，已展开的组后面跟着它的具体报警</summary>
        public static List<AlarmRankRow> BuildGroupRows(IEnumerable<AlarmGroupItem> groups, Func<string, bool> isExpanded)
        {
            var rows = new List<AlarmRankRow>();
            foreach (var group in groups)
            {
                bool expanded = isExpanded(group.Name);
                rows.Add(new AlarmRankRow(group.Label, group.Count, group, null, false, expanded));
                if (expanded)
                    rows.AddRange(group.Items.Select(i => new AlarmRankRow(i.Message, i.Count, null, i, true)));
            }
            return rows;
        }

        private static List<AlarmRankItem> BuildRanking(IEnumerable<AlarmRecord> records)
            => records
                .GroupBy(r => (r.ErrorCode, r.Source))
                .Select(g => new AlarmRankItem(g.Key.ErrorCode, g.Key.Source, g.First().Message, g.Count()))
                .OrderByDescending(i => i.Count)
                .ThenBy(i => i.ErrorCode, StringComparer.Ordinal)
                .ToList();
    }
}
