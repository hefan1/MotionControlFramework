using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.TaskEngine.Wpf.Monitoring
{
    /// <summary>把任务工位的内存证据投影到操作页只读契约，不读取硬件。</summary>
    public static class TaskStationOperationProjection
    {
        /// <summary>保留所有活动末端的等待项；任何一项缺少诊断时明确标记集合不完整。</summary>
        public static StationOperationStatus Read(StationTaskSnapshot station)
        {
            if (station == null) throw new ArgumentNullException(nameof(station));
            return ReadRun(station.StationId, station.Name, station.State, station.Run, station.Detail, station.Diagnostics);
        }

        /// <summary>独立工位操作沿用自动工位的活动末端、完整等待和未知反馈投影。</summary>
        public static StationOperationStatus ReadOperatorAction(string stationId, string name, TaskRunSnapshot run)
        {
            if (run == null) throw new ArgumentNullException(nameof(run));
            var state = run.State == TaskRunState.Failed ? StationTaskState.WaitingReset
                : run.State == TaskRunState.Completed ? StationTaskState.Completed
                : run.State == TaskRunState.Cancelled ? StationTaskState.Stopped : StationTaskState.Executing;
            return ReadRun(stationId, name, state, run, run.Error?.Message, null);
        }

        private static StationOperationStatus ReadRun(string stationId, string name, StationTaskState state,
            TaskRunSnapshot run, string detail, TaskStepDiagnostics stationDiagnostics)
        {
            var activeNodes = new List<TaskNodeSnapshot>();
            var nodes = new List<TaskNodeSnapshot>();
            if ((state == StationTaskState.Executing || state == StationTaskState.WaitingReset)
                && run != null)
            {
                activeNodes.AddRange(run.Nodes.Where(node => node.State == TaskNodeState.Running
                    || node.State == TaskNodeState.Waiting || node.State == TaskNodeState.Moving
                    || (state == StationTaskState.WaitingReset && node.State == TaskNodeState.Failed)));
                nodes = activeNodes.Where(node => !activeNodes.Any(child => child.ParentExecutionId == node.ExecutionId)).ToList();
            }
            var waits = new List<StationWaitItem>();
            bool provided = true;
            DateTime? captured = null;
            var descriptions = new List<string>();
            var pendingBranchNames = new List<string>();
            // 并行分支逐个登记。父项已有全部配置时，尚未登记的分支不能因过滤父项而消失。
            foreach (TaskNodeSnapshot parent in activeNodes)
            {
                if (nodes.Contains(parent) || parent.Diagnostics == null
                    || parent.Diagnostics.WaitKind != StationWaitKind.Parallel) continue;
                foreach (StationWaitItem item in parent.Diagnostics.WaitItems)
                {
                    if (item.ObjectKind != StationObjectKind.Step || string.IsNullOrEmpty(item.ObjectId)) continue;
                    bool registered = run.Nodes.Any(child => child.ParentExecutionId == parent.ExecutionId
                        && child.NodeId == item.ObjectId);
                    if (registered) continue;
                    waits.Add(item);
                    pendingBranchNames.Add(item.ObjectName ?? item.ObjectId);
                    provided = false;
                    if (!captured.HasValue || parent.Diagnostics.CapturedAtUtc < captured.Value)
                        captured = parent.Diagnostics.CapturedAtUtc;
                }
            }
            foreach (TaskNodeSnapshot node in nodes)
            {
                if (!string.IsNullOrWhiteSpace(node.Detail)) descriptions.Add(node.Detail);
                if (node.State != TaskNodeState.Waiting && node.State != TaskNodeState.Moving
                    && node.State != TaskNodeState.Failed) continue;
                TaskStepDiagnostics diagnostics = node.Diagnostics;
                if (diagnostics == null || !diagnostics.HasWaitInformation) provided = false;
                if (diagnostics == null) continue;
                waits.AddRange(diagnostics.WaitItems);
                // 多项采样以最早证据的时间提示，不能用刷新时间伪装为新硬件采样。
                if (!captured.HasValue || diagnostics.CapturedAtUtc < captured.Value)
                    captured = diagnostics.CapturedAtUtc;
            }
            if (nodes.Count == 0 && (state == StationTaskState.WaitingRequest
                || state == StationTaskState.WaitingReset))
            {
                TaskStepDiagnostics diagnostics = stationDiagnostics;
                provided = diagnostics != null && diagnostics.HasWaitInformation;
                if (diagnostics != null)
                {
                    waits.AddRange(diagnostics.WaitItems);
                    captured = diagnostics.CapturedAtUtc;
                }
            }
            string description = descriptions.Count == 0 ? detail : string.Join("；", descriptions);
            if (run != null)
            {
                if (run.PauseStatus == TaskPauseStatus.Pending || run.State == TaskRunState.Paused && run.PauseStatus == TaskPauseStatus.NotPaused)
                    description = "暂停中，等待动作停止确认" + (string.IsNullOrWhiteSpace(description) ? "" : "；" + description);
                else if (run.PauseStatus == TaskPauseStatus.Failed)
                    description = "暂停失败，停止状态未确认" + (string.IsNullOrWhiteSpace(run.PauseFailure) ? "" : "：" + run.PauseFailure);
                else if (run.State == TaskRunState.Cancelling)
                    description = "停止中，等待动作收尾" + (string.IsNullOrWhiteSpace(description) ? "" : "；" + description);
            }
            return new StationOperationStatus(stationId, name,
                nodes.Count == 1 && pendingBranchNames.Count == 0 ? nodes[0].NodeId : null,
                nodes.Count == 0 ? null : string.Join(" / ", nodes.Select(node => node.Name).Concat(pendingBranchNames)),
                ReadState(state, run, nodes), waits, description, capturedAtUtc: captured,
                hasWaitInformation: provided);
        }

        /// <summary>只使用工位阶段和该工位运行状态，不把整机状态复制给所有工位。</summary>
        private static StationOperationState ReadState(StationTaskState state, TaskRunSnapshot run, IReadOnlyList<TaskNodeSnapshot> nodes)
        {
            if (run?.PauseStatus == TaskPauseStatus.Pending || run?.PauseStatus == TaskPauseStatus.Failed)
                return StationOperationState.NotProvided;
            switch (state)
            {
                case StationTaskState.Disabled: return StationOperationState.Disabled;
                case StationTaskState.WaitingInitialization: return StationOperationState.Idle;
                case StationTaskState.WaitingRequest: return StationOperationState.Waiting;
                case StationTaskState.WaitingReset: return StationOperationState.WaitingReset;
                case StationTaskState.Completed: return StationOperationState.Completed;
                case StationTaskState.Stopped: return StationOperationState.Stopped;
                case StationTaskState.Executing:
                    if (run == null) return StationOperationState.NotProvided;
                    if (run.State == TaskRunState.Cancelling) return StationOperationState.NotProvided;
                    if (run.State == TaskRunState.Paused)
                        return run.PauseStatus == TaskPauseStatus.Confirmed ? StationOperationState.Paused : StationOperationState.NotProvided;
                    if (nodes.Any(node => node.State == TaskNodeState.Waiting)) return StationOperationState.Waiting;
                    return StationOperationState.Running;
                default: return StationOperationState.NotProvided;
            }
        }
    }
}
