using PF.Core.Models;
using System.Threading;
using System.Threading.Tasks;

namespace PF.Core.Interfaces.Routines
{
    /// <summary>
    /// 例程：生产之外、需要多个模组配合动作的流程（标定、样本采集、换型、清洁、维护保养动作等）。
    /// <para>
    /// 例程是编排层，在例程里引用多个模组是正当的；模组之间仍不为协同动作互相引用。
    /// 由 <see cref="IRoutineRunner"/> 执行：执行期间独占主控（主控拒绝初始化 / 启动 / 恢复 / 复位），
    /// 停止、暂停、急停、开门时被中止。一般继承 <c>PF.Infrastructure.Routines.MachineRoutine</c>，不直接实现本接口。
    /// </para>
    /// </summary>
    public interface IMachineRoutine
    {
        /// <summary>例程名称（日志、界面提示、主控占用者名），如"工位1正反样本采集"。</summary>
        string Name { get; }

        /// <summary>
        /// 执行期间是否要求安全门上锁。动轴的例程应为 true：启动前"先锁后验"，门没关好拒绝启动；
        /// 运行中开门中止例程；结束后等轴停稳再解锁。不动轴的例程可为 false。
        /// </summary>
        bool RequiresDoorLock { get; }

        /// <summary>
        /// 例程主体。失败返回 <see cref="MechResult.Fail"/>；取消（含被中止）时抛 <see cref="System.OperationCanceledException"/>。
        /// </summary>
        /// <param name="context">进度与状态上报。</param>
        /// <param name="token">调用方取消或主控收回占用时取消；所有等待、运动都要传下去。</param>
        Task<MechResult> ExecuteAsync(IRoutineContext context, CancellationToken token);

        /// <summary>
        /// 失败、取消、被中止后由执行器调用：停轴、关危险输出。不可抛异常（抛了只记日志）。
        /// </summary>
        Task OnAbortAsync();
    }

    /// <summary>例程执行上下文：上报步骤提示与进度。</summary>
    public interface IRoutineContext
    {
        /// <summary>正在执行的例程名称。</summary>
        string RoutineName { get; }

        /// <summary>上报当前步骤提示（同时写 Info 日志）。</summary>
        void ReportStatus(string text);

        /// <summary>上报进度（如第 current 个点 / 共 total 个点）。</summary>
        void ReportProgress(int current, int total);
    }

    /// <summary>例程进度快照，经 <see cref="System.IProgress{T}"/> 回传给调用方（界面）。</summary>
    /// <param name="RoutineName">例程名称。</param>
    /// <param name="Status">最近一次步骤提示。</param>
    /// <param name="Current">当前进度；未上报为 0。</param>
    /// <param name="Total">总数；未上报为 0。</param>
    public sealed record RoutineProgress(string RoutineName, string? Status, int Current, int Total);
}
