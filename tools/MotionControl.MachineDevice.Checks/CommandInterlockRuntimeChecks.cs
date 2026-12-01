using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.MachineDevice;

namespace MotionControl.MachineDevice.Checks
{
    /// <summary>不依赖界面轮询，检查正式任务执行器与整机运行状态同会话收尾。</summary>
    internal static partial class Program
    {
        private static async Task CommandInterlockFaultUpdatesRuntimeAndResumesAsync()
        {
            var axis = new FakeAxis("X");
            var io = new FakeLogicalIo { InputValue = true };
            var temporary = CreateDevice(axis, io, out var variables, out MachineRuntime runtime);
            var group = (MotionCardGroup)typeof(MachineTaskDevice).GetField("_motionCards",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(temporary);
            await runtime.ConnectAsync(CancellationToken.None);
            await runtime.ResetAsync(CancellationToken.None);
            var device = new MachineTaskDevice(temporary.Catalog, group, io, variables, runtime,
                runtime.ConnectionSessionId.Value);
            var task = new TaskDefinition
            {
                TaskId = "GuardedCycle", Name = "命令前反馈复核",
                Root = new SequenceNode
                {
                    Id = "root", Name = "交接流程", Children = new List<TaskNode>
                    {
                        new SetOutputNode { Id = "prior", Name = "先完成夹持", OutputName = "Vacuum", Value = true },
                        new DelayNode { Id = "handoff", Name = "交接等待", Milliseconds = 300 },
                        new MoveAxisNode
                        {
                            Id = "guarded", Name = "确认后定位", AxisName = "X", Mode = TaskMoveMode.Absolute,
                            Target = new TaskValueBinding { Source = TaskValueSource.Constant,
                                DataType = MotionControl.Framework.Contracts.Variables.DeviceVariableType.Number, Constant = "10" },
                            Profile = new TaskMotionProfile { Speed = 10, Acceleration = 100, Deceleration = 100 },
                            CommandInterlock = new TaskInterlock
                            {
                                Inputs = new List<TaskInputInterlock>
                                {
                                    new TaskInputInterlock { InputName = "Sensor", Expected = true }
                                }
                            }
                        }
                    }
                }
            };
            var configuration = new TaskMachineConfiguration
            {
                MachineId = "GuardedCycle", Name = "命令互锁整机状态",
                Stations = new List<StationTaskConfiguration>
                {
                    new StationTaskConfiguration { StationId = "S1", Name = "上料工位", TaskId = task.TaskId,
                        Enabled = true, Mode = StationTaskMode.Once }
                }
            };
            var machine = new TaskMachineController(configuration, new[] { task }, device, runtime.AlarmService);
            var operations = device.CreateOperations(machine);
            Exception failure = null;
            try
            {
                await operations.ResetAsync();
                await operations.StartAsync();
                await WaitForAsync(() => io.OutputWrites == 1 && machine.GetSnapshot().Stations[0].Run?.Nodes
                    .Any(node => node.NodeId == "handoff" && node.State == TaskNodeState.Waiting) == true,
                    "前一步未完成或未进入命令前交接等待。");
                io.InputValue = false;
                await WaitForAsync(() => machine.GetSnapshot().State == TaskMachineState.Faulted,
                    "命令互锁失效后任务整机未进入故障状态。");
                await WaitForAsync(() => runtime.State == MachineRunState.Alarmed,
                    "任务整机已 Faulted，但 Runtime 仍为 " + runtime.State + "；正式 Host 不应依赖界面定时器同步报警。");
                Ensure(axis.MoveCalls == 0 && io.OutputWrites == 1,
                    "互锁失效后仍下发定位命令，或重复执行已完成输出。");

                io.InputValue = true;
                await operations.ResetAsync();
                await operations.StartAsync();
                await WaitForAsync(() => axis.Moving, "反馈恢复后当前定位步骤未续跑。");
                Ensure(io.OutputWrites == 1 && axis.MoveCalls == 1,
                    "同会话续跑重放了先前夹持动作，或重复发出定位命令。");
                axis.Complete();
                await WaitForAsync(() => machine.GetSnapshot().Stations[0].CompletedCycles == 1,
                    "恢复后的定位动作未完成本周期。");
                Ensure(io.OutputWrites == 1 && axis.MoveCalls == 1,
                    "完成当前动作后重播了先前动作。");
            }
            catch (Exception error) { failure = error; throw; }
            finally
            {
                // 失败检查也要收尾；清理异常不能遮盖最初的不一致状态。
                try
                {
                    if (runtime.State == MachineRunState.Running || runtime.State == MachineRunState.Pausing)
                        await operations.AbortAsync();
                    else if (failure == null) await operations.PauseAsync();
                    await machine.CloseAsync();
                }
                catch when (failure != null) { }
            }
        }
    }
}
