using PF.Core.Constants;
using PF.Core.Enums;
using PF.Core.Interfaces.Station;
using PF.Core.Models;

namespace PF.Infrastructure.Station
{
    // 主控占用：例程（标定、样本采集等生产之外要动机构的流程）运行期间独占主控。
    // 设计稿 DOC/受监控资源与跨模组编排设计稿.md §5.3 / §5.4。
    public abstract partial class BaseMasterController
    {
        /// <summary>当前占用凭据。登记在 <c>_machineLock</c> 内完成（与状态判断原子）；读用 Volatile。</summary>
        private MasterOccupancy? _occupancy;

        /// <summary>当前占用主控的例程名；未被占用时为 null。</summary>
        public string? OccupiedBy => Volatile.Read(ref _occupancy)?.Owner;

        /// <summary>占用状态变化时触发（申请成功、释放），在线程池线程派发。</summary>
        public event EventHandler? OccupancyChanged;

        /// <summary>
        /// 申请主控占用。只能在 Idle / Uninitialized / InitAlarm 下申请；同一时刻只有一个占用者。
        /// <paramref name="requiresDoorLock"/> 为 true 且配置了安全门监控时，走与启动相同的"先锁后验"：
        /// 预上锁 → 等锁定监控型门信号稳定 → 查门 →（状态锁内）再查一次并转为上锁许可。
        /// </summary>
        /// <exception cref="OperationCanceledException"><paramref name="token"/> 取消。</exception>
        public async Task<MechResult<IMasterOccupancy>> TryAcquireOccupancyAsync(string owner, bool requiresDoorLock, CancellationToken token = default)
        {
            if (string.IsNullOrWhiteSpace(owner)) throw new ArgumentException("占用者名称不能为空", nameof(owner));
            if (Volatile.Read(ref _disposed) != 0)
                return MechResult<IMasterOccupancy>.Fail(MasterOccupancyErrors.InvalidState, "主控已释放");

            // 锁外预检：明显不允许时不去动门锁；真正的判断在锁内再做一次
            var refused = CheckOccupancyAllowed();
            if (refused != null) return refused;

            var monitor = requiresDoorLock ? _safetyInputMonitor : null;
            if (requiresDoorLock && monitor == null)
                _logger.Info($"【主控】例程「{owner}」要求上锁，但未配置安全门监控，不做门锁处理");

            bool preLocked = false;
            try
            {
                if (monitor != null)
                {
                    // 与启动一致：从头开始，先清掉工站开门窗口残留的停用标记
                    monitor.ResetAllSafetyDoorsEnabled();
                    preLocked = true;
                    IReadOnlyList<string> notClosed;
                    try
                    {
                        notClosed = await monitor.PreLockAndVerifyAsync(token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception ex)
                    {
                        _logger.Error($"【主控】例程「{owner}」安全门先锁后验异常，拒绝启动：{ex.Message}");
                        return MechResult<IMasterOccupancy>.Fail(MasterOccupancyErrors.DoorNotClosed, $"安全门检查异常：{ex.Message}");
                    }
                    if (notClosed.Count > 0)
                        return RefuseDoorNotClosed(owner, notClosed);
                }

                token.ThrowIfCancellationRequested();

                if (!await _machineLock.WaitAsync(TimeSpan.FromSeconds(5), token).ConfigureAwait(false))
                {
                    _logger.Error($"【主控】例程「{owner}」申请占用时获取状态锁超时");
                    return MechResult<IMasterOccupancy>.Fail(MasterOccupancyErrors.InvalidState, "主控忙（获取状态锁超时），请稍后再试");
                }

                MasterOccupancy occupancy;
                try
                {
                    refused = CheckOccupancyAllowed();
                    if (refused != null) return refused;

                    if (monitor != null)
                    {
                        // 此时预上锁已生效、信号可信，再查一次后转为上锁许可（与 TryArmDoorLocks 相同）
                        var open = monitor.GetOpenArmedDoors();
                        if (open.Count > 0) return RefuseDoorNotClosed(owner, open);

                        _alarmService?.ClearAlarmAutomatically("主控", AlarmCodes.Safety.DoorNotClosed);
                        lock (_doorLockSync)
                        {
                            // 代次 +1：作废主控上一次离开上锁状态时尚未完成的延迟解锁，否则它会解开例程的锁
                            Interlocked.Increment(ref _doorLockGeneration);
                            monitor.SetLockPermit(true);
                        }
                    }

                    occupancy = new MasterOccupancy(this, owner, monitor != null);
                    Volatile.Write(ref _occupancy, occupancy);
                }
                finally
                {
                    try { _machineLock.Release(); } catch (ObjectDisposedException) { }
                }

                _logger.Info($"【主控】例程「{owner}」已占用主控（主控状态 {CurrentState}，安全门{(occupancy.HoldsDoorLock ? "已上锁" : "不上锁")}）");
                RaiseOccupancyChanged();
                return MechResult<IMasterOccupancy>.Success(occupancy);
            }
            finally
            {
                // 锁已由许可接管（或申请失败），撤销预上锁，输出不会闪断
                if (preLocked) monitor!.ReleasePreLock();
            }
        }

        /// <summary>锁外 / 锁内共用的占用条件判断；允许返回 null。</summary>
        private MechResult<IMasterOccupancy>? CheckOccupancyAllowed()
        {
            var current = Volatile.Read(ref _occupancy);
            if (current != null)
                return MechResult<IMasterOccupancy>.Fail(MasterOccupancyErrors.AlreadyOccupied, $"例程「{current.Owner}」正在运行");

            var state = CurrentState;
            if (state is not (MachineState.Idle or MachineState.Uninitialized or MachineState.InitAlarm))
                return MechResult<IMasterOccupancy>.Fail(MasterOccupancyErrors.InvalidState,
                    $"主控状态为 {state}，只有待机、未初始化或初始化报警时才能运行例程");
            return null;
        }

        private MechResult<IMasterOccupancy> RefuseDoorNotClosed(string owner, IReadOnlyList<string> doors)
        {
            var text = string.Join("、", doors);
            _logger.Warn($"【主控】安全门未关闭或门锁未吸合，拒绝启动例程「{owner}」：{text}");
            _alarmService?.TriggerAlarm("主控", AlarmCodes.Safety.DoorNotClosed, $"未关闭或门锁未吸合：{text}");
            return MechResult<IMasterOccupancy>.Fail(MasterOccupancyErrors.DoorNotClosed, $"安全门未关闭或门锁未吸合：{text}");
        }

        /// <summary>
        /// 被占用时拒绝会让机构动作或改变工站状态的操作（初始化、启动、恢复、复位），并记 Warn。
        /// 停止、暂停、报警不受影响（它们会收回占用，见 <see cref="AbortOccupancy"/>）。
        /// </summary>
        /// <returns>true = 已拒绝，调用方直接返回。</returns>
        private bool RefuseWhenOccupied(string action)
        {
            var occupancy = Volatile.Read(ref _occupancy);
            if (occupancy == null) return false;
            _logger.Warn($"【主控】例程「{occupancy.Owner}」正在运行，拒绝{action}。请先等例程结束或停止例程");
            return true;
        }

        /// <summary>Fire 内（状态锁中）的最后一道检查，堵住"入口检查之后才占用"的窗口。</summary>
        private bool IsTriggerBlockedByOccupancy(MachineTrigger trigger)
            => trigger is MachineTrigger.Initialize or MachineTrigger.Start or MachineTrigger.Resume or MachineTrigger.Reset
               && RefuseWhenOccupied(trigger.ToString());

        /// <summary>
        /// 收回占用：取消占用者的 <see cref="IMasterOccupancy.AbortToken"/>。没有占用时什么都不做。
        /// 取消在线程池上执行，可以在状态锁内调用（占用者的取消回调不会在锁内运行）。
        /// </summary>
        /// <param name="reason">原因，写进日志并交给占用者。</param>
        protected void AbortOccupancy(string reason) => Volatile.Read(ref _occupancy)?.Abort(reason);

        /// <summary>主控进入报警时收回占用（在 OnTransitioned 内调用）。</summary>
        private void OnTransitionForOccupancy(MachineState destination)
        {
            if (destination is MachineState.InitAlarm or MachineState.RunAlarm)
                AbortOccupancy($"主控进入{destination}");
        }

        /// <summary>例程持有门锁时，主控状态变化不触发延迟解锁（由释放占用时统一处理）。</summary>
        private bool OccupancyHoldsDoorLock => Volatile.Read(ref _occupancy)?.HoldsDoorLock == true;

        /// <summary>
        /// 独立于 <see cref="OnHardwareInputReceived"/> 的订阅（子类重写它而不调 base 时也生效）：
        /// 急停、暂停按钮、安全门、光栅触发时收回占用。
        /// </summary>
        private void OnHardwareInputForOccupancy(string inputType)
        {
            switch (inputType)
            {
                case HardwareInputType.EStop:        AbortOccupancy("急停"); break;
                case HardwareInputType.Pause:        AbortOccupancy("暂停按钮"); break;
                case HardwareInputType.SafeDoor:
                case HardwareInputType.SafeDoor1:
                case HardwareInputType.SafeDoor2:    AbortOccupancy($"安全门打开（{inputType}）"); break;
                case HardwareInputType.LightCurtain: AbortOccupancy("安全光栅触发"); break;
            }
        }

        private void ReleaseOccupancy(MasterOccupancy occupancy)
        {
            if (Interlocked.CompareExchange(ref _occupancy, null, occupancy) != occupancy) return;

            _logger.Info($"【主控】例程「{occupancy.Owner}」已释放主控" +
                         (occupancy.AbortReason != null ? $"（曾被收回：{occupancy.AbortReason}）" : string.Empty));

            // 与主控离开上锁状态相同：后台等所有轴停稳再撤销上锁许可，超时保持上锁并报 HW_SAFE_005。
            // 主控此刻处于上锁状态时（理论上不会：占用期间拒绝初始化 / 启动 / 恢复）锁归主控，不解。
            if (occupancy.HoldsDoorLock && !IsDoorLockState(CurrentState))
                BeginDeferredDoorUnlock();

            RaiseOccupancyChanged();
        }

        private void RaiseOccupancyChanged()
        {
            var handler = OccupancyChanged;
            if (handler == null) return;
            _ = Task.Run(() =>
            {
                try { handler.Invoke(this, EventArgs.Empty); }
                catch (Exception ex) { _logger.Error($"【主控】OccupancyChanged 订阅者异常: {ex.Message}"); }
            });
        }

        /// <summary>占用凭据实现。Dispose = 释放占用。</summary>
        private sealed class MasterOccupancy : IMasterOccupancy
        {
            private readonly BaseMasterController _owner;
            private readonly CancellationTokenSource _abortCts = new();
            private string? _abortReason;
            private int _disposed;

            public MasterOccupancy(BaseMasterController owner, string name, bool holdsDoorLock)
            {
                _owner = owner;
                Owner = name;
                HoldsDoorLock = holdsDoorLock;
            }

            public string Owner { get; }
            public bool HoldsDoorLock { get; }
            public CancellationToken AbortToken => _abortCts.Token;
            public string? AbortReason => Volatile.Read(ref _abortReason);

            public void Abort(string reason)
            {
                if (Volatile.Read(ref _disposed) != 0) return;
                if (Interlocked.CompareExchange(ref _abortReason, reason, null) != null) return; // 只记第一次原因
                _owner._logger.Warn($"【主控】收回例程「{Owner}」的占用：{reason}");
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try { _abortCts.Cancel(); }
                    catch (ObjectDisposedException) { }
                    catch (Exception ex) { _owner._logger.Error($"【主控】例程「{Owner}」取消回调异常：{ex.Message}"); }
                });
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                _owner.ReleaseOccupancy(this);
                // 不 Dispose _abortCts：Abort 可能刚把 Cancel 排进线程池；未注册定时器的 CTS 交给 GC 即可
            }
        }
    }
}
