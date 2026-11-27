using System;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Flow;

namespace MotionControl.Framework.Runtime.Machine
{
    /// <summary>把图形化任务执行纳入整机运行状态、急停监控和手动操作互斥。</summary>
    public sealed partial class MachineRuntime
    {
        /// <summary>确认任务执行入口持有设备并启动运行期间的急停监控。</summary>
        public Task BeginTaskEngineRunAsync(CancellationToken cancellationToken)
        {
            return BeginTaskEngineRunCoreAsync(ConnectionSessionId, null, CaptureProductionStartGeneration(), false, cancellationToken);
        }

        /// <summary>正式任务页面只可为自己已装载的连接与设备建立生产许可。</summary>
        public Task BeginTaskEngineRunAsync(Guid session, object deviceOwner, CancellationToken cancellationToken)
        {
            if (deviceOwner == null) throw new ArgumentNullException(nameof(deviceOwner));
            return BeginTaskEngineRunCoreAsync(session, deviceOwner, CaptureProductionStartGeneration(), false, cancellationToken);
        }

        /// <summary>正式任务启动复用提交时的停止代次。</summary>
        public Task BeginTaskEngineRunAsync(Guid session, object deviceOwner, long stopGeneration, CancellationToken cancellationToken)
        {
            if (deviceOwner == null) throw new ArgumentNullException(nameof(deviceOwner));
            return BeginTaskEngineRunCoreAsync(session, deviceOwner, stopGeneration, false, cancellationToken);
        }

        /// <summary>任务调试按手动模式检查；普通生产按自动模式检查。</summary>
        public Task BeginTaskEngineRunAsync(Guid session, object deviceOwner, long stopGeneration, bool stepDebug, CancellationToken cancellationToken)
        {
            if (deviceOwner == null) throw new ArgumentNullException(nameof(deviceOwner));
            return BeginTaskEngineRunCoreAsync(session, deviceOwner, stopGeneration, stepDebug, cancellationToken);
        }

        /// <summary>在命令锁内核对连接、实际控制权和设备联锁，建立任务运行状态。</summary>
        private async Task BeginTaskEngineRunCoreAsync(Guid? session, object deviceOwner, long stopGeneration, bool stepDebug, CancellationToken cancellationToken)
        {
            bool enteredRunning = false;
            bool startedSafetyMonitor = false;
            bool runningConnectionInvalid = false;
            await _commandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (deviceOwner != null) EnsureTaskDeviceBinding(session, deviceOwner);
                if (ControlOwner != MachineControlOwner.TaskEngine)
                    throw new InvalidOperationException("当前设备控制权不属于图形化任务执行入口。");
                lock (_controlOwnerLock)
                    if (!(_taskEngineOwner is IAutomaticProductionPause))
                        throw new InvalidOperationException("任务执行入口未提供受控暂停能力，不能启动生产。");
                if (!IsConnectionSessionCurrent(session))
                    throw new InvalidOperationException("控制器连接会话未确认或已变化，不能启动任务。");
                EnsureStopFeedbackReadSettled();
                string modeIssue = stepDebug ? GetPanelDebugModeIssue() : GetPanelStartModeIssue(false);
                if (modeIssue != null) throw new InvalidOperationException(modeIssue);
                EnsureOneOfStates(new[] { MachineRunState.Ready }, "设备必须先复位到就绪状态，再启动任务。");
                if (ProductionStopReviewRequired) throw new InvalidOperationException("生产已停止，旧工步尚未明确核查，不能启动任务。");
                EnsureRecoveryTrusted();
                await EnsurePreparationsReadyForStartAsync(cancellationToken).ConfigureAwait(false);
                if (_flowScheduler.IsRunning)
                    throw new InvalidOperationException("C# 工位流程仍在运行，任务执行入口不能启动。");
                EnsureNoManualOperationsInProgress("启动任务");
                _alarmService.EnsureStopAlarmConditionsRecovered();
                if (!IsEmergencyStopMonitoringConfigured())
                    throw new InvalidOperationException("任务自动运行必须配置有效的急停输入。");
                if (await UpdateEmergencyStopAlarmAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("急停输入仍处于触发状态，任务不能启动。");

                foreach (IAxis axis in _motionCards.Axes)
                {
                    AxisStatus status = await axis.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
                    if (!AxisStopFeedback.IsConfirmedStopped(status))
                        throw new InvalidOperationException("逻辑轴仍在运动或速度状态未知，不能启动任务：" + axis.Name + "。");
                    if (status.AlarmActive)
                        throw new InvalidOperationException("逻辑轴存在报警，不能启动任务：" + axis.Name + "，" + status.AlarmMessage);
                }

                if (!IsConnectionSessionCurrent(session))
                    throw new InvalidOperationException("控制器连接会话已失效，不能启动任务。");
                RecordBeforeAutomaticRun();
                EnsureConnectionSessionCurrent(session, "启动任务");
                ExecuteProductionStartIfCurrent(stopGeneration, () => { });
                SetRunningIfNoStopAlarm("启动任务列表");
                enteredRunning = true;
                StartEmergencyStopMonitor();
                startedSafetyMonitor = true;
                // 若外部连接反馈本身抛错，状态未确认，不能从启动失败恢复 Ready。
                runningConnectionInvalid = true;
                if (!IsConnectionSessionCurrent(session))
                    throw new InvalidOperationException("控制器连接会话已失效，不能发放任务启动许可。");
                runningConnectionInvalid = false;
            }
            catch (Exception startError)
            {
                if (startedSafetyMonitor) await StopEmergencyStopMonitorAsync().ConfigureAwait(false);
                if (runningConnectionInvalid || _alarmService.HasLatchedStopAlarm)
                    SetStatus(MachineRunState.Alarmed, "任务列表启动失败", startError);
                else if (enteredRunning && State == MachineRunState.Running)
                    SetStatus(MachineRunState.Ready, "任务启动许可已撤销", startError);
                throw;
            }
            finally
            {
                _commandLock.Release();
            }
        }

        /// <summary>任务执行器实际接受生产启动后确认会话已进入生产；仅打开运行保护不算生产开始。</summary>
        public void ConfirmTaskEngineProductionStarted()
        {
            if (IsShutdownInProgress) throw new InvalidOperationException("设备正在安全退出，不能确认新的生产启动。");
            if (ControlOwner != MachineControlOwner.TaskEngine || IsPreparing)
                throw new InvalidOperationException("当前没有可确认的任务生产启动。");
            MachineRunState state = State;
            if (state != MachineRunState.Running && state != MachineRunState.Pausing && state != MachineRunState.Alarmed)
                throw new InvalidOperationException("任务尚未取得运行状态，不能确认生产已开始。");
            MarkPreparationProductionStarted();
        }

        /// <summary>保留原有无身份参数的任务状态结束入口，供兼容调用使用。</summary>
        public Task FinishTaskEngineRunAsync(bool faulted, Exception error)
        {
            return FinishTaskEngineRunCoreAsync(null, null, faulted, error);
        }

        /// <summary>正式任务完成暂停或终止后，必须按原连接和设备所有者归还运行状态。</summary>
        public Task FinishTaskEngineRunAsync(Guid expectedSession, object deviceOwner, bool faulted, Exception error)
        {
            if (deviceOwner == null) throw new ArgumentNullException(nameof(deviceOwner));
            return FinishTaskEngineRunCoreAsync(expectedSession, deviceOwner, faulted, error);
        }

        /// <summary>先核对本次任务身份，再停止急停监控并提交状态；迟到的旧会话不能结束新任务。</summary>
        private async Task FinishTaskEngineRunCoreAsync(Guid? expectedSession, object deviceOwner, bool faulted, Exception error)
        {
            await _commandLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                if (deviceOwner != null) EnsureTaskDeviceBinding(expectedSession, deviceOwner);
                if (ControlOwner != MachineControlOwner.TaskEngine)
                    throw new InvalidOperationException("当前设备控制权不属于图形化任务执行入口，不能结束任务运行状态。");
                await StopEmergencyStopMonitorAsync().ConfigureAwait(false);
                // 等待监控收尾期间可能断线；再次核对，禁止旧会话把新设备状态写成暂停。
                if (deviceOwner != null) EnsureTaskDeviceBinding(expectedSession, deviceOwner);

                // 不在状态锁内调用可由外部实现的报警服务，避免不同组件锁顺序反转。
                bool hasStopAlarm = _alarmService.HasLatchedStopAlarm;
                bool changed = false;
                lock (_statusLock)
                {
                    // 停机报警事件也使用此锁，不能在检查后把已报警状态覆盖成暂停。
                    if (_state == MachineRunState.Alarmed || hasStopAlarm || faulted)
                    {
                        ApplyStateTransition(MachineRunState.Alarmed, "任务列表故障收尾", error ?? _lastError);
                        changed = true;
                    }
                    else if (_state == MachineRunState.Running || _state == MachineRunState.Pausing)
                    {
                        ApplyStateTransition(MachineRunState.Paused, "任务列表已确认暂停收尾", error);
                        changed = true;
                    }
                }
                if (changed) RaiseStatusChanged();
            }
            finally
            {
                _commandLock.Release();
            }
        }
    }
}
