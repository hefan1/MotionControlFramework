using System;
using MotionControl.Framework.Contracts.Flow;

namespace MotionControl.Framework.Runtime.FlowScheduling
{
    /// <summary>调度器确认的 C# 工位执行阶段，和工艺内部的动作及等待分开。</summary>
    public sealed class StationFlowExecutionStatus
    {
        /// <summary>调度器观察到的阶段。</summary>
        public StationOperationState State { get; }
        /// <summary>调度器上次观察到的阶段；首次执行时为空。</summary>
        public StationOperationState? PreviousState { get; }
        /// <summary>当前阶段的触发原因。</summary>
        public string Reason { get; }
        /// <summary>调度器观察到该阶段的 UTC 时间。</summary>
        public DateTime TimeUtc { get; }

        /// <summary>创建只读阶段快照。</summary>
        internal StationFlowExecutionStatus(StationOperationState? previousState, StationOperationState state, string reason)
        {
            PreviousState = previousState;
            State = state;
            Reason = reason;
            TimeUtc = DateTime.UtcNow;
        }
    }
}
