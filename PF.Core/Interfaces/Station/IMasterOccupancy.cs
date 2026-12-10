using System;
using System.Threading;

namespace PF.Core.Interfaces.Station
{
    /// <summary>
    /// 主控占用凭据：例程等"生产之外、要动机构"的流程向主控申请到的独占权。
    /// <para>
    /// 持有期间主控拒绝初始化、启动、恢复、复位（含人工清除报警触发的单工站复位），只放行停止、暂停与急停；
    /// 停止、暂停、急停、安全门 / 光栅触发、主控进入报警时，主控取消 <see cref="AbortToken"/> 收回占用。
    /// </para>
    /// <para>
    /// 用完必须 <see cref="IDisposable.Dispose"/>（释放占用；申请时带了门锁的，等所有轴停稳后再解锁）。
    /// 一般不直接使用，交给 <c>IRoutineRunner</c> 管理。
    /// </para>
    /// </summary>
    public interface IMasterOccupancy : IDisposable
    {
        /// <summary>占用者名称（例程名），用于日志与界面提示。</summary>
        string Owner { get; }

        /// <summary>申请时是否一并取得了安全门上锁许可。</summary>
        bool HoldsDoorLock { get; }

        /// <summary>主控收回占用时取消。持有者应据此停止动作。</summary>
        CancellationToken AbortToken { get; }

        /// <summary>主控收回占用的原因（如"停止""急停""安全门打开"）；未收回时为 null。</summary>
        string? AbortReason { get; }
    }
}
