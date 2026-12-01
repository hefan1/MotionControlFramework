using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Resources;

namespace MotionControl.TaskEngine.Execution
{
    internal sealed partial class TaskNodeExecutor
    {
        private async Task CoordinatedPathAsync(TaskExecutionScope scope, CoordinatedPathNode node)
        {
            if (scope.CoordinatedMotionInterrupted)
                throw new InvalidOperationException("多段轨迹已中断，部分运动和边界输出可能已经发生；禁止自动重放，请核查现场并重新建立任务会话。");
            var device = _device as ITaskCoordinatedPathMotion;
            if (device == null || !device.SupportsCoordinatedPathMotion) throw new NotSupportedException("当前设备未接入多段轨迹和组停止能力。");
            var names = node.ResourceNames().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            TaskResourceRequest acquired = null;
            IDisposable inFlight = null, pauseStop = null;
            CancellationTokenSource cancel = null;
            Task operation = null;
            bool started = false, completed = false;
            bool reportTimeout = false;
            int interrupted = 0, blocked = 0;
            var stopRequest = new TaskPathStopRequest();
            void Block(string reason)
            {
                if (Interlocked.Exchange(ref blocked, 1) != 0) return;
                var lease = acquired ?? scope.ResourceLease;
                if (lease != null) _device.Resources.Block(lease, reason);
            }
            try
            {
                acquired = await AcquireActionResourcesAsync(scope, names).ConfigureAwait(false);
                cancel = CancellationTokenSource.CreateLinkedTokenSource(scope.Token);
                CancellationToken token = cancel.Token;
                await scope.SubmitCommandAsync(() =>
                {
                    inFlight = _run.RegisterInFlightOperation();
                    started = true;
                    operation = Task.Run(() => device.ExecuteTaskPathAsync(node, stopRequest, token));
                    pauseStop = _run.RegisterPauseStopAction(async () =>
                    {
                        lock (cancel)
                            if (!operation.IsCompleted) { Interlocked.Exchange(ref interrupted, 1); scope.CoordinatedMotionInterrupted = true; cancel.Cancel(); }
                        try { await operation.ConfigureAwait(false); }
                        catch (OperationCanceledException) when (token.IsCancellationRequested || stopRequest.IsRequested) { }
                        catch (Exception error) { Block("路径停止收尾未确认：" + error.Message); _run.MarkUnconfirmedPauseFailure(); throw; }
                        if (Volatile.Read(ref interrupted) != 0) Block("轨迹已受控停止；部分运动和边界输出可能已发生，不能自动重放，请核查现场。");
                    }, () =>
                    {
                        if (!operation.IsCompleted)
                        {
                            Interlocked.Exchange(ref interrupted, 1);
                            scope.CoordinatedMotionInterrupted = true;
                            stopRequest.RequestStop();
                        }
                    });
                }).ConfigureAwait(false);
                while (!operation.IsCompleted)
                {
                    await Task.WhenAny(operation, Task.Delay(10)).ConfigureAwait(false);
                    if (stopRequest.IsRequested) lock (cancel) cancel.Cancel();
                    scope.Token.ThrowIfCancellationRequested();
                    scope.RequireTimeBudget();
                }
                await operation.ConfigureAwait(false);
                if (Volatile.Read(ref interrupted) != 0) throw new InvalidOperationException("多段轨迹被暂停中断，禁止自动重放运动和边界输出。");
                completed = true;
                pauseStop.Dispose(); pauseStop = null;
                inFlight.Dispose(); inFlight = null;
                await scope.StepAsync(() => scope.Diagnostics = new TaskStepDiagnostics("全部路径段、到位停稳与边界输出均已确认。")).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                reportTimeout = error is TaskExecutionException timeout && timeout.FailureKind == TaskExecutionFailureKind.Timeout
                    && timeout.NodeId == node.Id && node.TimeoutAlarmCodes != null && node.TimeoutAlarmCodes.Count > 0;
                if (started && !completed)
                {
                    scope.CoordinatedMotionInterrupted = true;
                    lock (cancel) cancel.Cancel();
                    if (operation != null)
                    {
                        try { await operation.ConfigureAwait(false); }
                        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                        catch (Exception settleError)
                        {
                            Block("轨迹失败或停止收尾未确认；禁止自动重放：" + settleError.Message);
                            scope.RetainFailureHandoff(inFlight); inFlight = null;
                            throw new AggregateException("轨迹失败，轴与输出资源保留待核查。", error, settleError);
                        }
                    }
                    Block("轨迹已中断；已有运动和边界输出不能自动重放，请核查现场。" + error.Message);
                    if (!(error is OperationCanceledException && scope.Token.IsCancellationRequested))
                    { scope.RetainFailureHandoff(inFlight); inFlight = null; }
                    if (error is OperationCanceledException && !scope.Token.IsCancellationRequested)
                        throw new InvalidOperationException("多段轨迹已受控停止；部分运动和边界输出可能已经发生，禁止自动重放，请核查现场并重新建立任务会话。", error);
                }
                throw;
            }
            finally
            {
                pauseStop?.Dispose(); inFlight?.Dispose();
                if (cancel != null) lock (cancel) cancel.Dispose();
                if (acquired != null) _device.Resources.Release(acquired);
                if (reportTimeout) ReportTimeoutAlarms(scope, node.TimeoutAlarmCodes, "多段轨迹执行超时；已执行运动与边界输出禁止自动重放，请核查现场。");
            }
        }
    }
}
