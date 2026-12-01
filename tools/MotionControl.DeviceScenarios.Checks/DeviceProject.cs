using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.Host.Wpf;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Preparation;
using MotionControl.TaskEngine.Validation;
using Newtonsoft.Json.Linq;

namespace MotionControl.DeviceScenarios.Checks
{
    internal static class DeviceProject
    {
        internal const string MachineId = "Machine01";
        /// <summary>复用正式Host的实际能力声明，验证工具不能自行勾选尚未实现的能力。</summary>
        internal static TaskDeviceCapabilities Capabilities(MachineConfigurationStore store)
        {
            var type = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.HostTaskCapabilities", true);
            try
            {
                return (TaskDeviceCapabilities)type.GetMethod("ForCurrentProject", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { store, MachineId })
                    ?? throw new InvalidOperationException("当前工程没有正式Host能力声明。");
            }
            catch (TargetInvocationException error) when (error.InnerException != null)
            { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
        }

        internal static void Create(ScenarioDefinition scenario, string root, int port)
        {
            ScenarioPaths.Require(root, false);
            if (port < 1024 || port > 65535) throw new ArgumentOutOfRangeException(nameof(port));
            new MachineProjectCreationService().Create(root, new MachineProjectCreationSettings {
                EquipmentId = "Scenario-" + scenario.Key, MachineName = scenario.Name, PhysicalAxisCount = 4,
                UsedAxisCount = scenario.Axes.Length, DigitalInputCount = 0, DigitalOutputCount = 0,
                StationCount = 0, SoftwarePort = port });
            var store = new MachineConfigurationStore(root);
            var axes = store.LoadJson<JObject>(MachineId, "HardwareConfig/AxisParameters.json");
            for (int i = 0; i < scenario.Axes.Length; i++)
            {
                var axis = (JObject)axes["axes"][i];
                axis["name"] = scenario.Axes[i]; axis["minimumPosition"] = -20; axis["maximumPosition"] = 100;
                axis["engineeringUnit"] = "mm"; axis["unitsPerEngineeringUnit"] = 1000; axis["softLimitEnabled"] = true;
                axis["manualSpeed"] = 20; axis["positionTolerance"] = 0.05;
                axis["datumInputChannel"] = 100 + 3 * i;
            }
            store.SaveJson(MachineId, "HardwareConfig/AxisParameters.json", axes);
            var inputs = new Dictionary<string, int>(scenario.Inputs);
            for (int i = 0; i < scenario.Axes.Length; i++)
            { inputs.Add(scenario.Axes[i] + "Origin", 100 + i * 3); inputs.Add(scenario.Axes[i] + "Negative", 101 + i * 3); inputs.Add(scenario.Axes[i] + "Positive", 102 + i * 3); }
            store.SaveJson(MachineId, "HardwareConfig/IoMapping.json", new JObject { ["schemaVersion"] = 1,
                ["digitalInputs"] = IoRows(inputs), ["digitalOutputs"] = IoRows(scenario.Outputs) });
            store.SaveJson(MachineId, "HardwareConfig/SafetyInterlock.json", new { schemaVersion = 1,
                emergencyStopInputName = "EmergencyStop", modeSource = "screen", startSource = "both" });
            store.SaveJson(MachineId, "Parameters/DeviceVariables.json", new DeviceVariableConfigurationDocument {
                Variables = scenario.BooleanVariables.Select(name => new DeviceVariableDefinition { Name = name, DataType = "Boolean",
                    InitialValue = "false", AllowOperatorWrite = false, Description = "实际双反馈同轮采样" }).ToList() });
            new MachineAlarmCatalogStore(store).Save(MachineId, new MachineAlarmCatalogDocument { Alarms = new List<MachineAlarmCatalogEntry> {
                new MachineAlarmCatalogEntry { Code = "SCENARIO_FEEDBACK_TIMEOUT", Message = "设备动作或交接反馈超时", Kind = MachineAlarmKind.StopMachine,
                    CheckGuidance = "查看当前工步对应机构、输入及条件；核对传感器是否冲突或未到位。",
                    RecoveryGuidance = "确认轴停止和夹持物料状态，处理原因后复位；由操作员明确继续。" } } });

            var workspace = new TaskWorkspaceStore(store, Capabilities(store));
            var draft = workspace.Load(MachineId);
            workspace.RebaseDraftToCurrentSources(draft);
            draft.Machine.Name = scenario.Name; draft.Machine.Stations = scenario.Stations; draft.Machine.NamedResources = scenario.Regions;
            draft.Tasks = scenario.Tasks.Select(task => new TaskWorkspaceTask { FileName = task.TaskId + ".json", Definition = task }).ToList();
            workspace.SaveDraft(draft); RequireNoErrors(workspace.Check(draft)); workspace.Apply(draft, out string warning);
            if (!string.IsNullOrWhiteSpace(warning)) throw new InvalidOperationException(warning);
            var preparationStore = new TaskStationPreparationStore(store);
            var preparation = preparationStore.LoadForEditing(MachineId);
            preparation.Configuration.Stations.Add(new TaskStationPreparationDefinition { Id = "DeviceReady", Name = "设备回零与待机确认",
                TaskId = "PrepareDevice", StationIds = scenario.Stations.Select(station => station.StationId).ToList(),
                Axes = scenario.Axes.Select(axis => new TaskPreparationAxis { Name = axis, Position = 0, Tolerance = 0.05 }).ToList(),
                Inputs = new List<TaskPreparationSignal> { new TaskPreparationSignal { Name = "EmergencyStop", Expected = false } },
                Outputs = scenario.Outputs.Keys.Select(name => new TaskPreparationSignal { Name = name, Expected = false }).ToList() });
            RequireNoErrors(preparationStore.Check(preparation)); preparationStore.Apply(preparation, () => true);
            File.WriteAllText(Path.Combine(root, "DeviceScenario.json"), new JObject { ["schemaVersion"] = 1, ["scenario"] = scenario.Key }.ToString());
            Check(root);
        }

        internal static ScenarioDefinition Read(string root)
        {
            ScenarioPaths.Require(root, true);
            var marker = JObject.Parse(File.ReadAllText(Path.Combine(root, "DeviceScenario.json")));
            if ((int?)marker["schemaVersion"] != 1) throw new InvalidDataException("设备场景版本不支持。");
            return ScenarioDefinition.Create((string)marker["scenario"]);
        }

        internal static void Check(string root, DeviceActionRegistry actions = null)
        {
            var scenario = Read(root); var store = new MachineConfigurationStore(root);
            if (!string.Equals(MachineProjectCreationService.ReadProjectRoot(Path.Combine(root, "EquipmentProject.json")), Path.GetFullPath(root), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("工程根身份不一致。");
            var workspace = new TaskWorkspaceStore(store, Capabilities(store), actions); var active = workspace.Load(MachineId, false);
            RequireNoErrors(workspace.Check(active));
            if (!active.Machine.Stations.Select(station => station.StationId).SequenceEqual(scenario.Stations.Select(station => station.StationId)))
                throw new InvalidDataException("设备工位与本验收场景不一致，不能继续运行原夹具。");
            var axes = store.LoadJson<JObject>(MachineId, "HardwareConfig/AxisParameters.json")["axes"];
            if (!axes.Select(axis => (string)axis["name"]).SequenceEqual(scenario.Axes)) throw new InvalidDataException("轴映射已变化。");
            for (int i = 0; i < scenario.Axes.Length; i++)
                if ((int?)axes[i]["axisNumber"] != i || (string)axes[i]["controllerId"] != "Card01")
                    throw new InvalidDataException("场景物理轴通道已变化，不能沿用原设备反馈模型。");
            var io = store.LoadJson<JObject>(MachineId, "HardwareConfig/IoMapping.json");
            foreach (var pair in scenario.Inputs) RequireIo((JArray)io["digitalInputs"], pair.Key, pair.Value);
            foreach (var pair in scenario.Outputs) RequireIo((JArray)io["digitalOutputs"], pair.Key, pair.Value);
            if (new TaskStationPreparationStore(store).Load(MachineId).Stations.Single().TaskId != "PrepareDevice")
                throw new InvalidDataException("准备配置不一致。");
            new MachineProjectPackageService(store, MachineId, new[] { "Virtual" }, actionRegistry: actions,
                resolveTaskCapabilities: backend => Capabilities(store),
                validateCard: card => card.AxisCount == 4 && card.CardCount == 1 && card.Backend == "Virtual" && card.AdapterType == "Virtual"
                    ? null : "场景控制器选择已变化。").ValidateTaskOnlyProject();
            RejectUnsupportedInterlock(store, actions);
            Console.WriteLine("PASS: " + scenario.Name + " v2工程、任务、准备与轴IO引用。");
        }

        /// <summary>只修改内存副本作负控，确认正式检查和应用均拒绝尚未实现的资源互锁。</summary>
        private static void RejectUnsupportedInterlock(MachineConfigurationStore store, DeviceActionRegistry actions)
        {
            var capabilities = Capabilities(store);
            if (capabilities.SupportsAxisGroupMove || capabilities.SupportsInterlockConditions
                || !capabilities.SupportsCoordinatedMotion || !capabilities.SupportsCoordinatedPathMotion)
                throw new InvalidOperationException("当前Virtual能力边界变化，请重新审阅设备验收夹具。");
            var workspace = new TaskWorkspaceStore(store, capabilities, actions); var copy = workspace.Load(MachineId, false);
            string before = workspace.ComputeSignature(MachineId);
            var scope = copy.Tasks.SelectMany(task => Scopes(task.Definition.Root)).First();
            string axis = scope.Resources.First(resource => resource.StartsWith("Axis:", StringComparison.Ordinal)).Substring(5);
            scope.ExitInterlock = new TaskInterlock { Axes = new List<TaskAxisInterlock> {
                new TaskAxisInterlock { AxisName = axis, MinimumPosition = -0.05, MaximumPosition = 0.05 } } };
            if (!workspace.Check(copy).Any(issue => issue.Severity == TaskIssueSeverity.Error && issue.Field == "Capability.ResourceInterlock"))
                throw new InvalidOperationException("负控失败：正式检查错误地接受了不支持的ResourceInterlock。");
            bool rejected = false;
            try { workspace.Apply(copy, out string warning); }
            catch (InvalidOperationException error) when (error.Message.Contains("Capability.ResourceInterlock")) { rejected = true; }
            if (!rejected || workspace.ComputeSignature(MachineId) != before || workspace.HasPendingApply(MachineId))
                throw new InvalidOperationException("负控失败：资源互锁应用未明确拒绝，或改变了原运行文件。");
            Console.WriteLine("PASS: 正式Host能力拒绝ResourceInterlock，运行文件保持原字节。");
        }

        private static IEnumerable<ResourceScopeNode> Scopes(TaskNode node)
        {
            if (node is ResourceScopeNode scope) { yield return scope; foreach (var nested in Scopes(scope.Body)) yield return nested; }
            else if (node is SequenceNode sequence)
                foreach (var child in sequence.Children) foreach (var nested in Scopes(child)) yield return nested;
        }

        private static JArray IoRows(IDictionary<string, int> rows) => new JArray(rows.OrderBy(pair => pair.Value).Select(pair => new JObject {
            ["controllerId"] = "Card01", ["name"] = pair.Key, ["channel"] = pair.Value, ["activeHigh"] = true }));
        private static void RequireIo(JArray rows, string name, int channel)
        {
            var matches = rows.OfType<JObject>().Where(row => (string)row["name"] == name).ToArray();
            if (matches.Length != 1 || (int?)matches[0]["channel"] != channel || (string)matches[0]["controllerId"] != "Card01"
                || (bool?)matches[0]["activeHigh"] != true)
                throw new InvalidDataException("场景IO通道或极性已变化：" + name + "，不能沿用原设备反馈模型。");
        }
        private static void RequireNoErrors(IEnumerable<TaskValidationIssue> issues)
        {
            var errors = issues.Where(issue => issue.Severity == TaskIssueSeverity.Error).Select(issue => issue.ToString()).ToArray();
            if (errors.Length != 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }
    }
}
