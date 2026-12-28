using PF.Core.Constants;
using PF.Core.Interfaces.Logging;
using PF.Core.Interfaces.Routines;
using PF.Core.Interfaces.Station;
using System.Diagnostics;

namespace PF.Services.Routines;

/// <summary>
/// 例程执行器（见 <see cref="IRoutineRunner"/>）：同一时刻只运行一个例程；执行前向主控申请占用，
/// 失败 / 取消 / 被中止时调例程的 <see cref="IMachineRoutine.OnAbortAsync"/>，结束后无论结果都释放占用。
/// </summary>
public sealed class RoutineRunner : IRoutineRunner
{
    /// <summary>例程停轴（OnAbortAsync）的最长等待时间，超时只记日志。</summary>
    private static readonly TimeSpan AbortTimeout = TimeSpan.FromSeconds(30);

    private readonly IMasterController _master;
    private readonly ILogService? _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _runCts;
    private string? _abortReason;
    private string? _current;

    /// <summary>构造执行器。</summary>
    public RoutineRunner(IMasterController master, ILogService? logger = null)
    {
        _master = master ?? throw new ArgumentNullException(nameof(master));
        _logger = logger;
    }

    /// <inheritdoc/>
    public bool IsRunning => Volatile.Read(ref _current) != null;

    /// <inheritdoc/>
    public string? CurrentRoutine => Volatile.Read(ref _current);

    /// <inheritdoc/>
    public event EventHandler<string?>? CurrentRoutineChanged;

    /// <summary>执行记录最多保留条数。</summary>
    private const int MaxRecentResults = 50;

    private readonly LinkedList<RoutineRunResult> _recent = new();
    private readonly object _recentLock = new();
    private RoutineProgress? _currentProgress;
    private DateTime? _currentStartedAt;
    private bool _currentRequiresDoorLock;

    /// <inheritdoc/>
    public RoutineProgress? CurrentProgress => Volatile.Read(ref _currentProgress);

    /// <inheritdoc/>
    public DateTime? CurrentStartedAt { get { lock (_recentLock) return _currentStartedAt; } }

    /// <inheritdoc/>
    public bool CurrentRequiresDoorLock => Volatile.Read(ref _currentRequiresDoorLock);

    /// <inheritdoc/>
    public event EventHandler<RoutineProgress>? ProgressChanged;

    /// <inheritdoc/>
    public IReadOnlyList<RoutineRunResult> RecentResults { get { lock (_recentLock) return [.. _recent]; } }

    /// <inheritdoc/>
    public event EventHandler<RoutineRunResult>? RunCompleted;

    /// <inheritdoc/>
    public async Task<RoutineRunResult> RunAsync(IMachineRoutine routine, IProgress<RoutineProgress>? progress = null, CancellationToken token = default)
    {
        ArgumentNullException.ThrowIfNull(routine);
        var startedAt = DateTime.Now;
        var r = await RunCoreAsync(routine, progress, token).ConfigureAwait(false);
        var result = new RoutineRunResult
        {
            RoutineName = r.RoutineName, Outcome = r.Outcome, ErrorCode = r.ErrorCode, Message = r.Message,
            Elapsed = r.Elapsed, StartedAt = startedAt,
        };
        lock (_recentLock)
        {
            _recent.AddFirst(result);
            while (_recent.Count > MaxRecentResults) _recent.RemoveLast();
        }
        var handler = RunCompleted;
        if (handler != null)
        {
            try { handler(this, result); }
            catch (Exception ex) { _logger?.Error($"[例程] RunCompleted 订阅者异常：{ex.Message}", LogCategories.Process); }
        }
        return result;
    }

    private async Task<RoutineRunResult> RunCoreAsync(IMachineRoutine routine, IProgress<RoutineProgress>? progress, CancellationToken token)
    {
        var name = string.IsNullOrWhiteSpace(routine.Name) ? routine.GetType().Name : routine.Name;

        if (!await _gate.WaitAsync(0).ConfigureAwait(false))
            return Refused(name, null, $"例程「{CurrentRoutine}」正在运行");

        var sw = Stopwatch.StartNew();
        IMasterOccupancy? occupancy = null;
        CancellationTokenSource? linked = null;
        try
        {
            if (token.IsCancellationRequested)
                return Result(name, RoutineOutcome.Canceled, null, "启动前已取消", TimeSpan.Zero);

            try
            {
                var acquire = await _master.TryAcquireOccupancyAsync(name, routine.RequiresDoorLock, token).ConfigureAwait(false);
                if (!acquire.IsSuccess)
                    return Refused(name, acquire.ErrorCode, acquire.ErrorMessage);
                occupancy = acquire.Data;
            }
            catch (OperationCanceledException)
            {
                return Result(name, RoutineOutcome.Canceled, null, "申请主控占用时取消", TimeSpan.Zero);
            }

            linked = CancellationTokenSource.CreateLinkedTokenSource(token, occupancy.AbortToken);
            Volatile.Write(ref _abortReason, null);
            Volatile.Write(ref _runCts, linked);
            Volatile.Write(ref _currentProgress, null);
            Volatile.Write(ref _currentRequiresDoorLock, routine.RequiresDoorLock);
            lock (_recentLock) _currentStartedAt = DateTime.Now;
            SetCurrent(name);
            Log($"例程「{name}」开始（安全门{(occupancy.HoldsDoorLock ? "已上锁" : "不上锁")}）");

            var context = new RoutineContext(name, progress, _logger, OnProgress);
            RoutineRunResult result;
            try
            {
                var r = await routine.ExecuteAsync(context, linked.Token).ConfigureAwait(false);
                if (r == null)
                    result = Result(name, RoutineOutcome.Failed, null, "例程返回了 null", sw.Elapsed);
                else if (r.IsSuccess)
                    result = Result(name, RoutineOutcome.Succeeded, null, null, sw.Elapsed);
                else
                    result = Result(name, RoutineOutcome.Failed, r.ErrorCode, r.ErrorMessage, sw.Elapsed);
            }
            catch (OperationCanceledException) when (linked.IsCancellationRequested)
            {
                var reason = occupancy.AbortReason ?? Volatile.Read(ref _abortReason);
                result = reason != null
                    ? Result(name, RoutineOutcome.Aborted, null, reason, sw.Elapsed)
                    : Result(name, RoutineOutcome.Canceled, null, "调用方取消", sw.Elapsed);
            }
            catch (Exception ex)
            {
                _logger?.Error($"[例程] 「{name}」异常：{ex}", LogCategories.Process);
                result = Result(name, RoutineOutcome.Failed, null, ex.Message, sw.Elapsed);
            }

            if (!result.IsSuccess)
                await RunAbortAsync(routine, name).ConfigureAwait(false);

            var line = $"例程「{name}」结束：{result.Outcome}，耗时 {result.Elapsed.TotalSeconds:0.0} s" +
                       (string.IsNullOrEmpty(result.Message) ? string.Empty : $"，{result.Message}");
            if (result.Outcome is RoutineOutcome.Succeeded or RoutineOutcome.Canceled) Log(line);
            else _logger?.Warn("[例程] " + line, LogCategories.Process);
            return result;
        }
        finally
        {
            Volatile.Write(ref _runCts, null);
            try { occupancy?.Dispose(); }
            catch (Exception ex) { _logger?.Error($"[例程] 「{name}」释放主控占用异常：{ex.Message}", LogCategories.Process); }
            linked?.Dispose();
            if (occupancy != null)
            {
                Volatile.Write(ref _currentProgress, null);
                Volatile.Write(ref _currentRequiresDoorLock, false);
                lock (_recentLock) _currentStartedAt = null;
                SetCurrent(null);
            }
            _gate.Release();
        }
    }

    /// <inheritdoc/>
    public void AbortCurrent(string reason)
    {
        var cts = Volatile.Read(ref _runCts);
        if (cts == null) return;
        if (Interlocked.CompareExchange(ref _abortReason, string.IsNullOrWhiteSpace(reason) ? "人工中止" : reason, null) == null)
            _logger?.Warn($"[例程] 中止「{CurrentRoutine}」：{_abortReason}", LogCategories.Process);
        try { cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    private async Task RunAbortAsync(IMachineRoutine routine, string name)
    {
        try
        {
            await routine.OnAbortAsync().WaitAsync(AbortTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _logger?.Error($"[例程] 「{name}」OnAbortAsync 超过 {AbortTimeout.TotalSeconds:0} s 未返回（停轴可能未完成），继续释放占用", LogCategories.Process);
        }
        catch (Exception ex)
        {
            _logger?.Error($"[例程] 「{name}」OnAbortAsync 异常：{ex.Message}", LogCategories.Process);
        }
    }

    private RoutineRunResult Refused(string name, string? code, string? message)
    {
        _logger?.Warn($"[例程] 「{name}」未启动：{message}", LogCategories.Process);
        return Result(name, RoutineOutcome.Refused, code, message, TimeSpan.Zero);
    }

    private static RoutineRunResult Result(string name, RoutineOutcome outcome, string? code, string? message, TimeSpan elapsed)
        => new() { RoutineName = name, Outcome = outcome, ErrorCode = code, Message = message, Elapsed = elapsed };

    private void SetCurrent(string? name)
    {
        Volatile.Write(ref _current, name);
        var handler = CurrentRoutineChanged;
        if (handler == null) return;
        try { handler(this, name); }
        catch (Exception ex) { _logger?.Error($"[例程] CurrentRoutineChanged 订阅者异常：{ex.Message}", LogCategories.Process); }
    }

    private void Log(string text) => _logger?.Info("[例程] " + text, LogCategories.Process);

    private void OnProgress(RoutineProgress p)
    {
        Volatile.Write(ref _currentProgress, p);
        var handler = ProgressChanged;
        if (handler == null) return;
        try { handler(this, p); }
        catch (Exception ex) { _logger?.Warn($"[例程] ProgressChanged 订阅者异常：{ex.Message}", LogCategories.Process); }
    }

    private sealed class RoutineContext : IRoutineContext
    {
        private readonly IProgress<RoutineProgress>? _progress;
        private readonly ILogService? _logger;
        private readonly Action<RoutineProgress> _broadcast;
        private string? _status;
        private int _current, _total;

        public RoutineContext(string name, IProgress<RoutineProgress>? progress, ILogService? logger, Action<RoutineProgress> broadcast)
        {
            RoutineName = name;
            _progress = progress;
            _logger = logger;
            _broadcast = broadcast;
        }

        public string RoutineName { get; }

        public void ReportStatus(string text)
        {
            _status = text;
            _logger?.Info($"[例程] 「{RoutineName}」{text}", LogCategories.Process);
            Report();
        }

        public void ReportProgress(int current, int total)
        {
            _current = current;
            _total = total;
            Report();
        }

        private void Report()
        {
            var p = new RoutineProgress(RoutineName, _status, _current, _total);
            _broadcast(p);
            try { _progress?.Report(p); }
            catch (Exception ex) { _logger?.Warn($"[例程] 进度回调异常：{ex.Message}", LogCategories.Process); }
        }
    }
}
