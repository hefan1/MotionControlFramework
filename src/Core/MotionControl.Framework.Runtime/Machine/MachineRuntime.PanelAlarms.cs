using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Framework.Runtime.Machine
{
    public sealed partial class MachineRuntime
    {
        // 报警服务用来源和编号共同标识一条记录，避免同编号的工位报警被误清。
        private const string EmergencyStopInputSource = "整机急停输入";

        public MachineAlarmRecord GetPanelClearCandidate()
        {
            return _alarmService.Alarms.FirstOrDefault(alarm =>
                alarm.SourceName == EmergencyStopInputSource && alarm.Definition.Code == EmergencyStopAlarm.Code);
        }

        /// <summary>实时读取本连接的急停和停稳反馈，只清除已恢复的急停报警，不复位设备或工位。</summary>
        public Task ClearEmergencyStopAlarmAsync(long identityVersion, CancellationToken cancellationToken)
        { return ClearEmergencyStopAlarmAsync(identityVersion, cancellationToken, null); }

        /// <summary>Host 可在提交前额外核对当前运行时引用；回调只读状态，不得等待或访问设备。</summary>
        public async Task ClearEmergencyStopAlarmAsync(long identityVersion, CancellationToken cancellationToken, Func<bool> isCurrentContext)
        {
            Guid? session = ConnectionSessionId;
            await _commandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                EnsureOperatorPermission(identityVersion, IdentityPermission.Run);
                EnsureConnectionSessionCurrent(session, "清除报警");
                EnsureAlarmContinuityTrusted();
                if (IsShutdownInProgress || IsPreparing || IsClearing || State == MachineRunState.Running || State == MachineRunState.Pausing)
                    throw new InvalidOperationException("设备动作或收尾正在进行，不能清除报警。");
                EnsureStopFeedbackReadSettled();
                EnsureNoManualOperationsInProgress("清除报警");
                if (!IsEmergencyStopMonitoringConfigured()) throw new InvalidOperationException("急停反馈未配置，无法确认报警原因已解除。");
                var service = _alarmService as MachineAlarmService;
                if (service == null) throw new InvalidOperationException("当前报警服务不支持单条报警清除。");
                if (GetPanelClearCandidate() == null)
                    throw new InvalidOperationException("无可清除的急停报警。");
                long alarmVersion = service.StopAlarmActivationVersion;
                long observationVersion = SafetyObservationVersion;
                if (observationVersion < 0) throw new InvalidOperationException("安全输入配置正在更新，反馈未确认。");
                foreach (var axis in _motionCards.Axes)
                {
                    EnsureConnectionSessionCurrent(session, "读取停稳反馈");
                    var status = await axis.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
                    if (!AxisStopFeedback.IsConfirmedStopped(status))
                        throw new InvalidOperationException("逻辑轴 '" + axis.Name + "' 停稳反馈未确认。");
                }
                EnsureConnectionSessionCurrent(session, "读取急停反馈");
                if (await UpdateEmergencyStopAlarmAsync(cancellationToken, resetSession: session).ConfigureAwait(false))
                    throw new InvalidOperationException("急停仍有效，不能清除报警。");
                cancellationToken.ThrowIfCancellationRequested();
                EnsureConnectionSessionCurrent(session, "清除报警");
                ExecuteOperatorIfCurrent(identityVersion, IdentityPermission.Run, () =>
                {
                    lock (_readSessionLock)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        if (isCurrentContext != null && !isCurrentContext())
                            throw new InvalidOperationException("当前设备已切换，不能清除原设备报警。");
                        if (_connectionSessionId != session || _safetyObservationVersion != observationVersion || _onlineSafetyInputsChanging)
                            throw new InvalidOperationException("连接或安全输入配置已变化，不能清除报警。");
                        EnsureAlarmContinuityTrusted();
                        if (!service.ClearRecoveredStopAlarm(EmergencyStopInputSource, EmergencyStopAlarm.Code, alarmVersion))
                            throw new InvalidOperationException("急停报警已变化，请重新查看。");
                    }
                });
                service.NotifyClearedStopAlarm();
            }
            finally { _commandLock.Release(); }
        }
    }
}
