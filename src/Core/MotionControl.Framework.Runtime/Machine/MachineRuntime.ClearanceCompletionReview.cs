using System;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Clearance;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Framework.Runtime.Machine
{
    public sealed partial class MachineRuntime
    {
        /// <summary>成功清料后的独立现场核查；原资源必须先核查并关闭旧任务会话。</summary>
        public Task ConfirmCompletedControlledClearanceAsync(string confirmation, Guid? expectedSession,
            long identityVersion, long stopGeneration, CancellationToken cancellationToken)
        {
            return ConfirmCompletedControlledClearanceCoreAsync(confirmation, expectedSession,
                identityVersion, stopGeneration, cancellationToken);
        }

        internal Task ConfirmCompletedControlledClearanceAsync(string confirmation, CancellationToken cancellationToken)
        {
            return ConfirmCompletedControlledClearanceCoreAsync(confirmation, ConnectionSessionId,
                null, CaptureProductionStartGeneration(), cancellationToken);
        }

        private async Task ConfirmCompletedControlledClearanceCoreAsync(string confirmation, Guid? expectedSession,
            long? identityVersion, long stopGeneration, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(confirmation))
                throw new ArgumentException("必须填写现场确认说明。", nameof(confirmation));
            ExecuteProductionStartIfCurrent(stopGeneration, () => { });
            await _commandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (identityVersion.HasValue) EnsureOperatorPermission(identityVersion.Value, IdentityPermission.Run);
                if (!IsConnectionSessionCurrent(expectedSession))
                    throw new InvalidOperationException("控制器连接会话未确认或已变化，不能核查清料。");
                ExecuteProductionStartIfCurrent(stopGeneration, () => { });
                ControlledClearanceProfile profile;
                ControlledClearanceExecutor executor;
                lock (_preparationSync)
                {
                    if (!_clearanceCompletionReviewRequired || _clearing || _preparing
                        || _preparationStopRequests != 0 || _clearanceStopRequests != 0
                        || !_preparationTask.IsCompleted || !_preparationStopTask.IsCompleted
                        || !_clearanceCancellationTask.IsCompleted)
                        throw new InvalidOperationException("清料动作或停止收尾尚未确认，不能核查完成。");
                    profile = _clearanceProfile;
                    executor = _clearanceExecutor;
                }
                if (profile == null || executor == null || !executor.InFlightSettlement.IsCompleted)
                    throw new InvalidOperationException("清料方案或设备命令收尾不可确认，不能核查完成。");
                if (_clearanceInspection == null || _clearanceSettlement == null)
                    throw new InvalidOperationException("清料核查或结算记录未配置，不能解除恢复门禁。");
                if (IsTaskEngineControlClaimed || GetTaskResourceRecoveryState() != TaskResourceRecoveryState.Clear)
                    throw new InvalidOperationException("原任务资源或任务会话仍待核查；请先在任务运行页确认资源并关闭旧任务会话。");
                if (!_motionCards.IsConnected || _controlInputIo == null || State != MachineRunState.ResetRequired)
                    throw new InvalidOperationException("控制器、逻辑 IO 或设备状态不可确认，不能核查清料完成。");
                EnsureAlarmContinuityTrusted();
                if (_safetyMonitorTask == null || !_safetyMonitorTask.IsCompleted || _safetyMonitorTask.IsFaulted)
                    throw new InvalidOperationException("急停监控尚未安全收尾，不能核查清料完成。", _safetyMonitorTask?.Exception);
                if (await UpdateEmergencyStopAlarmAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("急停输入有效，不能核查清料完成。");
                await StopPreparationAxesAsync().ConfigureAwait(false);
                await ReadClearanceRecoveryAsync(profile.Recovery, cancellationToken).ConfigureAwait(false);
                string observed = await ReadClearanceRecoveryAsync(profile.Recovery, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (identityVersion.HasValue) EnsureOperatorPermission(identityVersion.Value, IdentityPermission.Run);
                if (!IsConnectionSessionCurrent(expectedSession))
                    throw new InvalidOperationException("控制器连接会话已变化，不能记录清料核查。");
                ExecuteProductionStartIfCurrent(stopGeneration, () => { });
                _clearanceInspection("设备清料配置：" + profile.Id + Environment.NewLine
                    + "现场确认：" + confirmation.Trim() + Environment.NewLine + observed);
                await ReadClearanceRecoveryAsync(profile.Recovery, cancellationToken).ConfigureAwait(false);
                if (await UpdateEmergencyStopAlarmAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("复核期间急停输入有效，不能完成清料结算。");
                _alarmService.EnsureStopAlarmConditionsRecovered();
                _alarmService.ResetStopAlarms();
                var gate = _alarmService as IMachineAlarmStartGate;
                if (gate == null) throw new InvalidOperationException("报警服务不支持原子检查清料结算许可。");
                lock (_statusLock)
                {
                    gate.ExecuteWhenNoStopAlarm(() =>
                    {
                        Action publish = () => ExecuteProductionStartIfCurrent(stopGeneration, () =>
                        {
                            if (!IsConnectionSessionCurrent(expectedSession)
                                || IsTaskEngineControlClaimed || GetTaskResourceRecoveryState() != TaskResourceRecoveryState.Clear)
                                throw new InvalidOperationException("连接或任务资源已变化，请重新核查清料。");
                            lock (_preparationSync)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                if (!_clearanceCompletionReviewRequired || _clearing || _preparing
                                    || !ReferenceEquals(profile, _clearanceProfile)
                                    || !ReferenceEquals(executor, _clearanceExecutor)
                                    || !executor.InFlightSettlement.IsCompleted || _clearanceStopRequests != 0)
                                    throw new InvalidOperationException("清料现场或收尾状态已变化，请重新核查。");
                                // 存储层先保存完整核查和资源释放证据，失败时保持恢复门禁。
                                _clearanceSettlement();
                                _clearanceCompletionReviewRequired = false;
                                _clearanceExecutor = null;
                                _clearancePlan = null;
                                _clearanceProfile = null;
                                RecoveryBlockReason = null;
                            }
                        });
                        if (identityVersion.HasValue)
                            ExecuteOperatorIfCurrent(identityVersion.Value, IdentityPermission.Run, publish);
                        else publish();
                    });
                }
                NotifyClearanceStatusChanged();
            }
            finally { _commandLock.Release(); }
        }
    }
}
