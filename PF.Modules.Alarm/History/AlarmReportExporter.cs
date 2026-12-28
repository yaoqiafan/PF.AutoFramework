using NPOI.SS.UserModel;
using NPOI.SS.Util;
using NPOI.XSSF.Streaming;
using PF.Core.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media.Imaging;

namespace PF.Modules.Alarm.History
{
    /// <summary>
    /// 把历史报警写成 Excel：「报警明细」逐条列出，「报警统计」按报警代码 + 来源汇总次数，
    /// 「分类统计」「来源统计」「等级统计」分别按分类、来源、等级汇总次数，「统计图表」放趋势图和排行。
    /// 时间写成 Excel 的日期值，可直接排序、筛选。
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
            ("触发时间", 21), ("清除时间", 21), ("排故指导", 60)
        };

        private static readonly (string Title, int Width)[] SummaryColumns =
        {
            ("代码", 20), ("来源", 24), ("级别", 8), ("分类", 16), ("最近一次描述", 50),
            ("次数", 10), ("未清除次数", 13), ("最近触发时间", 21)
        };

        /// <summary>分类 / 来源 / 等级统计表在名称列之后的公共列</summary>
        private static readonly (string Title, int Width)[] GroupColumns =
        {
            ("次数", 10), ("占比", 10), ("报警种类数", 13),
            ("未清除次数", 13), ("次数最多的报警", 50), ("最近触发时间", 21)
        };

        /// <summary>写出报表。<paramref name="records"/> 须按触发时间从新到旧排列；<paramref name="chart"/> 须已冻结</summary>
        public static void Export(IReadOnlyList<AlarmRecord> records, BitmapSource chart, string filePath)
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
                    WriteGroups(workbook, styles, records, "分类统计", new[] { ("大类", 16), ("小类", 16) },
                        r => AlarmCategoryName.Normalize(r.Category),
                        r => new[] { AlarmCategoryName.Major(r.Category), AlarmCategoryName.Minor(r.Category) });
                    WriteGroups(workbook, styles, records, "来源统计", new[] { ("来源", 28) },
                        AlarmChartData.SourceName, r => new[] { AlarmChartData.SourceName(r) });
                    WriteGroups(workbook, styles, records, "等级统计", new[] { ("等级", 12) },
                        r => r.SeverityDisplay, r => new[] { r.SeverityDisplay }, r => (int)r.Severity);
                    WriteChart(workbook, chart);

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
                SetText(row, 7, record.Solution, styles.Text);
            }
        }

        private static void WriteSummary(IWorkbook workbook, Styles styles, IReadOnlyList<AlarmRecord> records)
        {
            var groups = records
                .GroupBy(r => (r.ErrorCode, r.Source))
                .Select(g => (Latest: g.First(), Count: g.Count(),
                              Uncleared: g.Count(r => r.ClearTime == null)))
                .OrderByDescending(g => g.Count)
                .ThenByDescending(g => g.Latest.TriggerTime)
                .ToList();

            var sheet = CreateSheet(workbook, styles, "报警统计", SummaryColumns, groups.Count);

            for (int i = 0; i < groups.Count; i++)
            {
                var (latest, count, uncleared) = groups[i];
                var row = sheet.CreateRow(i + 1);
                SetText(row, 0, latest.ErrorCode, styles.Text);
                SetText(row, 1, latest.Source, styles.Text);
                SetText(row, 2, latest.SeverityDisplay, styles.Text);
                SetText(row, 3, latest.Category, styles.Text);
                SetText(row, 4, latest.Message, styles.Text);
                row.CreateCell(5).SetCellValue(count);
                row.CreateCell(6).SetCellValue(uncleared);
                SetDate(row, 7, latest.TriggerTime, styles.Date);
            }
        }

        /// <param name="workbook">工作簿</param>
        /// <param name="styles">单元格样式</param>
        /// <param name="records">全部记录，从新到旧</param>
        /// <param name="sheetName">表名</param>
        /// <param name="nameColumns">名称列</param>
        /// <param name="key">按什么归组</param>
        /// <param name="names">名称列的内容，个数与 <paramref name="nameColumns"/> 相同</param>
        /// <param name="order">优先按它从大到小排；不传则只按次数排</param>
        private static void WriteGroups(IWorkbook workbook, Styles styles, IReadOnlyList<AlarmRecord> records, string sheetName,
            (string Title, int Width)[] nameColumns, Func<AlarmRecord, string> key, Func<AlarmRecord, string[]> names, Func<AlarmRecord, int>? order = null)
        {
            var groups = records
                .GroupBy(key)
                .Select(g => (Latest: g.First(), Count: g.Count(), Uncleared: g.Count(r => r.ClearTime == null),
                              Alarms: g.GroupBy(r => (r.ErrorCode, r.Source)).OrderByDescending(a => a.Count()).ToList()))
                .OrderByDescending(g => order?.Invoke(g.Latest) ?? 0)
                .ThenByDescending(g => g.Count)
                .ThenByDescending(g => g.Latest.TriggerTime)
                .ToList();

            var sheet = CreateSheet(workbook, styles, sheetName, nameColumns.Concat(GroupColumns).ToArray(), groups.Count);

            for (int i = 0; i < groups.Count; i++)
            {
                var (latest, count, uncleared, alarms) = groups[i];
                var row = sheet.CreateRow(i + 1);
                int c = 0;
                foreach (var name in names(latest)) SetText(row, c++, name, styles.Text);
                row.CreateCell(c++).SetCellValue(count);
                var share = row.CreateCell(c++);
                share.SetCellValue((double)count / records.Count);
                share.CellStyle = styles.Percent;
                row.CreateCell(c++).SetCellValue(alarms.Count);
                row.CreateCell(c++).SetCellValue(uncleared);
                SetText(row, c++, alarms[0].First().Message, styles.Text);
                SetDate(row, c, latest.TriggerTime, styles.Date);
            }
        }

        private static void WriteChart(IWorkbook workbook, BitmapSource chart)
        {
            var sheet = workbook.CreateSheet("统计图表");
            sheet.DisplayGridlines = false;

            // 列宽固定 60 像素、行高 20 像素，据此算出图片占到哪一格，保持原比例
            const int columnPixels = 60, rowPixels = 20, emuPerPixel = 9525;
            int width = (int)Math.Round(chart.Width), height = (int)Math.Round(chart.Height);
            for (int i = 0; i <= width / columnPixels; i++)
                sheet.SetColumnWidth(i, columnPixels * 256 / 7);
            sheet.DefaultRowHeightInPoints = rowPixels * 0.75f;

            int picture = workbook.AddPicture(AlarmChartPainter.ToPng(chart), PictureType.PNG);
            var anchor = workbook.GetCreationHelper().CreateClientAnchor();
            anchor.AnchorType = AnchorType.MoveDontResize;
            anchor.Col1 = 0;
            anchor.Row1 = 0;
            anchor.Col2 = width / columnPixels;
            anchor.Dx2 = width % columnPixels * emuPerPixel;
            anchor.Row2 = height / rowPixels;
            anchor.Dy2 = height % rowPixels * emuPerPixel;
            sheet.CreateDrawingPatriarch().CreatePicture(anchor, picture);
        }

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

        private sealed class Styles
        {
            public Styles(IWorkbook workbook)
            {
                var format = workbook.CreateDataFormat();

                Text = workbook.CreateCellStyle();
                Text.VerticalAlignment = VerticalAlignment.Center;

                Date = workbook.CreateCellStyle();
                Date.DataFormat = format.GetFormat("yyyy-mm-dd hh:mm:ss");

                Percent = workbook.CreateCellStyle();
                Percent.DataFormat = format.GetFormat("0.0%");

                var font = workbook.CreateFont();
                font.IsBold = true;
                Header = workbook.CreateCellStyle();
                Header.SetFont(font);
            }

            public ICellStyle Header { get; }
            public ICellStyle Text { get; }
            public ICellStyle Date { get; }
            public ICellStyle Percent { get; }
        }
    }
}
