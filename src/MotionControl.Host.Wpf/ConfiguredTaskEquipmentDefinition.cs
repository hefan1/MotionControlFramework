using System.Collections.Generic;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Equipment;
using MotionControl.Framework.Contracts.Flow;

namespace MotionControl.Host.Wpf
{
    /// <summary>供新建设备使用的通用任务定义；工艺只来自人员配置的任务，不带示例动作或报警。</summary>
    internal sealed class ConfiguredTaskEquipmentDefinition : IEquipmentDefinition
    {
        /// <summary>工程配置中用于显式选择通用任务设备的稳定名称。</summary>
        public string EquipmentName { get { return "ConfiguredTaskMachine"; } }

        /// <summary>新工程的报警库为空，具体报警由设备工程自行维护。</summary>
        public IReadOnlyList<MachineAlarmDefinition> CreateDefaultAlarms()
        {
            return new MachineAlarmDefinition[0];
        }

        /// <summary>通用任务设备不生成 C# 工位；未配置任务时没有任何可运行工艺。</summary>
        public IReadOnlyList<IStationFlow> CreateStationFlows(IEquipmentContext context)
        {
            return new IStationFlow[0];
        }
    }
}
