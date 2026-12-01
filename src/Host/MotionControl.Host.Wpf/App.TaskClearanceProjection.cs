using System;
using System.Diagnostics;
using MotionControl.EquipmentProjects.Preparation;
using MotionControl.Framework.Contracts.Clearance;

namespace MotionControl.Host.Wpf
{
    public partial class App
    {
        /// <summary>离线也展示当前已应用的清料配置；读取失败须保留错误，不能解释为无方案。</summary>
        private void RefreshTaskClearanceProfiles()
        {
            if (_taskConfigurationPage == null) return;
            try
            {
                _taskConfigurationPage.SetClearanceProfiles(TaskControlledClearanceLoader.Load(_configurationStore, MachineId));
            }
            catch (Exception error)
            {
                Trace.TraceError("读取共享资源页清料配置失败：" + error);
                _taskConfigurationPage.SetClearanceProfiles(Array.Empty<ControlledClearanceProfile>(),
                    "当前工程的清料配置无法核对，不能移除共享资源：" + error.Message);
            }
        }
    }
}
