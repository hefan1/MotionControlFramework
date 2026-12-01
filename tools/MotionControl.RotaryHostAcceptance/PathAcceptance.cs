using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Preparation;
using MotionControl.TaskEngine.Validation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MotionControl.RotaryHostAcceptance
{
    /// <summary>正式 Host 插补验收的独立双轴工程；与十三轴生产模型互不装配。</summary>
    internal static partial class Program
    {
        private const string PathCardId = "PathCard";
        private const string PathEmergencyInput = "路径急停";
        private const string PathOutputName = "路径输出";
        private const string PathStationId = "PathStation";
        private const string PathStopMarker = "EndPathAcceptanceController.flag";
        private static readonly string[] PathAxes = { "Path_X", "Path_Y" };

        /// <summary>只写新的独立 v2 工程，发布明确的任务与准备配置并自检引用；不连接控制器。</summary>
        private static void CreatePathProject(string root, int port)
        {
            Require(Path.IsPathRooted(root) && !Directory.Exists(root) && !File.Exists(root),
                "插补验收工程必须创建到尚不存在的绝对目录。");
            Require(port >= 1024 && port <= 65535, "插补验收端口须在 1024 至 65535 之间。");
            root = Path.GetFullPath(root);
            new MachineProjectCreationService().Create(root, new MachineProjectCreationSettings
            {
                EquipmentId = "PathAcceptance", MachineName = "双轴路径与输出验收", PhysicalAxisCount = 2,
                UsedAxisCount = 2, DigitalInputCount = 7, DigitalOutputCount = 1, StationCount = 1, SoftwarePort = port
            });
            var store = new MachineConfigurationStore(root);
            JObject cards = store.LoadJson<JObject>(MachineId, "HardwareConfig/MotionCards.json");
            cards["motionCards"][0]["controllerId"] = PathCardId;
            store.SaveJson(MachineId, "HardwareConfig/MotionCards.json", cards);
            var axes = new JArray();
            var inputs = new JArray(PathIoRow(PathEmergencyInput, 0));
            for (int i = 0; i < PathAxes.Length; i++)
            {
                int origin = 100 + 3 * i;
                axes.Add(new JObject
                {
                    ["controllerId"] = PathCardId, ["name"] = PathAxes[i], ["axisNumber"] = i,
                    ["engineeringUnit"] = "mm", ["unitsPerEngineeringUnit"] = 1,
                    ["minimumPosition"] = -40, ["maximumPosition"] = 40, ["softLimitEnabled"] = true,
                    ["manualSpeed"] = 10, ["positionTolerance"] = 0.01,
                    ["homeMode"] = 0, ["homeModeAdapterType"] = "Virtual", ["homeSearchSpeed"] = 10,
                    ["homeCreepSpeed"] = 2, ["homeAcceleration"] = 50, ["homeDeceleration"] = 50,
                    ["datumInputChannel"] = origin
                });
                inputs.Add(PathIoRow(PathAxes[i] + "原点", origin));
                inputs.Add(PathIoRow(PathAxes[i] + "负限位", origin + 1));
                inputs.Add(PathIoRow(PathAxes[i] + "正限位", origin + 2));
            }
            store.SaveJson(MachineId, "HardwareConfig/AxisParameters.json", new JObject { ["schemaVersion"] = 1, ["axes"] = axes });
            store.SaveJson(MachineId, "HardwareConfig/IoMapping.json", new JObject
            {
                ["schemaVersion"] = 1, ["digitalInputs"] = inputs,
                ["digitalOutputs"] = new JArray(PathIoRow(PathOutputName, 0))
            });
            store.SaveJson(MachineId, "HardwareConfig/SafetyInterlock.json", new JObject
            {
                ["schemaVersion"] = 1, ["emergencyStopInputName"] = PathEmergencyInput,
                ["modeSource"] = "screen", ["startSource"] = "both"
            });
            new MachineAlarmCatalogStore(store).Save(MachineId, new MachineAlarmCatalogDocument
            {
                Alarms = new List<MachineAlarmCatalogEntry>
                {
                    PathCheckAlarm("PATH_X_NOT_AT_START", "Path_X 未确认在起点停稳。"),
                    PathCheckAlarm("PATH_Y_NOT_AT_START", "Path_Y 未确认在起点停稳。"),
                    PathCheckAlarm("PATH_OUTPUT_NOT_OFF", "路径输出实际回读尚未关闭。")
                }
            });
            var capabilities = PathCapabilities();
            var workspace = new TaskWorkspaceStore(store, capabilities);
            var draft = workspace.Load(MachineId);
            if (draft.BaseSignature != workspace.ComputeSignature(MachineId)) workspace.RebaseDraftToCurrentSources(draft);
            draft.Machine = new TaskMachineConfiguration
            {
                MachineId = MachineId, Name = "双轴插补任务会话", Revision = 1,
                SharedMechanisms = new List<TaskSharedMechanismConfiguration>
                {
                    new TaskSharedMechanismConfiguration
                    {
                        Id = "PathPlatform", Name = "双轴共用平台", StationIds = new List<string> { PathStationId },
                        AxisNames = PathAxes.ToList(), InputNames = new List<string> { PathEmergencyInput, "Path_X原点", "Path_Y原点" },
                        OutputNames = new List<string> { PathOutputName },
                        Actions = new List<TaskSharedMechanismAction> { new TaskSharedMechanismAction { StationId = PathStationId, ActionId = "CheckStart" } }
                    }
                },
                Stations = new List<StationTaskConfiguration>
                {
                    new StationTaskConfiguration { StationId = PathStationId, Name = "路径验收工位", TaskId = "PathIdle",
                        Enabled = true, Mode = StationTaskMode.Once,
                        OperatorActions = new List<StationOperatorActionConfiguration>
                        {
                            new StationOperatorActionConfiguration { ActionId = "CheckStart", Name = "检查双轴起点与停稳", TaskId = "PathCheckStart" }
                        } }
                }
            };
            draft.Tasks = new List<TaskWorkspaceTask>
            {
                new TaskWorkspaceTask { FileName = "PathIdle.json", Definition = new TaskDefinition
                {
                    TaskId = "PathIdle", Name = "路径会话待机", Revision = 1,
                    Root = new SequenceNode { Id = "idle-root", Name = "等待操作员选择路径", TimeoutMs = 3000,
                        Children = new List<TaskNode> { new DelayNode { Id = "idle", Name = "保持待机", Milliseconds = 200, TimeoutMs = 1000 } } }
                } },
                new TaskWorkspaceTask { FileName = "PathPrepare.json", Definition = new TaskDefinition
                {
                    TaskId = "PathPrepare", Name = "双轴回零并核对输出", Revision = 1,
                    Root = new SequenceNode { Id = "prepare-root", Name = "双轴准备", TimeoutMs = 30000,
                        Children = new List<TaskNode>
                        {
                            new SetOutputNode { Id = "output-off", Name = "关闭路径输出", OutputName = PathOutputName, Value = false, TimeoutMs = 3000 },
                            new AxisCommandNode { Id = "home-x", Name = "Path_X 回零", AxisName = PathAxes[0], Command = TaskAxisCommand.Home, TimeoutMs = 10000 },
                            new AxisCommandNode { Id = "home-y", Name = "Path_Y 回零", AxisName = PathAxes[1], Command = TaskAxisCommand.Home, TimeoutMs = 10000 }
                        } }
                } },
                new TaskWorkspaceTask { FileName = "PathCheckStart.json", Definition = new TaskDefinition
                {
                    TaskId = "PathCheckStart", Name = "检查双轴起点与停稳", Revision = 1,
                    Root = new SequenceNode { Id = "check-root", Name = "只读核查双轴与输出", TimeoutMs = 8000,
                        Children = new List<TaskNode>
                        {
                            new WaitAxisPositionNode { Id = "check-x", Name = "确认 Path_X 在零点停稳", AxisName = PathAxes[0], Position = 0, Tolerance = 0.02, TimeoutMs = 3000, TimeoutAlarmCodes = new List<string> { "PATH_X_NOT_AT_START" } },
                            new WaitAxisPositionNode { Id = "check-y", Name = "确认 Path_Y 在零点停稳", AxisName = PathAxes[1], Position = 0, Tolerance = 0.02, TimeoutMs = 3000, TimeoutAlarmCodes = new List<string> { "PATH_Y_NOT_AT_START" } },
                            new WaitOutputNode { Id = "check-output", Name = "确认路径输出实际关闭", OutputName = PathOutputName, Expected = false, TimeoutMs = 3000, TimeoutAlarmCodes = new List<string> { "PATH_OUTPUT_NOT_OFF" } },
                            new DelayNode { Id = "check-complete", Name = "核查已通过", Milliseconds = 800, TimeoutMs = 1500 }
                        } }
                } }
            };
            workspace.SaveDraft(draft);
            RequirePathIssuesClear(workspace.Check(draft));
            workspace.Apply(draft, out string taskWarning);
            Require(string.IsNullOrWhiteSpace(taskWarning), "发布路径任务时出现警告：" + taskWarning);
            var preparations = new TaskStationPreparationStore(store);
            var preparationDraft = preparations.LoadForEditing(MachineId);
            preparationDraft.Configuration.Stations.Clear();
            var preparation = new TaskStationPreparationDefinition
            {
                Id = "PathReady", Name = "双轴回零准备", TaskId = "PathPrepare",
                StationIds = new List<string> { PathStationId },
                Axes = PathAxes.Select(axis => new TaskPreparationAxis { Name = axis, Position = 0, Tolerance = 0.02 }).ToList(),
                Inputs = new List<TaskPreparationSignal> { new TaskPreparationSignal { Name = PathEmergencyInput, Expected = false } },
                Outputs = new List<TaskPreparationSignal> { new TaskPreparationSignal { Name = PathOutputName, Expected = false } }
            };
            foreach (string axis in PathAxes)
            {
                preparation.Inputs.Add(new TaskPreparationSignal { Name = axis + "原点", Expected = true });
                preparation.Inputs.Add(new TaskPreparationSignal { Name = axis + "负限位", Expected = false });
                preparation.Inputs.Add(new TaskPreparationSignal { Name = axis + "正限位", Expected = false });
            }
            preparationDraft.Configuration.Stations.Add(preparation);
            RequirePathIssuesClear(preparations.Check(preparationDraft));
            preparations.Apply(preparationDraft, () => true);
            // 准备配置属于来源签名；显式同步本工具创建的草稿，避免打开 Host 就看到过期基准。
            draft = workspace.Load(MachineId);
            if (draft.BaseSignature != workspace.ComputeSignature(MachineId)) workspace.RebaseDraftToCurrentSources(draft);
            draft.Machine.SharedMechanisms.Single().PreparationIds.Add("PathReady");
            workspace.SaveDraft(draft);
            RequirePathIssuesClear(workspace.Check(draft));
            workspace.Apply(draft, out string mechanismWarning);
            Require(string.IsNullOrWhiteSpace(mechanismWarning), "发布共用机构关联时出现警告：" + mechanismWarning);
            CheckPathProject(root);
            Console.WriteLine("PASS: 已创建 v2 双轴插补工程、实际 DO、待机任务与 Host 回零准备任务：" + root);
        }

        private static JObject PathIoRow(string name, int channel) => new JObject
        { ["controllerId"] = PathCardId, ["name"] = name, ["channel"] = channel, ["activeHigh"] = true };

        private static MachineAlarmCatalogEntry PathCheckAlarm(string code, string message) => new MachineAlarmCatalogEntry
        {
            Code = code, Message = message, Kind = MachineAlarmKind.StopMachine,
            CheckGuidance = "在轴与 IO 监控核对真实位置、回零、停稳及路径输出；检查任务不会移动轴或修改输出。",
            RecoveryGuidance = "停止并核查后按正式 Host 提示处理报警、重新读取会话与准备设备；不要直接绕过检查。"
        };

        private static TaskDeviceCapabilities PathCapabilities() => new TaskDeviceCapabilities("MachineTaskDevice/Virtual", false, false, true, true);

        /// <summary>读取正式配置存储与工程包预检，检查硬件、任务及准备引用；不执行准备或其他动作。</summary>
        private static void CheckPathProject(string root)
        {
            Require(Path.IsPathRooted(root) && Directory.Exists(root), "插补验收工程目录不存在。");
            MachineProjectCreationService.ReadProjectRoot(Path.Combine(root, MachineProjectCreationService.ProjectFileName));
            var store = new MachineConfigurationStore(root);
            var axes = store.LoadJson<JObject>(MachineId, "HardwareConfig/AxisParameters.json")["axes"].ToObject<List<AxisHardwareDefinition>>();
            JObject io = store.LoadJson<JObject>(MachineId, "HardwareConfig/IoMapping.json");
            var inputs = io["digitalInputs"].ToObject<List<DigitalIoHardwareDefinition>>();
            var outputs = io["digitalOutputs"].ToObject<List<DigitalIoHardwareDefinition>>();
            Require(axes.Count == 2 && axes.Select(axis => axis.Name).SequenceEqual(PathAxes)
                && axes.Select(axis => axis.AxisNumber).SequenceEqual(new[] { 0, 1 })
                && axes.All(axis => axis.ControllerId == PathCardId && axis.EngineeringUnit == "mm" && axis.SoftLimitEnabled == true
                    && axis.MinimumPosition == -40 && axis.MaximumPosition == 40), "插补工程轴映射、单位或限位不符。");
            Require(inputs.Count == 7 && inputs.All(input => input.ControllerId == PathCardId && input.ActiveHigh)
                && inputs.Select(input => input.Channel).SequenceEqual(new[] { 0, 100, 101, 102, 103, 104, 105 }),
                "双轴原点、限位或急停反馈映射不符。");
            Require(outputs.Count == 1 && outputs[0].Name == PathOutputName && outputs[0].ControllerId == PathCardId
                && outputs[0].Channel == 0 && outputs[0].ActiveHigh, "路径输出没有映射到本卡实际 DO0。");
            var workspace = new TaskWorkspaceStore(store, PathCapabilities());
            var active = workspace.Load(MachineId, false);
            RequirePathIssuesClear(workspace.Check(active));
            Require(active.Tasks.Count == 3 && active.Machine.Stations.Count == 1
                && active.Machine.Stations[0].StationId == PathStationId && active.Machine.Stations[0].Enabled,
                "路径任务库或当前工位引用不符。");
            var operation = active.Machine.Stations[0].OperatorActions.Single();
            Require(operation.ActionId == "CheckStart" && operation.TaskId == "PathCheckStart"
                && active.Tasks.Any(task => task.Definition.TaskId == operation.TaskId), "独立工位操作没有引用已发布的检查任务。");
            var mechanism = active.Machine.SharedMechanisms.Single();
            Require(mechanism.Id == "PathPlatform" && mechanism.AxisNames.SequenceEqual(PathAxes)
                && mechanism.PreparationIds.SequenceEqual(new[] { "PathReady" })
                && mechanism.Actions.Single().ActionId == "CheckStart" && mechanism.Actions.Single().StationId == PathStationId,
                "共用机构没有引用本轮真实双轴、准备项与独立操作。");
            JObject safety = store.LoadJson<JObject>(MachineId, "HardwareConfig/SafetyInterlock.json");
            Require((string)safety["modeSource"] == "screen" && (string)safety["startSource"] == "both", "验收工程须使用屏幕模式和允许屏幕启动的 both 来源。");
            var preparations = new TaskStationPreparationStore(store);
            RequirePathIssuesClear(preparations.Check(preparations.LoadForEditing(MachineId)));
            new MachineProjectPackageService(store, MachineId, new[] { "Virtual" },
                validateCard: card => card.Backend == "Virtual" && card.Vendor == "Virtual"
                    && card.CardType == "VirtualMotionCard" && card.AdapterType == "Virtual" && card.AxisCount == 2 && card.CardCount == 1
                    ? null : "路径工程必须使用单卡双轴软件控制器。",
                resolveTaskCapabilities: backend => backend == "Virtual" ? PathCapabilities() : null).ValidateTaskOnlyProject();
            var draft = workspace.Load(MachineId);
            Require(draft.BaseSignature == workspace.ComputeSignature(MachineId), "路径工程草稿来源没有同步。");
            Console.WriteLine("PASS: 2 轴、7 DI、1 DO、3 任务、1 工位、1 独立操作、1 共用机构及回零准备的正式引用检查。");
        }

        private static void RequirePathIssuesClear(IEnumerable<TaskValidationIssue> issues)
        {
            string[] errors = issues.Where(issue => issue.Severity == TaskIssueSeverity.Error).Select(issue => issue.ToString()).ToArray();
            Require(errors.Length == 0, string.Join(Environment.NewLine, errors));
        }

        /// <summary>只配置双轴传感器及初始伺服；回零必须由正式 Host 准备任务执行。</summary>
        private static void ServePath(string root, string exe)
        {
            root = Path.GetFullPath(root);
            CheckPathProject(root);
            int port = ProjectPort(root);
            string stop = Path.Combine(root, PathStopMarker);
            string ready = Path.Combine(root, "PathControllerReady.json");
            Require(!File.Exists(stop) && !File.Exists(ready), "该工程已有本轮就绪或结束证据；请使用新的独立验收工程。");
            string evidence = Path.Combine(root, "PathAcceptanceEvidence", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(evidence);
            string session = ProjectSession(root);
            using (Process controller = StartController(exe, port, session))
            {
                for (int axis = 0; axis < PathAxes.Length; axis++)
                    Raw(port, new JObject
                    {
                        ["command"] = "configureAxisSensors", ["axis"] = axis,
                        ["originInputChannel"] = 100 + 3 * axis, ["negativeInputChannel"] = 101 + 3 * axis, ["positiveInputChannel"] = 102 + 3 * axis,
                        ["originPosition"] = 0, ["originHalfWidth"] = 0.05, ["negativeLimit"] = -45, ["positiveLimit"] = 45
                    });
                SetInput(port, 0, false);
                string lease = (string)Raw(port, new JObject { ["command"] = "acquireLease" })["leaseId"];
                try
                {
                    for (int axis = 0; axis < PathAxes.Length; axis++)
                        Raw(port, new JObject { ["command"] = "servo", ["leaseId"] = lease, ["axis"] = axis, ["value"] = true });
                }
                finally { Raw(port, new JObject { ["command"] = "releaseLease", ["leaseId"] = lease }); }
                JObject initial = ReadPathControllerEvidence(port, controller, session);
                Require((bool)initial["allAxesStopped"]
                    && ((JArray)initial["axes"]).All(axis => (bool)axis["state"]["servoEnabled"] && !(bool)axis["state"]["homed"]),
                    "初始伺服或未回零状态不符，不能交给 Host 验收。");
                SavePathEvidence(Path.Combine(evidence, "initial.json"), initial);
                initial["evidenceDirectory"] = evidence;
                SavePathEvidence(ready, initial);
                Console.WriteLine("双轴模型已就绪，PID=" + controller.Id + "，端口=" + port + "；两轴已使能、未回零。等待正式 Host 初始化。");
                Console.WriteLine("结束前在 Host 停止并断开，再创建：" + stop);
                bool waitingReported = false;
                while (true)
                {
                    if (controller.HasExited) throw new InvalidOperationException("插补设备模型控制器意外退出；配置和证据已保留。");
                    if (!File.Exists(stop)) { Thread.Sleep(250); continue; }
                    JObject final = ReadPathControllerEvidence(port, controller, session);
                    if (!(bool)final["allAxesStopped"])
                    {
                        if (!waitingReported)
                        {
                            SavePathEvidence(Path.Combine(evidence, "end-request-unsettled.json"), final);
                            Console.Error.WriteLine("结束请求已记录，但轴停稳未确认；控制器继续保留，请在 Host 停止并核查。");
                            waitingReported = true;
                        }
                        Thread.Sleep(250); continue;
                    }
                    SavePathEvidence(Path.Combine(evidence, "final.json"), final);
                    final["evidenceDirectory"] = evidence;
                    SavePathEvidence(Path.Combine(root, "FormalHostPathControllerResult.json"), final);
                    controller.Kill();
                    Require(controller.WaitForExit(5000), "已保存停稳证据，但本轮控制器关闭未确认。");
                    Console.WriteLine("PASS: 两轴停稳、位置/限位/原点与实际 DO 已保存，已关闭本轮控制器；工程配置保留。");
                    return;
                }
            }
        }

        private static JObject ReadPathControllerEvidence(int port, Process controller, string session)
        {
            JObject identity = Raw(port, new JObject { ["command"] = "ping" });
            Require((int)identity["processId"] == controller.Id && (string)identity["projectSession"] == session,
                "插补验收控制器身份已变化，不能保存其他进程的证据或关闭它。");
            JObject plant = Raw(port, new JObject { ["command"] = "readRotaryProductionPlant" });
            Require((bool?)plant["configured"] == false, "本双轴工程误启用了十三轴生产模型，不能继续插补验收。");
            var axes = new JArray(); bool stopped = true;
            for (int axis = 0; axis < PathAxes.Length; axis++)
            {
                JObject state = (JObject)Raw(port, new JObject { ["command"] = "readAxis", ["axis"] = axis })["axisState"];
                JObject sensors = (JObject)Raw(port, new JObject { ["command"] = "readAxisSensors", ["axis"] = axis })["axisSensors"];
                double? velocity = (double?)state["velocity"], position = (double?)state["position"];
                stopped &= state["moving"]?.Type == JTokenType.Boolean && (bool)state["moving"] == false
                    && velocity.HasValue && !double.IsNaN(velocity.Value) && !double.IsInfinity(velocity.Value) && Math.Abs(velocity.Value) <= 0.000001
                    && position.HasValue && !double.IsNaN(position.Value) && !double.IsInfinity(position.Value);
                axes.Add(new JObject { ["name"] = PathAxes[axis], ["axis"] = axis, ["state"] = state, ["sensors"] = sensors });
            }
            JObject output = Raw(port, new JObject { ["command"] = "readOutput", ["channel"] = 0 });
            Require(output["value"]?.Type == JTokenType.Boolean, "路径 DO0 实际回读未知，不能生成完整结束证据。");
            return new JObject
            {
                ["capturedAtUtc"] = DateTime.UtcNow.ToString("O"), ["controller"] = identity,
                ["rotaryProductionModelEnabled"] = false, ["allAxesStopped"] = stopped, ["axes"] = axes,
                ["output"] = new JObject { ["name"] = PathOutputName, ["channel"] = 0, ["actualValue"] = output["value"] }
            };
        }

        /// <summary>只发布本轮新证据；写入失败保持控制器，不能以缺失记录宣布收尾成功。</summary>
        private static void SavePathEvidence(string path, JObject document)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            using (var writer = new StreamWriter(file, new UTF8Encoding(false)))
            { writer.Write(document.ToString(Formatting.Indented)); writer.Flush(); file.Flush(true); }
            File.Move(temporary, path);
        }
    }
}
