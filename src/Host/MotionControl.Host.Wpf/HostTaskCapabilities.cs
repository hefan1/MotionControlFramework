using System;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Device;

namespace MotionControl.Host.Wpf
{
    /// <summary>把已安装控制器后端的任务能力统一提供给编辑、工程预检和运行装载。</summary>
    internal static class HostTaskCapabilities
    {
        internal static TaskDeviceCapabilities ForCurrentProject(MachineConfigurationStore store, string machineId)
        {
            string backend = HostMotionCardBackendSelection.ReadSaved(store, machineId)?.Backend;
            return backend == null ? null : ForBackend(backend);
        }

        /// <summary>当前正式 Host 只安装单卡；其他厂商插补未验收时一律保守拒绝。</summary>
        internal static TaskDeviceCapabilities ForBackend(string backend)
        {
            if (string.IsNullOrWhiteSpace(backend)) return null;
            if (!Array.Exists(HostMotionCardBackendSelection.SupportedBackends,
                item => string.Equals(item, backend, StringComparison.OrdinalIgnoreCase)))
                return null;
            bool virtualController = string.Equals(backend, "Virtual", StringComparison.OrdinalIgnoreCase);
            return new TaskDeviceCapabilities("MachineTaskDevice/" + backend, false, false, virtualController, virtualController);
        }
    }
}
