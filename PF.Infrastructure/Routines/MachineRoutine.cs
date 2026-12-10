using PF.Core.Interfaces.Routines;
using PF.Core.Models;

namespace PF.Infrastructure.Routines
{
    /// <summary>
    /// 例程基类：生产之外、需要多个模组配合动作的流程（标定、样本采集、换型、清洁、维护保养动作等）。
    /// 交给 <see cref="IRoutineRunner"/> 执行，执行期间独占主控。
    /// <para>
    /// 写法：构造函数注入用到的模组（例程是编排层，引用多个模组是正当的）；
    /// 在 <see cref="ExecuteAsync"/> 里按步骤调用模组方法，每一步把 token 传下去，用 <c>context.ReportStatus</c> 上报进度；
    /// 在 <see cref="OnAbortAsync"/> 里停掉本例程会动的轴、关掉危险输出。
    /// </para>
    /// <para>两工位镜像这类"模组没有公共接口"的情况，推荐把要用的动作包成委托传进例程（同一份流程两工位共用）。</para>
    /// </summary>
    public abstract class MachineRoutine : IMachineRoutine
    {
        /// <inheritdoc/>
        public abstract string Name { get; }

        /// <summary>
        /// 执行期间是否要求安全门上锁。默认 true（例程一般会动轴）；确定不动轴的例程重写为 false。
        /// </summary>
        public virtual bool RequiresDoorLock => true;

        /// <summary>
        /// 例程主体。失败返回 <see cref="MechResult.Fail"/>；取消（含主控收回占用）时让 <see cref="OperationCanceledException"/> 抛出，不要吞掉。
        /// </summary>
        protected abstract Task<MechResult> ExecuteAsync(IRoutineContext context, CancellationToken token);

        /// <summary>
        /// 失败、取消、被中止后调用：停轴、关危险输出。默认什么都不做。
        /// 此时 token 已取消，这里的动作不要再用它；自己控制超时，不要抛异常。
        /// </summary>
        protected virtual Task OnAbortAsync() => Task.CompletedTask;

        Task<MechResult> IMachineRoutine.ExecuteAsync(IRoutineContext context, CancellationToken token) => ExecuteAsync(context, token);

        Task IMachineRoutine.OnAbortAsync() => OnAbortAsync();

        /// <inheritdoc/>
        public override string ToString() => Name;
    }
}
