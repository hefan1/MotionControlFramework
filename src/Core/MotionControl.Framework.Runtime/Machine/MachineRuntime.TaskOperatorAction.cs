using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Framework.Runtime.Machine
{
    /// <summary>工位按钮任务使用手动模式的独立准入；不进入自动生产，并撤销已可能失效的设备准备资格。</summary>
    public sealed partial class MachineRuntime
    {
        private Func<Task> _taskOperatorActionStop;
        private int _taskOperatorActionActive;

        /// <summary>在原任务设备持权期间运行一次按钮任务；停止请求可立即触发任务受控收尾。</summary>
        public async Task<T> RunTaskOperatorActionAsync<T>(Guid session, object deviceOwner,
            Func<Action<Action>, CancellationToken, Task<T>> execute,
            Func<Task> requestStop, long identityVersion, CancellationToken cancellationToken)
        {
            if (deviceOwner == null) throw new ArgumentNullException(nameof(deviceOwner));
            if (execute == null) throw new ArgumentNullException(nameof(execute));
            if (requestStop == null) throw new ArgumentNullException(nameof(requestStop));
            long generation = CaptureProductionStartGeneration();
            await _commandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                EnsureTaskDeviceBinding(session, deviceOwner);
                EnsureOperatorPermission(identityVersion, IdentityPermission.Run);
                string modeIssue = GetPanelDebugModeIssue();
                if (modeIssue != null) throw new InvalidOperationException(modeIssue);
                EnsureState(MachineRunState.Ready, "工位操作要求设备就绪。");
                EnsureRecoveryTrusted();
                EnsureStopFeedbackReadSettled();
                if (ProductionStopReviewRequired)
                    throw new InvalidOperationException("生产停止后仍待核查，不能执行工位操作。");
                if (IsPreparing || IsClearing)
                    throw new InvalidOperationException("设备准备或清料尚未结束，不能执行工位操作。");
                if (GetTaskResourceRecoveryState() != TaskResourceRecoveryState.Clear)
                    throw new InvalidOperationException("任务资源占用或状态未知，不能执行工位操作。");
                _alarmService.EnsureStopAlarmConditionsRecovered();
                if (!IsEmergencyStopMonitoringConfigured())
                    throw new InvalidOperationException("工位操作必须配置有效的急停输入。");
                if (await UpdateEmergencyStopAlarmAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("急停输入仍有效，不能执行工位操作。");
                await EnsurePreparationsReadyForStartAsync(cancellationToken).ConfigureAwait(false);
                foreach (IAxis axis in _motionCards.Axes)
                {
                    AxisStatus status = await axis.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
                    if (!AxisStopFeedback.IsConfirmedStopped(status) || status.AlarmActive)
                        throw new InvalidOperationException("工位操作前轴未确认停稳或存在报警：" + axis.Name + "。");
                }
                EnsureTaskDeviceBinding(session, deviceOwner);
                EnsureOperatorPermission(identityVersion, IdentityPermission.Run);
                lock (_productionStartStopGate)
                {
                    if (_productionStopsPending != 0 || generation != _productionStopGeneration)
                        throw new InvalidOperationException("停止请求已受理，工位操作未启动。");
                    if (Volatile.Read(ref _taskOperatorActionActive) != 0 || Volatile.Read(ref _activeManualOperationCount) != 0)
                        throw new InvalidOperationException("已有任务或手动动作正在执行。");
                    _taskOperatorActionStop = requestStop;
                    Interlocked.Increment(ref _activeManualOperationCount);
                    Volatile.Write(ref _taskOperatorActionActive, 1);
                }
            }
            finally { _commandLock.Release(); }

            try
            {
                // 独立任务可能移动轴、改变夹具或输出；旧准备结论不能供下一次生产沿用。
                InvalidatePreparations("已执行工位操作，请重新核对并完成设备准备。");
                StartEmergencyStopMonitor();
                Action<Action> publishGuard = publish =>
                {
                    ExecuteProductionStartIfCurrent(generation, () =>
                    {
                        EnsureTaskDeviceBinding(session, deviceOwner);
                        if (State != MachineRunState.Ready || IsPreparing || IsClearing
                            || GetTaskResourceRecoveryState() != TaskResourceRecoveryState.Clear)
                            throw new InvalidOperationException("工位操作许可发布时设备状态已变化。");
                        string modeIssue = GetPanelDebugModeIssue();
                        if (modeIssue != null) throw new InvalidOperationException(modeIssue);
                        _alarmService.EnsureStopAlarmConditionsRecovered();
                        ExecuteOperatorIfCurrent(identityVersion, IdentityPermission.Run, publish);
                    });
                };
                T result = await execute(publishGuard, cancellationToken).ConfigureAwait(false);
                await ConfirmTaskOperatorActionFinishedAsync(session, deviceOwner, generation).ConfigureAwait(false);
                return result;
            }
            catch (Exception error)
            {
                // 任一阶段失败都要求现场核查；停止回调只请求任务收尾，不以异常代替停轴。
                Exception stopError = null;
                try { await requestStop().ConfigureAwait(false); }
                catch (Exception failure) { stopError = failure; }
                MachineRunState reviewState = error is OperationCanceledException && stopError == null
                    && (State == MachineRunState.Ready || State == MachineRunState.Paused)
                    ? MachineRunState.Paused : MachineRunState.Alarmed;
                SetStatus(reviewState, "工位操作待核查", stopError ?? error);
                if (stopError != null)
                    throw new AggregateException("工位操作失败且停止收尾未确认。", error, stopError);
                throw;
            }
            finally
            {
                try { await StopEmergencyStopMonitorAsync().ConfigureAwait(false); }
                catch (Exception monitorError)
                {
                    SetStatus(MachineRunState.Alarmed, "工位操作安全监控收尾未确认", monitorError);
                    throw;
                }
                finally
                {
                    lock (_productionStartStopGate)
                    {
                        _taskOperatorActionStop = null;
                        Volatile.Write(ref _taskOperatorActionActive, 0);
                        Interlocked.Decrement(ref _activeManualOperationCount);
                    }
                }
            }
        }

        private async Task ConfirmTaskOperatorActionFinishedAsync(Guid session, object owner, long generation)
        {
            await _commandLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                EnsureTaskDeviceBinding(session, owner);
                ExecuteProductionStartIfCurrent(generation, () => { });
                if (State != MachineRunState.Ready || _alarmService.HasLatchedStopAlarm
                    || GetTaskResourceRecoveryState() != TaskResourceRecoveryState.Clear)
                    throw new InvalidOperationException("工位操作完成后设备或资源状态未确认。");
                foreach (IAxis axis in _motionCards.Axes)
                {
                    AxisStatus status = await ReadStopFeedbackAsync(axis, CancellationToken.None).ConfigureAwait(false);
                    if (!AxisStopFeedback.IsConfirmedStopped(status) || status.AlarmActive)
                        throw new InvalidOperationException("工位操作完成后轴停稳或报警状态未确认：" + axis.Name + "。");
                }
                EnsureTaskDeviceBinding(session, owner);
                ExecuteProductionStartIfCurrent(generation, () => { });
            }
            finally { _commandLock.Release(); }
        }
    }
}
