using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Threading;

namespace PF.Application.Base.Services
{
    /// <summary>
    /// 空闲超时监控：鼠标/键盘无操作超过阈值后触发 IdleTimeout 事件
    /// </summary>
    public sealed class IdleMonitorService : IDisposable
    {
        private readonly DispatcherTimer _timer;
        private bool _disposed;
        private CursorPoint _lastCursor;

        /// <summary>最短超时。再短的话登录后来不及操作就被降权，连改回来的机会都没有</summary>
        private static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(10);

        /// <summary>DispatcherTimer 允许的最长间隔（约 24.8 天），超过会抛异常</summary>
        private static readonly TimeSpan MaxTimeout = TimeSpan.FromMilliseconds(int.MaxValue);

        /// <summary>无操作超时事件，由 UI 线程触发。</summary>
        public event EventHandler? IdleTimeout;

        /// <summary>构造并配置空闲超时时长。</summary>
        public IdleMonitorService(TimeSpan timeout) : this(timeout.TotalSeconds) { }

        /// <summary>构造并配置空闲超时时长（秒）。小于 10 按 10 秒处理。</summary>
        public IdleMonitorService(double timeoutSeconds)
        {
            _timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle)
            {
                Interval = Normalize(timeoutSeconds)
            };
            _timer.Tick += OnTimerTick;
        }

        /// <summary>修改超时时长（秒），正在计时的重新开始计时。</summary>
        public void SetTimeout(double seconds)
        {
            if (_disposed) return;
            var timeout = Normalize(seconds);
            if (timeout != _timer.Interval) _timer.Interval = timeout;
        }

        /// <summary>把配置值限制在可用范围：负数、超大值直接给计时器会抛异常，主窗口就打不开了</summary>
        private static TimeSpan Normalize(double seconds)
        {
            if (!(seconds > MinTimeout.TotalSeconds)) return MinTimeout;
            return seconds >= MaxTimeout.TotalSeconds ? MaxTimeout : TimeSpan.FromSeconds(seconds);
        }

        private bool _running;

        /// <summary>
        /// 启动监控：注册全局输入事件并开始计时。已在运行时只重新计时。
        /// <para>必须幂等：用户从工程师直接切到管理员等连续登录会重复调用 Start。此前每次都追加一份输入订阅，
        /// Stop 只摘掉一份，降回操作员后残留的订阅一有输入就把计时器重新拉起，
        /// 于是操作员停手 NoUseTime 秒后当前页面被自动关掉，且每次都记一条"无操作超时"。</para>
        /// </summary>
        public void Start()
        {
            if (_disposed) return;
            if (!_running)
            {
                GetCursorPos(out _lastCursor);
                InputManager.Current.PreProcessInput += OnInputActivity;
                _running = true;
            }
            _timer.Stop();
            _timer.Start();
        }

        /// <summary>停止监控：取消计时并移除全局输入事件订阅。</summary>
        public void Stop()
        {
            _timer.Stop();
            if (!_running) return;
            InputManager.Current.PreProcessInput -= OnInputActivity;
            _running = false;
        }

        private void OnInputActivity(object sender, PreProcessInputEventArgs e)
        {
            var input = e.StagingItem.Input;
            if (!IsUserActivity(input)) return;
            _timer.Stop();
            _timer.Start();
        }

        /// <summary>
        /// 是否为人的操作。界面刷新时 WPF 会在鼠标没动的情况下补发移动事件，程序切换焦点也会产生键盘类事件，
        /// 都不能算操作，否则停在实时刷新的页面上可能一直不降权。
        /// </summary>
        private bool IsUserActivity(InputEventArgs input)
        {
            switch (input)
            {
                case MouseButtonEventArgs or MouseWheelEventArgs or KeyEventArgs or TextCompositionEventArgs or StylusEventArgs or TouchEventArgs:
                    return true;
                case MouseEventArgs:
                    if (!GetCursorPos(out var cursor)) return true;
                    if (cursor.Equals(_lastCursor)) return false;
                    _lastCursor = cursor;
                    return true;
                default:
                    return false;
            }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetCursorPos(out CursorPoint point);

        [StructLayout(LayoutKind.Sequential)]
        private record struct CursorPoint(int X, int Y);

        private void OnTimerTick(object? sender, EventArgs e)
        {
            _timer.Stop();
            IdleTimeout?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>释放定时器资源并停止监控。</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Stop();
            _timer.Tick -= OnTimerTick;
        }
    }
}
