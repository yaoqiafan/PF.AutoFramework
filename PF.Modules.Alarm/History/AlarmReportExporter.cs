using NPOI.SS.UserModel;
using NPOI.SS.Util;
using NPOI.XSSF.Streaming;
using PF.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PF.Modules.Alarm.History
{
    /// <summary>
    /// 把历史报警写成 Excel：「报警明细」逐条列出，「报警统计」按报警代码 + 来源汇总。
    /// 时间和时长写成 Excel 的日期 / 时间值，可直接排序、筛选、求和。
    /// </summary>
    internal static class AlarmReportExporter
    {
        /// <summary>单个工作表能放的明细条数（Excel 上限 1048576 行，减去表头）</summary>
        internal const int MaxRecords = 1_048_575;

        // 超出 Excel 单元格文本上限时 NPOI 抛异常，会导致整次导出失败
        private const int CellMaxLength = 32767;

        private static readonly (string Title, int Width)[] DetailColumns =
        {
            ("级别", 8), ("分类", 16), ("代码", 20), ("来源", 24), ("描述", 50),
            ("触发时间", 21), ("清除时间", 21), ("持续时长", 13), ("排故指导", 60)
        };

        private static readonly (string Title, int Width)[] SummaryColumns =
        {
            ("代码", 20), ("来源", 24), ("级别", 8), ("分类", 16), ("最近一次描述", 50),
            ("次数", 10), ("未清除次数", 13), ("累计时长", 13), ("平均时长", 13), ("最近触发时间", 21)
        };

        /// <summary>写出报表。<paramref name="records"/> 须按触发时间从新到旧排列</summary>
        public static void Export(IReadOnlyList<AlarmRecord> records, string filePath)
        {
            if (records.Count > MaxRecords)
                throw new InvalidOperationException($"共 {records.Count} 条，超过单个工作表上限 {MaxRecords} 条，请缩小时间范围后分次导出。");

            // 先写临时文件再替换：中途失败不会留下半个文件，也不会毁掉同名的旧报表
            var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
            try
            {
                // 流式写出：行数多时不把整个工作簿留在内存里
                using (var workbook = new SXSSFWorkbook(200))
                {
                    var styles = new Styles(workbook);
                    WriteDetail(workbook, styles, records);
                    WriteSummary(workbook, styles, records);

                    using var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write);
                    workbook.Write(stream, leaveOpen: true);
                }

                File.Move(tempPath, filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
        }

        private static void WriteDetail(IWorkbook workbook, Styles styles, IReadOnlyList<AlarmRecord> records)
        {
            var sheet = CreateSheet(workbook, styles, "报警明细", DetailColumns, records.Count);

            for (int i = 0; i < records.Count; i++)
            {
                var record = records[i];
                var row = sheet.CreateRow(i + 1);
                SetText(row, 0, record.SeverityDisplay, styles.Text);
                SetText(row, 1, record.Category, styles.Text);
                SetText(row, 2, record.ErrorCode, styles.Text);
                SetText(row, 3, record.Source, styles.Text);
                SetText(row, 4, record.Message, styles.Text);
                SetDate(row, 5, record.TriggerTime, styles.Date);
                if (record.ClearTime is { } clearTime) SetDate(row, 6, clearTime, styles.Date);
                else SetText(row, 6, "未清除", styles.Text);
                if (GetDuration(record) is { } duration) SetDuration(row, 7, duration, styles.Duration);
                SetText(row, 8, record.Solution, styles.Text);
            }
        }

        private static void WriteSummary(IWorkbook workbook, Styles styles, IReadOnlyList<AlarmRecord> records)
        {
            var groups = records
                .GroupBy(r => (r.ErrorCode, r.Source))
                .Select(g => (Latest: g.First(), Count: g.Count(),
                              Uncleared: g.Count(r => r.ClearTime == null),
                              Durations: g.Select(GetDuration).OfType<TimeSpan>().ToList()))
                .OrderByDescending(g => g.Count)
                .ThenByDescending(g => g.Latest.TriggerTime)
                .ToList();

            var sheet = CreateSheet(workbook, styles, "报警统计", SummaryColumns, groups.Count);

            for (int i = 0; i < groups.Count; i++)
            {
                var (latest, count, uncleared, durations) = groups[i];
                var row = sheet.CreateRow(i + 1);
                SetText(row, 0, latest.ErrorCode, styles.Text);
                SetText(row, 1, latest.Source, styles.Text);
                SetText(row, 2, latest.SeverityDisplay, styles.Text);
                SetText(row, 3, latest.Category, styles.Text);
                SetText(row, 4, latest.Message, styles.Text);
                row.CreateCell(5).SetCellValue(count);
                row.CreateCell(6).SetCellValue(uncleared);
                if (durations.Count > 0)
                {
                    var total = TimeSpan.FromTicks(durations.Sum(d => d.Ticks));
                    SetDuration(row, 7, total, styles.Duration);
                    SetDuration(row, 8, total / durations.Count, styles.Duration);
                }
                SetDate(row, 9, latest.TriggerTime, styles.Date);
            }
        }

        /// <summary>已清除报警的持续时长；未清除，或系统时间被往回调过（清除早于触发）时为 null</summary>
        private static TimeSpan? GetDuration(AlarmRecord record)
            => record.ClearTime is { } clearTime && clearTime >= record.TriggerTime
                ? clearTime - record.TriggerTime
                : null;

        private static ISheet CreateSheet(
            IWorkbook workbook, Styles styles, string name, (string Title, int Width)[] columns, int rowCount)
        {
            var sheet = workbook.CreateSheet(name);
            var header = sheet.CreateRow(0);
            for (int i = 0; i < columns.Length; i++)
            {
                SetText(header, i, columns[i].Title, styles.Header);
                sheet.SetColumnWidth(i, columns[i].Width * 256);
            }
            sheet.CreateFreezePane(0, 1);
            sheet.SetAutoFilter(new CellRangeAddress(0, rowCount, 0, columns.Length - 1));
            return sheet;
        }

        private static void SetText(IRow row, int column, string? text, ICellStyle style)
        {
            text ??= string.Empty;
            var cell = row.CreateCell(column);
            cell.SetCellValue(text.Length > CellMaxLength ? text[..CellMaxLength] : text);
            cell.CellStyle = style;
        }

        private static void SetDate(IRow row, int column, DateTime value, ICellStyle style)
        {
            var cell = row.CreateCell(column);
            cell.SetCellValue(value);
            cell.CellStyle = style;
        }

        private static void SetDuration(IRow row, int column, TimeSpan value, ICellStyle style)
        {
            var cell = row.CreateCell(column);
            cell.SetCellValue(value.TotalDays);
            cell.CellStyle = style;
        }

        private sealed class Styles
        {
            public Styles(IWorkbook workbook)
            {
                var format = workbook.CreateDataFormat();

                Text = workbook.CreateCellStyle();
                Text.VerticalAlignment = VerticalAlignment.Center;

                Date = workbook.CreateCellStyle();
                Date.DataFormat = format.GetFormat("yyyy-mm-dd hh:mm:ss");

                // [h] 让超过 24 小时的时长继续累加显示，而不是从 0 重新开始
                Duration = workbook.CreateCellStyle();
                Duration.DataFormat = format.GetFormat("[h]:mm:ss");

                var font = workbook.CreateFont();
                font.IsBold = true;
                Header = workbook.CreateCellStyle();
                Header.SetFont(font);
            }

            public ICellStyle Header { get; }
            public ICellStyle Text { get; }
            public ICellStyle Date { get; }
            public ICellStyle Duration { get; }
        }
    }
}
