using System;
using System.IO;
using System.Reflection;
using System.Threading;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Adapter.MotionCard.Leadshine;
using MotionControl.Framework.Contracts.Configuration;
using System.Collections.Generic;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.Host.Wpf;
using MotionControl.EquipmentProjects;

namespace MotionControl.LeadshineHost.Checks
{
    /// <summary>检查雷赛 Host 的设备配置与后端选择，不打开厂商 SDK。</summary>
    internal static class Program
    {
        /// <summary>运行错误配置与旧后端兼容检查。</summary>
        private static int Main()
        {
            string root = Path.Combine(Path.GetTempPath(), "LeadshineHostChecks-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new MachineConfigurationStore(root);
                string machine = store.GetMachineDirectory("Machine01");
                Directory.CreateDirectory(Path.Combine(machine, "HardwareConfig"));
                Directory.CreateDirectory(Path.Combine(machine, "Parameters"));
                Type selector = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.HostMotionCardBackendSelection", true);
                MethodInfo create = selector.GetMethod("Create", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo virtualOnly = selector.GetMethod("CreateVirtualOnly", BindingFlags.Static | BindingFlags.NonPublic);
                if (!(create.Invoke(null, new object[] { store, "Machine01" }) is ZMotionAxisMappingCardConnection))
                    throw new Exception("缺省后端发生变化。");
                File.WriteAllText(Path.Combine(machine, "Parameters", "ControllerBackend.json"), "{\"backend\":\"Leadshine\"}");
                var connection = (LeadshineAxisMappingCardConnection)create.Invoke(null, new object[] { store, "Machine01" });
                try
                {
                    virtualOnly.Invoke(null, new object[] { store, "Machine01" });
                    throw new Exception("默认软件控制器入口错误接纳雷赛后端。");
                }
                catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { }
                var settings = new MotionCardSettingsDocument { MotionCardVendor = "雷赛", MotionCardType = "总线型", AxisCount = 8 };
                settings.MotionCards.Add(new MotionCardConnectionDefinition
                {
                    ControllerId = "Card", AdapterType = "Leadshine", ConnectionConfigurationFile = "HardwareConfig/LeadshineBus.json"
                });
                File.WriteAllText(Path.Combine(machine, "HardwareConfig", "LeadshineBus.json"),
                    "{\"schemaVersion\":1,\"cardNumber\":0,\"busPort\":2,\"supportedHomeModes\":[33],\"axes\":[{\"name\":\"X\",\"homeOffset\":0}]}");
                File.WriteAllText(Path.Combine(machine, "HardwareConfig", "MotionCards.json"),
                    "{\"schemaVersion\":1,\"motionCardVendor\":\"雷赛\",\"motionCardType\":\"总线型\",\"axisCount\":8,\"motionCards\":[{\"controllerId\":\"Card\",\"adapterType\":\"Leadshine\",\"connectionConfigurationFile\":\"HardwareConfig/LeadshineBus.json\"}]}");
                var modes = connection.GetSupportedHomeModes(connection.SupportedMotionCards[0], 0);
                if (modes.Count != 1 || modes[0].ModeNumber != 33)
                    throw new Exception("设备登记的回零模式没有提供给轴映射页。");
                string axisPath = Path.Combine(machine, "HardwareConfig", "AxisParameters.json");
                string axisJson = "{\"schemaVersion\":1,\"axes\":[{\"controllerId\":\"Card\",\"axisNumber\":0,\"name\":\"X\",\"engineeringUnit\":\"mm\",\"unitsPerEngineeringUnit\":1000,\"positionTolerance\":0.01,\"minimumPosition\":-10,\"maximumPosition\":10,\"softLimitEnabled\":true,\"manualSpeed\":1,\"homeMode\":33,\"homeModeAdapterType\":\"ZMotion\",\"homeSearchSpeed\":2,\"homeCreepSpeed\":1,\"homeAcceleration\":4,\"homeDeceleration\":4}]}";
                File.WriteAllText(axisPath, axisJson);
                ExpectFailure(connection, settings, "不属于", "回零模式");
                File.WriteAllText(axisPath, axisJson.Replace("ZMotion", "Leadshine"));
                File.WriteAllText(Path.Combine(machine, "HardwareConfig", "LeadshineBus.json"),
                    "{\"schemaVersion\":1,\"cardNumber\":0,\"busPort\":2,\"supportedHomeModes\":[33],\"axes\":[{\"name\":\"X\"}]}");
                ExpectFailure(connection, settings, "回零偏移");
                File.WriteAllText(Path.Combine(machine, "HardwareConfig", "LeadshineBus.json"),
                    "{\"schemaVersion\":1,\"cardNumber\":0,\"busPort\":2,\"supportedHomeModes\":[33],\"axes\":[{\"name\":\"X\",\"homeOffset\":0}]}");
                ExpectFailure(connection, settings, "从站地址");
                File.WriteAllText(Path.Combine(machine, "HardwareConfig", "LeadshineBus.json"),
                    "{\"schemaVersion\":1,\"cardNumber\":0,\"busPort\":2,\"supportedHomeModes\":[33],\"axes\":[{\"name\":\"X\",\"homeOffset\":0}]}");
                File.WriteAllText(Path.Combine(machine, "HardwareConfig", "LeadshineBus.json"),
                    "{\"schemaVersion\":1,\"cardNumber\":0,\"busPort\":2,\"supportedHomeModes\":[33],\"axes\":[{\"name\":\"X\",\"homeOffset\":0,\"slaveAddress\":1,\"subAddress\":0}]}");
                File.WriteAllText(axisPath, axisJson.Replace("ZMotion", "Leadshine").Replace("\"manualSpeed\":1", "\"manualSpeed\":-1"));
                ExpectFailure(connection, settings, "手动速度无效");
                File.WriteAllText(axisPath, axisJson.Replace("ZMotion", "Leadshine"));
                File.WriteAllText(Path.Combine(machine, "HardwareConfig", "IoMapping.json"), "{\"schemaVersion\":2}");
                ExpectFailure(connection, settings, "IO 映射配置无效");
                CheckPackagePreflight(store, machine);
                CheckPendingExposure(connection);                if (connection.HasPendingCleanup || connection.ConnectedMotionCard != null)
                    throw new Exception("配置预检失败后错误保留或暴露卡。");
                Console.WriteLine("雷赛 Host 后端选择、软件控制器隔离及错误配置检查通过，未加载 SDK。");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        /// <summary>从工程包暂存内容检查雷赛配置，确保无效包不能借用现场的有效文件通过预检。</summary>
        private static void CheckPackagePreflight(MachineConfigurationStore store, string machine)
        {
            string busPath = Path.Combine(machine, "HardwareConfig", "LeadshineBus.json");
            string validBus = "{\"schemaVersion\":1,\"cardNumber\":0,\"busPort\":2,\"supportedHomeModes\":[33],\"axes\":[{\"name\":\"X\",\"homeOffset\":0,\"slaveAddress\":1,\"subAddress\":0}]}";
            File.WriteAllText(Path.Combine(machine, "HardwareConfig", "IoMapping.json"),
                "{\"schemaVersion\":1,\"digitalInputs\":[{\"controllerId\":\"Card\",\"name\":\"急停\",\"channel\":0,\"activeHigh\":true}],\"digitalOutputs\":[]}");
            File.WriteAllText(Path.Combine(machine, "HardwareConfig", "SafetyInterlock.json"), "{\"schemaVersion\":1,\"emergencyStopInputName\":\"急停\"}");
            File.WriteAllText(Path.Combine(machine, "Parameters", "Equipment.json"), "{\"schemaVersion\":1,\"definition\":\"Demo\",\"executionOwner\":\"None\"}");
            Type validator = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.HostEquipmentProjectCardValidation", true);
            MethodInfo method = validator.GetMethod("ValidateBackendConfiguration", BindingFlags.Static | BindingFlags.NonPublic);
            var validate = (Action<string, MachineConfigurationStore, string>)Delegate.CreateDelegate(
                typeof(Action<string, MachineConfigurationStore, string>), method);
            var service = new MachineProjectPackageService(store, "Machine01", new[] { "Demo" }, new[] { "Leadshine" },
                validateCard: selection => null, validateBackendConfiguration: validate);
            string package = Path.Combine(Path.GetDirectoryName(machine), "leadshine-check.mcpkg.json");
            File.WriteAllText(busPath, validBus.Replace(",\"homeOffset\":0", ""));
            service.Export(package);
            File.WriteAllText(busPath, validBus);
            try { service.Preview(package); }
            catch (InvalidOperationException error)
            {
                if (!error.Message.Contains("回零偏移")) throw;
                service.Export(package);
                service.Preview(package);
                return;
            }
            throw new Exception("无效工程包借用现场有效配置通过了预检。");
        }

        /// <summary>离线设置连接状态，验证待清理会话不能暴露卡或 IO，也不会声明连接成功。</summary>
        private static void CheckPendingExposure(LeadshineAxisMappingCardConnection connection)
        {
            var fakeState = new LeadshineBusMotionCard("Card", 0, 2, new AxisHardwareDefinition[0],
                new Dictionary<string, double>(), new Dictionary<string, LeadshineHomeProfile>(),
                new DigitalIoHardwareDefinition[0], new DigitalIoHardwareDefinition[0]);
            FieldInfo cardField = typeof(LeadshineAxisMappingCardConnection).GetField("card", BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo publishedField = typeof(LeadshineAxisMappingCardConnection).GetField("connectionPublished", BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo sdkField = typeof(LeadshineBusMotionCard).GetField("sdkOpen", BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo connectedField = typeof(LeadshineBusMotionCard).GetField("connected", BindingFlags.NonPublic | BindingFlags.Instance);
            FieldInfo pendingField = typeof(LeadshineBusMotionCard).GetField("cleanupPending", BindingFlags.NonPublic | BindingFlags.Instance);
            try
            {
                cardField.SetValue(connection, fakeState);
                sdkField.SetValue(fakeState, true);
                if (!connection.HasPendingCleanup || connection.IsConnected
                    || connection.ConnectedMotionCard != null || connection.ConnectedLogicalIo != null)
                    throw new Exception("失败连接的待清理卡被错误发布。");
                publishedField.SetValue(connection, true);
                connectedField.SetValue(fakeState, true);
                pendingField.SetValue(fakeState, true);
                if (!connection.HasPendingCleanup || connection.IsConnected
                    || connection.ConnectedMotionCard != null || connection.ConnectedLogicalIo != null)
                    throw new Exception("断开失败的待清理卡被错误发布。");
            }
            finally
            {
                cardField.SetValue(connection, null);
                publishedField.SetValue(connection, false);
                sdkField.SetValue(fakeState, false);
                connectedField.SetValue(fakeState, false);
                pendingField.SetValue(fakeState, false);
            }
        }
        /// <summary>验证配置错误在调用厂商 SDK 前被明确拒绝。</summary>
        private static void ExpectFailure(LeadshineAxisMappingCardConnection connection, MotionCardSettingsDocument settings, params string[] expected)
        {
            try { connection.ConnectAsync(settings, CancellationToken.None).GetAwaiter().GetResult(); }
            catch (InvalidOperationException error)
            {
                foreach (string value in expected)
                    if (error.Message.Contains(value)) return;
                throw;
            }
            throw new Exception("错误配置没有被拒绝。");
        }
    }
}
