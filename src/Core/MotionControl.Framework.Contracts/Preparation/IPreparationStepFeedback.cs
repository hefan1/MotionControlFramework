using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace MotionControl.Framework.Contracts.Preparation
{
    /// <summary>可选的准备任务实际步骤反馈；仅观察已执行的步骤，不改变准备资格或设备状态。</summary>
    public interface IPreparationStepFeedback
    {
        PreparationStepReport ReadPreparationStepReport();
    }

    public enum PreparationStepAvailability
    {
        /// <summary>设备准备实现没有提供步骤反馈能力。</summary>
        NotProvided,
        /// <summary>支持步骤反馈，但当前准备项尚无执行记录。</summary>
        NotStarted,
        /// <summary>有本次安装和连接周期内的实际执行记录。</summary>
        Available,
        /// <summary>连接或准备配置已变化，不能显示旧记录。</summary>
        Unavailable
    }

    public enum PreparationStepRunState { Running, Paused, Cancelling, Completed, Cancelled, Failed }

    public enum PreparationStepState { Running, Waiting, Moving, Completed, Cancelled, Failed }

    /// <summary>一次真实节点调用的不可变反馈；同一节点多次调用使用不同 ExecutionId。</summary>
    public sealed class PreparationStepEntry
    {
        public PreparationStepEntry(string executionId, string parentExecutionId, string taskId,
            string nodeId, string name, PreparationStepState state, string detail, DateTime updatedAtUtc)
        {
            ExecutionId = executionId ?? string.Empty;
            ParentExecutionId = parentExecutionId ?? string.Empty;
            TaskId = taskId ?? string.Empty;
            NodeId = nodeId ?? string.Empty;
            Name = name ?? string.Empty;
            State = state;
            Detail = detail ?? string.Empty;
            UpdatedAtUtc = updatedAtUtc;
        }

        public string ExecutionId { get; }
        public string ParentExecutionId { get; }
        public string TaskId { get; }
        public string NodeId { get; }
        public string Name { get; }
        public PreparationStepState State { get; }
        public string Detail { get; }
        public DateTime UpdatedAtUtc { get; }
    }

    /// <summary>一次准备任务的只读执行反馈；节点取自实际运行记录，不用动作名称推断状态。</summary>
    public sealed class PreparationStepReport
    {
        public PreparationStepReport(PreparationStepAvailability availability, string taskName,
            string runId, PreparationStepRunState? runState, string failure,
            IEnumerable<PreparationStepEntry> steps)
        {
            Availability = availability;
            TaskName = taskName ?? string.Empty;
            RunId = runId ?? string.Empty;
            RunState = runState;
            Failure = failure ?? string.Empty;
            Steps = new ReadOnlyCollection<PreparationStepEntry>((steps ?? Enumerable.Empty<PreparationStepEntry>()).ToArray());
        }

        public PreparationStepAvailability Availability { get; }
        public string TaskName { get; }
        public string RunId { get; }
        public PreparationStepRunState? RunState { get; }
        public string Failure { get; }
        public IReadOnlyList<PreparationStepEntry> Steps { get; }

        public static PreparationStepReport Status(PreparationStepAvailability availability) =>
            new PreparationStepReport(availability, string.Empty, string.Empty, null, string.Empty, null);
    }
}
