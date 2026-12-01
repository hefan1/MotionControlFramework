using System;

namespace MotionControl.TaskEngine.Wpf.Monitoring
{
    /// <summary>只读报警导航目标；发布会话和节点调用身份必须在接收端再次复核，不携带执行许可。</summary>
    public sealed class TaskStepNavigationRequest
    {
        public Guid PublishedSessionId { get; }
        public string StationId { get; }
        public string TaskId { get; }
        public string NodeId { get; }
        public string ExecutionId { get; }

        public TaskStepNavigationRequest(Guid publishedSessionId, string stationId, string taskId, string nodeId, string executionId)
        {
            if (publishedSessionId == Guid.Empty) throw new ArgumentException("任务发布会话标识不能为空。", nameof(publishedSessionId));
            if (string.IsNullOrWhiteSpace(stationId) || string.IsNullOrWhiteSpace(taskId)
                || string.IsNullOrWhiteSpace(nodeId) || string.IsNullOrWhiteSpace(executionId))
                throw new ArgumentException("报警步骤导航缺少工位、任务、节点或调用标识。");
            PublishedSessionId = publishedSessionId; StationId = stationId; TaskId = taskId; NodeId = nodeId; ExecutionId = executionId;
        }
    }
}
