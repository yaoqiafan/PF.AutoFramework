using System.Text.Json;
using System.Text.Json.Serialization;

namespace PF.Vision.VisionMaster.Internal;

/// <summary>与 worker（Newtonsoft.Json）互通的 System.Text.Json 设置。</summary>
internal static class WorkerJson
{
    /// <summary>
    /// 属性名原样（PascalCase）、读时不区分大小写；浮点数 NaN / Infinity 按字符串读写（worker 端设置了 FloatFormatHandling.String）。
    /// </summary>
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Deserialize<T>(string? json)
        => string.IsNullOrEmpty(json) ? default : JsonSerializer.Deserialize<T>(json, Options);
}

/// <summary>worker 不可用（未启动、已退出、管道断开）。</summary>
internal sealed class WorkerUnavailableException : IOException
{
    public WorkerUnavailableException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>等待 worker 应答超时。超时后 worker 已被结束（应答可能永远不来，继续用会读到错位的应答）。</summary>
internal sealed class WorkerTimeoutException : TimeoutException
{
    public WorkerTimeoutException(string command, TimeSpan timeout)
        : base($"等待 VisionMaster worker 应答超时（{timeout.TotalMilliseconds:0}ms），命令：{command}")
    {
        Command = command;
    }

    public string Command { get; }
}

/// <summary>worker 与主程序协议版本不一致。</summary>
internal sealed class WorkerProtocolMismatchException : InvalidOperationException
{
    public WorkerProtocolMismatchException(string message) : base(message) { }
}

/// <summary>worker 断开的原因。</summary>
internal sealed class WorkerDisconnectedEventArgs : EventArgs
{
    public WorkerDisconnectedEventArgs(string reason, bool expected, bool processAlive)
    {
        Reason = reason;
        Expected = expected;
        ProcessAlive = processAlive;
    }

    /// <summary>原因说明。</summary>
    public string Reason { get; }

    /// <summary>是否由主程序主动结束（关闭、重启、超时后结束）；false 表示意外退出。</summary>
    public bool Expected { get; }

    /// <summary>断开时 worker 进程是否还在（管道断了但进程没退出）。</summary>
    public bool ProcessAlive { get; }
}
