using PF.Modules.Alarm.History;
using PF.UI.Shared.Tools;
using ScottPlot;
using ScottPlot.Plottables;
using ScottPlot.WPF;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PF.Modules.Alarm.Views
{
    /// <summary>
    /// 历史报警统计图表：左边次数趋势，右边报警排行。颜色取主题画刷，切换主题 / 主色后重画。
    /// </summary>
    public partial class AlarmChartsView : UserControl
    {
        private readonly AlarmChartPainter _painter;

        /// <summary>图表数据来源</summary>
        public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
            nameof(Source), typeof(AlarmChartSource), typeof(AlarmChartsView),
            new PropertyMetadata(null, (d, _) => ((AlarmChartsView)d).Redraw()));

        /// <summary>点击排行中一项时执行，参数为 <see cref="AlarmRankItem"/></summary>
        public static readonly DependencyProperty ItemCommandProperty = DependencyProperty.Register(
            nameof(ItemCommand), typeof(ICommand), typeof(AlarmChartsView));

        /// <summary>点「导出图片」时执行</summary>
        public static readonly DependencyProperty SaveImageCommandProperty = DependencyProperty.Register(
            nameof(SaveImageCommand), typeof(ICommand), typeof(AlarmChartsView));

        private int _hoverIndex = -1;
        private List<AlarmTrendItem> _trend = new();
        private List<AlarmRankItem> _ranking = new();
        private BarPlot? _trendBars;
        private BarPlot? _rankBars;

        /// <summary>初始化图表视图</summary>
        public AlarmChartsView()
        {
            InitializeComponent();
            _painter = new AlarmChartPainter(key => (TryFindResource(key) as SolidColorBrush)?.Color,
                isEmboss: () => !ThemeManager.State.IsFlat);

            foreach (var control in new[] { TrendPlot, RankPlot })
            {
                control.UserInputProcessor.Disable();   // 时间范围由上方的筛选条件决定，图上不缩放、拖动
                control.Menu?.Clear();
                control.MouseLeave += (_, _) => Hover(control, -1);
            }
            TrendPlot.MouseMove += (_, e) => Hover(TrendPlot, HitTrend(e), e);
            RankPlot.MouseMove += (_, e) => Hover(RankPlot, HitRank(e), e);
            RankPlot.MouseLeftButtonUp += (_, e) =>
            {
                int i = HitRank(e);
                if (i < 0) return;
                Hover(RankPlot, -1);
                ItemCommand?.Execute(_ranking[i]);
            };

            Loaded += (_, _) =>
            {
                ThemeManager.ThemeChanged -= OnThemeChanged;
                ThemeManager.ThemeChanged += OnThemeChanged;
                Redraw();
            };
            Unloaded += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
        }

        /// <summary>图表数据来源</summary>
        public AlarmChartSource? Source
        {
            get => (AlarmChartSource?)GetValue(SourceProperty);
            set => SetValue(SourceProperty, value);
        }

        /// <summary>点击排行中一项时执行的命令</summary>
        public ICommand? ItemCommand
        {
            get => (ICommand?)GetValue(ItemCommandProperty);
            set => SetValue(ItemCommandProperty, value);
        }

        /// <summary>保存图片的命令</summary>
        public ICommand? SaveImageCommand
        {
            get => (ICommand?)GetValue(SaveImageCommandProperty);
            set => SetValue(SaveImageCommandProperty, value);
        }

        private void OnThemeChanged(object? sender, EventArgs e) => Redraw();

        private void Redraw()
        {
            if (!IsLoaded) return;
            Tip.IsOpen = false;
            _hoverIndex = -1;

            var source = Source;
            bool empty = source == null || source.Records.Count == 0;
            EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            TrendPlot.Visibility = RankScroll.Visibility = empty ? Visibility.Hidden : Visibility.Visible;
            SaveImageButton.IsEnabled = !empty;

            (var unit, _trend) = empty ? (string.Empty, new()) : AlarmChartData.BuildTrend(source!);
            _ranking = empty ? new() : AlarmChartData.BuildRanking(source!);
            TrendTitle.Text = AlarmChartPainter.TrendTitle(unit);
            RankTitle.Text = AlarmChartPainter.RankTitle(_ranking.Count);
            if (empty) return;

            RankPlot.Height = AlarmChartPainter.RankHeight(_ranking.Count);
            _trendBars = _painter.DrawTrend(TrendPlot.Plot, _trend, TrendPlot.ActualWidth, TrendPlot.DisplayScale);
            _rankBars = _painter.DrawRanking(RankPlot.Plot, _ranking, RankPlot.DisplayScale);
            TrendPlot.Refresh();
            RankPlot.Refresh();
        }

        // ── 悬停 ─────────────────────────────────────────────────────────────

        private int HitTrend(MouseEventArgs e)
        {
            int i = (int)Math.Round(Locate(TrendPlot, e.GetPosition(TrendPlot)).X);
            return i >= 0 && i < _trend.Count ? i : -1;
        }

        private int HitRank(MouseEventArgs e)
        {
            int i = -(int)Math.Round(Locate(RankPlot, e.GetPosition(RankPlot)).Y);
            return i >= 0 && i < _ranking.Count ? i : -1;
        }

        private static Coordinates Locate(WpfPlot control, System.Windows.Point p)
            => control.Plot.GetCoordinates(new Pixel(p.X * control.DisplayScale, p.Y * control.DisplayScale));

        private void Hover(WpfPlot control, int index, MouseEventArgs? e = null)
        {
            bool trend = control == TrendPlot;
            var bars = (trend ? _trendBars : _rankBars)?.Bars.ToList();
            if (bars == null) return;

            if (index != _hoverIndex)
            {
                _hoverIndex = index;
                // 其余柱子变淡，突出当前这一根
                var color = _painter.GetColor("PrimaryBrush");
                for (int i = 0; i < bars.Count; i++)
                    bars[i].FillColor = index < 0 || i == index ? color : color.WithAlpha(0.45);
                control.Refresh();
                control.Cursor = !trend && index >= 0 ? Cursors.Hand : Cursors.Arrow;
            }
            Tip.IsOpen = index >= 0;
            if (index < 0 || e == null) return;

            TipText.Text = trend
                ? $"{_trend[index].FullLabel}\n{_trend[index].Count} 次"
                : $"{_ranking[index].Message}\n代码：{_ranking[index].ErrorCode}\n来源：{_ranking[index].Source}\n" +
                  $"次数：{_ranking[index].Count}\n点击查看明细";
            var p = e.GetPosition(control);
            Tip.PlacementTarget = control;
            Tip.HorizontalOffset = p.X + 12;
            Tip.VerticalOffset = p.Y + 12;
        }
    }
}
