using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.MachineDevice;

namespace MotionControl.MachineDevice.Checks
{
    internal static partial class Program
    {
        private static void OperatorActionUsesManualTaskGate()
        {
            OperatorActionUsesManualTaskGateAsync().GetAwaiter().GetResult();
        }

        private static async Task OperatorActionUsesManualTaskGateAsync()
        {
            var axis = new FakeAxis("X");
            var io = new FakeLogicalIo();
            var temporary = CreateDevice(axis, io, out var variables, out MachineRuntime runtime);
            var group = (MotionCardGroup)typeof(MachineTaskDevice).GetField("_motionCards",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(temporary);
            string users = Path.Combine(Path.GetTempPath(), "motion-action-check-" + Guid.NewGuid().ToString("N"));
            var identity = new LocalIdentityService(users);
            identity.Setup("test-admin", "test-password", "test-recovery");
            identity.Login("test-admin", "test-password");
            runtime.OperatorIdentity = identity;
            await runtime.ConnectAsync(CancellationToken.None);
            await runtime.ResetAsync(CancellationToken.None);
            var device = new MachineTaskDevice(temporary.Catalog, group, io, variables, runtime,
                runtime.ConnectionSessionId.Value);
            TaskDefinition automatic = new TaskDefinition { TaskId = "Auto", Name = "自动工位",
                Root = new SequenceNode { Id = "root", Name = "自动周期", Children = new List<TaskNode> {
                    new DelayNode { Id = "delay", Name = "等待", Milliseconds = 10 } } } };
            TaskDefinition action = MoveTask(false);
            var station = new StationTaskConfiguration { StationId = "S1", Name = "工位", TaskId = automatic.TaskId,
                Enabled = true, Mode = StationTaskMode.Once,
                OperatorActions = new List<StationOperatorActionConfiguration> {
                    new StationOperatorActionConfiguration { ActionId = "move", Name = "定位", TaskId = action.TaskId }
                } };
            var machine = new TaskMachineController(new TaskMachineConfiguration { MachineId = "ActionCheck",
                Name = "按钮检查", Stations = new List<StationTaskConfiguration> { station } },
                new[] { automatic, action }, device, runtime.AlarmService);
            var operations = device.CreateOperations(machine);
            await operations.ResetAsync();
            long permission = runtime.CaptureOperatorPermission(IdentityPermission.Run);
            Task<TaskRunSnapshot> successful = operations.RunOperatorActionAsync("S1", "move", permission,
                null, CancellationToken.None);
            await WaitForAsync(() => axis.Moving, "按钮任务正常路径未开始运动。");
            axis.Complete();
            TaskRunSnapshot completed = await successful;
            Ensure(completed.State == TaskRunState.Completed && runtime.State == MachineRunState.Ready
                && !machine.OperatorActionReviewRequired && !machine.GetSnapshot().HasStarted,
                "独立按钮正常完成后未保持手动就绪，或误启动自动工位。");
            Task<TaskRunSnapshot> running = operations.RunOperatorActionAsync("S1", "move", permission,
                null, CancellationToken.None);
            await WaitForAsync(() => axis.Moving, "独立按钮任务没有驱动真实任务设备轴。");
            Ensure(runtime.State == MachineRunState.Ready && machine.GetSnapshot().HasStarted == false,
                "独立工位操作误进入自动生产流程。");
            await operations.StopOperatorActionAsync();
            bool cancelled = false;
            try { await running; }
            catch (OperationCanceledException) { cancelled = true; }
            Ensure(cancelled && axis.StopCalls > 0 && !axis.Moving && machine.OperatorActionReviewRequired,
                "顶栏停止没有取消按钮任务并确认轴停稳、保留核查。");
            Ensure(runtime.State == MachineRunState.Paused || runtime.State == MachineRunState.Alarmed,
                "操作停止后仍报告整机就绪。");
            await machine.CloseAsync();
        }
    }
}
