using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace PF.UI.Infrastructure.Controls
{
    /// <summary>
    /// 分批生成内容的骨架屏容器。
    /// <para>控件库的 SkeletonPanel 在骨架结束时一次性生成全部内容，表格、属性面板这类较重的内容会让骨架光带和淡入动画停顿。
    /// 这里在骨架播放期间把内容放在下面（透明），逐步放大高度，让只生成可见行的列表每帧只生成几行，全部就绪后再淡入。</para>
    /// <para>只适合放 DataGrid、PropertyGrid 这类自带滚动和行虚拟化的内容。</para>
    /// </summary>
    [ContentProperty(nameof(Body))]
    public class StagedSkeletonPanel : Grid
    {
        /// <summary>每批放大的高度，约三四行。再小总时间变长，再大动画又会停顿</summary>
        private const double StepHeight = 120;

        /// <summary>同一时刻只生成一个面板的内容，避免几个面板挤在同一帧（只在 UI 线程访问）</summary>
        private static Task _buildQueue = Task.CompletedTask;

        private readonly ContentPresenter _placeholder = new() { Content = string.Empty };
        private FrameworkElement? _body;
        private bool _entered;

        /// <summary>每次重新开始加载 / 生成时加一，用来作废还没走完的旧流程</summary>
        private int _version;

        /// <summary>构造</summary>
        public StagedSkeletonPanel()
        {
            Children.Add(_placeholder);
            Loaded += OnLoaded;
            Unloaded += (_, _) => _version++;
        }

        /// <summary>真实内容</summary>
        public FrameworkElement? Body
        {
            get => _body;
            set
            {
                if (_body != null) Children.Remove(_body);
                _body = value;
                if (_body == null) return;
                _body.Visibility = Visibility.Collapsed;
                Children.Insert(0, _body);
            }
        }

        /// <summary>骨架模板</summary>
        public DataTemplate? PlaceholderTemplate
        {
            get => _placeholder.ContentTemplate;
            set => _placeholder.ContentTemplate = value;
        }

        /// <summary>首次打开时，至少先显示骨架多少毫秒再开始生成内容（等切页动画播完）</summary>
        public int EntryDelay { get; set; } = 300;

        /// <summary>再次加载时，超过多少毫秒仍未完成才显示骨架，避免快速刷新时闪一下</summary>
        public int ShowDelay { get; set; } = 200;

        /// <summary>IsLoading 依赖属性</summary>
        public static readonly DependencyProperty IsLoadingProperty = DependencyProperty.Register(
            nameof(IsLoading), typeof(bool), typeof(StagedSkeletonPanel),
            new PropertyMetadata(false, (d, _) => ((StagedSkeletonPanel)d).OnIsLoadingChanged()));

        /// <summary>是否正在加载数据</summary>
        public bool IsLoading
        {
            get => (bool)GetValue(IsLoadingProperty);
            set => SetValue(IsLoadingProperty, value);
        }

        private bool IsPlaceholderVisible => _placeholder.Visibility == Visibility.Visible;

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (!_entered)
            {
                await Task.Delay(EntryDelay);
                _entered = true;
            }

            // 生成到一半被卸载又装回时，也从这里重新生成，不会一直停在骨架上
            if (!IsLoading && IsPlaceholderVisible) await RevealAsync();
        }

        private async void OnIsLoadingChanged()
        {
            if (!_entered) return; // 首次打开由 OnLoaded 统一处理

            if (!IsLoading)
            {
                if (IsPlaceholderVisible) await RevealAsync();
                return;
            }

            int version = ++_version;
            if (!IsPlaceholderVisible) await Task.Delay(ShowDelay);
            if (version != _version || !IsLoading) return;

            _placeholder.Visibility = Visibility.Visible;
            if (_body != null) _body.Visibility = Visibility.Collapsed;
        }

        private async Task RevealAsync()
        {
            int version = ++_version;
            var previous = _buildQueue;
            var done = new TaskCompletionSource();
            _buildQueue = done.Task;
            try
            {
                await previous;
                await BuildAsync(version);
            }
            finally
            {
                done.SetResult();
            }
        }

        private async Task BuildAsync(int version)
        {
            if (_body is not { } body || version != _version || !IsLoaded) return;

            body.BeginAnimation(OpacityProperty, null);
            body.Opacity = 0;
            body.IsHitTestVisible = false;
            body.VerticalAlignment = VerticalAlignment.Top;
            body.Height = 0;
            body.Visibility = Visibility.Visible;

            for (double height = StepHeight; height < ActualHeight; height += StepHeight)
            {
                body.Height = height;
                // 等这一批布局完并让出一帧，骨架动画才能继续播
                await NextFrameAsync();
                if (version != _version || !IsLoaded) break;
            }

            body.ClearValue(HeightProperty);
            body.ClearValue(VerticalAlignmentProperty);
            await NextFrameAsync();

            body.ClearValue(IsHitTestVisibleProperty);
            body.ClearValue(OpacityProperty);
            if (version != _version) return; // 期间又开始加载：骨架继续显示，等下一次生成

            _placeholder.Visibility = Visibility.Collapsed;
            body.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(200))
            {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                FillBehavior = FillBehavior.Stop
            });
        }

        private async Task NextFrameAsync() => await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
    }
}
