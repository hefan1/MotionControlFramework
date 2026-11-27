using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Execution;

namespace MotionControl.TaskEngine.Machine
{
    /// <summary>单步模式沿用生产执行器，仅给实际工位流程增加逐步授权。</summary>
    public sealed partial class TaskMachineController
    {
        /// <summary>首次启动决定本会话是否等待工步授权，暂停和复位不会切换方式。</summary>
        private bool _isStepDebug;
        /// <summary>单步续跑校验期间发生再次暂停或报警时，已读取的交接结果作废。</summary>
        private long _debugPauseVersion;

        /// <summary>复位后进入调试或继续同一调试会话，尚未授权的步骤不执行。</summary>
        public void StartStepDebug()
        {
            StartCore(true, ReadStepDebugResumeCheck());
        }

        /// <summary>先完成调试交接采样，再在最终许可提交时进入调用方并发门禁。</summary>
        public void StartStepDebug(Action<Action> publishGuard)
        { StartCore(true, ReadStepDebugResumeCheck(), publishGuard); }

        /// <summary>正式 Host 在 Runtime 进入运行状态之前检查是否仍可继续原调试步骤。</summary>
        public void ValidateStepDebugStartPrerequisites()
        {
            var resume = ReadStepDebugResumeCheck();
            lock (_sync) RequireSameStepDebugResume(resume);
        }

        /// <summary>在锁外只复核已获许可但尚未完成的请求工位，持有的调试步骤不会因为准备校验而运行。</summary>
        private StepDebugResumeCheck ReadStepDebugResumeCheck()
        {
            StepDebugResumeCheck resume;
            lock (_sync)
            {
                ValidateStartState(true);
                resume = new StepDebugResumeCheck(_debugPauseVersion, _stations.Where(station =>
                    station.Configuration.Mode == StationTaskMode.OnRequest && station.AuthorizedDebugRun != null)
                    .ToDictionary(station => station, station => station.AuthorizedDebugRun));
            }
            foreach (var entry in resume.AuthorizedRuns) VerifyDebugRequest(entry.Key);
            return resume;
        }

        /// <summary>在整机锁内排除采样期间被停止、重新暂停或被替换的原运行。</summary>
        private void RequireSameStepDebugResume(StepDebugResumeCheck resume)
        {
            ValidateStartState(true);
            if (resume.PauseVersion != _debugPauseVersion || resume.AuthorizedRuns.Any(entry =>
                !ReferenceEquals(entry.Key.AuthorizedDebugRun, entry.Value) || !ReferenceEquals(entry.Key.CurrentRun, entry.Value)))
                throw new InvalidOperationException("调试工位在交接核对过程中发生变化，请重新确认整机状态后继续。");
        }

        /// <summary>授权指定工位当前实际等待的一个步骤，无缓冲队列；动作完成和等待原因通过快照观察。</summary>
        public void ReleaseDebugStep(string stationId, string expectedStepId)
        { ReleaseDebugStep(stationId, expectedStepId, null); }

        /// <summary>在最终步骤许可处复核外部停止代次和人工会话。</summary>
        public void ReleaseDebugStep(string stationId, string expectedStepId, Action<Action> publishGuard)
        {
            StationExecutionControl station;
            lock (_sync)
            {
                station = AllStations().FirstOrDefault(item => string.Equals(item.Configuration.StationId, stationId, StringComparison.OrdinalIgnoreCase));
                RequireDebugStep(station, expectedStepId);
            }

            // 点击前可能已等待很久，重新采样触发协议。读回不占整机状态锁，暂停和终止可以先推进。
            if (station.Configuration.Mode == StationTaskMode.OnRequest) VerifyDebugRequest(station);

            lock (_sync)
            {
                PendingTaskDebugStep pending = RequireDebugStep(station, expectedStepId);
                var startGate = AlarmService as IMachineAlarmStartGate;
                if (startGate == null)
                    throw new InvalidOperationException("报警服务无法核对步骤执行许可。");
                startGate.ExecuteWhenNoStopAlarm(() =>
                {
                    Action publish = () =>
                    {
                        station.PendingDebugStep = null;
                        station.AuthorizedDebugRun = station.CurrentRun;
                        station.Detail = "已授权执行：" + pending.NodeName;
                        pending.Release.TrySetResult(true);
                    };
                    if (publishGuard == null) publish(); else publishGuard(publish);
                });
            }
        }

        /// <summary>有效请求须持续为真且完成为假；采样期间不持整机锁。</summary>
        private void VerifyDebugRequest(StationExecutionControl station)
        {
            _device.ReadHandshake(station.Configuration.RequestVariable, station.Configuration.CompletedVariable,
                out bool? request, out bool? completed);
            if (request != true || completed != false)
                throw new InvalidOperationException("工位 '" + station.Configuration.StationId + "' 的交接请求或完成信号已变化或无效，未执行步骤。"
                    + station.Configuration.RequestVariable + "=" + Show(request) + "；"
                    + station.Configuration.CompletedVariable + "=" + Show(completed));
        }

        /// <summary>调用方持有整机锁，依据当前模式、状态和单次标识验证执行许可。</summary>
        private PendingTaskDebugStep RequireDebugStep(StationExecutionControl station, string expectedStepId)
        {
            RequireOpen();
            if (!_isStepDebug || _state != TaskMachineState.Running)
                throw new InvalidOperationException("当前会话没有处于可执行的单步调试状态。");
            var pending = station?.PendingDebugStep;
            if (pending == null || !string.Equals(expectedStepId, pending.PermissionId, StringComparison.Ordinal))
                throw new InvalidOperationException("工位的待执行步骤已变化，请刷新查看后重新选择。");
            return pending;
        }

        /// <summary>在节点计时开始前挂起等待，保留调用栈和设备所有权；取消时清除本次许可。</summary>
        internal async Task<bool> WaitForDebugStepAsync(StationExecutionControl station, TaskRun run, TaskNode node, CancellationToken token)
        {
            PendingTaskDebugStep pending;
            lock (_sync)
            {
                if (!_isStepDebug) return false;
                token.ThrowIfCancellationRequested();
                pending = new PendingTaskDebugStep(node, NewSignal());
                station.PendingDebugStep = pending;
                station.Detail = "等待执行步骤：" + node.Name;
                run.SetDebugStepWaiting(true);
            }
            try
            {
                await StationExecutionControl.WaitSignalAsync(pending.Release.Task, token).ConfigureAwait(false);
                return true;
            }
            finally
            {
                lock (_sync)
                {
                    if (ReferenceEquals(station.PendingDebugStep, pending)) station.PendingDebugStep = null;
                    if (token.IsCancellationRequested && ReferenceEquals(station.AuthorizedDebugRun, run)) station.AuthorizedDebugRun = null;
                    run.SetDebugStepWaiting(false);
                }
            }
        }

        /// <summary>完成、取消或失败退出后，后续恢复不再复核这个已经结束的步骤。</summary>
        internal void FinishDebugStep(StationExecutionControl station, TaskRun run)
        {
            lock (_sync)
                if (ReferenceEquals(station.AuthorizedDebugRun, run)) station.AuthorizedDebugRun = null;
        }

        /// <summary>在整机锁内取得的一次续跑校验上下文，工位阶段变化时不能复用采样。</summary>
        private sealed class StepDebugResumeCheck
        {
            /// <summary>采样前暂停代际。</summary>
            internal long PauseVersion { get; }
            /// <summary>仍在一个已获许可步骤里的请求工位及其周期身份。</summary>
            internal Dictionary<StationExecutionControl, TaskRun> AuthorizedRuns { get; }

            /// <summary>保存待锁外读取的交接集合。</summary>
            internal StepDebugResumeCheck(long pauseVersion, Dictionary<StationExecutionControl, TaskRun> authorizedRuns)
            {
                PauseVersion = pauseVersion;
                AuthorizedRuns = authorizedRuns;
            }
        }
    }

    /// <summary>工位当前步骤边界的一次授权；存活与更新都由整机控制器在锁内管理。</summary>
    internal sealed class PendingTaskDebugStep
    {
        /// <summary>每次边界或暂停后的唯一授权标识。</summary>
        internal string PermissionId { get; private set; } = Guid.NewGuid().ToString("N");
        /// <summary>步骤定义标识，便于页面定位。</summary>
        internal string NodeId { get; }
        /// <summary>工位待执行步骤名称。</summary>
        internal string NodeName { get; }
        /// <summary>授权信号仅在验证通过后完成；任务停止通过原取消令牌退出。</summary>
        internal TaskCompletionSource<bool> Release { get; }

        /// <summary>保存当前定义和异步授权信号。</summary>
        internal PendingTaskDebugStep(TaskNode node, TaskCompletionSource<bool> release)
        {
            NodeId = node.Id;
            NodeName = node.Name;
            Release = release;
        }

        /// <summary>暂停使原点击失效，同时保留同一工步及等待者。</summary>
        internal void RenewPermission()
        {
            PermissionId = Guid.NewGuid().ToString("N");
        }
    }
}
