using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Preparation.Checks
{
    internal static partial class Program
    {
        private static async Task PanelAlarmChecksAsync()
        {
            var f = new Fixture();
            var identity = new LocalIdentityService(Path.Combine(Path.GetTempPath(), "panel-alarm-" + Guid.NewGuid().ToString("N")));
            identity.Setup("admin", "password", "recovery"); identity.Login("admin", "password");
            f.Runtime.OperatorIdentity = identity;
            await f.ConnectAsync();
            var emergency = new MachineAlarmDefinition("EMERGENCY_STOP", "急停输入已触发或无法读取", MachineAlarmKind.StopMachine);
            var other = new MachineAlarmDefinition("OTHER", "其他停机报警", MachineAlarmKind.StopMachine);
            f.Runtime.AlarmService.ReportCondition(emergency, "整机急停输入", true, "急停");
            f.Runtime.AlarmService.ReportCondition(other, "其他来源", true, "原因仍在");
            f.Safety.Active = true;
            await RejectAsync(() => f.Runtime.ClearEmergencyStopAlarmAsync(identity.CurrentSession.Version, CancellationToken.None), "急停仍有效时不得清除。");
            Ensure(f.Runtime.AlarmService.Alarms.Count == 2, "拒绝时应保留所有报警。");
            f.Safety.Active = false;
            await f.Runtime.ClearEmergencyStopAlarmAsync(identity.CurrentSession.Version, CancellationToken.None);
            Ensure(f.Runtime.AlarmService.Alarms.Count == 1 && f.Runtime.AlarmService.Alarms.Single().Definition.Code == "OTHER", "只清除已核实恢复的急停报警。");
            Ensure(f.Axis.ResetCount == 0 && f.Flow.ResetCount == 0, "清警不得复位轴或工位。");
            await RejectAsync(() => f.Runtime.ClearEmergencyStopAlarmAsync(identity.CurrentSession.Version, CancellationToken.None), "没有急停报警时不得报告清除成功。");
            f.Runtime.AlarmService.ReportCondition(emergency, "整机急停输入", true, "急停");
            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); f.Safety.NextRead = pending;
            long oldVersion = identity.CurrentSession.Version;
            Task clear = f.Runtime.ClearEmergencyStopAlarmAsync(oldVersion, CancellationToken.None);
            identity.Logout(oldVersion); pending.SetResult(false);
            await RejectAsync(() => clear, "采样期间身份变更不得清除。");
            Ensure(f.Runtime.AlarmService.Alarms.Any(x => x.Definition.Code == "EMERGENCY_STOP"), "身份变化应保留报警。");
            identity.Login("admin", "password");
            f.Axis.Moving = true;
            await RejectAsync(() => f.Runtime.ClearEmergencyStopAlarmAsync(identity.CurrentSession.Version, CancellationToken.None), "轴未停稳时不得清除。");
            f.Axis.Moving = false;
            var failedRead = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); failedRead.SetException(new IOException("安全输入读取失败")); f.Safety.NextRead = failedRead;
            await RejectAsync(() => f.Runtime.ClearEmergencyStopAlarmAsync(identity.CurrentSession.Version, CancellationToken.None), "急停反馈未知时不得清除。");
            Ensure(f.Runtime.AlarmService.Alarms.Any(x => x.Definition.Code == "EMERGENCY_STOP"), "反馈未知应保留报警。");
            var newAlarm = new MachineAlarmDefinition("NEW", "采样期间报警", MachineAlarmKind.StopMachine);
            var readGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); f.Safety.NextRead = readGate;
            Task stale = f.Runtime.ClearEmergencyStopAlarmAsync(identity.CurrentSession.Version, CancellationToken.None);
            f.Runtime.AlarmService.ReportCondition(newAlarm, "其他来源", true, "短时报警");
            f.Runtime.AlarmService.ReportCondition(newAlarm, "其他来源", false, "已恢复");
            readGate.SetResult(false);
            await RejectAsync(() => stale, "采样期间出现新报警不得沿用旧采样。");
            Ensure(f.Runtime.AlarmService.Alarms.Any(x => x.Definition.Code == "EMERGENCY_STOP"), "报警并发变化应保留目标记录。");
            var contextRead = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously); f.Safety.NextRead = contextRead;
            bool current = true;
            Task changedContext = f.Runtime.ClearEmergencyStopAlarmAsync(identity.CurrentSession.Version, CancellationToken.None, () => current);
            current = false; contextRead.SetResult(false);
            await RejectAsync(() => changedContext, "采样期间窗口运行时改变不得清除旧设备报警。");
            Ensure(f.Runtime.AlarmService.Alarms.Any(x => x.Definition.Code == "EMERGENCY_STOP"), "窗口切换后应保留旧报警。");
        }
    }
}
