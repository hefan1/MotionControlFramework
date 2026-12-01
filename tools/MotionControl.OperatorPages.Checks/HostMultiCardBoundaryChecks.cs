using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.Host.Wpf;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>正式 Host 尚未装配多卡时，必须在接触任一控制器前拒绝两卡工程。</summary>
    internal static class HostMultiCardBoundaryChecks
    {
        internal static void Run()
        {
            string root = Path.Combine(Path.GetTempPath(), "motion-host-multicard-" + Guid.NewGuid().ToString("N"));
            new MachineProjectCreationService().Create(root, new MachineProjectCreationSettings
            {
                MachineName = "双卡拒绝检查", PhysicalAxisCount = 8, UsedAxisCount = 1,
                DigitalInputCount = 1, DigitalOutputCount = 1, StationCount = 0, SoftwarePort = 19833
            });
            try
            {
                const string machineId = "Machine01";
                var store = new MachineConfigurationStore(root);
                var settings = store.LoadJson<MotionCardSettingsDocument>(machineId, "HardwareConfig/MotionCards.json");
                settings.MotionCards.Add(new MotionCardConnectionDefinition
                {
                    ControllerId = "Card02", AdapterType = "Virtual",
                    ConnectionConfigurationFile = "HardwareConfig/VirtualConnection.Card02.json"
                });
                store.SaveJson(machineId, "HardwareConfig/MotionCards.json", settings);
                store.SaveJson(machineId, "HardwareConfig/VirtualConnection.Card02.json",
                    new { SchemaVersion = 1, Backend = "Virtual" });
                string machine = store.GetMachineDirectory(machineId);
                string[] files =
                {
                    Path.Combine(machine, "HardwareConfig", "MotionCards.json"),
                    Path.Combine(machine, "HardwareConfig", "AxisParameters.json"),
                    Path.Combine(machine, "HardwareConfig", "IoMapping.json")
                };
                byte[][] before = files.Select(File.ReadAllBytes).ToArray();

                // 与正式 Host 相同的后端选择和工程连接前校验，不启动软件控制器进程。
                Type selector = typeof(App).Assembly.GetType("MotionControl.Host.Wpf.HostMotionCardBackendSelection", true);
                MethodInfo create = selector.GetMethod("Create", BindingFlags.Static | BindingFlags.NonPublic);
                var connection = (IMotionCardHostConnection)create.Invoke(null, new object[] { store, machineId });
                if (!(connection is VirtualAxisMappingCardConnection))
                    throw new InvalidOperationException("双卡软件工程没有选中正式 Virtual 连接器。");
                var app = (App)FormatterServices.GetUninitializedObject(typeof(App));
                const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
                typeof(App).GetField("_configurationStore", instance).SetValue(app, store);
                typeof(App).GetField("_cardConnection", instance).SetValue(app, connection);
                MethodInfo readSettings = typeof(App).GetMethod("ReadEquipmentProjectControllerSettings", instance);
                try
                {
                    readSettings.Invoke(app, null);
                    throw new InvalidOperationException("正式工程入口接受了两张卡，可能只连接首卡。");
                }
                catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException
                    && error.InnerException.Message.Contains("一张有效的控制卡配置")) { }

                int beforeConnectCalls = 0;
                typeof(VirtualAxisMappingCardConnection).GetProperty("BeforeConnect", instance)
                    .SetValue(connection, (Action)(() => beforeConnectCalls++));
                try
                {
                    connection.ConnectAsync(settings, CancellationToken.None).GetAwaiter().GetResult();
                    throw new InvalidOperationException("Virtual 连接器接受了两张卡，可能只连接首卡。");
                }
                catch (NotSupportedException error) when (error.Message.Contains("不能忽略额外卡配置")) { }
                if (beforeConnectCalls != 0 || connection.IsConnected
                    || connection.ConnectedMotionCard != null || connection.ConnectedLogicalIo != null
                    || connection.AxisHardwareDefinitions.Count != 0 || connection.DigitalInputs.Count != 0
                    || connection.DigitalOutputs.Count != 0)
                    throw new InvalidOperationException("拒绝双卡后仍暴露了首卡连接或逻辑映射。");
                for (int i = 0; i < files.Length; i++)
                    if (!before[i].SequenceEqual(File.ReadAllBytes(files[i])))
                        throw new InvalidOperationException("拒绝双卡时改写了设备配置：" + Path.GetFileName(files[i]));
            }
            finally
            {
                // 只删除本检查独占创建的临时工程；本检查从不启动控制器进程。
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }
    }
}
