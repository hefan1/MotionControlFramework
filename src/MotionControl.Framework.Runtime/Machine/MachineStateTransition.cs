using System;

namespace MotionControl.Framework.Runtime.Machine
{
    /// <summary>已经提交的整机状态变化。原因仅供显示和诊断。</summary>
    public sealed class MachineStateTransition : EventArgs
    {
        /// <summary>同一 Runtime 内从一开始递增的顺序号。</summary>
        public long Sequence { get; }
        /// <summary>提交变化的 UTC 时间。</summary>
        public DateTime TimeUtc { get; }
        /// <summary>变化前的状态。</summary>
        public MachineRunState From { get; }
        /// <summary>变化后的状态。</summary>
        public MachineRunState To { get; }
        /// <summary>命令或反馈触发这次变化的原因。</summary>
        public string Reason { get; }
        /// <summary>触发变化的异常，正常转换时为空。</summary>
        public Exception Error { get; }

        /// <summary>由 Runtime 在状态锁内创建。</summary>
        internal MachineStateTransition(long sequence, MachineRunState from, MachineRunState to, string reason, Exception error)
        {
            Sequence = sequence;
            TimeUtc = DateTime.UtcNow;
            From = from;
            To = to;
            Reason = reason;
            Error = error;
        }
    }
}
