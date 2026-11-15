using System;
using System.IO;
using System.Linq;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Validation;
using Newtonsoft.Json.Linq;

namespace MotionControl.MachineProject.Checks
{
    /// <summary>空白工程的独立目录、编辑草稿与入口文件检查。</summary>
    internal static partial class Program
    {
        /// <summary>验证独立新建不复制任务、运行记录或猜测安全条件，并覆盖容量与使用数量的边界。</summary>
        private static void CheckBlankProjectCreation(string temporary)
        {
            var service = new MachineProjectCreationService();
            var sessions = new System.Collections.Generic.HashSet<string>(StringComparer.Ordinal);
            string current = Path.Combine(temporary, "ExistingProject");
            Write(current, "Machine01/Runtime/RecoverySnapshot.json", "现场证据");
            Write(current, "Machine01/Drafts/TaskWorkspace.json", "旧草稿");
            Write(current, "Machine01/Parameters/User.json", "旧设备配置");
            var sizes = new[]
            {
                new MachineProjectCreationSettings { MachineName = " 零配置设备 ", PhysicalAxisCount = 1, UsedAxisCount = 0, StationCount = 0 },
                new MachineProjectCreationSettings { MachineName = "四轴设备", PhysicalAxisCount = 16, UsedAxisCount = 4, DigitalInputCount = 8, DigitalOutputCount = 6, StationCount = 3, SoftwarePort = 19322 },
                new MachineProjectCreationSettings { MachineName = "最大规模", PhysicalAxisCount = 64, UsedAxisCount = 64, DigitalInputCount = 4096, DigitalOutputCount = 4096, StationCount = 128, SoftwarePort = 65535 }
            };
            for (int index = 0; index < sizes.Length; index++)
            {
                MachineProjectCreationSettings settings = sizes[index];
                string root = Path.Combine(temporary, "BlankProject" + index);
                MachineProjectCreationResult result = service.Create(root, settings);
                string sessionPath = Path.Combine(root, "ProjectSession.id");
                Require(File.Exists(sessionPath), "新工程缺少独立控制器会话编号。");
                string sessionId = File.ReadAllText(sessionPath);
                Require(Guid.TryParseExact(sessionId, "N", out Guid sessionGuid) && sessionGuid != Guid.Empty && sessions.Add(sessionId), "新工程复用了无效或旧控制器会话编号。");
                Require(result.ConfigurationRootDirectory == root && result.MachineId == "Machine01"
                    && result.MachineDirectory == Path.Combine(root, "Machine01") && result.MachineName == settings.MachineName.Trim(), "创建结果路径或设备名错误。");
                Require(MachineProjectCreationService.ReadProjectRoot(result.ProjectFilePath) == root, "工程入口未返回独立配置根目录。");
                var store = new MachineConfigurationStore(root);
                JObject cards = store.LoadJson<JObject>("Machine01", "HardwareConfig/MotionCards.json");
                JArray axes = (JArray)store.LoadJson<JObject>("Machine01", "HardwareConfig/AxisParameters.json")["axes"];
                JObject io = store.LoadJson<JObject>("Machine01", "HardwareConfig/IoMapping.json");
                Require((int)cards["axisCount"] == settings.PhysicalAxisCount && axes.Count == settings.UsedAxisCount, "物理轴容量被错误当作使用轴数量。");
                Require(axes.All(axis => axis["unitsPerEngineeringUnit"].Type == JTokenType.Null && axis["softLimitEnabled"].Type == JTokenType.Null), "空工程猜测了未确认的物理轴参数。");
                Require(((JArray)io["digitalInputs"]).Count == settings.DigitalInputCount && ((JArray)io["digitalOutputs"]).Count == settings.DigitalOutputCount, "IO 数量不匹配。");
                Require((string)store.LoadJson<JObject>("Machine01", "HardwareConfig/SafetyInterlock.json")["emergencyStopInputName"] == "", "空工程擅自指定了急停输入。");
                JObject equipment = store.LoadJson<JObject>("Machine01", "Parameters/Equipment.json");
                Require((string)equipment["definition"] == "ConfiguredTaskMachine" && (string)equipment["executionOwner"] == "TaskEngine", "空工程未选择通用任务执行入口。");
                JObject backend = store.LoadJson<JObject>("Machine01", "Parameters/ControllerBackend.json");
                Require((string)backend["backend"] == "Virtual" && (int)backend["port"] == settings.SoftwarePort, "新工程后端或端口错误。");
                var workspace = new TaskWorkspaceStore(store);
                TaskWorkspaceDocument draft = workspace.Load("Machine01");
                Require(draft.BaseSignature == workspace.ComputeSignature("Machine01"), "整体发布工程后草稿来源签名失效。");
                Require(draft.Tasks.Count == 0 && draft.Machine.Stations.Count == settings.StationCount
                    && draft.Machine.Stations.All(station => !station.Enabled && string.IsNullOrEmpty(station.TaskId) && station.Mode == StationTaskMode.OnRequest), "新建工位未保持禁用、未绑定任务的草稿状态。");
                Require(workspace.Check(draft).Any(issue => issue.Severity == TaskIssueSeverity.Error), "不完整空工程被错误通过运行校验。");
                Require(!File.Exists(Path.Combine(result.MachineDirectory, "Parameters/TaskMachine.json"))
                    && !Directory.Exists(Path.Combine(result.MachineDirectory, "Runtime"))
                    && !Directory.Exists(Path.Combine(result.MachineDirectory, "Tasks")), "新工程引入了运行清单、运行证据或示例任务。");
                Require(!Directory.GetFiles(root, "*", SearchOption.AllDirectories).Any(path => path.Contains("Demo")), "新工程引入了示例文件。");
                ExpectFailure(() => service.Create(root, settings), "已存在");
            }
            ExpectFailure(() => service.Create(current, new MachineProjectCreationSettings()), "已存在");
            Require(File.ReadAllText(Path.Combine(current, "Machine01/Runtime/RecoverySnapshot.json")) == "现场证据"
                && File.ReadAllText(Path.Combine(current, "Machine01/Drafts/TaskWorkspace.json")) == "旧草稿"
                && File.ReadAllText(Path.Combine(current, "Machine01/Parameters/User.json")) == "旧设备配置", "创建或拒绝覆盖时改变了旧工程。");
            string invalid = Path.Combine(temporary, "InvalidNewProject");
            ExpectAnyFailure(() => service.Create(invalid, null));
            ExpectFailure(() => service.Create(invalid, new MachineProjectCreationSettings { MachineName = " " }), "名称");
            ExpectFailure(() => service.Create(invalid, new MachineProjectCreationSettings { PhysicalAxisCount = 65 }), "物理轴");
            ExpectFailure(() => service.Create(invalid, new MachineProjectCreationSettings { PhysicalAxisCount = 0 }), "物理轴");
            ExpectFailure(() => service.Create(invalid, new MachineProjectCreationSettings { UsedAxisCount = 17 }), "使用轴");
            ExpectFailure(() => service.Create(invalid, new MachineProjectCreationSettings { UsedAxisCount = -1 }), "使用轴");
            ExpectFailure(() => service.Create(invalid, new MachineProjectCreationSettings { DigitalInputCount = -1 }), "数字输入");
            ExpectFailure(() => service.Create(invalid, new MachineProjectCreationSettings { DigitalOutputCount = 4097 }), "数字输出");
            ExpectFailure(() => service.Create(invalid, new MachineProjectCreationSettings { StationCount = 129 }), "工位");
            ExpectFailure(() => service.Create(invalid, new MachineProjectCreationSettings { SoftwarePort = 0 }), "端口");
            ExpectFailure(() => service.Create("C:relative-project", new MachineProjectCreationSettings()), "相对路径");
            Require(!Directory.Exists(invalid), "校验失败后遗留半成品目标工程。");
            ExpectFailure(() => MachineProjectCreationService.ReadProjectRoot(Path.Combine(current, "Machine01/Parameters/User.json")), "入口");
            string marker = Path.Combine(temporary, "BlankProject0", "EquipmentProject.json");
            string savedMarker = File.ReadAllText(marker);
            File.WriteAllText(marker, "{\"schemaVersion\":1,\"format\":\"Other\",\"machineId\":\"Machine01\",\"name\":\"设备\"}");
            ExpectFailure(() => MachineProjectCreationService.ReadProjectRoot(marker), "格式");
            File.WriteAllText(marker, savedMarker.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 1,\"schemaVersion\": 1"));
            ExpectAnyFailure(() => MachineProjectCreationService.ReadProjectRoot(marker));
            File.WriteAllText(marker, savedMarker + "{}");
            ExpectAnyFailure(() => MachineProjectCreationService.ReadProjectRoot(marker));
            File.WriteAllText(marker, savedMarker);
            string backendFile = Path.Combine(temporary, "BlankProject0", "Machine01/Parameters/ControllerBackend.json");
            File.Delete(backendFile);
            ExpectFailure(() => MachineProjectCreationService.ReadProjectRoot(marker), "配置");
            Console.WriteLine("空白工程：容量/使用轴分离、0/常规/最大规模、禁用工位草稿、运行拒绝、独立目录及入口检查通过。");
        }
    }
}
