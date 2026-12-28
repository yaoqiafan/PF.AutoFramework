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
    /// 历史报警统计图表：左边次数趋势，右边排行（按分类 / 来源 / 等级，可展开；或按报警）。颜色取主题画刷，切换主题 / 主色后重画。
    /// </summary>
    public partial class AlarmChartsView : UserControl
    {
        private const int TrendPageSize = 31;   // 趋势图一屏显示的天数（一个月）

        private readonly AlarmChartPainter _painter;

        /// <summary>图表数据来源</summary>
        public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(
            nameof(Source), typeof(AlarmChartSource), typeof(AlarmChartsView),
            new PropertyMetadata(null, (d, _) => ((AlarmChartsView)d).Redraw()));

        /// <summary>点击排行中的具体报警时执行，参数为 <see cref="AlarmRankItem"/></summary>
        public static readonly DependencyProperty ItemCommandProperty = DependencyProperty.Register(
            nameof(ItemCommand), typeof(ICommand), typeof(AlarmChartsView));

        /// <summary>点「导出图片」时执行</summary>
        public static readonly DependencyProperty SaveImageCommandProperty = DependencyProperty.Register(
            nameof(SaveImageCommand), typeof(ICommand), typeof(AlarmChartsView));

        private int _hoverIndex = -1;
        private List<AlarmTrendItem> _trend = new();
        private List<AlarmRankRow> _ranking = new();
        private readonly HashSet<(AlarmRankMode Mode, string Name)> _expanded = new();   // 已展开的组，重新查询、切换归类方式后保持
        private Bar[]? _trendBars;
        private Bar[]? _rankBars;
        private string _trendUnit = string.Empty;
        private AlarmChartSource? _trendSource;   // 趋势图当前画的数据，数据没变时重画保持横移位置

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
            }
            TrendPlot.MouseLeave += (_, _) => Hover(TrendPlot, -1);
            RankArea.MouseLeave += (_, _) => Hover(RankPlot, -1);
            TrendPlot.SizeChanged += (_, _) => ShowTrendPage();
            TrendPlot.MouseWheel += (_, e) =>
            {
                if (TrendScroll.Visibility != Visibility.Visible) return;
                TrendScroll.Value -= Math.Sign(e.Delta) * 3;   // 向上滚看更早的
                e.Handled = true;
            };
            TrendPlot.MouseMove += (_, e) => Hover(TrendPlot, HitTrend(e), e);
            RankArea.MouseMove += (_, e) => Hover(RankPlot, HitRank(e), e);
            RankArea.MouseLeftButtonUp += (_, e) =>
            {
                int i = HitRank(e);
                if (i < 0) return;
                Hover(RankPlot, -1);
                if (_ranking[i].Item is { } item) ItemCommand?.Execute(item);
                else ToggleGroup(_ranking[i].Group!.Name);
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

        /// <summary>点击排行中的具体报警时执行的命令</summary>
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

        private void OnRankModeChanged(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded) return;
            RankScroll.ScrollToTop();
            Redraw();
        }

        private AlarmRankMode RankMode =>
            ByCategoryButton.IsChecked == true ? AlarmRankMode.Category
            : BySourceButton.IsChecked == true ? AlarmRankMode.Source
            : BySeverityButton.IsChecked == true ? AlarmRankMode.Severity
            : AlarmRankMode.Alarm;

        private void ToggleGroup(string name)
        {
            var key = (RankMode, name);
            if (!_expanded.Remove(key)) _expanded.Add(key);
            Redraw();
        }

        private int TrendPage => _trendUnit == "每天" && _trend.Count > TrendPageSize + 1 ? TrendPageSize : _trend.Count;

        private void OnTrendScrolled(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            Hover(TrendPlot, -1);
            ShowTrendPage();
        }

        /// <summary>按滚动条位置显示一屏，标题写出当前这一屏的日期</summary>
        private void ShowTrendPage()
        {
            if (_trendBars == null || _trend.Count == 0) return;
            int page = TrendPage;
            int first = (int)Math.Round(TrendScroll.Value);
            AlarmChartPainter.ShowTrendRange(TrendPlot.Plot, _trend, first, page, TrendPlot.ActualWidth);
            TrendTitle.Text = page == _trend.Count
                ? AlarmChartPainter.TrendTitle(_trendUnit)
                : $"{AlarmChartPainter.TrendTitle(_trendUnit)}  {_trend[first].FullLabel} ～ {_trend[first + page - 1].FullLabel}";
            TrendPlot.Refresh();
        }

        private void DrawTrend(AlarmChartSource source)
        {
            (_trendUnit, _trend) = AlarmChartData.BuildTrend(source);
            _trendBars = _painter.DrawTrend(TrendPlot.Plot, _trend, TrendPlot.DisplayScale);

            int page = TrendPage;
            TrendScroll.Visibility = page < _trend.Count ? Visibility.Visible : Visibility.Collapsed;
            TrendScroll.Maximum = _trend.Count - page;
            TrendScroll.ViewportSize = TrendScroll.LargeChange = page;
            TrendScroll.SmallChange = 1;
            if (!ReferenceEquals(_trendSource, source)) TrendScroll.Value = TrendScroll.Maximum;   // 新数据先看最近的
            _trendSource = source;
            ShowTrendPage();
        }

        private void Redraw()
        {
            if (!IsLoaded) return;
            Tip.IsOpen = false;
            _hoverIndex = -1;

            var source = Source;
            bool empty = source == null || source.Records.Count == 0;
            EmptyText.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            TrendArea.Visibility = RankScroll.Visibility = empty ? Visibility.Hidden : Visibility.Visible;
            SaveImageButton.IsEnabled = !empty;

            if (empty)
            {
                _trend = new();
                _ranking = new();
                RankNames.ItemsSource = null;
                TrendTitle.Text = AlarmChartPainter.TrendTitle(string.Empty);
                RankTitle.Text = "次数排行";
                return;
            }

            var mode = RankMode;
            if (mode != AlarmRankMode.Alarm)
            {
                var groups = AlarmChartData.BuildGroups(source!, mode);
                _ranking = AlarmChartData.BuildGroupRows(groups, name => _expanded.Contains((mode, name)));
                RankTitle.Text = mode switch
                {
                    AlarmRankMode.Category => $"次数排行（{groups.Count} 类）",
                    AlarmRankMode.Source => $"次数排行（{groups.Count} 个）",
                    _ => "次数（按等级）"
                };
            }
            else
            {
                _ranking = AlarmChartData.BuildAlarmRows(AlarmChartData.BuildRanking(source!));
                RankTitle.Text = $"次数排行（{_ranking.Count} 种）";
            }

            RankPlot.Height = AlarmChartPainter.RankHeight(_ranking.Count);
            RankNames.ItemsSource = _ranking;
            DrawTrend(source!);
            _rankBars = _painter.DrawRanking(RankPlot.Plot, _ranking, RankPlot.DisplayScale, drawNames: false);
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
            int i = (int)Math.Floor((e.GetPosition(RankArea).Y - AlarmChartPainter.RankTopPadding) / AlarmChartPainter.RankRowHeight);
            return i >= 0 && i < _ranking.Count ? i : -1;
        }

        private static Coordinates Locate(WpfPlot control, System.Windows.Point p)
            => control.Plot.GetCoordinates(new Pixel(p.X * control.DisplayScale, p.Y * control.DisplayScale));

        private void Hover(WpfPlot control, int index, MouseEventArgs? e = null)
        {
            bool trend = control == TrendPlot;
            var bars = trend ? _trendBars : _rankBars;
            if (bars == null) return;

            if (index != _hoverIndex)
            {
                _hoverIndex = index;
                // 其余柱子变淡，突出当前这一根
                for (int i = 0; i < bars.Length; i++)
                {
                    var color = trend ? _painter.GetColor("PrimaryBrush") : _painter.RankColor(_ranking[i]);
                    bars[i].FillColor = index < 0 || i == index ? color : color.WithAlpha(color.A / 255.0 * 0.45);
                }
                control.Refresh();
                if (!trend) RankArea.Cursor = index >= 0 ? Cursors.Hand : Cursors.Arrow;
            }
            Tip.IsOpen = index >= 0;
            if (index < 0 || e == null) return;

            TipText.Text = trend
                ? $"{_trend[index].FullLabel}\n{_trend[index].Count} 次"
                : DescribeRow(_ranking[index]);
            var p = e.GetPosition(control);
            Tip.PlacementTarget = control;
            Tip.HorizontalOffset = p.X + 12;
            Tip.VerticalOffset = p.Y + 12;
        }

        private string DescribeRow(AlarmRankRow row)
        {
            if (row.Item is { } item)
                return $"{item.Message}\n代码：{item.ErrorCode}\n来源：{item.Source}\n次数：{item.Count}\n点击查看明细";

            var group = row.Group!;
            return $"{group.Name}\n次数：{group.Count}（占 {(double)group.Count / Source!.Records.Count:P0}）\n" +
                   $"包含 {group.Items.Count} 种报警，点击{(row.IsExpanded ? "收起" : "展开")}";
        }
    }
}
