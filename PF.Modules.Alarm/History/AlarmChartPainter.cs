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
        private const double RankRowHeight = 28;
        private const double RankPadding = 24;   // 图表上下自带的留白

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
        public static string RankTitle(int kinds) => kinds == 0 ? "报警次数排行" : $"报警次数排行（共 {kinds} 种）";
        public static double RankHeight(int kinds) => kinds * RankRowHeight + RankPadding;

        public BarPlot DrawTrend(Plot plot, IReadOnlyList<AlarmTrendItem> trend, double width, float scale)
        {
            Reset(plot, scale);
            var bars = plot.Add.Bars(trend.Select((t, i) => NewBar(i, t.Count, 0.7)).ToArray());

            // 标签太密时隔几个显示一个
            int step = Math.Max(1, (int)Math.Ceiling(trend.Count / Math.Max(4, width / 70)));
            var shown = Enumerable.Range(0, trend.Count).Where(i => i % step == 0).ToArray();
            plot.Axes.Bottom.TickGenerator = new NumericManual(
                shown.Select(i => (double)i).ToArray(), shown.Select(i => trend[i].AxisLabel).ToArray());
            plot.Axes.Left.TickGenerator = new NumericAutomatic { IntegerTicksOnly = true, TargetTickCount = 5 };
            plot.Grid.XAxisStyle.IsVisible = false;
            plot.Axes.SetLimits(-0.6, trend.Count - 0.4, 0, Math.Max(1, trend.Max(t => t.Count)) * 1.1);
            AddEmboss(plot, bars, horizontal: false);
            return bars;
        }

        public BarPlot DrawRanking(Plot plot, IReadOnlyList<AlarmRankItem> ranking, float scale)
        {
            Reset(plot, scale);
            var bars = plot.Add.Bars(ranking.Select((r, i) =>
            {
                var bar = NewBar(-i, r.Count, 0.6);   // 第一名在最上面
                bar.ValueLabel = r.Count.ToString();
                return bar;
            }).ToArray());
            bars.Horizontal = true;
            bars.ValueLabelStyle.ForeColor = GetColor("PrimaryTextBrush");
            bars.ValueLabelStyle.FontName = ChartFont;
            bars.ValueLabelStyle.FontSize = 13;

            plot.Axes.Left.TickGenerator = new NumericManual(
                ranking.Select((_, i) => (double)-i).ToArray(), ranking.Select(r => Shorten(r.Message, 14)).ToArray());
            // 数值已经标在条形末端，不再画坐标刻度和网格
            plot.Axes.Bottom.TickGenerator = new EmptyTickGenerator();
            plot.Axes.Bottom.FrameLineStyle.IsVisible = false;
            plot.HideGrid();
            plot.Axes.SetLimits(0, ranking.Max(r => r.Count) * 1.2, -ranking.Count + 0.5, 0.5);
            AddEmboss(plot, bars, horizontal: true);
            return bars;
        }

        public ScottPlot.Color GetColor(string brushKey)
        {
            var c = FindColor(brushKey);
            return new ScottPlot.Color(c.R, c.G, c.B, c.A);
        }

        private System.Windows.Media.Color FindColor(string brushKey) => _findColor(brushKey) ?? System.Windows.Media.Colors.Gray;

        /// <summary>
        /// 画一张完整的统计图用于导出：标题与查询条件、趋势、全部排行。须在界面线程调用，<paramref name="source"/> 不能没有记录。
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
            var (unit, trend) = AlarmChartData.BuildTrend(source);
            var ranking = AlarmChartData.BuildRanking(source);

            const double width = 1200, margin = 24, trendHeight = 340, titleHeight = 32;
            const double contentWidth = width - margin * 2;
            const double trendTop = margin + 68;
            const double rankTop = trendTop + titleHeight + trendHeight + 20;
            double rankHeight = RankHeight(ranking.Count);
            double height = rankTop + titleHeight + rankHeight + margin;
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
                DrawPlot(plot => DrawTrend(plot, trend, contentWidth, scale), trendTop + titleHeight, trendHeight);
                DrawText(RankTitle(ranking.Count), 16, true, "PrimaryTextBrush", rankTop);
                DrawPlot(plot => DrawRanking(plot, ranking, scale), rankTop + titleHeight, rankHeight);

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
