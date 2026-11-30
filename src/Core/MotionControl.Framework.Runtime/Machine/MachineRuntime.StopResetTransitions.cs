using System;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Runtime.Alarms;

namespace MotionControl.Framework.Runtime.Machine
{
    /// <summary>集中定义生产停止与整机复位的状态准入和结果提交。</summary>
    public sealed partial class MachineRuntime
    {
        /// <summary>已请求停止生产；旧工步核查要求跨连接保留，直至明确核查且复位成功。</summary>
        private bool _productionStopReviewRequired;

        /// <summary>同一连接中正在收尾的停止由所有调用者共享。</summary>
        private TaskCompletionSource<bool> _productionStop;

        /// <summary>共享停止请求所属的控制器连接，重连不会沿用该请求。</summary>
        private Guid? _productionStopSession;

        /// <summary>在命令锁内登记停止。已确认停止时直接返回，正在收尾时复用原请求。</summary>
        private TaskCompletionSource<bool> BeginProductionStopTransition(Guid? session, out bool startsStop, out bool needsPause)
        {
            EnsureConnectionSessionCurrent(session, "请求停止生产");
            lock (_readSessionLock)
            lock (_statusLock)
            {
                EnsureStopResetTransitionSession(session, "请求停止生产");
                startsStop = false;
                needsPause = false;
                if (_productionStopSession == session && _productionStop != null && !_productionStop.Task.IsCompleted)
                    return _productionStop;
                if (_state == MachineRunState.Stopped && _productionStopSession == session && _productionStopReviewRequired)
                    return null;
                if (_state != MachineRunState.Running && _state != MachineRunState.Pausing && _state != MachineRunState.Paused)
                    throw new InvalidOperationException("只有正在运行或已暂停的生产可以请求停止。 当前状态：" + _state + "。");

                _productionStopReviewRequired = true;
                _productionStopSession = session;
                _productionStop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                startsStop = true;
                needsPause = _state == MachineRunState.Running || _state == MachineRunState.Pausing;
                return _productionStop;
            }
        }

        /// <summary>流程暂停已确认才可读取停稳反馈，报警优先于停止成功。</summary>
        private void EnsureProductionStopCanBeConfirmed()
        {
            EnsureState(MachineRunState.Paused, "生产尚未完成暂停或存在报警，不能确认停止。");
        }

        /// <summary>在连接、整机状态和报警检查下提交 Paused → Stopped。</summary>
        private void CompleteProductionStopTransition(Guid? session, TaskCompletionSource<bool> operation)
        {
            EnsureConnectionSessionCurrent(session, "确认停止");
            lock (_readSessionLock)
            lock (_statusLock)
            {
                EnsureStopResetTransitionSession(session, "确认停止");
                EnsureProductionStopCanBeConfirmed();
                if (_productionStopSession != session || !ReferenceEquals(_productionStop, operation) || !_productionStopReviewRequired)
                    throw new InvalidOperationException("停止核查期间请求已变化，不能确认停止。");
                CommitStopResetWithoutAlarm(MachineRunState.Stopped);
                operation.TrySetResult(true);
            }
            NotifyStatusSubscribers(StatusChanged, "生产停止状态");
        }

        /// <summary>在命令锁内检查复位允许的来源状态与生产停止核查门禁。</summary>
        private void EnsureResetTransitionAllowed(Guid? session, bool confirmedStoppedProduction)
        {
            EnsureConnectionSessionCurrent(session, "复位设备");
            lock (_readSessionLock)
            lock (_statusLock)
            {
                CheckResetSourceState(session, confirmedStoppedProduction);
            }
        }

        /// <summary>持连接和状态锁检查本轮复位的来源状态与停止核查资格。</summary>
        private void CheckResetSourceState(Guid? session, bool confirmedStoppedProduction)
        {
            EnsureStopResetTransitionSession(session, "复位设备");
            if (_productionStopSession == session && _productionStop != null && !_productionStop.Task.IsCompleted)
                throw new InvalidOperationException("生产停止仍在收尾，不能复位。");
            if (_state != MachineRunState.ResetRequired && _state != MachineRunState.Paused
                && _state != MachineRunState.Stopped && _state != MachineRunState.Alarmed)
                throw new InvalidOperationException("设备当前状态不允许复位。 当前状态：" + _state + "。");
            if (_productionStopReviewRequired && !confirmedStoppedProduction)
                throw new InvalidOperationException("生产已停止，旧工步仍保留；请先通过顶部报警复位入口核查并明确确认。");
        }

        /// <summary>在读取轴和急停之前记录停机条件版本，覆盖整个复位执行阶段。</summary>
        private long? ReadResetAlarmVersion()
        {
            return (_alarmService as MachineAlarmService)?.StopAlarmActivationVersion;
        }

        /// <summary>每次下发复位前重新核对连接、交接门禁及本轮以来是否有新停机条件。</summary>
        private void EnsureResetCanContinue(Guid? session, long? alarmVersion, long stopGeneration, string operation)
        {
            ExecuteProductionStartIfCurrent(stopGeneration, () => { });
            EnsureConnectionSessionCurrent(session, operation);
            EnsureAlarmContinuityTrusted();
            if (_alarmService is MachineAlarmService service && alarmVersion.HasValue)
                service.EnsureStopAlarmResetCanContinue(alarmVersion.Value);
            else
                _alarmService.EnsureStopAlarmConditionsRecovered();
        }

        /// <summary>同一次原子操作中核对新报警并清除可复位的锁存。</summary>
        private void ClearResetAlarms(Guid? session, long? alarmVersion)
        {
            lock (_readSessionLock)
            {
                if (_connectionSessionId != session)
                    throw new InvalidOperationException("控制器连接会话已变化，不能清除停机报警。");
                EnsureAlarmContinuityTrusted();
                if (_alarmService is MachineAlarmService service)
                    service.ResetStopAlarms(alarmVersion);
                else
                    _alarmService.ResetStopAlarms();
            }
        }

        /// <summary>确认当前连接、复位来源及报警条件后，进入就绪并解除已核查的停止门禁。</summary>
        private void CompleteResetTransition(Guid? session, bool confirmedStoppedProduction, long stopGeneration)
        {
            EnsureConnectionSessionCurrent(session, "确认设备复位完成");
            lock (_readSessionLock)
            lock (_statusLock)
            {
                CheckResetSourceState(session, confirmedStoppedProduction);
                EnsureAlarmContinuityTrusted();
                CommitStopResetWithoutAlarm(MachineRunState.Ready, stopGeneration);
            }
            NotifyStatusSubscribers(StatusChanged, "整机复位状态");
        }

        /// <summary>持连接和状态锁提交纯内存转换。正式报警服务将提交与新报警锁存排序。</summary>
        private void CommitStopResetWithoutAlarm(MachineRunState nextState, long? resetStopGeneration = null)
        {
            void Commit()
            {
                if (nextState == MachineRunState.Ready)
                {
                    _productionStopReviewRequired = false;
                    _productionStop = null;
                    _productionStopSession = null;
                }
                ApplyStateTransition(nextState, nextState == MachineRunState.Ready
                    ? "整机复位完成" : "流程和资源已收尾，所有映射轴反馈停稳");
            }

            void GuardedCommit()
            {
                if (resetStopGeneration.HasValue) ExecuteProductionStartIfCurrent(resetStopGeneration.Value, Commit);
                else Commit();
            }
            var gate = _alarmService as IMachineAlarmStartGate;
            if (gate != null)
                gate.ExecuteWhenNoStopAlarm(GuardedCommit);
            else
            {
                if (_alarmService.HasLatchedStopAlarm)
                    throw new InvalidOperationException("仍有停机报警，不能确认停止或复位完成。");
                GuardedCommit();
            }
        }

        /// <summary>失败只允许更新原连接；保留停机报警来源和失败上下文。</summary>
        private void PublishStopOrResetFailure(Guid? session, Exception error, TaskCompletionSource<bool> stop = null)
        {
            bool changed = false;
            lock (_readSessionLock)
            lock (_statusLock)
            {
                try
                {
                    if (session.HasValue && _connectionSessionId == session && _state != MachineRunState.Disconnected)
                    {
                        var failure = stop == null ? error
                            : new InvalidOperationException("生产停止未确认，保留工步和现场资源。", error);
                        var alarm = GetFirstStopAlarm();
                        ApplyStateTransition(MachineRunState.Alarmed, stop == null ? "整机复位失败" : "生产停止未确认",
                            alarm == null ? failure : CreateStopAlarmError(alarm, failure));
                        changed = true;
                    }
                }
                finally
                {
                    if (error is OperationCanceledException) stop?.TrySetCanceled();
                    else stop?.TrySetException(error);
                }
            }
            if (changed) NotifyStatusSubscribers(StatusChanged, "停止或复位失败状态");
        }

        /// <summary>持连接锁检查身份；驱动连接反馈在进入状态锁前读取。</summary>
        private void EnsureStopResetTransitionSession(Guid? session, string operation)
        {
            if (!session.HasValue || _connectionSessionId != session || _state == MachineRunState.Disconnected)
                throw new InvalidOperationException("控制器连接会话未确认或已变化，不能" + operation + "。");
        }
    }
}
