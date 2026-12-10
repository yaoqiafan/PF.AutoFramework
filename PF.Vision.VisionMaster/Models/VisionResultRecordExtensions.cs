using PF.Core.Interfaces.Vision;

namespace PF.Vision.VisionMaster.Models;

/// <summary>
/// 把 <see cref="IVisionResult.ControlOutputs"/> 里"按目标序号对齐的平行数组"组装成"一个目标一条记录"。
/// <para>VisionMaster 同一模块的各输出按目标序号对齐：识别到 N 个条码时 CodeStr / CodeType / Rect… 都是长度 N 的数组。
/// 手工按下标对很容易错位，用 <see cref="VisionResultRecordExtensions.ToRecords"/> 一次组装，长度不一致直接报错。</para>
/// <code>
/// foreach (var c in result.ToRecords("条码识别1.CodeStr", "条码识别1.Rect"))
/// {
///     string code = c.Get&lt;string&gt;("CodeStr");
///     var box     = c.Get&lt;VisionRect&gt;("Rect");
/// }
/// </code>
/// </summary>
public sealed class VisionRecord
{
    private readonly IReadOnlyDictionary<string, object?> _outputs;
    private readonly Dictionary<string, string> _shortToFull;

    internal VisionRecord(IReadOnlyDictionary<string, object?> outputs, Dictionary<string, string> shortToFull, int index)
    {
        _outputs = outputs;
        _shortToFull = shortToFull;
        Index = index;
    }

    /// <summary>第几个目标（从 0 起）。</summary>
    public int Index { get; }

    /// <summary>取指定输出的本行值。键可以是完整键（"条码识别1.CodeStr"）或不歧义的短名（"CodeStr"）。</summary>
    public T Get<T>(string key)
    {
        string full = _shortToFull.TryGetValue(key, out var f) ? f : key;
        if (!_outputs.TryGetValue(full, out var raw) || raw is not Array array)
            throw new KeyNotFoundException($"结果里没有数组类型的输出「{key}」");
        return (T)array.GetValue(Index)!;
    }
}

/// <summary><see cref="IVisionResult"/> 的记录视图扩展。</summary>
public static class VisionResultRecordExtensions
{
    /// <summary>
    /// 把几个输出按下标组装成记录列表。这些输出须来自同一目标序列（通常是同一模块），长度必须一致，
    /// 否则抛异常并指出哪个键错位——宁可报错也不给错位的数据。
    /// </summary>
    public static IReadOnlyList<VisionRecord> ToRecords(this IVisionResult result, params string[] keys)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (keys == null || keys.Length == 0)
            throw new ArgumentException("至少指定一个输出键", nameof(keys));

        int count = -1;
        string countSetter = "";
        var shortToFull = new Dictionary<string, string>();
        var shortSeen = new HashSet<string>();

        foreach (var key in keys)
        {
            if (!result.ControlOutputs.TryGetValue(key, out var raw) || raw is not Array array)
                throw new KeyNotFoundException($"结果里没有输出「{key}」（或它不是数组），确认请求的 OutputModules 里包含它所在的模块");

            if (count < 0) { count = array.Length; countSetter = key; }
            else if (array.Length != count)
                throw new InvalidOperationException(
                    $"输出「{key}」有 {array.Length} 个值，与「{countSetter}」的 {count} 个不一致，无法按下标对应。请确认它们来自同一个模块的同一次执行。");

            int dot = key.IndexOf('.');
            string shortName = dot >= 0 ? key[(dot + 1)..] : key;
            if (shortSeen.Add(shortName)) shortToFull[shortName] = key;
            else shortToFull.Remove(shortName); // 短名歧义就只认完整键
        }

        var records = new VisionRecord[count];
        for (int i = 0; i < count; i++)
            records[i] = new VisionRecord(result.ControlOutputs, shortToFull, i);
        return records;
    }
}
