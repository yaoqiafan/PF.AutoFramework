using PF.Core.Enums;
using PF.Core.Interfaces.Alarm;
using PF.Core.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace PF.Modules.Alarm.History
{
    /// <summary>历史报警查询条件（查询那一刻的快照），字段为 null 表示不过滤</summary>
    internal sealed record AlarmHistoryFilter(
        DateTime StartTime,
        DateTime EndTime,
        AlarmSeverity? Severity,
        string? Category,
        string? Source,
        string? ErrorCode,
        string? DescriptionKeyword);

    /// <summary>
    /// 查询结果。<see cref="Categories"/> / <see cref="Sources"/> 是该时间范围内出现过的全部分类和来源，
    /// 不受其余条件影响，供下拉框使用——按过滤后的结果取，选过一项后就只剩这一项。
    /// </summary>
    internal sealed record AlarmHistoryResult(
        List<AlarmRecord> Records,
        IReadOnlyList<string> Categories,
        IReadOnlyList<string> Sources);

    /// <summary>
    /// 按条件取出全部历史报警，查询和导出共用。
    /// <para>IAlarmService 每次只查一个年度分表，且先分页、再按等级 / 分类 / 描述过滤，直接调用会漏掉跨年
    /// 和 5000 条以外的记录。这里逐年、逐页取完，等级 / 分类 / 描述取完后再过滤。</para>
    /// </summary>
    internal static class AlarmHistoryReader
    {
        private const int PageSize = 5000;

        /// <summary>最多往前查的年数：查询不存在的年份会建出空的年度分表，防止误填很早的日期</summary>
        internal const int MaxYearsBack = 10;

        /// <summary>按触发时间从新到旧返回全部符合条件的记录</summary>
        public static async Task<AlarmHistoryResult> ReadAllAsync(IAlarmService alarmService, AlarmHistoryFilter filter)
        {
            // 界面时间精确到秒，把结束那一秒内的记录也算进来
            var inRange = await ReadRangeAsync(
                alarmService, filter.StartTime, filter.EndTime.AddSeconds(1).AddTicks(-1), null, null).ConfigureAwait(false);

            return new AlarmHistoryResult(
                inRange.Where(r => Matches(r, filter)).ToList(),
                // 同时列出大类，选大类时包含它下面的全部小类
                DistinctNames(inRange.SelectMany(r => new[] { AlarmCategoryName.Major(r.Category), AlarmCategoryName.Normalize(r.Category) })),
                DistinctNames(inRange.Select(r => r.Source)));
        }

        /// <summary>
        /// 某条报警之前 <paramref name="days"/> 天内，同一代码 + 来源发生过几次、最近一次是什么时候（都不含它自己）。
        /// </summary>
        public static async Task<(int Count, DateTime? LastTime)> ReadPreviousAsync(IAlarmService alarmService, AlarmRecord alarm, int days)
        {
            var records = await ReadRangeAsync(
                alarmService, alarm.TriggerTime.AddDays(-days), alarm.TriggerTime, alarm.Source, alarm.ErrorCode).ConfigureAwait(false);

            // 服务端的代码条件是包含匹配，这里再精确比较一次
            var previous = records
                .Where(r => r.ErrorCode == alarm.ErrorCode && r.TriggerTime < alarm.TriggerTime)
                .ToList();
            return (previous.Count, previous.Count == 0 ? null : previous.Max(r => r.TriggerTime));
        }

        private static List<string> DistinctNames(IEnumerable<string?> names)
            => names.Where(n => !string.IsNullOrEmpty(n)).Select(n => n!).Distinct().OrderBy(n => n).ToList();

        /// <summary>逐年、逐页取完时间范围内的记录，从新到旧</summary>
        private static async Task<List<AlarmRecord>> ReadRangeAsync(
            IAlarmService alarmService, DateTime startTime, DateTime endTime, string? source, string? errorCode)
        {
            var result = new List<AlarmRecord>();
            int currentYear = DateTime.Now.Year;
            int firstYear = Math.Max(startTime.Year, currentYear - MaxYearsBack);
            int lastYear = Math.Min(endTime.Year, currentYear);

            for (int year = lastYear; year >= firstYear; year--)
            {
                // 取数期间有新报警写入时，后一页会重复前一页末尾的记录，按主键去重
                var seen = new HashSet<long>();

                for (int page = 0; ; page++)
                {
                    // 不传等级 / 分类 / 描述：它们在分页之后才过滤，传了就无法用返回条数判断是否取完
                    var batch = await alarmService.QueryHistoricalAlarmsAsync(
                        year: year,
                        startTime: startTime,
                        endTime: endTime,
                        source: source,
                        errorCode: errorCode,
                        pageSize: PageSize,
                        page: page).ConfigureAwait(false);

                    foreach (var record in batch)
                    {
                        if (seen.Add(record.Id))
                            result.Add(record);
                    }

                    if (batch.Count < PageSize) break;
                }
            }

            return result;
        }

        private static bool Matches(AlarmRecord record, AlarmHistoryFilter filter)
            => (filter.Severity == null || record.Severity == filter.Severity)
               && (filter.Category == null || AlarmCategoryName.IsIn(record.Category, filter.Category))
               && (filter.Source == null || record.Source == filter.Source)
               && (filter.ErrorCode == null || record.ErrorCode.Contains(filter.ErrorCode, StringComparison.OrdinalIgnoreCase))
               && (filter.DescriptionKeyword == null
                   || (record.Message?.Contains(filter.DescriptionKeyword, StringComparison.OrdinalIgnoreCase) ?? false));
    }
}
