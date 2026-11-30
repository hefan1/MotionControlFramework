using System;
using System.Linq;
using System.Threading;
using MotionControl.Framework.Contracts.Alarms;

namespace MotionControl.Framework.Runtime.Machine
{
    /// <summary>单机运行时中的报警响应和状态转换处理。</summary>
    public sealed partial class MachineRuntime
    {
        /// <summary>停机报警立即锁定整机；任务执行器订阅同一报警源并受控停轴。</summary>
        private void OnStopAlarmRaised(object sender, MachineAlarmRaisedEventArgs eventArgs)
        {
            if (!_alarmService.HasLatchedStopAlarm)
            {
                return;
            }

            // 停机报警可能改变机构或现场条件，之前的准备标记沿用资格立即失效。
            lock (_preparationSync) _preparationRecordReusable = false;
            var alarmError = CreateStopAlarmError(eventArgs.Alarm, null);
            if (IsClearing)
            {
                SetClearanceStatus(MachineRunState.Alarmed, alarmError);
                _ = StopClearanceAfterAlarmAsync();
                return;
            }
            if (IsPreparing)
            {
                SetStatus(MachineRunState.Alarmed, "设备准备期间触发停机报警", alarmError);
                // 先同步取消已发布的准备许可；停止命令随后等待命令锁时不允许准备继续发动作。
                CancellationTokenSource preparation = RequestPreparationStop();
                if (preparation != null) _ = StopPreparationAfterAlarmAsync(preparation);
                return;
            }
            lock (_statusLock)
            {
                if (_state == MachineRunState.Disconnected)
                {
                    return;
                }

                ApplyStateTransition(MachineRunState.Alarmed, "触发停机报警", alarmError);
            }
            RaiseStatusChanged();
        }

        /// <summary>将报警服务的变化事件转发给界面。</summary>
        private void OnAlarmsChanged(object sender, EventArgs eventArgs)
        {
            var alarmsChanged = AlarmsChanged;
            if (alarmsChanged != null)
            {
                alarmsChanged(this, EventArgs.Empty);
            }
        }

        /// <summary>检查启动条件并把设备状态切换到运行或报警。</summary>
        private void SetRunningIfNoStopAlarm(string reason)
        {
            var hasStopAlarm = false;

            lock (_statusLock)
            {
                if (_state != MachineRunState.Ready)
                {
                    throw new InvalidOperationException(
                        "启动前必须先成功复位设备。当前状态：" + _state + "。");
                }

                if (_alarmService.HasLatchedStopAlarm)
                {
                    hasStopAlarm = true;
                    ApplyStateTransition(MachineRunState.Alarmed, "停机报警阻止启动", CreateStopAlarmError(GetFirstStopAlarm(), null));
                }
                else
                {
                    ApplyStateTransition(MachineRunState.Running, reason);
                }
            }

            RaiseStatusChanged();

            if (hasStopAlarm)
            {
                throw new InvalidOperationException("存在尚未复位的停机报警，设备不能启动。");
            }
        }

        /// <summary>返回当前最先找到的停机报警记录。</summary>
        private MachineAlarmRecord GetFirstStopAlarm()
        {
            return _alarmService.Alarms.FirstOrDefault(
                alarm => alarm.Definition.Kind == MachineAlarmKind.StopMachine);
        }

        /// <summary>根据停机报警记录创建带设备定位信息的异常。</summary>
        private static Exception CreateStopAlarmError(MachineAlarmRecord alarm, Exception innerError)
        {
            if (alarm == null)
            {
                return new InvalidOperationException("存在尚未复位的停机报警，整机不能继续运行。", innerError);
            }

            var message = "停机报警 '" + alarm.SourceName + "/" + alarm.Definition.Code
                + "'：" + alarm.Definition.Message + "。整机已请求暂停。";
            if (!string.IsNullOrWhiteSpace(alarm.Detail))
            {
                message += " " + alarm.Detail;
            }

            return new InvalidOperationException(message, innerError);
        }
    }
}
