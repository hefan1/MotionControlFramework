using System;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Execution;

namespace MotionControl.TaskEngine.Machine
{
    /// <summary>活动请求丢失时不能在原调用栈内重试可能已部分执行的动作。</summary>
    internal sealed class MultiRequestHandshakeException : InvalidOperationException
    {
        internal MultiRequestHandshakeException(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>一个工位的多个独立请求共享一名执行 worker，动作按绑定顺序串行，完成反馈分别复归。</summary>
    public sealed partial class TaskMachineController
    {
        /// <summary>每次受控步骤提交前复核当前请求；设备级互锁仍负责动作瞬间和持续运动的现场准入。</summary>
        internal void RequireActiveMultiRequest(StationExecutionControl station)
        {
            StationAutomaticTaskConfiguration binding = station.ActiveBinding;
            if (binding == null) return;
            bool? request, completed;
            try { _device.ReadHandshake(binding.RequestVariable, binding.CompletedVariable, out request, out completed); }
            catch (Exception error)
            {
                throw new MultiRequestHandshakeException("工位 '" + station.Configuration.StationId + "' 的自动任务 '"
                    + binding.Name + "' 活动请求读取失败；未执行下一步骤。", error);
            }
            if (request != true || completed != false)
                throw new MultiRequestHandshakeException("工位 '" + station.Configuration.StationId + "' 的自动任务 '"
                    + binding.Name + "' 活动请求或完成反馈已变化："
                    + binding.RequestVariable + "=" + Show(request) + "；"
                    + binding.CompletedVariable + "=" + Show(completed) + "。未执行下一步骤。");
        }

        /// <summary>首次启动不能把上次异常退出残留的高电平当作新请求。</summary>
        private void ValidateMultiRequestInitialState()
        {
            foreach (StationExecutionControl station in _stations.Where(item =>
                item.Configuration.Enabled && item.Configuration.AutomaticTasks != null))
            {
                foreach (StationAutomaticTaskConfiguration binding in station.Configuration.AutomaticTasks)
                {
                    bool? request, completed;
                    try { _device.ReadHandshake(binding.RequestVariable, binding.CompletedVariable, out request, out completed); }
                    catch (Exception error)
                    {
                        throw new InvalidOperationException("工位 '" + station.Configuration.StationId + "' 的自动任务 '"
                            + binding.Name + "' 无法读取请求与完成反馈。", error);
                    }
                    if (request != false || completed != false)
                        throw new InvalidOperationException("工位 '" + station.Configuration.StationId + "' 的自动任务 '"
                            + binding.Name + "' 请求与完成反馈须先确认复归为低电平，再启动新会话。当前 "
                            + binding.RequestVariable + "=" + Show(request) + "；"
                            + binding.CompletedVariable + "=" + Show(completed) + "。");
                }
            }
        }

        /// <summary>暂停或同会话报警后先复核原活动请求，再给已暂停的任务执行器放行。</summary>
        private void ValidateMultiRequestResumeState()
        {
            foreach (StationExecutionControl station in _stations.Where(item =>
                item.Configuration.Enabled && item.Configuration.AutomaticTasks != null))
            {
                foreach (StationAutomaticTaskConfiguration binding in station.Configuration.AutomaticTasks)
                {
                    if (!string.Equals(station.ActiveBinding?.BindingId, binding.BindingId, StringComparison.OrdinalIgnoreCase)
                        && !station.PendingCompletionBindingIds.Contains(binding.BindingId)) continue;
                    bool? request, completed;
                    try { _device.ReadHandshake(binding.RequestVariable, binding.CompletedVariable, out request, out completed); }
                    catch (Exception error)
                    {
                        throw new InvalidOperationException("工位 '" + station.Configuration.StationId + "' 的自动任务 '"
                            + binding.Name + "' 恢复前无法读取请求与完成反馈。", error);
                    }
                    bool active = string.Equals(station.ActiveBinding?.BindingId, binding.BindingId, StringComparison.OrdinalIgnoreCase);
                    if (active && (request != true || completed != false)
                        || station.PendingCompletionBindingIds.Contains(binding.BindingId) && completed != true)
                        throw new InvalidOperationException("工位 '" + station.Configuration.StationId + "' 的自动任务 '"
                            + binding.Name + "' 恢复前交接反馈与保留的请求不一致："
                            + binding.RequestVariable + "=" + Show(request) + "；"
                            + binding.CompletedVariable + "=" + Show(completed) + "。未继续动作。");
                }
            }
        }

        /// <summary>轮询所有绑定；已完成的请求不阻挡另一任务进入工位。</summary>
        private async Task<StationAutomaticTaskConfiguration> WaitMultiRequestAsync(StationExecutionControl station,
            CancellationToken token)
        {
            while (true)
            {
                StationAutomaticTaskConfiguration selected = null;
                await StepAsync(() =>
                {
                    long now = Stopwatch.GetTimestamp();
                    StationAutomaticTaskConfiguration waiting = null;
                    bool? waitingRequest = null, waitingCompleted = null;
                    foreach (StationAutomaticTaskConfiguration binding in station.Configuration.AutomaticTasks)
                    {
                        _device.ReadHandshake(binding.RequestVariable, binding.CompletedVariable,
                            out bool? request, out bool? completed);
                        if (request == null || completed == null)
                            throw new InvalidOperationException("工位 '" + station.Configuration.StationId + "' 的自动任务 '"
                                + binding.Name + "' 请求或完成反馈未知，不能继续调度。");

                        if (station.PendingCompletionBindingIds.Contains(binding.BindingId))
                        {
                            if (completed != true)
                                throw new InvalidOperationException("工位 '" + station.Configuration.StationId + "' 的自动任务 '"
                                    + binding.Name + "' 已发布的完成反馈异常消失，须核查现场。");
                            if (request == false && _device.TryClearCompletion(binding.RequestVariable, binding.CompletedVariable))
                                station.PendingCompletionBindingIds.Remove(binding.BindingId);
                        }
                        else
                        {
                            if (completed != false)
                                throw new InvalidOperationException("工位 '" + station.Configuration.StationId + "' 的自动任务 '"
                                    + binding.Name + "' 出现未由本会话发布的完成反馈，须核查现场。");
                            if (request == true && selected == null
                                && (!station.NextEligibleTimestamp.TryGetValue(binding.BindingId, out long readyAt) || now >= readyAt))
                                selected = binding;
                        }
                        if (waiting == null)
                        {
                            waiting = binding;
                            waitingRequest = request;
                            waitingCompleted = completed;
                        }
                    }
                    if (selected != null)
                    {
                        station.TransitionTo(StationTaskState.WaitingRequest, "已接收自动任务请求：" + selected.Name + "。");
                        station.Diagnostics = DescribeHandshake(station, true, false, true, false, true,
                            "handshake.request_ready", requestVariable: selected.RequestVariable,
                            completedVariable: selected.CompletedVariable);
                    }
                    else if (waiting != null)
                    {
                        station.TransitionTo(StationTaskState.WaitingRequest,
                            "等待自动任务请求；" + waiting.Name + "：" + waiting.RequestVariable + "=" + Show(waitingRequest)
                            + "，" + waiting.CompletedVariable + "=" + Show(waitingCompleted) + "。");
                        station.Diagnostics = DescribeHandshake(station, waitingRequest, waitingCompleted, false,
                            station.PendingCompletionBindingIds.Contains(waiting.BindingId), true, "handshake.wait_request",
                            requestVariable: waiting.RequestVariable, completedVariable: waiting.CompletedVariable);
                    }
                }, token).ConfigureAwait(false);
                if (selected != null) return selected;
                await Task.Delay(10, token).ConfigureAwait(false);
            }
        }

        /// <summary>执行期间持续核对原请求，并让其他已完成绑定及时复归；反馈异常先停机，不推进下一步骤。</summary>
        private Task MonitorMultiRequestDuringRunAsync(StationExecutionControl station,
            StationAutomaticTaskConfiguration active, CancellationToken token)
        {
            return StepAsync(() =>
            {
                foreach (StationAutomaticTaskConfiguration binding in station.Configuration.AutomaticTasks)
                {
                    if (!ReferenceEquals(binding, active)
                        && !station.PendingCompletionBindingIds.Contains(binding.BindingId)) continue;
                    _device.ReadHandshake(binding.RequestVariable, binding.CompletedVariable,
                        out bool? request, out bool? completed);
                    if (request == null || completed == null)
                        throw new InvalidOperationException("工位 '" + station.Configuration.StationId + "' 的自动任务 '"
                            + binding.Name + "' 执行期间握手反馈未知，须停止并核查。");
                    if (ReferenceEquals(binding, active))
                    {
                        if (request != true || completed != false)
                            throw new InvalidOperationException("工位 '" + station.Configuration.StationId + "' 的自动任务 '"
                                + binding.Name + "' 执行期间请求撤销或完成反馈异常，须停止并核查。");
                    }
                    else
                    {
                        if (completed != true)
                            throw new InvalidOperationException("工位 '" + station.Configuration.StationId + "' 的自动任务 '"
                                + binding.Name + "' 已发布的完成反馈异常消失，须停止并核查。");
                        if (request == false && _device.TryClearCompletion(binding.RequestVariable, binding.CompletedVariable))
                            station.PendingCompletionBindingIds.Remove(binding.BindingId);
                    }
                }
            }, token);
        }

        /// <summary>只提交当前绑定的完成反馈；即使同工位其他绑定尚未复归，也可继续受理新请求。</summary>
        private async Task PublishMultiCompletionAsync(StationExecutionControl station,
            StationAutomaticTaskConfiguration binding, CancellationToken token)
        {
            while (true)
            {
                bool published = false;
                await StepAsync(() =>
                {
                    published = _device.TryPublishCompletion(binding.RequestVariable, binding.CompletedVariable);
                    if (!published) return;
                    station.PendingCompletionBindingIds.Add(binding.BindingId);
                    station.NextEligibleTimestamp[binding.BindingId] = Stopwatch.GetTimestamp()
                        + (long)station.Configuration.CycleIntervalMs * Stopwatch.Frequency / 1000;
                    station.ActiveBinding = null;
                    station.TransitionTo(StationTaskState.WaitingRequest,
                        "自动任务 '" + binding.Name + "' 已完成；等待请求复归，可处理其他请求。");
                    station.Diagnostics = DescribeHandshake(station, true, true, true, true, false,
                        "handshake.wait_request_reset_after_completion", requestVariable: binding.RequestVariable,
                        completedVariable: binding.CompletedVariable);
                }, token).ConfigureAwait(false);
                if (published) return;
                var error = new TaskExecutionException(binding.TaskId, "__handshake", null,
                    "自动任务 '" + binding.Name + "' 的请求在完成前被撤销或反馈无效："
                    + binding.RequestVariable + "。恢复只重新提交完成反馈，不重做已完成动作。");
                station.Diagnostics = DescribeHandshake(station, null, null, true, false, false,
                    "handshake.publish_not_accepted", requestVariable: binding.RequestVariable,
                    completedVariable: binding.CompletedVariable).WithFailure(error);
                Task permit = await ReportNodeFaultAsync(station, error).ConfigureAwait(false);
                await StationExecutionControl.WaitSignalAsync(permit, token).ConfigureAwait(false);
            }
        }
    }
}
