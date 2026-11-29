using System;
using System.IO;
using MotionControl.Equipment.Demo;
#if MOTIONCONTROL_OFFLINE_SUPPORT
using MotionControl.Equipment.Demo.WeldingExample;
using MotionControl.Equipment.Demo.RotaryWelding;
#endif
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Contracts.Equipment;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Configuration;

namespace MotionControl.Host.Wpf
{
    /// <summary>读取设备选择配置，显式选择设备项目与运行入口；不创建运行时或启动设备。</summary>
    internal static class HostEquipmentSelection
    {
        /// <summary>通用示例设备的配置名称。</summary>
        private const string DemoDefinition = "Demo";
        /// <summary>焊接示例设备的配置名称。</summary>
        private const string WeldingDefinition = "WeldingExample";
        /// <summary>带记录的双夹位示例设备配置名称。</summary>
        private const string RotaryDefinition = "RotaryWelding";
        /// <summary>纯运动双夹位示例设备配置名称。</summary>
        private const string RotaryMotionDefinition = "RotaryMotionValidation";
        /// <summary>从空白配置创建、由任务列表定义工艺的通用设备。</summary>
        private const string ConfiguredTaskDefinition = "ConfiguredTaskMachine";
        /// <summary>当前程序显式支持的设备定义名称，供工程导入校验使用。</summary>
#if MOTIONCONTROL_OFFLINE_SUPPORT
        internal static readonly string[] SupportedDefinitions = { DemoDefinition, WeldingDefinition, RotaryDefinition, RotaryMotionDefinition, ConfiguredTaskDefinition };
#else
        internal static readonly string[] SupportedDefinitions = { DemoDefinition, ConfiguredTaskDefinition };
#endif

        /// <summary>已安装设备项目的专用参数文件，启动恢复前可直接读取此清单。</summary>
        internal static readonly string[] EquipmentProjectParameterPaths =
        {
            DemoEquipmentDefinition.StationSetPath,
            DemoEquipmentDefinition.LegacyStationPath
        };

        /// <summary>设备定义与执行入口在设备配置目录内使用的相对路径。</summary>
        private const string EquipmentSelectionPath = "Parameters/Equipment.json";

        /// <summary>按配置名称选择设备定义；新增设备项目时在这里显式登记。</summary>
        internal static IEquipmentDefinition ResolveEquipmentDefinition(MachineConfigurationStore store, string machineId)
        {
            EquipmentSelectionSettings settings = LoadEquipmentSelection(store, machineId);
            string name = settings == null || settings.Definition == null
                ? string.Empty
                : settings.Definition.Trim();
            if (name.Length == 0)
            {
                name = DemoDefinition;
            }

            if (string.Equals(name, ConfiguredTaskDefinition, StringComparison.OrdinalIgnoreCase))
            {
                return new ConfiguredTaskEquipmentDefinition();
            }

            if (string.Equals(name, DemoDefinition, StringComparison.OrdinalIgnoreCase))
            {
                return new DemoEquipmentDefinition();
            }

#if MOTIONCONTROL_OFFLINE_SUPPORT
            if (string.Equals(name, WeldingDefinition, StringComparison.OrdinalIgnoreCase))
            {
                return new WeldingExampleEquipmentDefinition();
            }

            if (string.Equals(name, RotaryDefinition, StringComparison.OrdinalIgnoreCase))
            {
                return new RotaryWeldingEquipmentDefinition();
            }

            if (string.Equals(name, RotaryMotionDefinition, StringComparison.OrdinalIgnoreCase))
            {
                return new RotaryWeldingEquipmentDefinition(false);
            }
#else
            if (string.Equals(name, WeldingDefinition, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, RotaryDefinition, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, RotaryMotionDefinition, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("该设备定义属于外部离线验证示例。请准备验证工具并重新构建，或选择当前设备项目。");
#endif

            throw new InvalidOperationException(
                "设备定义配置 '" + EquipmentSelectionPath + "' 指定了未登记的设备定义：" + name
                + "。当前版本支持：" + string.Join("、", SupportedDefinitions) + "。");
        }

        /// <summary>区分新建通用任务工程与兼容的历史工程，决定是否允许自动补入旧模板和启动连接。</summary>
        internal static bool IsConfiguredTaskMachine(MachineConfigurationStore store, string machineId)
        {
            EquipmentSelectionSettings settings = LoadEquipmentSelection(store, machineId);
            return string.Equals(settings.Definition?.Trim(), ConfiguredTaskDefinition, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>解析 C# 工位、任务列表或手动入口；留空交由 Runtime 按工位配置判断。</summary>
        internal static MachineControlOwner? ResolveExecutionOwner(MachineConfigurationStore store, string machineId)
        {
            EquipmentSelectionSettings settings = LoadEquipmentSelection(store, machineId);
            string value = settings == null || settings.ExecutionOwner == null
                ? string.Empty
                : settings.ExecutionOwner.Trim();
            if (value.Length == 0)
            {
                return null;
            }

            if (string.Equals(value, "StationFlows", StringComparison.OrdinalIgnoreCase))
            {
                return MachineControlOwner.StationFlows;
            }

            if (string.Equals(value, "TaskEngine", StringComparison.OrdinalIgnoreCase))
            {
                return MachineControlOwner.TaskEngine;
            }

            if (string.Equals(value, "None", StringComparison.OrdinalIgnoreCase))
            {
                return MachineControlOwner.None;
            }

            throw new InvalidOperationException(
                "设备配置 '" + EquipmentSelectionPath + "' 的执行入口无法识别：" + value
                + "。可填写 StationFlows、TaskEngine 或 None，留空表示按工位流程自动判断。");
        }

        /// <summary>读取设备选择文件；缺少文件时写入与现有 Host 一致的默认配置。</summary>
        private static EquipmentSelectionSettings LoadEquipmentSelection(MachineConfigurationStore store, string machineId)
        {
            RequireStandaloneProjectIdentity(store, machineId);
            string fullPath = Path.Combine(
                store.GetMachineDirectory(machineId),
                EquipmentSelectionPath.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
            {
                store.SaveJson(machineId, EquipmentSelectionPath, new EquipmentSelectionSettings());
            }

            return store.LoadJson<EquipmentSelectionSettings>(machineId, EquipmentSelectionPath);
        }

        /// <summary>独立工程缺文件时拒绝回退到旧模板；无入口标记的历史设备继续保持兼容。</summary>
        private static void RequireStandaloneProjectIdentity(MachineConfigurationStore store, string machineId)
        {
            string projectRoot = Path.GetDirectoryName(store.GetMachineDirectory(machineId));
            string marker = Path.Combine(projectRoot, MachineProjectCreationService.ProjectFileName);
            try { File.GetAttributes(marker); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            MachineProjectCreationService.ReadProjectRoot(marker);
        }
    }
}
