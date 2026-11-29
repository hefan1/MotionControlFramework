using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using MotionControl.Adapter.MotionCard.Googol.Gen;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Host.Wpf;

namespace MotionControl.GoogolHost.Checks
{
    /// <summary>不启动控制器或调用 SDK 的固高 GEN Host 配置检查。</summary>
    internal static class Program
    {
        /// <summary>检查后端选择、配置轴冲突和清理门禁。</summary>
        private static int Main()
        {
            string root = Path.Combine(Path.GetTempPath(), "GoogolHostChecks-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new MachineConfigurationStore(root);
                string machine = store.GetMachineDirectory("Machine01");
                Directory.CreateDirectory(Path.Combine(machine, "HardwareConfig"));
                Directory.CreateDirectory(Path.Combine(machine, "Parameters"));
                Type selector = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.HostMotionCardBackendSelection", true);
                MethodInfo create = selector.GetMethod("Create", BindingFlags.Static | BindingFlags.NonPublic);
                MethodInfo virtualOnly = selector.GetMethod("CreateVirtualOnly", BindingFlags.Static | BindingFlags.NonPublic);
                File.WriteAllText(Path.Combine(machine, "Parameters", "ControllerBackend.json"), "{\"backend\":\"GoogolGen\"}");
                var connection = create.Invoke(null, new object[] { store, "Machine01" }) as GenAxisMappingCardConnection;
                if (connection == null) throw new Exception("显式选择固高 GEN 未得到正确的连接器。");
                try
                {
                    virtualOnly.Invoke(null, new object[] { store, "Machine01" });
                    throw new Exception("默认软件控制器入口不应接受固高 GEN。");
                }
                catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { }

                string hardware = Path.Combine(machine, "HardwareConfig");
                File.WriteAllText(Path.Combine(hardware, "MotionCards.json"),
                    "{\"schemaVersion\":1,\"motionCardVendor\":\"固高\",\"motionCardType\":\"总线型\",\"axisCount\":8,\"motionCards\":[{\"controllerId\":\"Card\",\"adapterType\":\"GoogolGen\",\"connectionConfigurationFile\":\"HardwareConfig/Gen.json\"}]}");
                File.WriteAllText(Path.Combine(hardware, "Gen.json"),
                    "{\"schemaVersion\":1,\"channel\":0,\"parameter\":0,\"core\":1,\"supportedHomeModes\":[],\"axes\":[{\"name\":\"X\",\"axisNumber\":1,\"profileNumber\":1,\"profileUnitsPerEngineeringUnit\":1000,\"driveEncoderUnitsPerEngineeringUnit\":1000,\"homingConfigured\":false}],\"inputs\":[]}");
                File.WriteAllText(Path.Combine(hardware, "IoMapping.json"), "{\"schemaVersion\":1,\"digitalInputs\":[],\"digitalOutputs\":[]}");
                string axisFile = Path.Combine(hardware, "AxisParameters.json");
                string axis = "{\"schemaVersion\":1,\"axes\":[{\"controllerId\":\"Card\",\"axisNumber\":2,\"name\":\"X\",\"engineeringUnit\":\"mm\",\"unitsPerEngineeringUnit\":1000,\"positionTolerance\":0.01,\"minimumPosition\":-10,\"maximumPosition\":10,\"softLimitEnabled\":true,\"manualSpeed\":1}]}";
                File.WriteAllText(axisFile, axis);
                MethodInfo validate = typeof(GenAxisMappingCardConnection).GetMethod("ValidateConfiguration", BindingFlags.Instance | BindingFlags.NonPublic);
                try
                {
                    validate.Invoke(connection, null);
                    throw new Exception("GEN 专属轴号与映射页面冲突未被拒绝。");
                }
                catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException && error.InnerException.Message.Contains("不一致")) { }
                File.WriteAllText(axisFile, axis.Replace("\"axisNumber\":2", "\"axisNumber\":1"));
                validate.Invoke(connection, null);
                CheckOutputMapping(connection, validate, hardware);
                CheckPendingGate(connection);
                Console.WriteLine("固高 GEN Host 后端、配置和待清理门禁离线检查通过，未启动控制器或调用 SDK。");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
        }

        /// <summary>验证逻辑输出必须完整映射到独立的 PDO 位，旧的无输出工程仍可导入。</summary>
        private static void CheckOutputMapping(GenAxisMappingCardConnection connection, MethodInfo validate, string hardware)
        {
            string configPath = Path.Combine(hardware, "Gen.json");
            string oldConfig = File.ReadAllText(configPath);
            File.WriteAllText(Path.Combine(hardware, "IoMapping.json"),
                "{\"schemaVersion\":1,\"digitalInputs\":[],\"digitalOutputs\":["
                + "{\"controllerId\":\"Card\",\"name\":\"Lamp\",\"channel\":0,\"activeHigh\":true},"
                + "{\"controllerId\":\"Card\",\"name\":\"Clamp\",\"channel\":1,\"activeHigh\":false}]}");
            string mappings = ",\"outputs\":[{\"name\":\"Lamp\",\"pdoByteOffset\":10,\"bit\":0},"
                + "{\"name\":\"Clamp\",\"pdoByteOffset\":10,\"bit\":7}]}";
            string configured = oldConfig.Substring(0, oldConfig.Length - 1) + mappings;
            File.WriteAllText(configPath, configured);
            validate.Invoke(connection, null);
            File.WriteAllText(configPath, configured.Replace("\"bit\":7", "\"bit\":0"));
            ExpectOutputMappingRejected(connection, validate, "PDO 位重复");
            File.WriteAllText(configPath, oldConfig);
            ExpectOutputMappingRejected(connection, validate, "PDO");
        }

        /// <summary>确认错误的输出映射在工程预检中被拒绝。</summary>
        private static void ExpectOutputMappingRejected(GenAxisMappingCardConnection connection, MethodInfo validate, string reason)
        {
            try { validate.Invoke(connection, null); }
            catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException
                && error.InnerException.Message.Contains(reason)) { return; }
            throw new InvalidOperationException("GEN 输出配置未按预期被拒绝：" + reason);
        }

        /// <summary>注入隔离的内存状态，检查待清理时不发布卡且 Host 识别门禁。</summary>
        private static void CheckPendingGate(GenAxisMappingCardConnection connection)
        {
            var axis = new GenAxisConfiguration
            {
                Axis = new AxisHardwareDefinition { ControllerId = "Card", Name = "X", AxisNumber = 1 },
                PositionUnitsPerEngineeringUnit = 1000, ProfileNumber = 1,
                ProfileUnitsPerEngineeringUnit = 1000, DriveEncoderUnitsPerEngineeringUnit = 1000
            };
            var card = new GenMotionCard("Card", 0, 0, 1, new[] { axis });
            Type connectionType = typeof(GenAxisMappingCardConnection);
            FieldInfo cardField = connectionType.GetField("card", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo publishedField = connectionType.GetField("published", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo connectedField = typeof(GenMotionCard).GetField("_connected", BindingFlags.Instance | BindingFlags.NonPublic);
            FieldInfo pendingField = typeof(GenMotionCard).GetField("_closePending", BindingFlags.Instance | BindingFlags.NonPublic);
            Type appType = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.App", true);
            object app = FormatterServices.GetUninitializedObject(appType);
            FieldInfo appConnection = appType.GetField("_cardConnection", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo gate = appType.GetMethod("HasPendingMotionCardCleanup", BindingFlags.Instance | BindingFlags.NonPublic);
            try
            {
                cardField.SetValue(connection, card);
                appConnection.SetValue(app, connection);
                if (!connection.HasPendingCleanup || !(bool)gate.Invoke(app, null))
                    throw new Exception("连接未发布时没有触发待清理门禁。");
                publishedField.SetValue(connection, true);
                connectedField.SetValue(card, true);
                pendingField.SetValue(card, true);
                if (!connection.HasPendingCleanup || connection.IsConnected || connection.ConnectedMotionCard != null
                    || connection.ConnectedLogicalIo != null || !(bool)gate.Invoke(app, null))
                    throw new Exception("关闭状态未知时错误暴露卡或未触发 Host 门禁。");
            }
            finally
            {
                cardField.SetValue(connection, null);
                publishedField.SetValue(connection, false);
                connectedField.SetValue(card, false);
                pendingField.SetValue(card, false);
                appConnection.SetValue(app, null);
            }
        }
    }
}
