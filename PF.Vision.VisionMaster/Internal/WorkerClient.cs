using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using PF.Core.Constants;
using PF.Core.Interfaces.Logging;
using PF.Vision.VisionMaster.Protocol;
using PF.Vision.VisionMaster.Settings;

namespace PF.Vision.VisionMaster.Internal;

/// <summary>
/// 一个 worker 进程的连接（启动一次 = 一个 WorkerClient；重启时整个换新）。
/// <para>与 WinForms 版 VisionMasterEngine 的区别（设计稿 §8）：</para>
/// <list type="bullet">
///   <item>独立的读循环按 Id 分发应答、转发事件；请求用 <see cref="SemaphoreSlim"/> 异步排队，不占线程池线程。</item>
///   <item>超时只有一个裁判（<see cref="WatchAsync"/>）：超时就结束 worker——应答可能永远不来，留着它下一条请求会读到错位的应答。</item>
///   <item>调用方取消只是不再等应答；这条请求在 worker 里仍会执行完，读完应答（或超时结束 worker）之前新请求排队。</item>
///   <item>本类不做任何自动重试与重启，由 <see cref="VisionMasterInstance"/> 决定。</item>
/// </list>
/// </summary>
internal sealed class WorkerClient : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    private readonly VisionMasterInstanceSettings _settings;
    private readonly ILogService? _log;
    private readonly string _tag;
    private readonly string _pipeName;
    private readonly string _frameChannelName;

    private Process? _process;
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private SharedFrameWriter? _frames;

    private readonly SemaphoreSlim _sendGate = new(1, 1);
    private readonly object _pendingLock = new();
    private int _pendingId;
    private TaskCompletionSource<WorkerMessage>? _pending;
    private int _nextId;

    private int _disconnected;
    private volatile bool _expectedExit;

    public WorkerClient(VisionMasterInstanceSettings settings, ILogService? log, string tag)
    {
        _settings = settings;
        _log = log;
        _tag = tag;
        // 每次启动用新名字：旧 worker 还没完全退出时，同名管道 / 共享内存会冲突
        string id = $"{Environment.ProcessId}.{Guid.NewGuid():N}";
        _pipeName = WorkerProtocol.NamePrefix + id;
        _frameChannelName = _pipeName + ".Frames";
    }

    /// <summary>worker 主动推送的事件（读循环线程上触发）。</summary>
    public event EventHandler<WorkerMessage>? EventReceived;

    /// <summary>断开（只触发一次）。</summary>
    public event EventHandler<WorkerDisconnectedEventArgs>? Disconnected;

    /// <summary>某条请求等应答超时（随后 worker 会被结束）。参数为命令名。</summary>
    public event EventHandler<string>? RequestTimedOut;

    /// <summary>Ping 结果（启动成功后有值）。</summary>
    public PingResult? Ping { get; private set; }

    /// <summary>worker 进程在、管道连着、未判定断开。</summary>
    public bool IsAlive => Volatile.Read(ref _disconnected) == 0 && IsProcessAlive && _pipe is { IsConnected: true };

    /// <summary>worker 进程是否还在。</summary>
    public bool IsProcessAlive
    {
        get
        {
            try { return _process is { HasExited: false }; }
            catch { return false; }
        }
    }

    /// <summary>worker 进程号（未启动为 null）。</summary>
    public int? ProcessId
    {
        get
        {
            try { return _process?.Id; }
            catch { return null; }
        }
    }

    // ── 启动 ────────────────────────────────────────────────────────────────

    /// <summary>启动 worker 进程、连接管道、Ping 并校验协议版本。失败时已结束进程，异常原样抛出。</summary>
    public async Task StartAsync(CancellationToken token)
    {
        try
        {
            await StartCoreAsync(token).ConfigureAwait(false);
        }
        catch
        {
            Kill("启动失败", expected: true);
            throw;
        }
    }

    private async Task StartCoreAsync(CancellationToken token)
    {
        string exePath = ResolveWorkerExePath();

        // 帧通道必须先于 worker 收到第一条 Run 建好（worker 按名 OpenExisting）
        if (_settings.UseFrameChannel)
            _frames = new SharedFrameWriter(_frameChannelName, Math.Max(1, _settings.FrameSlotCount), Math.Max(1, _settings.FrameSlotBytes));

        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            Arguments = $"--pipe {_pipeName} --parent-pid {Environment.ProcessId}",
            WorkingDirectory = Path.GetDirectoryName(exePath)!,
            UseShellExecute = false,
            CreateNoWindow = !_settings.ShowWorkerWindow,
        };
        _process = Process.Start(psi) ?? throw new WorkerUnavailableException("启动 worker 进程失败：" + exePath);
        _process.EnableRaisingEvents = true;
        _process.Exited += (_, _) => OnDisconnected(DescribeExit("worker 进程已退出"));
        _log?.Info($"[{_tag}] worker 已启动，进程号 {_process.Id}：{exePath}", LogCategories.Vision);

        _pipe = new NamedPipeClientStream(".", _pipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
        using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            connectCts.CancelAfter(Math.Max(1000, _settings.ConnectTimeoutMs));
            var connectTask = _pipe.ConnectAsync(connectCts.Token);
            var exitTask = _process.WaitForExitAsync(connectCts.Token);
            var first = await Task.WhenAny(connectTask, exitTask).ConfigureAwait(false);
            if (first == exitTask && !connectTask.IsCompletedSuccessfully)
            {
                token.ThrowIfCancellationRequested();
                if (_process.HasExited)
                    throw new WorkerUnavailableException(_process.ExitCode == WorkerProtocol.ExitCodeSdkMissing
                        ? "worker 无法加载 VisionMaster SDK：本机未安装 VisionMaster 运行时，或版本 / 位数与 worker 编译所用不一致" +
                          "（详见 D:\\PF_Logs\\Vision\\VisionMasterWorker\\ 下的 worker 日志）"
                        : DescribeExit("worker 启动后立即退出") +
                          "。请确认本机已安装 VisionMaster 运行时，并查看 D:\\PF_Logs\\Vision\\VisionMasterWorker\\ 下的 worker 日志");
                throw new TimeoutException($"连接 VisionMaster worker 超时（{_settings.ConnectTimeoutMs}ms）");
            }
            try
            {
                await connectTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                throw new TimeoutException($"连接 VisionMaster worker 超时（{_settings.ConnectTimeoutMs}ms）");
            }
        }

        _reader = new StreamReader(_pipe, Utf8NoBom, detectEncodingFromByteOrderMarks: false);
        _writer = new StreamWriter(_pipe, Utf8NoBom) { AutoFlush = false };
        _ = Task.Run(ReadLoopAsync);

        var pingResponse = await SendAsync(WorkerCommands.Ping, null, TimeSpan.FromMilliseconds(Math.Max(1000, _settings.RequestTimeoutMs)), token)
            .ConfigureAwait(false);
        if (!pingResponse.Ok)
            throw new WorkerUnavailableException($"worker Ping 失败[{pingResponse.ErrorCode}]：{pingResponse.ErrorMessage}");

        var ping = WorkerJson.Deserialize<PingResult>(pingResponse.PayloadJson) ?? new PingResult();
        if (ping.ProtocolVersion != WorkerProtocol.Version || pingResponse.ProtocolVersion != WorkerProtocol.Version)
            throw new WorkerProtocolMismatchException(
                $"worker 协议版本 {ping.ProtocolVersion} 与主程序 {WorkerProtocol.Version} 不一致（worker {ping.WorkerVersion}，{exePath}），请重新部署程序");
        Ping = ping;
        _log?.Info($"[{_tag}] worker 已连接：协议 {ping.ProtocolVersion}，worker {ping.WorkerVersion}，VisionMaster SDK {ping.SdkVersion}", LogCategories.Vision);
    }

    private string ResolveWorkerExePath()
    {
        if (!string.IsNullOrWhiteSpace(_settings.WorkerExePath))
        {
            if (!File.Exists(_settings.WorkerExePath))
                throw new FileNotFoundException("配置的 VisionMaster worker 路径不存在：" + _settings.WorkerExePath);
            return _settings.WorkerExePath;
        }

        string baseDir = AppContext.BaseDirectory;
        string[] candidates =
        {
            Path.Combine(baseDir, WorkerProtocol.WorkerSubDirectory, WorkerProtocol.WorkerExeName),
            Path.Combine(baseDir, WorkerProtocol.WorkerExeName),
        };
        foreach (var c in candidates)
            if (File.Exists(c)) return c;

        throw new FileNotFoundException(
            $"找不到 VisionMaster worker（{WorkerProtocol.WorkerExeName}）。它随 PF.Vision.VisionMaster 包编译时复制到输出目录的 " +
            $"{WorkerProtocol.WorkerSubDirectory}\\ 下，发布 / 安装包须带上该目录。已查找：" + string.Join("；", candidates));
    }

    private string DescribeExit(string prefix)
    {
        try
        {
            if (_process is { HasExited: true })
                return $"{prefix}（退出码 {_process.ExitCode}）";
        }
        catch { /* 进程对象已释放 */ }
        return prefix;
    }

    // ── 收发 ────────────────────────────────────────────────────────────────

    /// <summary>发一条命令并等应答。</summary>
    public Task<WorkerMessage> SendAsync(string command, object? payload, TimeSpan timeout, CancellationToken token)
        => SendCoreAsync(command, () => payload == null ? null : WorkerJson.Serialize(payload), timeout, token);

    /// <summary>发执行请求：图像在拿到发送权之后才写进共享内存槽（保证在途帧不超过 1 个，槽位不被覆盖）。</summary>
    public Task<WorkerMessage> SendRunAsync(RunPayload payload, TimeSpan timeout, CancellationToken token)
        => SendCoreAsync(WorkerCommands.Run, () => WorkerJson.Serialize(ApplyFrameChannel(payload)), timeout, token);

    private async Task<WorkerMessage> SendCoreAsync(string command, Func<string?> payloadFactory, TimeSpan timeout, CancellationToken token)
    {
        await _sendGate.WaitAsync(token).ConfigureAwait(false);
        bool handedOff = false;
        try
        {
            if (Volatile.Read(ref _disconnected) != 0 || _writer == null)
                throw new WorkerUnavailableException("VisionMaster worker 未连接");

            int id = Interlocked.Increment(ref _nextId);
            var tcs = new TaskCompletionSource<WorkerMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
            lock (_pendingLock)
            {
                _pendingId = id;
                _pending = tcs;
            }

            string line = WorkerJson.Serialize(new WorkerRequest { Id = id, Command = command, PayloadJson = payloadFactory() });
            try
            {
                await _writer.WriteLineAsync(line).ConfigureAwait(false);
                await _writer.FlushAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                OnDisconnected($"写入管道失败：{ex.Message}");
                throw new WorkerUnavailableException("写入 VisionMaster worker 管道失败：" + ex.Message, ex);
            }

            handedOff = true;
            _ = WatchAsync(id, tcs, command, timeout);
            // 这里不设超时：超时只由 WatchAsync 判定（同一个裁判，避免"调用方超时了但应答其实到了"两边说法不一）
            return await tcs.Task.WaitAsync(token).ConfigureAwait(false);
        }
        finally
        {
            if (!handedOff)
            {
                ClearPending(null);
                _sendGate.Release();
            }
        }
    }

    /// <summary>等应答或超时；超时就结束 worker。无论哪种结局都由这里释放发送权。</summary>
    private async Task WatchAsync(int id, TaskCompletionSource<WorkerMessage> tcs, string command, TimeSpan timeout)
    {
        try
        {
            var finished = await Task.WhenAny(tcs.Task, Task.Delay(timeout)).ConfigureAwait(false);
            if (finished != tcs.Task)
            {
                // 先在锁内认领这条请求（之后迟到的应答找不到它，只记日志丢弃），
                // 再报警、排重启、结束 worker，最后才让调用方拿到超时——调用方一拿到 Timeout，报警必须已经在了
                bool claimed;
                lock (_pendingLock)
                {
                    claimed = ReferenceEquals(_pending, tcs) && !tcs.Task.IsCompleted;
                    if (claimed)
                    {
                        _pending = null;
                        _pendingId = 0;
                    }
                }
                if (claimed)
                {
                    _log?.Error($"[{_tag}] 命令 {command} 等待应答超时（{timeout.TotalMilliseconds:0}ms），结束 worker", LogCategories.Vision);
                    try { RequestTimedOut?.Invoke(this, command); }
                    catch (Exception ex) { _log?.Error($"[{_tag}] RequestTimedOut 订阅者异常：{ex.Message}", LogCategories.Vision); }
                    Kill($"命令 {command} 超时", expected: true);
                    tcs.TrySetException(new WorkerTimeoutException(command, timeout));
                }
            }
        }
        finally
        {
            ClearPending(id);
            _sendGate.Release();
        }
    }

    private void ClearPending(int? id)
    {
        lock (_pendingLock)
        {
            if (id == null || _pendingId == id)
            {
                _pending = null;
                _pendingId = 0;
            }
        }
    }

    private RunPayload ApplyFrameChannel(RunPayload payload)
    {
        var img = payload.Image;
        payload.FrameChannelName = null;
        payload.FrameSlotIndex = -1;
        var frames = _frames; // 快照：与 Kill 竞态时 _frames 可能被置空
        if (img?.Pixels is not { Length: > 0 } pixels || frames == null) return payload;

        try
        {
            if (frames.TryWriteFrame(pixels, out int slot))
            {
                payload.FrameChannelName = _frameChannelName;
                payload.FrameSlotIndex = slot;
                payload.Image = new WireImage { Width = img.Width, Height = img.Height, Format = img.Format, Pixels = null };
            }
            else
            {
                _log?.Warn($"[{_tag}] 图像 {pixels.Length} 字节超过共享内存槽容量 {_settings.FrameSlotBytes}，本次走管道内联传输（慢），" +
                           "请调大 FrameSlotBytes", LogCategories.Vision);
            }
        }
        catch (ObjectDisposedException)
        {
            // 与结束 worker 竞态：通道刚被释放，走内联（反正这条请求也会失败）
        }
        return payload;
    }

    private async Task ReadLoopAsync()
    {
        string reason = "管道已关闭";
        try
        {
            var reader = _reader!;
            while (true)
            {
                string? line = await reader.ReadLineAsync().ConfigureAwait(false);
                if (line == null) break;
                if (line.Length == 0) continue;
                Dispatch(line);
            }
        }
        catch (Exception ex)
        {
            reason = "读取管道失败：" + ex.Message;
        }
        OnDisconnected(DescribeExit(reason));
    }

    private void Dispatch(string line)
    {
        WorkerMessage? msg;
        try
        {
            msg = WorkerJson.Deserialize<WorkerMessage>(line);
        }
        catch (Exception ex)
        {
            _log?.Error($"[{_tag}] 无法解析 worker 消息：{ex.Message}", LogCategories.Vision);
            return;
        }
        if (msg == null) return;

        if (string.Equals(msg.Kind, WorkerMessageKinds.Event, StringComparison.Ordinal))
        {
            try { EventReceived?.Invoke(this, msg); }
            catch (Exception ex) { _log?.Error($"[{_tag}] worker 事件处理异常（{msg.Command}）：{ex.Message}", LogCategories.Vision); }
            return;
        }

        bool delivered;
        lock (_pendingLock)
        {
            // 在锁内完成（续体异步执行，不会在锁内跑调用方代码），与超时认领互斥
            delivered = _pending != null && _pendingId == msg.Id && _pending.TrySetResult(msg);
        }
        if (!delivered)
            _log?.Warn($"[{_tag}] 丢弃迟到的 worker 应答（Id={msg.Id}）", LogCategories.Vision);
    }

    private void OnDisconnected(string reason)
    {
        if (Interlocked.Exchange(ref _disconnected, 1) == 1) return;

        bool expected = _expectedExit;
        bool alive = IsProcessAlive;
        if (expected) _log?.Info($"[{_tag}] worker 已断开：{reason}", LogCategories.Vision);
        else if (Ping == null) _log?.Warn($"[{_tag}] worker 启动过程中退出：{reason}", LogCategories.Vision); // 启动失败由调用方报警
        else _log?.Error($"[{_tag}] worker 意外断开：{reason}（进程{(alive ? "仍在" : "已退出")}）", LogCategories.Vision);

        // 先通知（实例据此报警、排重启），再让在途请求失败——调用方拿到失败结果时报警必须已经在了
        try { Disconnected?.Invoke(this, new WorkerDisconnectedEventArgs(reason, expected, alive)); }
        catch (Exception ex) { _log?.Error($"[{_tag}] Disconnected 订阅者异常：{ex.Message}", LogCategories.Vision); }

        TaskCompletionSource<WorkerMessage>? tcs;
        lock (_pendingLock) tcs = _pending;
        tcs?.TrySetException(new WorkerUnavailableException("VisionMaster worker 已断开：" + reason));
    }

    // ── 结束 ────────────────────────────────────────────────────────────────

    /// <summary>
    /// 按规矩关闭：发 Shutdown 让 worker 先释放 VmSolution（直接结束进程会弄坏 VisionMasterServer 的状态，报 0xE0000700），
    /// 在 <paramref name="wait"/> 内没退出再强制结束。
    /// </summary>
    public async Task ShutdownAsync(TimeSpan wait)
    {
        _expectedExit = true;
        if (IsAlive)
        {
            try
            {
                using var cts = new CancellationTokenSource(wait);
                await SendAsync(WorkerCommands.Shutdown, null, wait, cts.Token).ConfigureAwait(false);
                if (_process != null)
                    await _process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log?.Warn($"[{_tag}] worker 未在 {wait.TotalSeconds:0} 秒内正常退出，强制结束：{ex.Message}", LogCategories.Vision);
            }
        }
        Kill("关闭", expected: true);
    }

    /// <summary>结束 worker 进程并释放连接。<paramref name="expected"/> = 主程序主动结束（不按意外退出报警）。</summary>
    public void Kill(string reason, bool expected)
    {
        if (expected) _expectedExit = true;
        try
        {
            if (_process is { HasExited: false })
                _process.Kill(entireProcessTree: true);
        }
        catch { /* 已退出 */ }

        OnDisconnected(reason);

        try { _writer?.Dispose(); } catch { }
        try { _reader?.Dispose(); } catch { }
        try { _pipe?.Dispose(); } catch { }
        try { _frames?.Dispose(); } catch { }
        _frames = null;
    }

    public void Dispose()
    {
        Kill("释放", expected: true);
        try { _process?.Dispose(); } catch { }
    }
}
