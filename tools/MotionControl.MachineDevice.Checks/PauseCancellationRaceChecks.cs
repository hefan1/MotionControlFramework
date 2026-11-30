using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Resources;

namespace MotionControl.MachineDevice.Checks
{
    internal static partial class Program
    {
        /// <summary>顶栏直接停轴可以先于排队的任务停轴回调；同步暂停标记必须覆盖这个交错。</summary>
        private static async Task PauseRequestMarkerPrecedesStopCallbackAsync()
        {
            var axis = new FakeAxis("X");
            var device = new FaultingDevice(CreateDevice(axis, new FakeLogicalIo(), out _, out _));
            var pollEntered = new ManualResetEventSlim(false);
            var releasePoll = new ManualResetEventSlim(false);
            int firstPoll = 0;
            device.BeforeIsMoveComplete = () =>
            {
                if (Interlocked.Exchange(ref firstPoll, 1) != 0) return;
                pollEntered.Set();
                if (!releasePoll.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("未释放完成采样。");
            };
            device.ClaimMachine(null);
            TaskRun run = new TaskExecutionEngine().Start(MoveTask(false), device);
            var callbackEntered = new ManualResetEventSlim(false);
            var releaseCallback = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                await WaitForAsync(() => pollEntered.IsSet, "运动未进入完成采样。");
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                object sync = typeof(TaskRun).GetField("_sync", flags).GetValue(run);
                lock (sync)
                {
                    var actions = (System.Collections.Generic.List<Func<Task>>)typeof(TaskRun).GetField("_pauseStopActions", flags).GetValue(run);
                    Func<Task> original = actions.Single();
                    actions[0] = async () =>
                    {
                        callbackEntered.Set();
                        await releaseCallback.Task.ConfigureAwait(false);
                        await original().ConfigureAwait(false);
                    };
                }
                Task pause = run.PauseAndWaitAsync();
                await WaitForAsync(() => callbackEntered.IsSet, "测试停轴回调未进入等待门。");
                await axis.StopAsync(MotionControl.Framework.Contracts.Motion.AxisStopMode.Controlled, CancellationToken.None);
                releasePoll.Set();
                await WaitForAsync(() => axis.StopCalls >= 2, "取消没有先于任务停轴回调进入节点收尾。");
                releaseCallback.SetResult(true);
                Ensure(await Task.WhenAny(pause, Task.Delay(2000)) == pause, "直接停轴后任务暂停未结算。");
                await pause;
                Ensure(run.GetSnapshot().PauseStatus == TaskPauseStatus.Confirmed && !run.Completion.IsCompleted,
                    "直接停轴发生在任务回调前时，任务错误地报告故障或完成。");
                int beforeResume = axis.MoveCalls;
                Ensure(run.Resume(), "已确认停止却不能继续原目标。");
                await WaitForAsync(() => axis.MoveCalls > beforeResume && axis.Moving, "继续后未重新接受原目标。");
                axis.Complete();
                await WaitForAsync(() => run.Completion.IsCompleted, "继续后原目标没有完成。");
                Ensure(run.GetSnapshot().State == TaskRunState.Completed && axis.Position == 10, "恢复后未到达原目标。");
            }
            finally
            {
                releasePoll.Set();
                releaseCallback.TrySetResult(true);
                if (!run.Completion.IsCompleted) run.Cancel();
                await WaitForAsync(() => run.Completion.IsCompleted, "交错测试收尾没有结束任务。");
                Ensure(!axis.Moving, "交错测试退出时轴仍在运动。");
                device.ReleaseMachine(null);
            }
        }

        /// <summary>取消恰在本轮完成采样内到达时，暂停仍须结束，继续仍须走完原目标。</summary>
        private static async Task PauseCancellationRaceAsync()
        {
            var axis = new FakeAxis("X");
            var device = new FaultingDevice(CreateDevice(axis, new FakeLogicalIo(), out _, out _));
            var pollEntered = new ManualResetEventSlim(false);
            var releasePoll = new ManualResetEventSlim(false);
            int firstPoll = 0;
            device.BeforeIsMoveComplete = () =>
            {
                if (Interlocked.Exchange(ref firstPoll, 1) != 0) return;
                pollEntered.Set();
                if (!releasePoll.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("未释放已进入的完成采样。");
            };
            device.ClaimMachine(null);
            TaskRun run = new TaskExecutionEngine().Start(MoveTask(false), device);
            try
            {
                await WaitForAsync(() => pollEntered.IsSet, "运动未进入完成采样。");
                Task pause = run.PauseAndWaitAsync();
                await WaitForAsync(() => axis.StopCalls > 0 && !axis.Moving, "暂停未停止真实任务设备的轴。");
                // 完成采样已越过 stoppedForPause 判断，此时允许它读到驱动取消结果。
                releasePoll.Set();
                Ensure(await Task.WhenAny(pause, Task.Delay(2000)) == pause, "轴已停稳且完成采样已取消，暂停仍未完成。");
                await pause;
                Ensure(run.GetSnapshot().PauseStatus == TaskPauseStatus.Confirmed, "暂停收尾未确认。");
                Ensure(!run.Completion.IsCompleted, "暂停中把未到目标的动作报告完成。");
                int acceptedBeforeResume = axis.MoveCalls;
                Ensure(run.Resume(), "停轴已确认但无法继续。");
                await WaitForAsync(() => axis.MoveCalls > acceptedBeforeResume && axis.Moving, "继续后没有重新接受原目标动作。");
                Ensure(!run.Completion.IsCompleted, "继续后未到目标便报告完成。");
                axis.Complete();
                await WaitForAsync(() => run.Completion.IsCompleted, "原目标完成后运行未结束。");
                Ensure(run.GetSnapshot().State == TaskRunState.Completed && axis.Position == 10, "继续未到达原固定目标。");
            }
            finally
            {
                releasePoll.Set();
                if (!run.Completion.IsCompleted) run.Cancel();
                await WaitForAsync(() => run.Completion.IsCompleted, "回归收尾没有结束任务。");
                Ensure(!axis.Moving, "回归退出时轴仍在运动。");
                device.ReleaseMachine(null);
            }
        }

        /// <summary>消费预期取消只解除故障交接，停止命令及有效停稳反馈仍是恢复的必要条件。</summary>
        private static async Task PauseCancellationWaitsForStopAsync(bool stopFails, bool unknownFeedback)
        {
            var stopGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var axis = new FakeAxis("X") { StopGate = stopGate };
            var device = new FaultingDevice(CreateDevice(axis, new FakeLogicalIo(), out _, out _));
            var pollEntered = new ManualResetEventSlim(false);
            var releasePoll = new ManualResetEventSlim(false);
            int firstPoll = 0;
            device.BeforeIsMoveComplete = () =>
            {
                if (Interlocked.Exchange(ref firstPoll, 1) != 0) return;
                pollEntered.Set();
                if (!releasePoll.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("未释放完成采样。");
            };
            device.ClaimMachine(null);
            TaskRun run = new TaskExecutionEngine().Start(MoveTask(false), device);
            try
            {
                await WaitForAsync(() => pollEntered.IsSet, "运动未进入完成采样。");
                Task pause = run.PauseAndWaitAsync();
                await WaitForAsync(() => axis.StopCalls > 0 && !axis.Moving, "取消尚未到达轴动作。");
                if (stopFails) axis.StopError = new InvalidOperationException("确定性停止失败");
                if (unknownFeedback) axis.ReportedVelocity = double.NaN;
                releasePoll.Set();
                // 轴动作任务已取消，但显式 StopAsync 仍未返回，暂停不能先报告成功。
                await Task.Delay(100);
                Ensure(!pause.IsCompleted && !run.Resume() && axis.MoveCalls == 1,
                    "停止命令未返回便完成暂停或允许了新运动。");
                stopGate.SetResult(true);
                Ensure(await Task.WhenAny(pause, Task.Delay(2000)) == pause, "取消采样后暂停收尾未结算。");
                if (stopFails || unknownFeedback)
                {
                    Exception failure = null;
                    try { await pause; } catch (Exception error) { failure = error; }
                    Ensure(failure != null && !run.Resume(), "停止失败或反馈未知却允许恢复。");
                    Ensure(device.ReadResources().Any(item => item.State == TaskResourceState.Blocked),
                        "停止失败或反馈未知没有隔离轴资源。");
                }
                else
                {
                    await pause;
                    Ensure(run.GetSnapshot().PauseStatus == TaskPauseStatus.Confirmed, "停止成功后仍未确认暂停。");
                }
            }
            finally
            {
                releasePoll.Set();
                stopGate.TrySetResult(true);
                if (!run.Completion.IsCompleted) run.Cancel();
                await WaitForAsync(() => run.Completion.IsCompleted, "边界检查收尾没有结束任务。");
                Ensure(!axis.Moving, "边界检查退出时轴仍在运动。");
                if (!stopFails && !unknownFeedback) device.ReleaseMachine(null);
            }
        }

        /// <summary>运行已暂停但原停轴回调尚未请求本动作停止时，独立的读取取消仍须作为故障。</summary>
        private static async Task PauseDoesNotSwallowUnrelatedCancellationAsync()
        {
            var axis = new FakeAxis("X");
            var device = new FaultingDevice(CreateDevice(axis, new FakeLogicalIo(), out _, out _));
            var pollEntered = new ManualResetEventSlim(false);
            var releasePoll = new ManualResetEventSlim(false);
            var callbackEntered = new ManualResetEventSlim(false);
            var releaseCallback = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            device.BeforeIsMoveComplete = () =>
            {
                pollEntered.Set();
                if (!releasePoll.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("未释放完成采样。");
            };
            device.CompletionReadError = new OperationCanceledException("独立设备读取被取消");
            device.ClaimMachine(null);
            TaskRun run = new TaskExecutionEngine().Start(MoveTask(false), device);
            try
            {
                await WaitForAsync(() => pollEntered.IsSet, "运动未进入完成采样。");
                const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
                object sync = typeof(TaskRun).GetField("_sync", flags).GetValue(run);
                lock (sync)
                {
                    var actions = (System.Collections.Generic.List<Func<Task>>)typeof(TaskRun).GetField("_pauseStopActions", flags).GetValue(run);
                    Func<Task> original = actions.Single();
                    actions[0] = async () =>
                    {
                        callbackEntered.Set();
                        await releaseCallback.Task;
                        await original();
                    };
                }
                Task pause = run.PauseAndWaitAsync();
                await WaitForAsync(() => callbackEntered.IsSet, "延迟暂停回调尚未进入。");
                // 暂停状态已成立，但这个动作的原停止回调仍被调度门阻塞。
                releasePoll.Set();
                await WaitForAsync(() => !axis.Moving, "其他取消没有进入节点异常收尾。");
                releaseCallback.SetResult(true);
                Ensure(await Task.WhenAny(pause, Task.Delay(2000)) == pause, "独立取消导致暂停收尾未结算。");
                await pause;
                await WaitForAsync(() => run.Completion.IsCompleted, "独立取消被错误吞成了可继续暂停。");
                Ensure(run.GetSnapshot().State == TaskRunState.Failed && run.GetSnapshot().Error.Message.Contains("独立设备读取被取消"),
                    "未由本动作暂停停止引起的取消没有保留原始故障。");
            }
            finally
            {
                releasePoll.Set();
                releaseCallback.TrySetResult(true);
                if (!run.Completion.IsCompleted) run.Cancel();
                await WaitForAsync(() => run.Completion.IsCompleted, "独立取消检查收尾没有结束任务。");
                Ensure(!axis.Moving, "独立取消检查退出时轴仍在运动。");
                device.ReleaseMachine(null);
            }
        }

        /// <summary>即使本动作已经收到停轴请求，独立读取取消也不能被误认为该动作的预期暂停取消。</summary>
        private static async Task PauseDoesNotSwallowCancellationAfterStopAsync()
        {
            var axis = new FakeAxis("X");
            var device = new FaultingDevice(CreateDevice(axis, new FakeLogicalIo(), out _, out _));
            var pollEntered = new ManualResetEventSlim(false);
            var releasePoll = new ManualResetEventSlim(false);
            device.BeforeIsMoveComplete = () =>
            {
                pollEntered.Set();
                if (!releasePoll.Wait(TimeSpan.FromSeconds(5))) throw new TimeoutException("未释放完成采样。");
            };
            device.CompletionReadError = new OperationCanceledException("停轴后独立设备读取被取消");
            device.ClaimMachine(null);
            TaskRun run = new TaskExecutionEngine().Start(MoveTask(false), device);
            try
            {
                await WaitForAsync(() => pollEntered.IsSet, "运动未进入完成采样。");
                Task pause = run.PauseAndWaitAsync();
                await WaitForAsync(() => axis.StopCalls > 0 && !axis.Moving, "暂停标记成立后尚未停止轴。");
                releasePoll.Set();
                Ensure(await Task.WhenAny(pause, Task.Delay(2000)) == pause, "停轴后独立取消导致暂停收尾未结算。");
                await pause;
                await WaitForAsync(() => run.Completion.IsCompleted, "停轴后独立取消被错误吞成了可继续暂停。");
                Ensure(run.GetSnapshot().State == TaskRunState.Failed && !run.Resume()
                    && run.GetSnapshot().Error.Message.Contains("停轴后独立设备读取被取消"),
                    "停轴后独立的读取取消没有保留故障或仍允许继续。");
            }
            finally
            {
                releasePoll.Set();
                if (!run.Completion.IsCompleted) run.Cancel();
                await WaitForAsync(() => run.Completion.IsCompleted, "停轴后独立取消检查收尾没有结束任务。");
                Ensure(!axis.Moving, "停轴后独立取消检查退出时轴仍在运动。");
                device.ReleaseMachine(null);
            }
        }
    }
}
