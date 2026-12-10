using System;
using System.Threading;
using System.Threading.Tasks;

namespace PF.Core.Interfaces.Routines
{
    /// <summary>
    /// 例程执行器（单例）。同一时刻只运行一个例程；执行前向主控申请占用，结束后无论结果都释放。
    /// <para>调试页、标定页等直接调用 <see cref="RunAsync"/>，不要自己检查整机状态——占用申请已在主控状态锁内完成判断。</para>
    /// </summary>
    public interface IRoutineRunner
    {
        /// <summary>是否有例程正在运行。</summary>
        bool IsRunning { get; }

        /// <summary>正在运行的例程名称；没有时为 null。</summary>
        string? CurrentRoutine { get; }

        /// <summary>例程开始 / 结束时触发（参数为当前例程名，结束时为 null）。可能在后台线程触发。</summary>
        event EventHandler<string?>? CurrentRoutineChanged;

        /// <summary>
        /// 执行例程：申请主控占用（需要时一并上锁）→ 执行 → 失败 / 取消 / 中止时调 <see cref="IMachineRoutine.OnAbortAsync"/> → 释放占用。
        /// 不抛异常，结果看 <see cref="RoutineRunResult.Outcome"/>。
        /// </summary>
        /// <param name="routine">要执行的例程。</param>
        /// <param name="progress">进度回传（可为 null）。按 <see cref="Progress{T}"/> 的约定，界面线程创建的实例会切回界面线程回调。</param>
        /// <param name="token">调用方取消（如界面"停止例程"按钮）。</param>
        Task<RoutineRunResult> RunAsync(IMachineRoutine routine, IProgress<RoutineProgress>? progress = null, CancellationToken token = default);

        /// <summary>中止正在运行的例程（没有则什么都不做）。只发出取消，不等待结束。</summary>
        /// <param name="reason">原因，写进日志和结果。</param>
        void AbortCurrent(string reason);
    }

    /// <summary>例程执行结果分类。</summary>
    public enum RoutineOutcome
    {
        /// <summary>执行完成且例程返回成功。</summary>
        Succeeded,
        /// <summary>例程返回失败或抛出异常。</summary>
        Failed,
        /// <summary>未开始：已有例程在运行、主控状态不允许、安全门未关好等。</summary>
        Refused,
        /// <summary>被主控收回占用（停止、暂停、急停、开门、报警）或被 <see cref="IRoutineRunner.AbortCurrent"/> 中止。</summary>
        Aborted,
        /// <summary>调用方取消。</summary>
        Canceled,
    }

    /// <summary>例程执行结果。</summary>
    public sealed class RoutineRunResult
    {
        /// <summary>例程名称。</summary>
        public string RoutineName { get; init; } = string.Empty;

        /// <summary>结果分类。</summary>
        public RoutineOutcome Outcome { get; init; }

        /// <summary>是否成功（= <see cref="RoutineOutcome.Succeeded"/>）。</summary>
        public bool IsSuccess => Outcome == RoutineOutcome.Succeeded;

        /// <summary>例程返回失败时的错误码（<c>MechResult.ErrorCode</c>）。</summary>
        public string? ErrorCode { get; init; }

        /// <summary>说明：失败原因、拒绝原因、中止原因。</summary>
        public string? Message { get; init; }

        /// <summary>耗时（拒绝时为 0）。</summary>
        public TimeSpan Elapsed { get; init; }

        /// <inheritdoc/>
        public override string ToString() => $"{RoutineName}：{Outcome}" + (string.IsNullOrEmpty(Message) ? string.Empty : $"（{Message}）");
    }
}
