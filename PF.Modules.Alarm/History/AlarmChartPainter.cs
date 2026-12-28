using PF.UI.Shared.Tools;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlot.TickGenerators;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PF.Modules.Alarm.History
{
    /// <summary>
    /// 画报警统计图。界面用当前主题的颜色；导出（PNG 图片、Excel）固定用浅色，不随界面主题变化。
    /// </summary>
    internal sealed class AlarmChartPainter
    {
        private const string ChartFont = "Microsoft YaHei UI";
        /// <summary>排行每行的高度，界面上左侧的名称按它对齐</summary>
        public const double RankRowHeight = 28;
        /// <summary>排行图第一行上方（以及最后一行下方）的留白</summary>
        public const double RankTopPadding = 12;
        private const double ExportMaxTrendDays = 400;   // 导出图宽度固定，再多每天的柱子就细到看不清了

        private readonly Func<string, System.Windows.Media.Color?> _findColor;

        private readonly Func<bool> _isEmboss;

        /// <param name="findColor">按主题画刷的键取颜色</param>
        /// <param name="isEmboss">柱子是否带微浮雕效果</param>
        public AlarmChartPainter(Func<string, System.Windows.Media.Color?> findColor, Func<bool> isEmboss)
        {
            _findColor = findColor;
            _isEmboss = isEmboss;
        }

        public static string TrendTitle(string unit) => unit.Length == 0 ? "报警次数趋势" : $"报警次数趋势（{unit}）";

        public static double RankHeight(int rows) => rows * RankRowHeight + RankTopPadding * 2;

        /// <summary>画趋势图的全部柱子，再用 <see cref="ShowTrendRange"/> 决定显示哪一段</summary>
        public Bar[] DrawTrend(Plot plot, IReadOnlyList<AlarmTrendItem> trend, float scale)
        {
            Reset(plot, scale);
            var bars = trend.Select((t, i) => NewBar(i, t.Count, 0.7)).ToArray();
            var barPlot = plot.Add.Bars(bars);
            plot.Axes.Left.TickGenerator = new NumericAutomatic { IntegerTicksOnly = true, TargetTickCount = 5 };
            plot.Grid.XAxisStyle.IsVisible = false;
            // 纵坐标按全部数据取，横移时高度可以直接比较
            plot.Axes.SetLimitsY(0, Math.Max(1, trend.Max(t => t.Count)) * 1.1);
            AddEmboss(plot, barPlot, horizontal: false);
            return bars;
        }

        /// <summary>趋势图显示从第 <paramref name="first"/> 根开始的 <paramref name="count"/> 根柱子</summary>
        public static void ShowTrendRange(Plot plot, IReadOnlyList<AlarmTrendItem> trend, double first, int count, double width)
        {
            // 标签太密时隔几个显示一个；按固定的序号取，横移时标签跟着柱子走
            int step = Math.Max(1, (int)Math.Ceiling(count / Math.Max(4, width / 70)));
            var shown = Enumerable.Range(0, trend.Count)
                .Where(i => i % step == 0 && i >= first - 0.5 && i <= first + count - 0.5).ToArray();
            plot.Axes.Bottom.TickGenerator = new NumericManual(
                shown.Select(i => (double)i).ToArray(), shown.Select(i => trend[i].AxisLabel).ToArray());
            plot.Axes.SetLimitsX(first - 0.6, first + count - 0.4);
        }

        /// <param name="plot">画到哪张图上</param>
        /// <param name="ranking">各行，从上到下</param>
        /// <param name="scale">清晰度倍数</param>
        /// <param name="drawNames">是否在图上画名称。界面上的名称由图左侧的文字列表显示，按层级区分字号和缩进</param>
        public Bar[] DrawRanking(Plot plot, IReadOnlyList<AlarmRankRow> ranking, float scale, bool drawNames)
        {
            Reset(plot, scale);
            var bars = ranking.Select((r, i) =>
            {
                var bar = NewBar(-i, r.Count, r.IsChild ? 0.36 : 0.64);   // 第一名在最上面
                bar.FillColor = RankColor(r);
                bar.ValueLabel = r.Count.ToString();
                return bar;
            }).ToArray();

            // 上下级的数字样式不同，分成两组画
            foreach (bool child in new[] { false, true })
            {
                var group = bars.Where((_, i) => ranking[i].IsChild == child).ToArray();
                if (group.Length == 0) continue;
                var barPlot = plot.Add.Bars(group);
                barPlot.Horizontal = true;
                barPlot.ValueLabelStyle.ForeColor = GetColor(child ? "SecondaryTextBrush" : "PrimaryTextBrush");
                barPlot.ValueLabelStyle.FontName = ChartFont;
                barPlot.ValueLabelStyle.FontSize = child ? 12 : 14;
                AddEmboss(plot, barPlot, horizontal: true);
            }

            if (drawNames)
            {
                plot.Axes.Left.TickGenerator = new NumericManual(
                    ranking.Select((_, i) => (double)-i).ToArray(), ranking.Select(r => Shorten(r.Label, 14)).ToArray());
            }
            else
            {
                plot.Axes.Left.TickGenerator = new EmptyTickGenerator();
                plot.Layout.Fixed(new PixelPadding(0, 4, (float)RankTopPadding, (float)RankTopPadding));
            }
            // 数值已经标在条形末端，不再画坐标刻度和网格
            plot.Axes.Bottom.TickGenerator = new EmptyTickGenerator();
            plot.Axes.Bottom.FrameLineStyle.IsVisible = false;
            plot.HideGrid();
            plot.Axes.SetLimits(0, ranking.Max(r => r.Count) * 1.25, -ranking.Count + 0.5, 0.5);
            return bars;
        }

        /// <summary>排行里一行的颜色：展开后的具体报警比它的分类浅一级</summary>
        public ScottPlot.Color RankColor(AlarmRankRow row)
        {
            var color = GetColor("PrimaryBrush");
            return row.IsChild ? color.WithAlpha(0.45) : color;
        }

        public ScottPlot.Color GetColor(string brushKey)
        {
            var c = FindColor(brushKey);
            return new ScottPlot.Color(c.R, c.G, c.B, c.A);
        }

        private System.Windows.Media.Color FindColor(string brushKey) => _findColor(brushKey) ?? System.Windows.Media.Colors.Gray;

        /// <summary>
        /// 画一张完整的统计图用于导出：标题与查询条件、趋势、类别 / 来源 / 等级排行、全部报警排行。须在界面线程调用，<paramref name="source"/> 不能没有记录。
        /// </summary>
        public static BitmapSource RenderForExport(AlarmChartSource source)
        {
            var light = new ResourceDictionary
            {
                Source = new Uri("pack://application:,,,/PF.UI.Resources;component/Colors/FlatDefault.xaml")
            };
            // 文字和线条固定取浅色主题，柱子用纯色便于打印；设置了品牌主色时柱子跟随主色
            var painter = new AlarmChartPainter(key =>
                key == "PrimaryBrush" && ThemeManager.Accent is { } accent ? accent : (light[key] as SolidColorBrush)?.Color,
                isEmboss: () => false);
            return painter.Render(source);
        }

        private BitmapSource Render(AlarmChartSource source)
        {
            var (unit, trend) = AlarmChartData.BuildTrend(source, ExportMaxTrendDays);
            var alarms = AlarmChartData.BuildAlarmRows(AlarmChartData.BuildRanking(source));
            List<AlarmRankRow> Rows(AlarmRankMode mode) => AlarmChartData.BuildGroupRows(AlarmChartData.BuildGroups(source, mode), _ => false);
            var (categories, sources, severities) = (Rows(AlarmRankMode.Category), Rows(AlarmRankMode.Source), Rows(AlarmRankMode.Severity));
            var rankings = new (string Title, List<AlarmRankRow> Rows)[]
            {
                ($"类别排行（共 {categories.Count} 类）", categories),
                ($"来源排行（共 {sources.Count} 个）", sources),
                ("等级分布", severities),
                ($"报警排行（共 {alarms.Count} 种）", alarms)
            };

            const double width = 1200, margin = 24, trendHeight = 340, titleHeight = 32;
            const double contentWidth = width - margin * 2;
            const double trendTop = margin + 68;
            const double rankTop = trendTop + titleHeight + trendHeight;
            double height = rankTop + rankings.Sum(r => 20 + titleHeight + RankHeight(r.Rows.Count)) + margin;
            // 默认 2 倍清晰度；报警种类特别多时降低，避免图片过大
            float scale = (float)Math.Max(0.5, Math.Min(2, 16000 / height));

            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));
                DrawText("异常统计", 22, true, "PrimaryTextBrush", margin);
                DrawText($"{source.StartTime:yyyy-MM-dd HH:mm:ss} ～ {source.EndTime:yyyy-MM-dd HH:mm:ss}    共 {source.Records.Count} 条"
                         + (source.FilterText.Length > 0 ? $"    {source.FilterText}" : string.Empty),
                    14, false, "SecondaryTextBrush", margin + 34);
                DrawText(TrendTitle(unit), 16, true, "PrimaryTextBrush", trendTop);
                DrawPlot(plot =>
                {
                    DrawTrend(plot, trend, scale);
                    ShowTrendRange(plot, trend, 0, trend.Count, contentWidth);
                }, trendTop + titleHeight, trendHeight);

                double top = rankTop;
                foreach (var (title, rows) in rankings)
                {
                    top += 20;
                    DrawText(title, 16, true, "PrimaryTextBrush", top);
                    top += titleHeight;
                    DrawPlot(plot => DrawRanking(plot, rows, scale, drawNames: true), top, RankHeight(rows.Count));
                    top += RankHeight(rows.Count);
                }

                void DrawText(string text, double size, bool bold, string brushKey, double y)
                {
                    var typeface = new Typeface(new FontFamily(ChartFont), FontStyles.Normal,
                        bold ? FontWeights.Bold : FontWeights.Normal, FontStretches.Normal);
                    var formatted = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                        typeface, size, new SolidColorBrush(FindColor(brushKey)), 1)
                    {
                        MaxTextWidth = contentWidth,
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis
                    };
                    dc.DrawText(formatted, new System.Windows.Point(margin, y));
                }

                void DrawPlot(Action<Plot> draw, double y, double plotHeight)
                {
                    using var plot = new Plot();
                    draw(plot);
                    var bytes = plot.GetImageBytes((int)(contentWidth * scale), (int)(plotHeight * scale), ImageFormat.Png);
                    using var stream = new MemoryStream(bytes);
                    var image = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    dc.DrawImage(image, new Rect(margin, y, contentWidth, plotHeight));
                }
            }

            var bitmap = new RenderTargetBitmap(
                (int)Math.Ceiling(width * scale), (int)Math.Ceiling(height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            bitmap.Freeze();
            return bitmap;
        }

        /// <summary>编码成 PNG</summary>
        public static byte[] ToPng(BitmapSource image)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }

        private void AddEmboss(Plot plot, BarPlot bars, bool horizontal)
        {
            if (_isEmboss()) EmbossBarEffect.Apply(plot, bars, horizontal, GetColor("EmbossShadowBrush"));
        }

        private Bar NewBar(double position, double value, double size) => new()
        {
            Position = position,
            Value = value,
            Size = size,
            FillColor = GetColor("PrimaryBrush"),
            LineWidth = 0
        };

        private void Reset(Plot plot, float scale)
        {
            plot.Clear();
            plot.ScaleFactor = scale;   // 不设的话，系统缩放 125% / 150% 时图里的文字会偏小
            plot.FigureBackground.Color = ScottPlot.Colors.Transparent;
            plot.DataBackground.Color = ScottPlot.Colors.Transparent;
            plot.Axes.Color(GetColor("SecondaryTextBrush"));
            plot.Grid.MajorLineColor = GetColor("BorderBrush").WithAlpha(0.6);
            plot.Font.Set(ChartFont);
            foreach (var axis in new IAxis[] { plot.Axes.Left, plot.Axes.Bottom })
            {
                axis.TickLabelStyle.FontSize = 13;
                axis.MajorTickStyle.Length = 0;
                axis.MinorTickStyle.Length = 0;
                axis.FrameLineStyle.Color = GetColor("BorderBrush");
            }
            plot.Axes.Left.FrameLineStyle.IsVisible = false;
            plot.Axes.Right.FrameLineStyle.IsVisible = false;
            plot.Axes.Top.FrameLineStyle.IsVisible = false;
        }

        private static string Shorten(string text, int max) => text.Length > max ? text[..max] + "…" : text;
    }
}
