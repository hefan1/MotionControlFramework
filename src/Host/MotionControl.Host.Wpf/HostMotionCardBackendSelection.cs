using System;
using System.Diagnostics;
using MotionControl.Framework.Runtime.Configuration;

namespace MotionControl.Host.Wpf
{
    /// <summary>根据单独的工程配置选择运动卡后端，不改动设备的卡与轴映射。</summary>
    internal static class HostMotionCardBackendSelection
    {
        /// <summary>正运动控制器后端的配置名称。</summary>
        private const string ZMotionBackend = "ZMotion";
        /// <summary>独立软件控制器后端的配置名称。</summary>
        private const string VirtualBackend = "Virtual";
        /// <summary>雷赛 LTDMC EtherCAT 后端的配置名称。</summary>
        private const string LeadshineBackend = "Leadshine";
        /// <summary>固高 GEN EtherCAT 后端的配置名称。</summary>
        private const string GoogolGenBackend = "GoogolGen";
        /// <summary>当前 Host 支持的控制器后端名称，供工程导入校验使用。</summary>
        internal static readonly string[] SupportedBackends = { ZMotionBackend, VirtualBackend, LeadshineBackend, GoogolGenBackend };

        /// <summary>工程明确选择控制器后端的文件路径。</summary>
        internal const string ConfigurationPath = SimulationConfigurationRoot.ControllerBackendPath;

        /// <summary>读取后端选择并显式创建连接；错误配置不回退到其他控制器。</summary>
        internal static IMotionCardHostConnection Create(MachineConfigurationStore store, string machineId)
        {
            return CreateCore(store, machineId, false);
        }

        /// <summary>本机默认软件工程只允许软件控制器，不能因为配置变化连接其他后端。</summary>
        internal static IMotionCardHostConnection CreateVirtualOnly(MachineConfigurationStore store, string machineId)
        {
            return CreateCore(store, machineId, true);
        }

        /// <summary>读取已经明确保存的后端，缺省时返回空，损坏的文件必须报错。</summary>
        internal static HostMotionCardBackendSettings ReadSaved(MachineConfigurationStore store, string machineId)
        {
            if (!SimulationConfigurationRoot.HasControllerBackendSelection(store, machineId)) return null;
            HostMotionCardBackendSettings settings = store.LoadJson<HostMotionCardBackendSettings>(machineId, ConfigurationPath);
            if (settings == null || string.IsNullOrWhiteSpace(settings.Backend))
                throw new InvalidOperationException("运动卡后端配置缺少 backend，不能启动设备连接。");
            settings.Backend = settings.Backend.Trim();
            return settings;
        }

        /// <summary>按需要校验软件控制器限制，再创建指定的连接。</summary>
        private static IMotionCardHostConnection CreateCore(MachineConfigurationStore store, string machineId, bool requireVirtual)
        {
            HostMotionCardBackendSettings settings = ReadSaved(store, machineId);
            if (settings == null)
            {
                if (requireVirtual) throw new InvalidOperationException("默认项目缺少软件控制器配置。");
                Trace.TraceInformation("控制器后端尚未配置，当前工程离线打开。");
                return new UnconfiguredMotionCardHostConnection();
            }
            if (requireVirtual && !string.Equals(settings.Backend, VirtualBackend, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("默认项目只允许连接本机软件控制器。");

            if (string.Equals(settings.Backend, ZMotionBackend, StringComparison.OrdinalIgnoreCase))
            {
                Trace.TraceInformation("运动卡后端：ZMotion（工程配置）。");
                return new ZMotionAxisMappingCardConnection(store, machineId);
            }

            if (string.Equals(settings.Backend, LeadshineBackend, StringComparison.OrdinalIgnoreCase))
            {
                Trace.TraceInformation("运动卡后端：Leadshine（工程配置）。");
                return new LeadshineAxisMappingCardConnection(store, machineId);
            }
            if (string.Equals(settings.Backend, GoogolGenBackend, StringComparison.OrdinalIgnoreCase))
            {
                Trace.TraceInformation("运动卡后端：GoogolGen（工程配置）。");
                return new GenAxisMappingCardConnection(store, machineId);
            }
            if (string.Equals(settings.Backend, VirtualBackend, StringComparison.OrdinalIgnoreCase))
            {
                if (settings.Port < 1 || settings.Port > 65535)
                    throw new InvalidOperationException("运动卡后端端口必须在 1 到 65535 之间。");
                Trace.TraceInformation("运动卡后端：Virtual，本机端口 " + settings.Port + "。");
                return new VirtualAxisMappingCardConnection(store, machineId, settings.Port);
            }

            throw new InvalidOperationException("未知运动卡后端 '" + settings.Backend + "'；支持 ZMotion、Virtual、Leadshine 和 GoogolGen，已拒绝启动。");
        }
    }

    /// <summary>工程侧的控制器后端选择；虚拟连接始终限定本机。</summary>
    internal sealed class HostMotionCardBackendSettings
    {
        /// <summary>显式选择 ZMotion、Virtual、Leadshine 或 GoogolGen。</summary>
        public string Backend { get; set; }

        /// <summary>独立控制器本机 TCP 端口，默认 18520。</summary>
        public int Port { get; set; } = 18520;
    }
}
