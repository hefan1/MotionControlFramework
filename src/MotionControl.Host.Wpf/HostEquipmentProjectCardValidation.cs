using System;
using System.Linq;
using MotionControl.Adapter.MotionCard.ZMotion;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.EquipmentProjects;

namespace MotionControl.Host.Wpf
{
    /// <summary>用当前 Host 实际支持的连接选项检查工程卡型，不连接控制器。</summary>
    internal static class HostEquipmentProjectCardValidation
    {
        /// <summary>按目标后端检查临时工程中的厂商配置，不加载 SDK。</summary>
        internal static void ValidateBackendConfiguration(string backend, MachineConfigurationStore store, string machineId)
        {
            if (string.Equals(backend, "ZMotion", StringComparison.OrdinalIgnoreCase))
            {
                var card = store.LoadJson<MotionCardSettingsDocument>(machineId, "HardwareConfig/MotionCards.json");
                string connectionPath = card.MotionCards.Single().ConnectionConfigurationFile.Replace('\\', '/');
                var configuration = store.LoadJson<ZMotionCardConfiguration>(machineId, connectionPath);
                configuration.Validate();
            }
            else if (string.Equals(backend, "Leadshine", StringComparison.OrdinalIgnoreCase))
                new LeadshineAxisMappingCardConnection(store, machineId).ValidateConfiguration();
            else if (string.Equals(backend, "GoogolGen", StringComparison.OrdinalIgnoreCase))
                new GenAxisMappingCardConnection(store, machineId).ValidateConfiguration();
        }

        /// <summary>按目标后端核查控制卡数量、厂商、卡型、适配器及可用轴数。</summary>
        internal static string Validate(MachineProjectCardSelection selection, MachineConfigurationStore store, string machineId)
        {
            if (selection == null || store == null) return "卡型或设备配置不可用。";
            if (selection.CardCount != 1) return "当前 Host 只支持一张运动控制卡。";
            bool virtualBackend = string.Equals(selection.Backend, "Virtual", StringComparison.OrdinalIgnoreCase);
            IMotionCardHostConnection connection = CreateCardOptionsSource(selection.Backend, store, machineId);
            if (connection == null) return "未知控制器后端：" + selection.Backend;

            MotionCardSelectionOption card = connection.SupportedMotionCards.FirstOrDefault(item => item != null
                && string.Equals(item.VendorCode, selection.Vendor, StringComparison.Ordinal)
                && string.Equals(item.CardTypeCode, selection.CardType, StringComparison.Ordinal)
                && string.Equals(item.AdapterType, selection.AdapterType, StringComparison.Ordinal));
            if (card == null) return "厂商、卡型或适配器不在该后端的已安装列表中。";
            if (virtualBackend)
            {
                // 软件控制器连接器允许 1 至 64 轴；其卡型映射仍必须是已登记的硬件选项。
                if (selection.AxisCount < 1 || selection.AxisCount > 64) return "软件控制器支持 1 至 64 个轴通道。";
            }
            else if (card.SupportedAxisCounts == null || !card.SupportedAxisCounts.Contains(selection.AxisCount))
                return "轴通道数量不在该卡型支持列表中。";
            return null;
        }

        /// <summary>构造以读取已登记卡型；连接仍只能由正式 Host 执行。</summary>
        internal static IMotionCardHostConnection CreateCardOptionsSource(string backend, MachineConfigurationStore store, string machineId)
        {
            if (string.Equals(backend, "Virtual", StringComparison.OrdinalIgnoreCase))
                return new VirtualAxisMappingCardConnection(store, machineId, 18520);
            if (string.Equals(backend, "ZMotion", StringComparison.OrdinalIgnoreCase))
                return new ZMotionAxisMappingCardConnection(store, machineId);
            if (string.Equals(backend, "Leadshine", StringComparison.OrdinalIgnoreCase))
                return new LeadshineAxisMappingCardConnection(store, machineId);
            if (string.Equals(backend, "GoogolGen", StringComparison.OrdinalIgnoreCase))
                return new GenAxisMappingCardConnection(store, machineId);
            return null;
        }
    }
}
