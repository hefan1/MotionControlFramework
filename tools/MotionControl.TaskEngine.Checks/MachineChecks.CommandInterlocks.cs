using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Resources;

namespace MotionControl.TaskEngine.Checks
{
    /// <summary>同会话故障恢复只重试当前命令，并重新读取设备条件。</summary>
    internal static partial class MachineChecks
    {
        internal static int RunCommandInterlockChecks()
        {
            int failures = 0;
            try { CommandInterlockRecovery().GetAwaiter().GetResult(); Console.WriteLine("[通过] 共享区域命令互锁恢复"); }
            catch (Exception error) { failures++; Console.Error.WriteLine("[失败] 共享区域命令互锁恢复\n" + error); }
            finally
            {
                foreach (var machine in Machines)
                    try { Wait(machine.CloseAsync()).GetAwaiter().GetResult(); }
                    catch (Exception error) { failures++; Console.Error.WriteLine("[失败] 命令互锁设备收尾：" + error); }
                Machines.Clear();
            }
            return failures;
        }

        private static async Task CommandInterlockRecovery()
        {
            var device = Device(); device.SetInput("PartReady", true);
            var prior = TaskFixtures.Move("prior"); prior.Target.Constant = "5"; prior.Profile.Speed = 100;
            var guarded = TaskFixtures.Move("guarded", "Y"); guarded.Profile.Speed = 100;
            guarded.CommandInterlock = new TaskInterlock {
                Inputs = new List<TaskInputInterlock> { new TaskInputInterlock { InputName = "PartReady", Expected = true } },
                Axes = new List<TaskAxisInterlock> { new TaskAxisInterlock { AxisName = "X", MinimumPosition = 5, MaximumPosition = 5 } }
            };
            var wait = new WaitInputNode { Id = "confirmed", Name = "确认来料", InputName = "PartReady", Expected = true,
                TimeoutAlarmCodes = new List<string> { "DEMO_SENSOR_TIMEOUT" } };
            var delay = new DelayNode { Id = "before-command", Name = "交接前等待", Milliseconds = 300, TimeoutMs = 2000 };
            var scope = new ResourceScopeNode { Id = "shared", Name = "占用共享区", TimeoutMs = 5000,
                Resources = new List<string> { "Axis:X", "Axis:Y", "Zone:Camera" },
                Body = Sequence("body", prior, wait, delay, guarded) };
            var machine = Machine(device, new[] { TaskDefinition("Transfer", scope) }, Station("transfer", "Transfer", StationTaskMode.Once));
            machine.Reset(); machine.Start();
            await Until(() => State(machine, "transfer").Run?.Nodes.Any(node => node.NodeId == "before-command"
                && node.State == TaskNodeState.Waiting) == true, "共享区内未进入命令前等待。");
            machine.Pause();
            await Until(() => machine.GetSnapshot().State == TaskMachineState.Paused, "暂停未确认。");
            device.SetInput("PartReady", null);
            machine.Reset(); machine.Start();
            await Until(() => machine.GetSnapshot().State == TaskMachineState.Faulted, "旧条件失效后没有报警停机。");
            var failed = State(machine, "transfer");
            CheckAssert.True(device.ReadAxis("X").AcceptedCommands == 1 && device.ReadAxis("Y").AcceptedCommands == 0
                && failed.Run.Nodes.Count(node => node.NodeId == "prior") == 1
                && device.ReadResources().Any(item => item.State == TaskResourceState.Held),
                "故障时没有保留已完成步骤或共享区域。");
            string guardedExecution = failed.Run.Nodes.Single(node => node.NodeId == "guarded").ExecutionId;
            device.SetInput("PartReady", true);
            machine.Reset(); machine.Start();
            await Until(() => State(machine, "transfer").CompletedCycles == 1, "条件恢复后原命令未完成。");
            var completed = State(machine, "transfer");
            CheckAssert.True(device.ReadAxis("X").AcceptedCommands == 1 && device.ReadAxis("Y").AcceptedCommands == 1
                && completed.Run.Nodes.Single(node => node.NodeId == "guarded").ExecutionId == guardedExecution
                && completed.Run.Nodes.Count(node => node.NodeId == "prior") == 1
                && device.ReadResources().Count == 0,
                "恢复时重放了已完成工步，或未复核当前条件。");
            await Wait(machine.CloseAsync()); Machines.Remove(machine);
        }
    }
}
