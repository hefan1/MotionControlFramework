using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Device.InMemory;
using MotionControl.TaskEngine.Execution;

namespace MotionControl.TaskEngine.Checks
{
    internal static partial class ExecutionChecks
    {
        /// <summary>构造只针对执行器生命周期的插补定义。</summary>
        private static CoordinatedMoveNode CoordinatedNode()
        {
            return new CoordinatedMoveNode { Id = "line", Name = "直线插补", TimeoutMs = 5000,
                Profile = TaskFixtures.Profile(), Targets = new List<AxisTarget> {
                    new AxisTarget { AxisName = "X", Target = TaskFixtures.Number("10") },
                    new AxisTarget { AxisName = "Y", Target = TaskFixtures.Number("5") } } };
        }

        /// <summary>启动测试替身；此替身不连接真实控制器。</summary>
        private static TaskRun StartCoordinated(CoordinatedTestDevice device)
        {
            TaskRun run = new TaskExecutionEngine().Start(TaskFixtures.Task(CoordinatedNode()), device);
            Runs.Add(run);
            return run;
        }

        /// <summary>暂停必须等停止完成；恢复只在设备验证后使用固定终点。</summary>
        private static async Task CoordinatedPauseResume()
        {
            var device = new CoordinatedTestDevice(Device());
            TaskRun run = StartCoordinated(device);
            await Until(() => device.Issued == 1, "插补未开始。");
            CheckAssert.True(run.Pause(), "无法暂停插补。");
            await Until(() => device.StopStarted, "暂停未触发组停止。");
            CheckAssert.True(run.GetSnapshot().PauseStatus == TaskPauseStatus.Pending, "停止未完成却显示暂停已确认。");
            CheckAssert.True(!run.Resume(), "组停止尚未完成就允许恢复。");
            device.AllowStop.TrySetResult(true);
            await Until(() => device.Captured, "未采集停止位置。");
            await Until(() => run.Resume(), "停稳后无法恢复。");
            Success(await Complete(run));
            CheckAssert.True(device.Issued == 2 && device.Verified == 1, "未核对后继续或重复调用错误。");
        }

        /// <summary>恢复条件失败时不得第二次发出插补。</summary>
        private static async Task CoordinatedResumeRejected()
        {
            var device = new CoordinatedTestDevice(Device()) { RejectResume = true };
            TaskRun run = StartCoordinated(device);
            await Until(() => device.Issued == 1, "插补未开始。");
            CheckAssert.True(run.Pause(), "无法暂停。");
            device.AllowStop.TrySetResult(true);
            await Until(() => device.Captured, "未采集停止位置。");
            await Until(() => run.Resume(), "无法恢复。");
            Failure(await Complete(run), "恢复核验失败");
            CheckAssert.True(device.Issued == 1, "恢复失败却再次下发。");
        }

        /// <summary>取消必须等待设备停止收尾，而非立即显示结束。</summary>
        private static async Task CoordinatedCancellation()
        {
            var device = new CoordinatedTestDevice(Device());
            TaskRun run = StartCoordinated(device);
            await Until(() => device.Issued == 1, "插补未开始。");
            run.Cancel();
            await Until(() => device.StopStarted, "取消未触发停止。");
            CheckAssert.True(!run.Completion.IsCompleted, "停止未完成就结束任务。");
            device.AllowStop.TrySetResult(true);
            CheckAssert.True((await Complete(run)).State == TaskRunState.Cancelled, "取消终态不正确。");
        }

        /// <summary>组停止失败必须让暂停报错且拒绝恢复。</summary>
        private static async Task CoordinatedStopFailed()
        {
            var device = new CoordinatedTestDevice(Device()) { StopFails = true };
            TaskRun run = StartCoordinated(device);
            await Until(() => device.Issued == 1, "插补未开始。");
            CheckAssert.True(run.Pause(), "无法暂停。");
            device.AllowStop.TrySetResult(true);
            try { await run.PauseAndWaitAsync(); throw new InvalidOperationException("停止失败却报告成功。"); }
            catch (InvalidOperationException error) { CheckAssert.True(error.Message.Contains("组停止失败"), "停止故障丢失。"); }
            CheckAssert.True(run.GetSnapshot().PauseStatus == TaskPauseStatus.Failed && run.GetSnapshot().PauseFailure.Contains("组停止失败"), "暂停失败状态或原因未公开。");
            CheckAssert.True(!run.Resume(), "停止失败却允许恢复。");
            run.Cancel();
            CheckAssert.True(run.GetSnapshot().PauseStatus == TaskPauseStatus.Failed
                && run.GetSnapshot().PauseFailure.Contains("组停止失败"), "取消后隐藏停止失败或原因。");
            TaskRunSnapshot terminal = await Complete(run);
            CheckAssert.True(terminal.PauseStatus == TaskPauseStatus.Failed
                && terminal.PauseFailure.Contains("组停止失败"), "终态隐藏未确认的停止故障。");
        }

        /// <summary>停止尚未确认即取消时，状态持续保留，结算之后才清除待确认提示。</summary>
        private static async Task CoordinatedCancelDuringPause()
        {
            var device = new CoordinatedTestDevice(Device());
            TaskRun run = StartCoordinated(device);
            await Until(() => device.Issued == 1, "插补未开始。");
            CheckAssert.True(run.Pause(), "暂停请求失败。");
            await Until(() => device.StopStarted, "停止未开始。");
            CheckAssert.True(run.Cancel(), "暂停期间取消失败。");
            CheckAssert.True(run.GetSnapshot().State == TaskRunState.Cancelling
                && run.GetSnapshot().PauseStatus == TaskPauseStatus.Pending, "取消后隐藏停止待确认状态。");
            device.AllowStop.TrySetResult(true);
            await Complete(run);
            await Until(() => run.GetSnapshot().PauseStatus == TaskPauseStatus.NotPaused, "停止完成后状态未结算。");
        }

        /// <summary>暂停版本改变后，恢复核验不得用于再次下发。</summary>
        private static async Task CoordinatedResumeInvalidated()
        {
            var device = new CoordinatedTestDevice(Device()) { HoldVerify = true };
            TaskRun run = StartCoordinated(device);
            await Until(() => device.Issued == 1, "插补未开始。");
            CheckAssert.True(run.Pause(), "第一次暂停失败。");
            device.AllowStop.TrySetResult(true);
            await Until(() => device.Captured, "未采集停止位置。");
            await Until(() => run.Resume(), "第一次恢复失败。");
            await Until(() => device.VerifyEntered, "未进入续行核验。");
            CheckAssert.True(run.Pause(), "核验期间不能再次暂停。");
            await run.PauseAndWaitAsync();
            CheckAssert.True(run.Resume(), "第二次暂停收尾后不能恢复。");
            device.AllowVerify.TrySetResult(true);
            Failure(await Complete(run), "过期核验结果");
            CheckAssert.True(device.Issued == 1, "使用了暂停前的过期核验结果下发。");
        }

        /// <summary>快速交错暂停、恢复后不得由旧请求重新进入暂停。</summary>
        private static async Task PauseResumeNoLatePause()
        {
            var delay = new DelayNode { Id = "long", Name = "等待", Milliseconds = 5000, TimeoutMs = 10000 };
            TaskRun run = Start(TaskFixtures.Task(delay), Device());
            await Until(() => HasNode(run, "long", TaskNodeState.Waiting), "等待步骤未启动。");
            for (int i = 0; i < 1000; i++)
            {
                CheckAssert.True(run.Pause(), "暂停状态异常。");
                await Until(() => run.Resume(), "暂停完成后未恢复。");
            }
            await Task.Delay(50);
            CheckAssert.True(run.GetSnapshot().State == TaskRunState.Running, "旧暂停请求在恢复后重新暂停。");
            run.Cancel(); await Complete(run);
        }

        /// <summary>注入可控异步动作，验证调用顺序，不模拟真实轨迹或运动卡。</summary>
        private sealed class CoordinatedTestDevice : NoRecordTaskDevice, ITaskCoordinatedMotion, ITaskCoordinatedRecovery
        {
            internal int Issued;
            internal int Verified;
            internal bool RejectResume;
            internal bool StopFails;
            internal bool HoldVerify;
            internal volatile bool VerifyEntered;
            internal readonly TaskCompletionSource<bool> AllowVerify = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal volatile bool StopStarted;
            internal volatile bool Captured;
            internal readonly TaskCompletionSource<bool> AllowStop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal CoordinatedTestDevice(InMemoryTaskDevice device) : base(device) { }
            public bool SupportsCoordinatedMotion => true;
            public async Task MoveLinearAbsoluteAsync(IReadOnlyList<CoordinatedAxisTarget> targets, AxisMotionProfile profile, CancellationToken token)
            {
                if (Interlocked.Increment(ref Issued) > 1) return;
                var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (token.Register(() => cancelled.TrySetResult(true))) await cancelled.Task.ConfigureAwait(false);
                StopStarted = true;
                await AllowStop.Task.ConfigureAwait(false);
                if (StopFails) throw new InvalidOperationException("组停止失败");
                token.ThrowIfCancellationRequested();
            }
            public Task<IReadOnlyList<CoordinatedAxisTarget>> CaptureStoppedAsync(IReadOnlyList<string> axes, CancellationToken token)
            {
                var values = new List<CoordinatedAxisTarget>();
                foreach (string name in axes) values.Add(new CoordinatedAxisTarget(name, 0));
                Captured = true;
                return Task.FromResult<IReadOnlyList<CoordinatedAxisTarget>>(values);
            }
            public async Task VerifyResumeAsync(IReadOnlyList<CoordinatedAxisTarget> start, IReadOnlyList<CoordinatedAxisTarget> stopped,
                IReadOnlyList<CoordinatedAxisTarget> targets, CancellationToken token)
            {
                Verified++;
                VerifyEntered = true;
                if (HoldVerify) await AllowVerify.Task.ConfigureAwait(false);
                if (RejectResume) throw new InvalidOperationException("恢复核验失败");
                CheckAssert.True(start.Count == 2 && stopped.Count == 2 && targets[0].Position == 10 && targets[1].Position == 5,
                    "恢复核验缺少固定起点、停止位置或目标。");
            }
        }
    }
}
