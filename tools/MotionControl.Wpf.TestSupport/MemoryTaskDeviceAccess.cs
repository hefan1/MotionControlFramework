using System;
using MotionControl.TaskEngine.Device.InMemory;

namespace MotionControl.TaskEngine.Wpf.Simulation
{
    /// <summary>验证代码显式取得会话中的内存设备，不把真实设备当成离线设备。</summary>
    public static class MemoryTaskDeviceAccess
    {
        /// <summary>取得会话原有的内存设备；设备类型不符时明确拒绝。</summary>
        public static InMemoryTaskDevice Require(TaskMonitorSession session)
        {
            if (session == null) throw new ArgumentNullException(nameof(session));
            return session.TaskDevice as InMemoryTaskDevice
                ?? throw new InvalidOperationException("此验证需要内存任务设备，不能使用其他设备。");
        }
    }
}
