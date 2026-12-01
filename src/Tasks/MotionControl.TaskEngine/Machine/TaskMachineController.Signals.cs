using System;
using System.Threading;
using MotionControl.Framework.Contracts.Flow;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Execution;

namespace MotionControl.TaskEngine.Machine
{
    /// <summary>请求和完成两变量的四阶段交接，完成方不擅自清请求。</summary>
    public sealed partial class TaskMachineController
    {
        /// <summary>单请求工位在新的设备命令或变量提交前复核握手，不打断已经接受的运动采样和收尾。</summary>
        internal void RequireActiveSingleRequest(StationExecutionControl station)
        {
            if (station.Configuration.Mode != StationTaskMode.OnRequest || station.Configuration.AutomaticTasks != null) return;
            bool? request, completed;
            try { _device.ReadHandshake(station.Configuration.RequestVariable, station.Configuration.CompletedVariable, out request, out completed); }
            catch (Exception error)
            {
                throw new TaskRequestHandshakeException("工位 '" + station.Configuration.StationId
                    + "' 的交接反馈读取失败，未提交新动作：" + station.Configuration.RequestVariable
                    + " / " + station.Configuration.CompletedVariable + "。", error);
            }
            if (request != true || completed != false)
                throw new TaskRequestHandshakeException("工位 '" + station.Configuration.StationId
                    + "' 的交接反馈已变化，未提交新动作：" + station.Configuration.RequestVariable + "=" + Show(request)
                    + "；" + station.Configuration.CompletedVariable + "=" + Show(completed) + "。");
        }

        /// <summary>尚在执行原周期的单请求工位，恢复前必须仍持有原请求；完成交接阶段不重放任务。</summary>
        private void ValidateSingleRequestResumeState()
        {
            // 单步入口已有按 AuthorizedDebugRun 核对的续跑许可；未授权步骤不应提前要求请求成立。
            if (_isStepDebug) return;
            foreach (StationExecutionControl station in _stations)
                if (station.Configuration.Enabled && station.CurrentRun != null)
                    RequireActiveSingleRequest(station);
        }

        /// <summary>旧完成为 true 时先等待请求复归，不把上一周期信号当作新请求。</summary>
        private async Task WaitRequestAsync(StationExecutionControl station, CancellationToken token)
        {
            bool accepted = false;
            while (!accepted)
            {
                await StepAsync(() =>
                {
                    bool? request, completed;
                    _device.ReadHandshake(station.Configuration.RequestVariable, station.Configuration.CompletedVariable, out request, out completed);
                    station.TransitionTo(StationTaskState.WaitingRequest, "等待请求：" + station.Configuration.RequestVariable + "=" + Show(request)
                        + "；" + station.Configuration.CompletedVariable + "=" + Show(completed));
                    string reasonCode = !request.HasValue || !completed.HasValue ? "handshake.unknown"
                        : completed.Value ? (request.Value ? "handshake.wait_request_reset" : "handshake.wait_completion_reset")
                        : request.Value ? "handshake.request_ready" : "handshake.wait_request";
                    station.Diagnostics = DescribeHandshake(station, request, completed,
                        expectedRequest: completed != true, expectedCompletion: completed == true, sampled: true, reasonCode: reasonCode);
                    if (request == false && completed == true)
                        _device.TryClearCompletion(station.Configuration.RequestVariable, station.Configuration.CompletedVariable);
                    else accepted = request == true && completed == false;
                }, token).ConfigureAwait(false);
                if (!accepted) await Task.Delay(10, token).ConfigureAwait(false);
            }
        }

        /// <summary>动作成功后发布完成；提前撤销请求会锁存故障，恢复只重做交接，不重做已完成动作。</summary>
        private async Task CompleteRequestAsync(StationExecutionControl station, CancellationToken token)
        {
            bool published = false;
            while (!published)
            {
                await StepAsync(() => published = _device.TryPublishCompletion(
                    station.Configuration.RequestVariable, station.Configuration.CompletedVariable), token).ConfigureAwait(false);
                if (!published)
                {
                    var error = new TaskExecutionException(station.Configuration.TaskId, "__handshake", null,
                        "交接请求在完成前被撤销或无效：" + station.Configuration.RequestVariable + "。请恢复请求后复位启动；不会重做已完成动作。");
                    station.Diagnostics = DescribeHandshake(station, null, null, expectedRequest: true,
                        expectedCompletion: false, sampled: false, reasonCode: "handshake.publish_not_accepted").WithFailure(error);
                    Task permit = await ReportNodeFaultAsync(station, error).ConfigureAwait(false);
                    await StationExecutionControl.WaitSignalAsync(permit, token).ConfigureAwait(false);
                }
            }
            bool cleared = false;
            while (!cleared)
            {
                await StepAsync(() =>
                {
                    // 复归由原子条件更新决定，监控附加读取失败不改变交接结果。
                    cleared = _device.TryClearCompletion(station.Configuration.RequestVariable, station.Configuration.CompletedVariable);
                    station.TransitionTo(StationTaskState.WaitingRequest, cleared ? "交接已复归。"
                        : "已完成，等待请求方清除 " + station.Configuration.RequestVariable + " 后复归完成信号。");
                    string sampleError = null;
                    bool? request = null;
                    bool? completed = null;
                    try
                    {
                        _device.ReadHandshake(station.Configuration.RequestVariable, station.Configuration.CompletedVariable,
                            out request, out completed);
                    }
                    catch (Exception error)
                    {
                        request = completed = null;
                        sampleError = error.GetBaseException().Message;
                    }
                    station.Diagnostics = DescribeHandshake(station, request, completed, expectedRequest: false,
                        expectedCompletion: !cleared, sampled: true,
                        reasonCode: cleared ? "handshake.reset_complete" : "handshake.wait_request_reset_after_completion", sampleError: sampleError);
                }, token).ConfigureAwait(false);
                if (!cleared) await Task.Delay(10, token).ConfigureAwait(false);
            }
        }

        /// <summary>分别保存请求与完成两个对象；未实际读取的阶段不补造布尔值。</summary>
        private static TaskStepDiagnostics DescribeHandshake(StationExecutionControl station, bool? request,
            bool? completed, bool expectedRequest, bool expectedCompletion, bool sampled, string reasonCode,
            string sampleError = null, string requestVariable = null, string completedVariable = null)
        {
            requestVariable = requestVariable ?? station.Configuration.RequestVariable;
            completedVariable = completedVariable ?? station.Configuration.CompletedVariable;
            StationValueQuality requestQuality = sampleError != null ? StationValueQuality.ReadFailed : !sampled ? StationValueQuality.NotProvided
                : request.HasValue ? StationValueQuality.Good : StationValueQuality.Unknown;
            StationValueQuality completedQuality = sampleError != null ? StationValueQuality.ReadFailed : !sampled ? StationValueQuality.NotProvided
                : completed.HasValue ? StationValueQuality.Good : StationValueQuality.Unknown;
            string detail = sampleError ?? station.Detail;
            var items = new[] {
                new StationWaitItem(StationWaitKind.Handshake, reasonCode, StationObjectKind.Variable,
                    requestVariable, requestVariable,
                    expectedRequest.ToString(), request?.ToString(), requestQuality,
                    sampled && request.HasValue ? (bool?)(request.Value == expectedRequest) : null,
                    description: detail),
                new StationWaitItem(StationWaitKind.Handshake, reasonCode, StationObjectKind.Variable,
                    completedVariable, completedVariable,
                    expectedCompletion.ToString(), completed?.ToString(), completedQuality,
                    sampled && completed.HasValue ? (bool?)(completed.Value == expectedCompletion) : null, description: detail) };
            return new TaskStepDiagnostics(detail, waitKind: StationWaitKind.Handshake,
                reasonCode: reasonCode, waitItems: items);
        }

        /// <summary>未知信号单独显示，不当作 OFF。</summary>
        private static string Show(bool? value)
        {
            return value.HasValue ? value.Value.ToString() : "未知";
        }
    }
}
