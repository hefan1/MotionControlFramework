using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Host.Wpf.Operation;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.MachineDevice;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Resources;
using MotionControl.TaskEngine.Wpf.Monitoring;

namespace MotionControl.Host.Wpf.Tasks
{
    /// <summary>将当前任务会话的只读工位快照交给操作员总览，并定位实际监控工位。</summary>
    internal sealed partial class TaskMonitorLauncher
    {
        /// <summary>资源隔离属于仍绑定原 Runtime 和连接的保留会话，不随准备定义换代自动解除。</summary>
        internal object ReadOverviewSafetySessionIdentity(MachineRuntime runtime, Guid? connectionSession)
        {
            var session = _session;
            var device = session?.TaskDevice as MachineTaskDevice;
            if (session == null || runtime == null || !connectionSession.HasValue
                || !ReferenceEquals(runtime, _runtime) || !IsControllerConnected()
                || runtime.ControlOwner != MachineControlOwner.TaskEngine || !runtime.IsTaskEngineControlClaimed
                || !runtime.IsConnectionSessionCurrent(connectionSession)
                || device?.BoundConnectionSessionId != connectionSession) return null;
            return ReferenceEquals(session, _session) && ReferenceEquals(runtime, _runtime) ? session : null;
        }

        /// <summary>只读汇总本会话待确认资源；不采样硬件，也不把保持输出的命令当成夹具反馈。</summary>
        internal string ReadOverviewSafetySummary()
        {
            var session = _session;
            if (session == null) return null;
            var blocked = session.TaskDevice.ReadResources()
                .Where(item => item.State == TaskResourceState.Blocked).ToList();
            if (blocked.Count == 0) return null;
            string owners = string.Join("、", blocked.Select(item => item.TaskName)
                .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().Take(3));
            string scope = string.IsNullOrWhiteSpace(owners) ? string.Empty : " · " + owners;
            return string.Format(PageText("待确认资源：{0} 组", "Resources awaiting inspection: {0} group(s)"), blocked.Count)
                + scope + "\n" + PageText("保持输出可能仍有效，夹具反馈和物料状态须现场核查；请进入工位运行查看资源及处理条件。",
                    "Holding outputs may remain active. Check fixture feedback and material state on site; open Station operation for resources and handling conditions.");
        }

        /// <summary>只读取当前有效发布会话的工位内存快照；来源变化后不继续展示旧工位。</summary>
        internal IReadOnlyList<StationOverviewData> ReadStationOverview()
        {
            var session = CurrentPublishedTaskSession;
            var monitor = _monitor;
            if (session == null || monitor == null) return null;
            Guid? connection = _runtime.ConnectionSessionId;
            Guid? publication = session.PublishedMetadata?.SessionId;
            TaskMachineSnapshot snapshot = session.Machine.GetSnapshot();
            var stations = new List<StationTaskSnapshot>();
            if (snapshot.Initialization != null) stations.Add(snapshot.Initialization);
            stations.AddRange(snapshot.Stations);
            var result = new List<StationOverviewData>();
            foreach (StationTaskSnapshot station in stations)
            {
                var row = new TaskStationRow(station.StationId);
                row.Update(station, snapshot.State, monitor.T);
                StationOperationStatus status = TaskStationOperationProjection.Read(station);
                result.Add(new StationOverviewData
                {
                    Id = status.StationId,
                    Name = status.StationName,
                    IndependentState = status.State,
                    StateText = station.Run?.PauseStatus == TaskPauseStatus.Pending || station.Run?.PauseStatus == TaskPauseStatus.Failed || station.State == StationTaskState.Executing && (station.Run?.State == TaskRunState.Cancelling || station.Run?.State == TaskRunState.Paused && station.Run.PauseStatus == TaskPauseStatus.NotPaused)
                        ? row.State : monitor.T(StationOperatorPresentation.StateKey(status.State)),
                    StateColor = row.Color,
                    CurrentStepId = status.StepId,
                    NodeExecutionIds = station.Run?.Nodes.Select(node => node.ExecutionId).ToArray() ?? new string[0],
                    PublishedTaskSessionId = publication,
                    // 主任务根容器不在既有步骤树中显示；不以它猜测任一子步骤。
                    ExecutedStepLocations = publication.HasValue && !session.IsExample
                        ? station.Run?.Nodes.Where(node => !string.IsNullOrWhiteSpace(node.ParentExecutionId))
                            .Select(node => new TaskStepNavigationRequest(publication.Value, station.StationId,
                                node.TaskId, node.NodeId, node.ExecutionId)).ToArray() ?? new TaskStepNavigationRequest[0]
                        : new TaskStepNavigationRequest[0],
                    CurrentStep = status.StepName,
                    Detail = status.Description,
                    WaitItems = status.WaitItems,
                    HasWaitInformation = status.HasWaitInformation,
                    NextAction = status.NextAction,
                    CompletionCondition = status.CompletionCondition,
                    StatusCapturedAtUtc = status.CapturedAtUtc,
                    WaitingInputName = OperationSnapshot.FindSingleWaitingInput(status.WaitItems, status.HasWaitInformation),
                    CompletedCycles = station.CompletedCycles
                });
            }
            if (!ReferenceEquals(session, CurrentPublishedTaskSession) || !ReferenceEquals(monitor, _monitor) || !IsControllerConnected()
                || !_runtime.IsConnectionSessionCurrent(connection)) return null;
            return result.AsReadOnly();
        }

        /// <summary>只定位当前有效发布会话的工位，定位前后复核同一来源，不发运动命令。</summary>
        internal bool FocusStationByName(string name)
        {
            var session = CurrentPublishedTaskSession;
            var monitor = _monitor;
            if (session == null || monitor == null || !monitor.FocusStationByName(name)) return false;
            return ReferenceEquals(session, CurrentPublishedTaskSession) && ReferenceEquals(monitor, _monitor);
        }

        /// <summary>仅在当前发布的设备会话中定位原插补工步。</summary>
        internal bool FocusConfiguredStep(string stationId, string taskId, string stepId)
        {
            return CurrentPublishedTaskSession != null && _monitor != null
                && _monitor.FocusConfiguredStep(stationId, taskId, stepId);
        }

        /// <summary>进入流程调试前核对当前正式发布会话；不改变查看选择。</summary>
        internal bool CanFocusAlarmStep(TaskStepNavigationRequest request)
        {
            var session = CurrentPublishedTaskSession;
            return request != null && session?.PublishedMetadata?.SessionId == request.PublishedSessionId
                && _monitor?.CanFocusExecutedStep(request) == true
                && ReferenceEquals(session, CurrentPublishedTaskSession);
        }

        /// <summary>导航目标再次核对同一发布身份和唯一调用，再选中实际步骤，不执行节点。</summary>
        internal bool FocusAlarmStep(TaskStepNavigationRequest request)
        {
            var session = CurrentPublishedTaskSession;
            return request != null && session?.PublishedMetadata?.SessionId == request.PublishedSessionId
                && _monitor?.FocusExecutedStep(request) == true
                && ReferenceEquals(session, CurrentPublishedTaskSession);
        }

    }
}
