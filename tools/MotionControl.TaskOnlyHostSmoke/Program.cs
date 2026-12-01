using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Preparation;
using MotionControl.TaskEngine.Validation;
using Newtonsoft.Json.Linq;

namespace MotionControl.TaskOnlyHostSmoke
{
    /// <summary>Creates a self-contained v2 equipment project for formal Host smoke checks.</summary>
    internal static partial class Program
    {
        private const string SmokeRootEnvironmentVariable = "MOTIONCONTROL_SMOKE_ROOT";
        private const string MachineId = MachineProjectCreationService.DefaultMachineId;
        private const string Axis = "Load_X";
        private const string Emergency = "EmergencyStop";
        private const string PartPresent = "PartPresent";
        private const string ClampClosed = "ClampClosed";
        private const string Clamp = "Clamp";
        private const string AlarmCode = "SMOKE_CLAMP_TIMEOUT";
        private const string PartAlarmCode = "SMOKE_PART_TIMEOUT";
        private const string ReleaseAlarmCode = "SMOKE_RELEASE_TIMEOUT";

        private static int Main(string[] args)
        {
            try
            {
                if (args.Length < 2 || args.Length > 3)
                    throw new ArgumentException("Usage: create <absolute-new-project-root> <port> | check <absolute-project-root> | exercise <absolute-project-root> <Release-controller-exe>");
                if (args[0] == "create" || args[0] == "create-ui")
                {
                    if (args.Length != 3 || !int.TryParse(args[2], out int port) || port < 1024 || port > 65535)
                        throw new ArgumentException("create requires a valid unprivileged port.");
                    Create(args[1], port);
                    if (args[0] == "create-ui") AddUiStations(args[1]);
                }
                else if (args[0] == "check" && args.Length == 2) Check(args[1]);
                else if (args[0] == "exercise" && args.Length == 3)
                    ExerciseAsync(args[1], args[2]).GetAwaiter().GetResult();
                else throw new ArgumentException("Unknown command or wrong argument count.");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        private static void Create(string root, int port)
        {
            RequireSmokeRoot(root, false);
            var created = new MachineProjectCreationService().Create(root, new MachineProjectCreationSettings
            {
                EquipmentId = "TaskSmoke", MachineName = "任务上料定位验证", PhysicalAxisCount = 4,
                UsedAxisCount = 1, DigitalInputCount = 3, DigitalOutputCount = 1,
                StationCount = 1, SoftwarePort = port
            });
            var store = new MachineConfigurationStore(created.ConfigurationRootDirectory);
            ConfigureHardware(store);
            ConfigureAlarmAndDisplayFeedback(store);
            PublishTasks(store);
            PublishPreparation(store);
            Check(root);
            Console.WriteLine("Created isolated v2 smoke project: " + root);
            Console.WriteLine("Port: " + port + "; axis Load_X=0, DI EmergencyStop=0, PartPresent=1, ClampClosed=2, DO Clamp=0.");
        }

        private static void RequireSmokeRoot(string root, bool mustExist)
        {
            if (!IsLocalAbsolutePath(root))
                throw new ArgumentException("Use an absolute smoke project path.");
            string full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string boundary = GetSmokeBoundary();
            if (!string.Equals(Path.GetDirectoryName(full), boundary, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Smoke projects must be a direct child of " + boundary);
            if (Directory.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("Smoke project cannot be a directory link: " + full);
            if (mustExist && !Directory.Exists(full)) throw new DirectoryNotFoundException(full);
            if (!mustExist && (Directory.Exists(full) || File.Exists(full)))
                throw new IOException("Target project already exists: " + full);
        }

        private static string GetSmokeBoundary()
        {
            string configured = Environment.GetEnvironmentVariable(SmokeRootEnvironmentVariable);
            if (!IsLocalAbsolutePath(configured))
                throw new ArgumentException(SmokeRootEnvironmentVariable + " must name an existing absolute local artifacts\\smoke directory.");
            string boundary = Path.GetFullPath(configured).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string parent = Path.GetDirectoryName(boundary);
            if (parent == null || !string.Equals(Path.GetFileName(boundary), "smoke", StringComparison.OrdinalIgnoreCase)
                || !string.Equals(Path.GetFileName(parent), "artifacts", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException(SmokeRootEnvironmentVariable + " must name an artifacts\\smoke directory.");
            string[] protectedRoots =
            {
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)
            };
            foreach (string protectedRoot in protectedRoots.Where(value => !string.IsNullOrWhiteSpace(value)))
                if (IsSameOrChild(boundary, protectedRoot))
                    throw new ArgumentException("Smoke root cannot be under application data: " + boundary);
            if (!Directory.Exists(boundary))
                throw new DirectoryNotFoundException("Smoke root directory does not exist: " + boundary);
            for (var current = new DirectoryInfo(boundary); current != null; current = current.Parent)
                if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("Smoke root cannot contain a directory link: " + current.FullName);
            return boundary;
        }

        private static bool IsLocalAbsolutePath(string path)
        {
            return !string.IsNullOrWhiteSpace(path) && path == path.Trim()
                && path.Length >= 3 && char.IsLetter(path[0]) && path[1] == ':'
                && (path[2] == Path.DirectorySeparatorChar || path[2] == Path.AltDirectorySeparatorChar);
        }

        private static bool IsSameOrChild(string path, string directory)
        {
            string parent = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return string.Equals(path, parent, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(parent + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private static void ConfigureHardware(MachineConfigurationStore store)
        {
            JObject axes = store.LoadJson<JObject>(MachineId, "HardwareConfig/AxisParameters.json");
            JObject axis = (JObject)((JArray)axes["axes"])[0];
            axis["name"] = Axis;
            axis["engineeringUnit"] = "mm";
            axis["unitsPerEngineeringUnit"] = 1000;
            axis["minimumPosition"] = -5;
            axis["maximumPosition"] = 100;
            axis["softLimitEnabled"] = true;
            axis["manualSpeed"] = 20;
            axis["positionTolerance"] = 0.05;
            store.SaveJson(MachineId, "HardwareConfig/AxisParameters.json", axes);

            JObject io = store.LoadJson<JObject>(MachineId, "HardwareConfig/IoMapping.json");
            JArray inputs = (JArray)io["digitalInputs"];
            ((JObject)inputs[0])["name"] = Emergency;
            ((JObject)inputs[1])["name"] = PartPresent;
            ((JObject)inputs[2])["name"] = ClampClosed;
            ((JObject)((JArray)io["digitalOutputs"])[0])["name"] = Clamp;
            store.SaveJson(MachineId, "HardwareConfig/IoMapping.json", io);
            store.SaveJson(MachineId, "HardwareConfig/SafetyInterlock.json",
                new JObject { ["schemaVersion"] = 1, ["emergencyStopInputName"] = Emergency });
        }

        private static void ConfigureAlarmAndDisplayFeedback(MachineConfigurationStore store)
        {
            new MachineAlarmCatalogStore(store).Save(MachineId, new MachineAlarmCatalogDocument
            {
                Alarms = new List<MachineAlarmCatalogEntry>
                {
                    new MachineAlarmCatalogEntry
                    {
                        Code = AlarmCode, Message = "夹具闭合反馈超时", Kind = MachineAlarmKind.StopMachine,
                        CheckGuidance = "检查夹具动作与夹紧到位输入。",
                        RecoveryGuidance = "解除故障，确认载具状态，再复位并由操作员继续。"
                    },
                    new MachineAlarmCatalogEntry
                    {
                        Code = PartAlarmCode, Message = "等待来料超时", Kind = MachineAlarmKind.StopMachine,
                        CheckGuidance = "检查上料位是否有料及到料传感器。",
                        RecoveryGuidance = "确认物料状态后复位，操作员决定是否继续。"
                    },
                    new MachineAlarmCatalogEntry
                    {
                        Code = ReleaseAlarmCode, Message = "夹具释放反馈超时", Kind = MachineAlarmKind.StopMachine,
                        CheckGuidance = "检查夹具是否已释放及反馈传感器。",
                        RecoveryGuidance = "解除故障并核对物料状态后复位。"
                    }
                }
            });
            new IoFeedbackAssociationStore(store, MachineId).Save(new IoFeedbackAssociationConfiguration
            {
                Associations = new List<IoFeedbackAssociation>
                {
                    new IoFeedbackAssociation { OutputName = Clamp, InputNames = new List<string> { ClampClosed } }
                }
            });
        }

        private static void PublishTasks(MachineConfigurationStore store)
        {
            var workspace = new TaskWorkspaceStore(store,
                new TaskDeviceCapabilities("Virtual", true, true, true));
            TaskWorkspaceDocument draft = workspace.Load(MachineId);
            // Creation writes the blank draft before its hardware is configured here.
            // Preserve that draft and explicitly rebase it to the new axis/IO/alarm sources.
            if (draft.BaseSignature != workspace.ComputeSignature(MachineId))
                workspace.RebaseDraftToCurrentSources(draft);
            draft.Machine.Name = "任务上料定位验证";
            StationTaskConfiguration station = draft.Machine.Stations.Single();
            station.StationId = "LoadStation";
            station.Name = "上料定位";
            station.TaskId = "LoadCycle";
            station.Enabled = true;
            station.Mode = StationTaskMode.Cyclic;
            station.CycleIntervalMs = 100;
            draft.Tasks.Add(new TaskWorkspaceTask { FileName = "PrepareLoad.json", Definition = PreparationTask() });
            draft.Tasks.Add(new TaskWorkspaceTask { FileName = "LoadCycle.json", Definition = CycleTask() });
            workspace.SaveDraft(draft);
            RequireNoErrors(workspace.Check(draft));
            workspace.Apply(draft, out string warning);
            if (!string.IsNullOrWhiteSpace(warning)) throw new InvalidOperationException(warning);
        }

        private static TaskDefinition PreparationTask()
        {
            return new TaskDefinition
            {
                TaskId = "PrepareLoad", Name = "上料模组回零待机",
                Root = new SequenceNode { Id = "prepare-root", Name = "准备上料模组", TimeoutMs = 30000,
                    Children = new List<TaskNode>
                    {
                        new AxisCommandNode { Id = "home-x", Name = "Load_X 回零", AxisName = Axis,
                            Command = TaskAxisCommand.Home, TimeoutMs = 10000 },
                        Move("park-x", "移动到待机位", 0)
                    } }
            };
        }

        private static TaskDefinition CycleTask()
        {
            return new TaskDefinition
            {
                TaskId = "LoadCycle", Name = "上料定位循环",
                Root = new SequenceNode { Id = "cycle-root", Name = "上料循环", TimeoutMs = 60000,
                    Children = new List<TaskNode>
                    {
                        new WaitInputNode { Id = "wait-part", Name = "等待来料", InputName = PartPresent,
                            Expected = true, TimeoutMs = 10000, TimeoutAlarmCodes = new List<string> { PartAlarmCode } },
                        new SetOutputNode { Id = "clamp-on", Name = "夹具闭合", OutputName = Clamp,
                            Value = true, TimeoutMs = 3000 },
                        new WaitInputNode { Id = "wait-clamp", Name = "等待夹紧到位", InputName = ClampClosed,
                            Expected = true, TimeoutMs = 2500, TimeoutAlarmCodes = new List<string> { AlarmCode } },
                        Move("position-x", "上料定位", 20),
                        Move("return-x", "退出装夹区", 0),
                        new SetOutputNode { Id = "clamp-off", Name = "夹具释放", OutputName = Clamp,
                            Value = false, TimeoutMs = 3000 },
                        new WaitInputNode { Id = "wait-release", Name = "等待夹具释放反馈", InputName = ClampClosed,
                            Expected = false, TimeoutMs = 2500, TimeoutAlarmCodes = new List<string> { ReleaseAlarmCode } },
                        new DelayNode { Id = "cycle-gap", Name = "周期间隔", Milliseconds = 500, TimeoutMs = 1500 }
                    } }
            };
        }

        private static MoveAxisNode Move(string id, string name, double position)
        {
            return new MoveAxisNode
            {
                Id = id, Name = name, AxisName = Axis, Mode = TaskMoveMode.Absolute, TimeoutMs = 10000,
                Target = new TaskValueBinding { Source = TaskValueSource.Constant,
                    DataType = DeviceVariableType.Number, Constant = position.ToString(System.Globalization.CultureInfo.InvariantCulture) },
                Profile = new TaskMotionProfile { Speed = 40, Acceleration = 100, Deceleration = 100 }
            };
        }

        private static void PublishPreparation(MachineConfigurationStore store)
        {
            var editor = new TaskStationPreparationStore(store);
            TaskStationPreparationEditDocument draft = editor.LoadForEditing(MachineId);
            draft.Configuration.Stations.Add(new TaskStationPreparationDefinition
            {
                Id = "LoadReady", Name = "上料模组准备", TaskId = "PrepareLoad",
                StationIds = new List<string> { "LoadStation" },
                Axes = new List<TaskPreparationAxis>
                {
                    new TaskPreparationAxis { Name = Axis, Position = 0, Tolerance = 0.05 }
                },
                Inputs = new List<TaskPreparationSignal>
                {
                    new TaskPreparationSignal { Name = PartPresent, Expected = false },
                    new TaskPreparationSignal { Name = ClampClosed, Expected = false }
                },
                Outputs = new List<TaskPreparationSignal>
                {
                    new TaskPreparationSignal { Name = Clamp, Expected = false }
                }
            });
            RequireNoErrors(editor.Check(draft));
            editor.Apply(draft, () => true);
        }

        private static void Check(string root)
        {
            RequireSmokeRoot(root, true);
            string marker = Path.Combine(root, "EquipmentProject.json");
            if (!string.Equals(MachineProjectCreationService.ReadProjectRoot(marker), Path.GetFullPath(root),
                StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("v2 root mismatch.");
            var store = new MachineConfigurationStore(root);
            JObject axes = store.LoadJson<JObject>(MachineId, "HardwareConfig/AxisParameters.json");
            JObject axis = (JObject)((JArray)axes["axes"]).Single();
            JObject io = store.LoadJson<JObject>(MachineId, "HardwareConfig/IoMapping.json");
            JArray inputs = (JArray)io["digitalInputs"];
            JArray outputs = (JArray)io["digitalOutputs"];
            if ((string)axis["name"] != Axis || (string)axis["controllerId"] != "Card01" || (int?)axis["axisNumber"] != 0
                || inputs.Count != 3 || outputs.Count != 1
                || (string)inputs[0]["name"] != Emergency || (int?)inputs[0]["channel"] != 0
                || (string)inputs[1]["name"] != PartPresent || (int?)inputs[1]["channel"] != 1
                || (string)inputs[2]["name"] != ClampClosed || (int?)inputs[2]["channel"] != 2
                || (string)outputs[0]["name"] != Clamp || (int?)outputs[0]["channel"] != 0)
                throw new InvalidOperationException("Smoke physical axis or IO mapping changed; exercise requires the original fixture.");
            var workspace = new TaskWorkspaceStore(store,
                new TaskDeviceCapabilities("Virtual", true, true, true));
            TaskWorkspaceDocument active = workspace.Load(MachineId, false);
            RequireNoErrors(workspace.Check(active));
            if (active.Tasks.Count != 2 || active.Machine.Stations.Count != 1
                || !active.Machine.Stations[0].Enabled)
                throw new InvalidOperationException("Published tasks or station missing.");
            var prep = new TaskStationPreparationStore(store).Load(MachineId);
            if (prep?.Stations.Count != 1 || prep.Stations[0].TaskId != "PrepareLoad")
                throw new InvalidOperationException("Published preparation missing.");
            new MachineProjectPackageService(store, MachineId, new[] { "Virtual" },
                validateCard: card => card.Backend == "Virtual" && card.Vendor == "Virtual"
                    && card.CardType == "VirtualMotionCard" && card.AdapterType == "Virtual"
                    && card.AxisCount == 4 && card.CardCount == 1 ? null : "Smoke controller selection mismatch.",
                resolveTaskCapabilities: backend => new TaskDeviceCapabilities(backend, true, true, true))
                .ValidateTaskOnlyProject();
            Console.WriteLine("PASS: v2 identity, task-only package, published station/steps, preparation, axes and IO references.");
        }

        private static void RequireNoErrors(IEnumerable<TaskValidationIssue> issues)
        {
            string[] errors = issues.Where(issue => issue.Severity == TaskIssueSeverity.Error)
                .Select(issue => issue.ToString()).ToArray();
            if (errors.Length != 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));
        }
    }
}
