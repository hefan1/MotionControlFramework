using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.TaskEngine.Checks
{
    internal static partial class MachineChecks
    {
        /// <summary>正式工位的具名动作失败须进入共享报警服务，供当前报警页定位。</summary>
        private static async Task DeviceActionFailureAlarm()
        {
            var device = Device();
            var action = new DeviceActionNode { Id = "close-grip", Name = "夹爪夹紧并确认", ActionId = "grip.close" };
            var task = TaskDefinition("GripCycle", action);
            var actions = new DeviceActionRegistry(new[] { "Vacuum" });
            actions.Register(new DeviceActionDescriptor("grip.close", "夹爪夹紧并确认",
                new DeviceActionParameterDescriptor[0], new[] { "Zone:Camera" }, new[] { "Vacuum" }),
                (context, token) => Task.FromException<DeviceActionResult>(new InvalidOperationException("夹紧反馈超时，输出保持")));
            var machine = new TaskMachineController(new TaskMachineConfiguration
            {
                MachineId = "Test01", Name = "动作报警检查",
                Stations = new List<StationTaskConfiguration> { Station("grip-station", task.TaskId, StationTaskMode.Once) }
            }, new[] { task }, device, actions: actions);
            try
            {
                machine.Reset(); machine.Start();
                await Until(() => machine.GetSnapshot().State == TaskMachineState.Faulted,
                    "具名动作失败没有使任务整机进入故障态。");
                var alarms = machine.AlarmService.Alarms.ToArray();
                CheckAssert.True(alarms.Length == 1 && alarms[0].Definition.Kind == MachineAlarmKind.StopMachine
                    && alarms[0].SourceName == "grip-station" && alarms[0].Definition.Code == "TASK_DEVICE_ACTION_FAILED"
                    && alarms[0].RequiresReset && !alarms[0].ConditionActive
                    && alarms[0].SourceConditionKey?.StartsWith("task-node:", StringComparison.Ordinal) == true
                    && alarms[0].Detail.Contains("GripCycle") && alarms[0].Detail.Contains("close-grip")
                    && alarms[0].Detail.Contains("grip.close") && alarms[0].Detail.Contains("夹紧反馈超时"),
                    "任务机故障只留在工位快照，当前报警服务缺少带工位、步骤和动作的停机记录。");
                CheckAssert.True(machine.GetSnapshot().Faults.Count == 1,
                    "任务机重复处理了自己发布的停机事件，导致相同工位故障再次收尾。");
                var conditions = (IMachineAlarmConditionContextService)machine.AlarmService;
                conditions.ReportConditionGroup(new[] { alarms[0].Definition }, "grip-station", true,
                    "同一工位另一动作失败", "task-node:another-call", null);
                conditions.ReportConditionGroup(new[] { alarms[0].Definition }, "grip-station", false,
                    "故障事件已结束，现场待核查", "task-node:another-call", null);
                CheckAssert.True(machine.AlarmService.Alarms.Count == 1
                    && machine.AlarmService.Alarms.Single().SourceConditionKey == null
                    && machine.GetSnapshot().Faults.Count == 1,
                    "同一工位多个动作故障的同码条件冲突或误把多调用定位为唯一工步。");
            }
            finally
            {
                // 反馈未知时资源应保持隔离；只终止本检查的内存工作线程，不伪造恢复。
                await machine.AbortAsync();
            }
        }

        /// <summary>操作员正常暂停使具名动作受控停止，不等于设备动作故障事件。</summary>
        private static async Task DeviceActionPauseDoesNotAlarm()
        {
            var device = Device();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var actions = new DeviceActionRegistry(new[] { "Vacuum" });
            actions.Register(new DeviceActionDescriptor("grip.close", "夹爪夹紧并确认",
                new DeviceActionParameterDescriptor[0], new[] { "Zone:Camera" }, new[] { "Vacuum" }),
                async (context, token) =>
                {
                    entered.TrySetResult(true);
                    while (!token.IsCancellationRequested) await Task.Delay(10).ConfigureAwait(false);
                    return DeviceActionResult.Stopped;
                });
            var task = TaskDefinition("GripCycle", new DeviceActionNode
                { Id = "close-grip", Name = "夹爪夹紧并确认", ActionId = "grip.close" });
            var machine = new TaskMachineController(new TaskMachineConfiguration
            {
                MachineId = "Test01", Name = "动作暂停检查",
                Stations = new List<StationTaskConfiguration> { Station("grip-station", task.TaskId, StationTaskMode.Once) }
            }, new[] { task }, device, actions: actions);
            try
            {
                machine.Reset(); machine.Start();
                await Until(() => entered.Task.IsCompleted, "具名动作尚未进入运行。");
                await Wait(machine.PauseAsync());
                CheckAssert.True(machine.AlarmService.Alarms.Count == 0,
                    "操作员正常暂停把已经确认停止的具名动作误报为停机报警。");
                machine.Reset(); machine.Start();
                await Until(() => machine.GetSnapshot().State == TaskMachineState.Faulted,
                    "被暂停中断的具名动作被重新发出，或没有明确拒绝继续。");
                CheckAssert.True(machine.AlarmService.Alarms.Any(alarm =>
                    alarm.Definition.Code == "TASK_DEVICE_ACTION_FAILED"
                    && alarm.Detail.Contains("不能在故障恢复后自动重发")),
                    "中断动作被拒绝续跑后，当前报警仍没有解释不可重发原因。");
            }
            finally { await machine.AbortAsync(); }
        }

        /// <summary>动作已失败且另一工位停轴失败时，报警仍须记录真实未确认状态。</summary>
        private static async Task DeviceActionAlarmWhenOtherStopFails()
        {
            var device = Device();
            var actionEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var failAction = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var actions = new DeviceActionRegistry(new[] { "Vacuum" });
            actions.Register(new DeviceActionDescriptor("grip.close", "夹爪夹紧并确认",
                new DeviceActionParameterDescriptor[0], new[] { "Zone:Camera" }, new[] { "Vacuum" }),
                async (context, token) =>
                {
                    actionEntered.TrySetResult(true);
                    await failAction.Task.ConfigureAwait(false);
                    throw new InvalidOperationException("夹紧反馈超时，输出保持");
                });
            var grip = TaskDefinition("GripCycle", new DeviceActionNode
                { Id = "close-grip", Name = "夹爪夹紧并确认", ActionId = "grip.close" });
            var other = TaskDefinition("OtherCycle", new DelayNode
                { Id = "other-wait", Name = "另一工位执行中", Milliseconds = 30000, TimeoutMs = 60000 });
            var machine = new TaskMachineController(new TaskMachineConfiguration
            {
                MachineId = "Test01", Name = "联动停轴失败检查",
                Stations = new List<StationTaskConfiguration>
                {
                    Station("grip-station", grip.TaskId, StationTaskMode.Once),
                    Station("other-station", other.TaskId, StationTaskMode.Once)
                }
            }, new[] { grip, other }, device, actions: actions);
            IDisposable stopFailure = null;
            try
            {
                machine.Reset(); machine.Start();
                await Until(() => actionEntered.Task.IsCompleted
                    && machine.GetSnapshot().Stations.Any(station => station.StationId == "other-station"
                        && station.Run != null && station.State == StationTaskState.Executing),
                    "动作和另一工位没有同时进入运行。");
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                var stations = (System.Collections.IEnumerable)typeof(TaskMachineController)
                    .GetField("_stations", flags).GetValue(machine);
                // 配置顺序固定为夹爪工位、另一工位；只给后者登记失败的停机回调。
                object otherStation = stations.Cast<object>().Last();
                var run = (TaskRun)otherStation.GetType().GetProperty("CurrentRun", flags).GetValue(otherStation);
                stopFailure = (IDisposable)typeof(TaskRun).GetMethod("RegisterPauseStopAction", flags)
                    .Invoke(run, new object[] { new Func<Task>(() => Task.FromException(
                        new InvalidOperationException("其他轴停止失败"))), null });
                failAction.TrySetResult(true);
                await Until(() => machine.GetSnapshot().State == TaskMachineState.Faulted,
                    "动作故障后的其他工位停轴失败未锁存整机。");
                await Until(() => machine.AlarmService.Alarms.Any(row =>
                    row.Definition.Code == "TASK_DEVICE_ACTION_FAILED"),
                    "停轴失败分支没有生成当前报警记录。");
                var alarm = machine.AlarmService.Alarms.Single(row =>
                    row.Definition.Code == "TASK_DEVICE_ACTION_FAILED");
                CheckAssert.True(alarm.Detail.Contains("夹紧反馈超时")
                    && alarm.Detail.Contains("其他轴停止失败") && alarm.Detail.Contains("停稳未确认")
                    && !machine.IsPauseSettlementConfirmed,
                    "停轴失败时报警未保留动作原因、停稳未知或恢复门禁。");
            }
            finally
            {
                failAction.TrySetResult(true);
                stopFailure?.Dispose();
                try { await machine.AbortAsync(); }
                catch (InvalidOperationException error) when (error.Message.Contains("其他轴停止失败")) { }
            }
        }
    }
}
