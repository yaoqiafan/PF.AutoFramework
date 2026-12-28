using PF.Core.Enums;
using PF.Core.Interfaces.Alarm;
using PF.Core.Models;
using System;
using System.Collections.Generic;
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
        public static async Task<List<AlarmRecord>> ReadAllAsync(IAlarmService alarmService, AlarmHistoryFilter filter)
        {
            var result = new List<AlarmRecord>();

            // 界面时间精确到秒，把结束那一秒内的记录也算进来
            var endTime = filter.EndTime.AddSeconds(1).AddTicks(-1);
            int currentYear = DateTime.Now.Year;
            int firstYear = Math.Max(filter.StartTime.Year, currentYear - MaxYearsBack);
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
                        startTime: filter.StartTime,
                        endTime: endTime,
                        source: filter.Source,
                        errorCode: filter.ErrorCode,
                        pageSize: PageSize,
                        page: page).ConfigureAwait(false);

                    foreach (var record in batch)
                    {
                        if (seen.Add(record.Id) && Matches(record, filter))
                            result.Add(record);
                    }

                    if (batch.Count < PageSize) break;
                }
            }

            return result;
        }

        private static bool Matches(AlarmRecord record, AlarmHistoryFilter filter)
            => (filter.Severity == null || record.Severity == filter.Severity)
               && (filter.Category == null || record.Category == filter.Category)
               && (filter.DescriptionKeyword == null
                   || (record.Message?.Contains(filter.DescriptionKeyword, StringComparison.OrdinalIgnoreCase) ?? false));
    }
}
