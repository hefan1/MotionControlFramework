using System;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Linq;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Recovery;
using Newtonsoft.Json.Linq;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>验证退出时不得用旧内存状态覆盖导入工程或隔离交接前的恢复证据。</summary>
    internal static class ShutdownEvidenceChecks
    {
        /// <summary>检查工程应用、待确认资源交接以及普通退出三种分支。</summary>
        internal static void Run()
        {
            CheckCase(true, false, false);
            CheckCase(false, true, false);
            CheckCase(false, false, true);
            CheckOutputObservation();
            CheckOutputMappingGuard();
            CheckRetainedRunPrompt();
        }

        /// <summary>资源记录已清也不能推断无料；异常和资源隔离仍沿用同一恢复门禁。</summary>
        private static void CheckRetainedRunPrompt()
        {
            string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mcf-retained-run-prompt-" + Guid.NewGuid().ToString("N")));
            try
            {
                var configuration = new MachineConfigurationStore(root);
                var store = new MachineRecoveryStore(configuration, "Machine01");
                store.MarkAutomaticRun();
                string runtime = Path.Combine(configuration.GetMachineDirectory("Machine01"), "Runtime");
                string marker = Path.Combine(runtime, "AutomaticRun.pending");
                string original = File.ReadAllText(marker);
                var recovery = new MachineRecoveryCoordinator(store,
                    new DeviceVariableStore(new DeviceVariableDefinition[0]), "Machine01");
                recovery.Load(out string warning);
                if (recovery.RecoveryBlockReason == null
                    || !warning.Contains("受控停机") || !warning.Contains("在制品")
                    || !warning.Contains("异常退出") || !warning.Contains("停稳")
                    || !warning.Contains("禁止直接清除运行标记")
                    || recovery.GetAutomaticStartBlockReason(null) == null
                    || !store.HasUnfinishedAutomaticRun() || File.ReadAllText(marker) != original)
                    throw new InvalidOperationException("无资源记录时的恢复提示不准确，或错误清除了运行标记。");

                string guards = Path.Combine(runtime, "ResourceGuards", "old-session");
                Directory.CreateDirectory(guards);
                string guard = Path.Combine(guards, "axis.guard");
                File.WriteAllText(guard, new JObject {
                    ["Version"] = 1, ["MachineId"] = "Machine01", ["TaskId"] = "GantryCycle",
                    ["TaskName"] = "龙门搬运", ["NodeId"] = "step-3", ["NodeName"] = "夹爪确认",
                    ["Resources"] = new JArray("Axis:Gantry_X"),
                    ["ExitInterlock"] = JValue.CreateNull(), ["ExitCondition"] = JValue.CreateNull()
                }.ToString());
                var blocked = new MachineRecoveryCoordinator(store,
                    new DeviceVariableStore(new DeviceVariableDefinition[0]), "Machine01");
                blocked.Load(out string blockedWarning);
                if (!blockedWarning.Contains("Axis:Gantry_X")
                    || blocked.GetAutomaticStartBlockReason(null) == null
                    || !File.Exists(guard) || File.ReadAllText(marker) != original)
                    throw new InvalidOperationException("资源隔离重启时丢失现场警示、运行标记或原始 guard。");
            }
            finally
            {
                if (root.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        }

        /// <summary>读取前后的逻辑名、卡、物理通道和极性任一变化，都不得沿用旧样本。</summary>
        private static void CheckOutputMappingGuard()
        {
            Type operation = typeof(App).Assembly.GetType("MotionControl.Host.Wpf.HostShutdownOperation", true);
            MethodInfo same = operation.GetMethod("SameOutputMappings", BindingFlags.Static | BindingFlags.NonPublic);
            if (same == null) throw new InvalidOperationException("找不到退出输出映射核对入口。");
            var before = new[] { new DigitalIoHardwareDefinition { Name = "夹具保持", ControllerId = "CardA", Channel = 11, ActiveHigh = true } };
            bool Matches(DigitalIoHardwareDefinition[] current) => (bool)same.Invoke(null, new object[] { before, current });
            if (!Matches(new[] { new DigitalIoHardwareDefinition { Name = "夹具保持", ControllerId = "CardA", Channel = 11, ActiveHigh = true } })
                || Matches(new[] { new DigitalIoHardwareDefinition { Name = "其他夹具", ControllerId = "CardA", Channel = 11, ActiveHigh = true } })
                || Matches(new[] { new DigitalIoHardwareDefinition { Name = "夹具保持", ControllerId = "CardB", Channel = 11, ActiveHigh = true } })
                || Matches(new[] { new DigitalIoHardwareDefinition { Name = "夹具保持", ControllerId = "CardA", Channel = 12, ActiveHigh = true } })
                || Matches(new[] { new DigitalIoHardwareDefinition { Name = "夹具保持", ControllerId = "CardA", Channel = 11, ActiveHigh = false } }))
                throw new InvalidOperationException("退出期间映射变化仍被视为同一次输出采样。");
        }

        /// <summary>阻塞交接仍须留下真实输出观察，且不能覆盖旧恢复快照。</summary>
        private static void CheckOutputObservation()
        {
            string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mcf-shutdown-outputs-" + Guid.NewGuid().ToString("N")));
            try
            {
                var configuration = new MachineConfigurationStore(root);
                var store = new MachineRecoveryStore(configuration, "Machine01");
                string runtime = Path.Combine(configuration.GetMachineDirectory("Machine01"), "Runtime");
                Directory.CreateDirectory(runtime);
                string recovery = Path.Combine(runtime, "RecoverySnapshot.json");
                const string oldEvidence = "{\"schemaVersion\":2,\"canResume\":false,\"evidence\":\"旧会话\"}";
                File.WriteAllText(recovery, oldEvidence);
                var outputs = new[] { new DigitalIoHardwareDefinition { Name = "夹具保持", ControllerId = "CardA", Channel = 11, ActiveHigh = false } };
                var values = new System.Collections.Generic.Dictionary<string, bool> { ["夹具保持"] = true };
                Guid session = Guid.NewGuid();
                DateTime sampled = new DateTime(2026, 12, 2, 3, 4, 5, DateTimeKind.Utc);
                store.AppendShutdownOutputObservation("CardA", session, sampled, outputs, values);
                store.AppendShutdownOutputObservation("CardA", Guid.NewGuid(), sampled.AddSeconds(1), outputs, values);
                string[] records = Directory.GetFiles(Path.Combine(runtime, "ShutdownOutputs"), "*.json");
                if (records.Length != 2 || Directory.GetFiles(Path.Combine(runtime, "ShutdownOutputs"), "*.writing").Length != 0
                    || File.ReadAllText(recovery) != oldEvidence)
                    throw new InvalidOperationException("退出输出证据未追加两次，或覆盖了旧恢复快照。");
                JObject record = records.Select(path => JObject.Parse(File.ReadAllText(path)))
                    .Single(item => (string)item["connectionSessionId"] == session.ToString());
                JObject point = (JObject)record["outputs"][0];
                if ((string)record["machineId"] != "Machine01" || (string)record["controllerId"] != "CardA"
                    || (DateTime)record["sampledAtUtc"] != sampled || (string)point["logicalName"] != "夹具保持"
                    || (string)point["controllerId"] != "CardA" || (int)point["channel"] != 11
                    || (bool)point["activeHigh"] || !(bool)point["logicalActive"])
                    throw new InvalidOperationException("退出输出证据缺少连接身份、通道极性或真实逻辑值。");
                try
                {
                    store.AppendShutdownOutputObservation("CardA", Guid.NewGuid(), sampled, outputs,
                        new System.Collections.Generic.Dictionary<string, bool>());
                    throw new InvalidOperationException("输出缺失仍被写成完整证据。");
                }
                catch (ArgumentException) { }

                string blockedRuntime = Path.Combine(configuration.GetMachineDirectory("BlockedMachine"), "Runtime");
                Directory.CreateDirectory(blockedRuntime);
                string blockedDirectory = Path.Combine(blockedRuntime, "ShutdownOutputs");
                File.WriteAllText(blockedDirectory, "不可写入输出证据");
                try
                {
                    new MachineRecoveryStore(configuration, "BlockedMachine")
                        .AppendShutdownOutputObservation("CardA", Guid.NewGuid(), sampled, outputs, values);
                    throw new InvalidOperationException("输出证据写入失败仍被报告为退出成功。");
                }
                catch (IOException) { }
                if (File.ReadAllText(blockedDirectory) != "不可写入输出证据")
                    throw new InvalidOperationException("写入失败时篡改了已有现场证据。");
            }
            finally
            {
                if (root.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        }

        /// <summary>无设备连接时直接调用正式退出处理，检查原恢复文件是否被改写。</summary>
        private static void CheckCase(bool projectChanged, bool retainedBlocked, bool shouldSave)
        {
            string root = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "mcf-shutdown-evidence-" + Guid.NewGuid().ToString("N")));
            try
            {
                var configuration = new MachineConfigurationStore(root);
                string folder = Path.Combine(configuration.GetMachineDirectory("Machine01"), "Runtime");
                Directory.CreateDirectory(folder);
                string file = Path.Combine(folder, "RecoverySnapshot.json");
                const string oldEvidence = "{\"schemaVersion\":2,\"canResume\":false,\"evidence\":\"旧会话恢复证据，不能由过期内存覆盖\"}";
                File.WriteAllText(file, oldEvidence);
                var coordinator = new MachineRecoveryCoordinator(new MachineRecoveryStore(configuration, "Machine01"),
                    new DeviceVariableStore(new DeviceVariableDefinition[0]), "Machine01");
                var app = (App)FormatterServices.GetUninitializedObject(typeof(App));
                SetField(app, "_machineRecoveryCoordinator", coordinator);
                SetField(app, "_taskEditsCloseConfirmed", true);
                SetField(app, "_equipmentProjectRestartRequired", projectChanged);
                SetField(app, "_shutdownRetainedBlockedEvidence", retainedBlocked);
                MethodInfo close = typeof(App).GetMethod("MainWindow_Closing", BindingFlags.Instance | BindingFlags.NonPublic);
                if (close == null) throw new InvalidOperationException("找不到正式 Host 退出处理。");
                var args = new CancelEventArgs();
                close.Invoke(app, new object[] { null, args });
                if (args.Cancel || (File.ReadAllText(file) != oldEvidence) != shouldSave)
                    throw new InvalidOperationException("退出时恢复证据保存分支错误。");
            }
            finally
            {
                if (root.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase) && Directory.Exists(root))
                    Directory.Delete(root, true);
            }
        }

        /// <summary>设置正式 Host 私有状态，仅供无界面的退出分支检查。</summary>
        private static void SetField(App app, string name, object value)
        {
            FieldInfo field = typeof(App).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
            if (field == null) throw new InvalidOperationException("找不到退出字段：" + name);
            field.SetValue(app, value);
        }
    }
}
