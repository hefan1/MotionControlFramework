using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Resources;

namespace MotionControl.TaskEngine.Execution
{
    /// <summary>执行真正的组级直线插补，不使用并发单轴命令模拟。</summary>
    internal sealed partial class TaskNodeExecutor
    {
        /// <summary>持有所有轴资源直至组动作结束；未能确认停止时隔离资源。</summary>
        private async Task CoordinatedMoveAsync(TaskExecutionScope scope, CoordinatedMoveNode node)
        {
            var device = _device as ITaskCoordinatedMotion;
            if (device == null || !device.SupportsCoordinatedMotion)
                throw new InvalidOperationException("当前设备未接入直线插补及组停止能力。");
            if (scope.CoordinatedMotionInterrupted)
                throw new InvalidOperationException("插补中断后尚未确认轨迹恢复条件，请核查现场并重新建立任务会话。");

            var names = new List<string>();
            foreach (AxisTarget target in node.Targets) names.Add("Axis:" + target.AxisName);
            TaskResourceRequest acquired = null;
            CancellationTokenSource motionCancel = null;
            IDisposable pauseRegistration = null;
            Task motion = null;
            int interrupted = 0;
            bool reportTimeout = false;
            bool completed = false;
            long? verifiedPauseVersion = null;
            var targets = new List<CoordinatedAxisTarget>();
            var start = new List<CoordinatedAxisTarget>();
            IReadOnlyList<CoordinatedAxisTarget> stopped = null;
            var recovery = _device as ITaskCoordinatedRecovery;
            var axisNames = new List<string>();
            foreach (AxisTarget target in node.Targets) axisNames.Add(target.AxisName);
            try
            {
                if (scope.ResourceLease == null) acquired = await AcquireAsync(scope, names).ConfigureAwait(false);
                else await scope.StepAsync(() => { foreach (string name in names) _device.Resources.RequireHeld(scope.ResourceLease, name); }).ConfigureAwait(false);

                await scope.StepAsync(() =>
                {
                    var variables = _device.ReadVariables();
                    foreach (AxisTarget target in node.Targets)
                    {
                        object value; string reason;
                        if (!TaskRuntimeValues.TryRead(target.Target, _device.Catalog, variables, out value, out reason))
                            throw new InvalidOperationException("插补目标无效：轴=" + target.AxisName + "。" + reason);
                        double position = TaskRuntimeValues.Number(value);
                        targets.Add(new CoordinatedAxisTarget(target.AxisName, position));
                        scope.AcceptedAxisTargets[target.AxisName] = position;
                        TaskAxisState state = _device.ReadAxis(target.AxisName);
                        if (state == null || !state.Enabled || !state.Homed || state.IsBusy || !string.IsNullOrEmpty(state.Alarm)
                            || double.IsNaN(state.Position) || double.IsInfinity(state.Position))
                            throw new InvalidOperationException("插补起点反馈或轴状态无效：" + target.AxisName);
                        start.Add(new CoordinatedAxisTarget(target.AxisName, state.Position));
                    }
                }).ConfigureAwait(false);

                while (!completed)
                {
                    interrupted = 0;
                    stopped = null;
                    await scope.SubmitCommandAsync(() =>
                    {
                        Action begin = () =>
                        {
                            motionCancel = CancellationTokenSource.CreateLinkedTokenSource(scope.Token);
                            CancellationToken token = motionCancel.Token;
                            motion = Task.Run(() => device.MoveLinearAbsoluteAsync(targets, ToAxisProfile(node.Profile), token));
                            pauseRegistration = _run.RegisterPauseStopAction(async () =>
                            {
                                Interlocked.Exchange(ref interrupted, 1);
                                motionCancel.Cancel();
                                try { await motion.ConfigureAwait(false); }
                                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                                if (recovery != null) stopped = await recovery.CaptureStoppedAsync(axisNames, CancellationToken.None).ConfigureAwait(false);
                            });
                        };
                        if (verifiedPauseVersion.HasValue)
                        {
                            if (!_run.TryCommitSample(verifiedPauseVersion.Value, begin))
                                throw new InvalidOperationException("插补恢复核验后暂停状态已变化，禁止使用过期核验结果。");
                        }
                        else begin();
                    }).ConfigureAwait(false);

                    while (!motion.IsCompleted)
                    {
                        await scope.StepAsync(() =>
                        {
                            ObserveAxes(scope, scope.AcceptedAxisTargets);
                            _run.Report(scope, TaskNodeState.Moving, "直线插补中，等待轴组到位。");
                        }).ConfigureAwait(false);
                        if (Interlocked.CompareExchange(ref interrupted, 0, 0) != 0) break;
                        await scope.NextPollAsync().ConfigureAwait(false);
                    }
                    if (Interlocked.CompareExchange(ref interrupted, 0, 0) != 0)
                    {
                        await _run.WaitForResumeAsync().ConfigureAwait(false);
                        if (recovery == null || stopped == null || stopped.Count != targets.Count)
                            throw new InvalidOperationException("插补停止位置或安全恢复条件无法确认，禁止自动重发。");
                        scope.CoordinatedMotionInterrupted = true;
                        long version = _run.PauseVersion;
                        await recovery.VerifyResumeAsync(start, stopped, targets, scope.Token).ConfigureAwait(false);
                        verifiedPauseVersion = version;
                        pauseRegistration?.Dispose(); pauseRegistration = null;
                        motionCancel.Dispose(); motionCancel = null;
                        motion = null;
                        continue;
                    }
                    await motion.ConfigureAwait(false);
                    if (Interlocked.CompareExchange(ref interrupted, 0, 0) != 0)
                        throw new InvalidOperationException("插补中途暂停；尚无法确认原轨迹恢复，禁止自动重发。");
                    completed = true;
                }
            }
            catch (TaskExecutionException error) when (error.FailureKind == TaskExecutionFailureKind.Timeout && node.TimeoutAlarmCodes != null && node.TimeoutAlarmCodes.Count > 0)
            {
                reportTimeout = true;
                throw;
            }
            finally
            {
                pauseRegistration?.Dispose();
                if (motion != null)
                {
                    if (!completed) scope.CoordinatedMotionInterrupted = true;
                    if (!motion.IsCompleted)
                    {
                        scope.CoordinatedMotionInterrupted = true;
                        motionCancel.Cancel();
                    }
                    try { await motion.ConfigureAwait(false); }
                    catch (OperationCanceledException) when (motionCancel.IsCancellationRequested) { }
                    catch (Exception error)
                    {
                        scope.CoordinatedMotionInterrupted = true;
                        _run.MarkUnconfirmedPauseFailure();
                        MotionFinish.BlockUnconfirmed(_device, acquired ?? scope.ResourceLease, string.Join(", ", names), error);
                        throw;
                    }
                }
                motionCancel?.Dispose();
                if (acquired != null) _device.Resources.Release(acquired);
                if (reportTimeout) ReportTimeoutAlarms(scope, node.TimeoutAlarmCodes, "直线插补超时。");
            }
        }
    }
}
