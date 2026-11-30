using System.Collections.Generic;
using MotionControl.TaskEngine.Device.InMemory;
using MotionControl.TaskEngine.Wpf.Monitoring;

namespace MotionControl.TaskEngine.Wpf.Views
{
    public partial class TaskMonitorView
    {
        /// <summary>仅对离线内存设备说明轴动作的信号覆盖范围。</summary>
        private void AddOfflineMotionDetails(List<TaskDetailField> fields)
        {
            if (_session.TaskDevice is InMemoryTaskDevice)
                fields.Add(Field("执行范围", T("仅内存轴，不模拟厂商回零信号")));
        }
    }
}
