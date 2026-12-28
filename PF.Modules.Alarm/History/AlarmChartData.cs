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

    /// <summary>把历史报警汇总成图表数据</summary>
    internal static class AlarmChartData
    {
        /// <summary>按时间跨度自动选择小时 / 天 / 周 / 月；没有报警的时段也保留，显示为空</summary>
        public static (string Unit, List<AlarmTrendItem> Items) BuildTrend(AlarmChartSource source)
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
            else if (days <= 62)
            {
                unit = "每天";
                floor = t => t.Date; next = t => t.AddDays(1);
                axis = t => t.ToString("MM-dd"); full = t => t.ToString("yyyy-MM-dd");
            }
            else if (days <= 400)
            {
                unit = "每周";
                floor = t => t.Date.AddDays(-(((int)t.DayOfWeek + 6) % 7)); next = t => t.AddDays(7);
                axis = t => t.ToString("MM-dd"); full = t => $"{t:yyyy-MM-dd}～{t.AddDays(6):MM-dd}";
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
        public static List<AlarmRankItem> BuildRanking(AlarmChartSource source)
            => source.Records
                .GroupBy(r => (r.ErrorCode, r.Source))
                .Select(g => new AlarmRankItem(g.Key.ErrorCode, g.Key.Source, g.First().Message, g.Count()))
                .OrderByDescending(i => i.Count)
                .ThenBy(i => i.ErrorCode, StringComparer.Ordinal)
                .ToList();
    }
}
