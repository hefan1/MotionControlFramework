using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Adapter.MotionCard.Virtual;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Safety;

namespace MotionControl.VirtualAdapter.Checks
{
    internal static partial class Program
    {
        private static async Task CheckPanelAlarmAsync(int port)
        {
            var axis = new AxisHardwareDefinition { Name = "Panel_X", ControllerId = "Panel", AxisNumber = 1, PositionTolerance = 0.01 };
            var input = new DigitalIoHardwareDefinition { Name = "Panel_EStop", ControllerId = "Panel", Channel = 44, ActiveHigh = true };
            var card = new VirtualMotionCard("Panel", new[] { axis }, new[] { input }, new DigitalIoHardwareDefinition[0], port, Path.Combine(DiagnosticsRoot, "panel-alarm"));
            var alarms = new MachineAlarmService();
            var historyStore = new MachineConfigurationStore(Path.Combine(DiagnosticsRoot, "alarm-history"));
            var history = new AlarmHistoryJournal(alarms, historyStore, "Panel");
            var runtime = new MachineRuntime(new MotionCardGroup(new IMotionCard[] { card }), new IStationFlow[0], alarms, new LogicalIoEmergencyStopStatus(card, input.Name));
            var identity = new LocalIdentityService(Path.Combine(DiagnosticsRoot, "identity"));
            identity.Setup("admin", "password", "recovery"); identity.Login("admin", "password"); runtime.OperatorIdentity = identity;
            var token = CancellationToken.None;
            try
            {
                await runtime.ConnectAsync(token);
                RequireCommandState(SendRaw(port, "{\"command\":\"setInput\",\"channel\":44,\"value\":true}").Contains("\"ok\":true"), "未能注入急停输入");
                await RequireCommandRejectedAsync(() => runtime.ResetAsync(token), "触发急停", "停机报警");
                RequireCommandState(alarms.Alarms.Any(x => x.Definition.Code == "EMERGENCY_STOP"), "未锁存真实采集的急停报警");
                await RequireCommandRejectedAsync(() => runtime.ClearEmergencyStopAlarmAsync(identity.CurrentSession.Version, token), "急停仍有效", "急停");
                var other = new MachineAlarmDefinition("PANEL_OTHER", "其他报警", MachineAlarmKind.StopMachine);
                alarms.ReportCondition(other, "其他工位", true, "仍有效");
                RequireCommandState(SendRaw(port, "{\"command\":\"setInput\",\"channel\":44,\"value\":false}").Contains("\"ok\":true"), "未能恢复急停输入");
                var beforeState = runtime.State;
                await runtime.ClearEmergencyStopAlarmAsync(identity.CurrentSession.Version, token);
                RequireCommandState(runtime.State == beforeState && alarms.Alarms.Any(x => x.Definition.Code == other.Code)
                    && !alarms.Alarms.Any(x => x.Definition.Code == "EMERGENCY_STOP"), "清警改变设备状态、其他报警或未清除目标");
                RequireCommandState(history.Close(TimeSpan.FromSeconds(5)).IsComplete, "清警历史未完成写入");
                using (var reader = new AlarmHistoryJournal(new MachineAlarmService(), historyStore, "Panel"))
                {
                    var entries = reader.ReadRecent(1, 100);
                    RequireCommandState(entries.Any(x => x.Code == "EMERGENCY_STOP" && x.Action == "发生")
                        && entries.Any(x => x.Code == "EMERGENCY_STOP" && x.Action == "清除报警"), "清警历史缺少发生或清除记录");
                }
                RequireCommandState(!(await card.Axes.Single().ReadStatusAsync(token)).Moving, "测试结束轴未停稳");
                alarms.ReportCondition(other, "其他工位", false, "已恢复");
                await runtime.ResetAsync(token);
                Console.WriteLine("[通过] 独立软件控制器急停输入的清警、实时条件与其他报警保留");
            }
            finally { history.Dispose(); if (card.IsConnected) await runtime.DisconnectAsync(token); }
        }
    }
}
