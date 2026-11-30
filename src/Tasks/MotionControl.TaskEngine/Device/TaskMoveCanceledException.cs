using System;

namespace MotionControl.TaskEngine.Device
{
    /// <summary>已接受的轴动作由设备报告取消；执行器仍须确认受控停止后才能将其视为暂停。</summary>
    public sealed class TaskMoveCanceledException : OperationCanceledException
    {
        public TaskMoveCanceledException(string axisName)
            : base("轴动作已取消：" + axisName + "。") { }
    }
}
