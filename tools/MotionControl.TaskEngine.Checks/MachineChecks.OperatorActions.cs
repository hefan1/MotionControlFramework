using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.TaskEngine.Checks
{
    internal static partial class MachineChecks
    {
        private static async Task OperatorActions()
        {
            var device = Device();
            TaskDefinition automatic = TaskDefinition("Auto", TaskFixtures.Delay("automatic"));
            TaskDefinition operation = TaskDefinition("Open", TaskFixtures.Delay("operation"));
            StationTaskConfiguration station = Station("station", automatic.TaskId, StationTaskMode.Once);
            station.OperatorActions = new List<StationOperatorActionConfiguration> {
                new StationOperatorActionConfiguration { ActionId = "open", Name = "夹具打开", TaskId = operation.TaskId }
            };
            var config = new TaskMachineConfiguration { MachineId = "Test01", Name = "按钮检查",
                Stations = new List<StationTaskConfiguration> { station } };
            CheckAssert.True(TaskMachineConfigurationValidator.Validate(config, new[] { automatic, operation }, device.Catalog).Count == 0,
                "合法的独立按钮任务被拒绝。");
            station.OperatorActions.Add(new StationOperatorActionConfiguration { ActionId = "OPEN", Name = "重复", TaskId = operation.TaskId });
            CheckAssert.True(TaskMachineConfigurationValidator.Validate(config, new[] { automatic, operation }, device.Catalog)
                .Any(issue => issue.Contains("重复")), "重复按钮标识未拒绝。");
            station.OperatorActions.RemoveAt(1);
            station.OperatorActions[0].TaskId = automatic.TaskId;
            CheckAssert.True(TaskMachineConfigurationValidator.Validate(config, new[] { automatic, operation }, device.Catalog)
                .Any(issue => issue.Contains("独立")), "自动生产任务被绑定为独立按钮。");
            TaskDefinition otherAutomatic = TaskDefinition("OtherAuto", TaskFixtures.Delay("other-automatic"));
            config.Stations.Add(Station("other", otherAutomatic.TaskId, StationTaskMode.Once));
            station.OperatorActions[0].TaskId = otherAutomatic.TaskId;
            CheckAssert.True(TaskMachineConfigurationValidator.Validate(config,
                new[] { automatic, operation, otherAutomatic }, device.Catalog)
                .Any(issue => issue.Contains("独立")), "其他工位的自动任务被绑定为独立按钮。");
            config.Stations.RemoveAt(1);
            station.OperatorActions[0].TaskId = operation.TaskId;

            var machine = new TaskMachineController(config, new[] { automatic, operation }, device);
            Machines.Add(machine);
            machine.Reset();
            TaskRunSnapshot first = await machine.ExecuteOperatorActionAsync("station", "open", publish => publish(),
                null, CancellationToken.None);
            CheckAssert.True(first.State == TaskRunState.Completed && machine.GetSnapshot().State == TaskMachineState.Ready
                && !machine.GetOperatorActionSnapshot().ReviewRequired, "按钮任务完成后未返回就绪。");
            TaskRunSnapshot second = await machine.ExecuteOperatorActionAsync("station", "open", publish => publish(),
                null, CancellationToken.None);
            CheckAssert.True(second.State == TaskRunState.Completed && first.RunId != second.RunId,
                "重复点击没有生成独立的任务运行。");
            bool blocked = false;
            try { await machine.ExecuteOperatorActionAsync("station", "open", _ => throw new InvalidOperationException("许可拒绝"),
                null, CancellationToken.None); }
            catch (InvalidOperationException) { blocked = true; }
            CheckAssert.True(blocked && machine.GetSnapshot().State == TaskMachineState.Ready
                && !machine.OperatorActionReviewRequired, "未发布的任务许可误动了设备或锁定会话。");

            operation.Root = new SequenceNode { Id = "root", Name = "独立操作",
                Children = new List<TaskNode> { new DelayNode { Id = "long", Name = "等待现场", Milliseconds = 5000,
                    TimeoutMs = 10000 } } };
            await machine.CloseAsync();
            Machines.Remove(machine);
            machine = new TaskMachineController(config, new[] { automatic, operation }, device);
            Machines.Add(machine);
            machine.Reset();
            Task<TaskRunSnapshot> running = machine.ExecuteOperatorActionAsync("station", "open", publish => publish(),
                null, CancellationToken.None);
            await Until(() => machine.GetOperatorActionSnapshot().Run?.Nodes.Any(node => node.NodeId == "long") == true,
                "独立操作任务没有进入等待步骤。");
            TaskRunSnapshot stopped = await machine.StopOperatorActionAsync();
            TaskRunSnapshot finished = await running;
            CheckAssert.True(stopped.State == TaskRunState.Cancelled && finished.RunId == stopped.RunId
                && machine.OperatorActionReviewRequired, "停止没有取消任务并保留待核查状态。");
            blocked = false;
            try { await machine.ExecuteOperatorActionAsync("station", "open", publish => publish(),
                null, CancellationToken.None); }
            catch (InvalidOperationException) { blocked = true; }
            CheckAssert.True(blocked, "待核查会话仍可重复运行按钮任务。");
        }
    }
}
