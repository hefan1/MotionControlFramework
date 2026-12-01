using System;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Resources;

namespace MotionControl.TaskEngine.Execution
{
    internal sealed partial class TaskNodeExecutor
    {
        /// <summary>取得所需资源后执行显式 handler；取消和暂停必须等待它报告收尾，未知反馈隔离资源。</summary>
        private async Task DeviceActionAsync(TaskExecutionScope scope, DeviceActionNode node)
        {
            if (scope.DeviceActionInterrupted)
            {
                // 上次正常暂停本身不报故障；人员再次要求继续时，此节点仍无法证明
                // 可以安全重发，因此把本次拒绝作为具名动作故障报告。
                scope.DeviceActionStoppedForPause = false;
                throw new InvalidOperationException("具名动作曾被中断，不能在故障恢复后自动重发：" + node.ActionId);
            }
            if (_actions == null || !_actions.TryGet(node.ActionId, out DeviceActionRegistration registration))
                throw new InvalidOperationException("具名动作没有已登记 handler：" + node.ActionId);
            string parameterError = registration.Descriptor.CheckParameters(node.Parameters);
            if (parameterError != null) throw new InvalidOperationException(parameterError);
            var resources = registration.Descriptor.ResolveResources(node.Parameters);
            TaskResourceRequest acquired = null;
            IDisposable inFlight = null;
            IDisposable pauseStop = null;
            Task<DeviceActionResult> operation = null;
            DeviceActionResult result = null;
            CancellationTokenSource actionCancellation = null;
            int blocked = 0;
            bool started = false;
            try
            {
                acquired = await AcquireActionResourcesAsync(scope, resources).ConfigureAwait(false);
                actionCancellation = CancellationTokenSource.CreateLinkedTokenSource(scope.Token);
                await scope.SubmitCommandAsync(() =>
                {
                    inFlight = _run.RegisterInFlightOperation();
                    started = true;
                    operation = registration.Handler(new DeviceActionContext(_device, scope.TaskId, node.Id,
                        new System.Collections.ObjectModel.ReadOnlyDictionary<string, string>(node.Parameters)), actionCancellation.Token);
                    if (operation == null) throw new InvalidOperationException("具名动作 handler 未返回收尾任务：" + node.ActionId);
                    pauseStop = _run.RegisterPauseStopAction(async () =>
                    {
                        // PauseAsync 可先快照本回调，再在线程池执行。动作恰好完成时，
                        // 主路径可能已经释放取消源；检查与释放须在同一锁内完成。
                        lock (actionCancellation)
                        {
                            if (!operation.IsCompleted)
                            {
                                scope.DeviceActionInterrupted = true;
                                actionCancellation.Cancel();
                            }
                        }
                        DeviceActionResult stopped;
                        try { stopped = await operation.ConfigureAwait(false); }
                        catch (TaskMoveCleanupPendingException pending)
                        {
                            MarkUnconfirmed(scope, acquired, ref blocked, pending);
                            await pending.PendingCleanup.ConfigureAwait(false);
                            throw;
                        }
                        catch (Exception error)
                        {
                            MarkUnconfirmed(scope, acquired, ref blocked, error);
                            throw;
                        }
                        if (stopped == null || stopped.Outcome == DeviceActionOutcome.Unconfirmed)
                        {
                            var error = new InvalidOperationException("具名动作暂停收尾未确认：" + node.ActionId + "，" + stopped?.Detail);
                            MarkUnconfirmed(scope, acquired, ref blocked, error);
                            throw error;
                        }
                    });
                }).ConfigureAwait(false);

                while (!operation.IsCompleted)
                {
                    await Task.WhenAny(operation, Task.Delay(10)).ConfigureAwait(false);
                    if (!operation.IsCompleted)
                    {
                        scope.Token.ThrowIfCancellationRequested();
                        scope.RequireTimeBudget();
                    }
                }
                result = await operation.ConfigureAwait(false);
                if (result == null || result.Outcome == DeviceActionOutcome.Unconfirmed)
                    throw new InvalidOperationException("具名动作反馈未确认：" + node.ActionId + "，" + result?.Detail);
                if (result.Outcome == DeviceActionOutcome.Stopped)
                {
                    scope.DeviceActionStoppedForPause = scope.DeviceActionInterrupted;
                    scope.DeviceActionInterrupted = true;
                    if (scope.Token.IsCancellationRequested) throw new OperationCanceledException(scope.Token);
                    throw new InvalidOperationException("具名动作已停止，未完成工序：" + node.ActionId);
                }
                if (scope.Token.IsCancellationRequested) throw new OperationCanceledException(scope.Token);
                pauseStop.Dispose(); pauseStop = null;
                inFlight.Dispose(); inFlight = null;
                await scope.StepAsync(() => scope.Diagnostics = new TaskStepDiagnostics("设备动作反馈已确认：" + node.ActionId)).ConfigureAwait(false);
            }
            catch (TaskMoveCleanupPendingException pending)
            {
                MarkUnconfirmed(scope, acquired, ref blocked, pending);
                try { await pending.PendingCleanup.ConfigureAwait(false); }
                catch (Exception cleanupError) { throw new AggregateException("具名动作停止及后台收尾均失败：" + node.ActionId, pending, cleanupError); }
                throw;
            }
            catch (Exception error)
            {
                if (started && operation != null && !operation.IsCompleted)
                {
                    scope.DeviceActionInterrupted = true;
                    actionCancellation.Cancel();
                    try { result = await operation.ConfigureAwait(false); }
                    catch (TaskMoveCleanupPendingException pending)
                    {
                        MarkUnconfirmed(scope, acquired, ref blocked, pending);
                        try { await pending.PendingCleanup.ConfigureAwait(false); }
                        catch (Exception cleanupError) { throw new AggregateException("具名动作中断及后台收尾均失败：" + node.ActionId, error, pending, cleanupError); }
                        throw new AggregateException("具名动作中断后停止未确认：" + node.ActionId, error, pending);
                    }
                    catch (Exception settleError)
                    {
                        MarkUnconfirmed(scope, acquired, ref blocked, settleError);
                        throw new AggregateException("具名动作中断后停止未确认：" + node.ActionId, error, settleError);
                    }
                }
                if (started && (result == null || result.Outcome == DeviceActionOutcome.Unconfirmed)
                    && !(error is TaskMoveRejectedBeforeCommandException))
                    MarkUnconfirmed(scope, acquired, ref blocked, error);
                if (started && !(error is OperationCanceledException && result?.Outcome == DeviceActionOutcome.Stopped))
                {
                    scope.RetainFailureHandoff(inFlight);
                    inFlight = null;
                }
                throw;
            }
            finally
            {
                pauseStop?.Dispose();
                inFlight?.Dispose();
                if (actionCancellation != null)
                    lock (actionCancellation) actionCancellation.Dispose();
                if (acquired != null) _device.Resources.Release(acquired);
            }
        }

        /// <summary>资源状态不明时只隔离一次；没有资源的动作仍锁存未确认暂停结果。</summary>
        private void MarkUnconfirmed(TaskExecutionScope scope, TaskResourceRequest acquired, ref int blocked, Exception error)
        {
            if (Interlocked.Exchange(ref blocked, 1) != 0) return;
            _run.MarkUnconfirmedPauseFailure();
            TaskResourceRequest uncertain = acquired ?? scope.ResourceLease;
            if (uncertain != null)
                _device.Resources.Block(uncertain, "具名动作状态未确认：" + scope.Node.Name + "，" + error.Message);
        }
    }
}
