using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Recovery;
using MotionControl.Host.Wpf.Recovery;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Device.Actions;
using Newtonsoft.Json.Linq;

namespace MotionControl.MachineProject.Checks
{
    internal static partial class Program
    {
        private static int RunTaskOnlyV2Checks()
        {
            string temporary = Path.Combine(Directory.GetCurrentDirectory(), ".v2-" + Guid.NewGuid().ToString("N").Substring(0, 12));
            Directory.CreateDirectory(temporary);
            try
            {
                CheckV2CreationAndLegacyEntry(temporary);
                CheckV2PackageAndLegacyPackage(temporary);
                CheckTaskClearanceConfiguration(temporary);
                CheckMalformedImportedProjectMessage(temporary);
                Console.WriteLine("task-only v2 工程创建、包版本与身份预检通过。");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
            finally { Directory.Delete(temporary, true); }
        }

        private static void CheckMalformedImportedProjectMessage(string temporary)
        {
            string file = Path.Combine(temporary, "broken.mcpkg.json");
            File.WriteAllText(file, "{invalid");
            try
            {
                new MachineProjectCreationService().Import(file, temporary,
                    _ => throw new InvalidOperationException("格式错误时不应创建包服务。"), _ => { });
            }
            catch (InvalidDataException error)
            {
                Require(error.Message.Contains("设备工程包格式错误") && error.InnerException is Newtonsoft.Json.JsonException,
                    "损坏工程包没有提供中文说明并保留解析错误。");
                return;
            }
            throw new InvalidOperationException("损坏工程包意外通过。");
        }

        private static void CheckV2CreationAndLegacyEntry(string temporary)
        {
            string unseeded = Path.Combine(temporary, "ExistingWithoutAlarmRecord");
            var oldProject = new AlarmContinuityStore(new MachineConfigurationStore(unseeded), "Machine01");
            oldProject.Open();
            Require(oldProject.BlockReason != null
                && !Directory.Exists(Path.Combine(unseeded, "Machine01", "Runtime")),
                "缺少报警交接记录的既有工程被自动补写。");
            string root = Path.Combine(temporary, "NewProject");
            var created = new MachineProjectCreationService().Create(root,
                new MachineProjectCreationSettings { EquipmentId = "DeviceA", MachineName = "设备 A", StationCount = 2 });
            JObject marker = JObject.Parse(File.ReadAllText(created.ProjectFilePath));
            Require((int)marker["schemaVersion"] == 2 && (string)marker["equipmentId"] == "DeviceA"
                && (string)marker["name"] == "设备 A", "v2 根入口没有独立保存设备身份和名称。");
            Require(!File.Exists(Path.Combine(root, "Machine01/Parameters/Equipment.json")),
                "新工程仍写入旧设备定义或重复的设备身份。");
            Require(MachineProjectCreationService.ReadProjectRoot(created.ProjectFilePath) == root,
                "v2 根入口不能打开。");
            var service = new MachineProjectPackageService(new MachineConfigurationStore(root), "Machine01",
                new[] { "Virtual" });
            Require(service.GetInitialLoadBlockedReason() == null, "原始 v2 新工程没有首次载入资格。");
            string machine = Path.Combine(root, "Machine01");
            string clean = Path.Combine(machine, "Runtime", "AlarmContinuity.clean");
            string pending = Path.Combine(machine, "Runtime", "AlarmContinuity.pending");
            Require(File.Exists(clean) && !File.Exists(pending)
                && File.ReadAllText(clean) == AlarmContinuityRecordFile.CleanContent("Machine01"),
                "新建软件工程未建立可信的首次报警交接记录。");
            var firstSession = new AlarmContinuityStore(new MachineConfigurationStore(root), "Machine01");
            firstSession.Open();
            Require(firstSession.BlockReason == null && !File.Exists(clean) && File.Exists(pending),
                "新工程首次打开未取得报警交接会话。");
            var hostService = new MachineProjectPackageService(new MachineConfigurationStore(root), "Machine01",
                new[] { "Virtual" }, isCurrentAlarmPendingOwned: firstSession.IsOwnedPendingCurrent);
            Require(service.GetInitialLoadBlockedReason() != null,
                "未持有当前报警会话的工程服务误认首次载入资格。");
            Require(hostService.GetInitialLoadBlockedReason() == null,
                "正式 Host 当前会话的 pending 错误阻断首次载入。");
            byte[] ownedPending = File.ReadAllBytes(pending);
            File.WriteAllText(pending, "changed-session");
            Require(hostService.GetInitialLoadBlockedReason() != null,
                "pending 内容改变后仍允许首次载入。");
            File.WriteAllBytes(pending, ownedPending);
            string backendConfiguration = Path.Combine(machine, "Parameters", "ControllerBackend.json");
            byte[] originalBackendConfiguration = File.ReadAllBytes(backendConfiguration);
            File.AppendAllText(backendConfiguration, " ");
            Require(hostService.GetInitialLoadBlockedReason() != null,
                "当前会话期间工程配置改变后仍允许首次载入。");
            File.WriteAllBytes(backendConfiguration, originalBackendConfiguration);
            Require(hostService.GetInitialLoadBlockedReason() == null,
                "当前会话恢复原始配置后仍错误阻断首次载入。");
            firstSession.CloseIfSettled(true);
            Require(File.Exists(clean) && !File.Exists(pending), "首次会话安全结束未恢复可信记录。");
            Require(service.GetInitialLoadBlockedReason() == null,
                "报警会话安全结束后原始工程仍错误阻断首次载入。");
            byte[] initialClean = File.ReadAllBytes(clean);
            File.WriteAllText(clean, "invalid-record");
            Require(service.GetInitialLoadBlockedReason() != null, "损坏的初始报警交接记录被当作新工程。");
            var corruptSession = new AlarmContinuityStore(new MachineConfigurationStore(root), "Machine01");
            corruptSession.Open();
            Require(corruptSession.BlockReason != null && File.ReadAllText(clean) == "invalid-record"
                && !File.Exists(pending), "损坏记录被打开或覆盖。");
            File.WriteAllBytes(clean, initialClean);
            File.WriteAllText(pending, "old-session");
            Require(service.GetInitialLoadBlockedReason() != null, "旧报警交接未结束仍被当作首次载入。");
            var interruptedSession = new AlarmContinuityStore(new MachineConfigurationStore(root), "Machine01");
            interruptedSession.Open();
            Require(interruptedSession.BlockReason != null && File.ReadAllText(pending) == "old-session",
                "旧会话待交接记录被新会话覆盖。");
            File.Delete(pending);
            Require(service.GetInitialLoadBlockedReason() == null, "撤销测试记录后新建工程仍被错误阻断。");
            string snapshot = "{\"schemaVersion\":2,\"machineId\":\"Machine01\",\"configurationSignature\":\""
                + new string('A', 64) + "\",\"savedAt\":\"2026-11-30T00:00:00+08:00\",\"canResume\":false,"
                + "\"resumeBlockedReason\":\"尚无受控暂停时保存的流程断点。\",\"deviceVariables\":[]}";
            Write(machine, "Runtime/RecoverySnapshot.json", snapshot);
            Require(service.GetInitialLoadBlockedReason() == null, "v2 空关窗记录错误取消首次载入资格。");
            Write(machine, "Runtime/RecoverySnapshot.json", snapshot.Replace("\"schemaVersion\":2", "\"schemaVersion\":1"));
            Require(service.GetInitialLoadBlockedReason() != null, "v1 恢复记录被当作 v2 空关窗证据。");
            File.Delete(Path.Combine(machine, "Runtime/RecoverySnapshot.json"));
            marker["equipmentId"] = "AnotherDevice";
            File.WriteAllText(created.ProjectFilePath, marker.ToString());
            Require(service.GetInitialLoadBlockedReason() != null, "修改根入口身份后仍可首次载入。");
            marker["schemaVersion"] = 1;
            File.WriteAllText(created.ProjectFilePath, marker.ToString());
            ExpectFailure(() => MachineProjectCreationService.ReadProjectRoot(created.ProjectFilePath), "v1");
        }

        private static void CheckV2PackageAndLegacyPackage(string temporary)
        {
            string sourceRoot = Path.Combine(temporary, "SourceProject");
            string sourceMachine = Path.Combine(sourceRoot, "Source01");
            CreateFixture(sourceMachine, "Source01", "AxisA", "TaskEngine");
            File.Delete(Path.Combine(sourceMachine, "Parameters/Equipment.json"));
            Write(sourceMachine, "Parameters/DeviceVariables.json",
                "{\"schemaVersion\":1,\"variables\":[{\"name\":\"Carrier.Occupied\",\"dataType\":\"Boolean\"}]}");
            Write(sourceMachine, "Parameters/MaterialPositions.json",
                "{\"schemaVersion\":1,\"positions\":[{\"id\":\"CarrierA\",\"name\":\"A 夹位\",\"stationId\":\"S1\",\"occupiedVariableName\":\"Carrier.Occupied\"}]}");
            Write(sourceMachine, "Parameters/Communication.json",
                "{\"schemaVersion\":1,\"revision\":0,\"connections\":[],\"templates\":[]}");
            Write(sourceRoot, "EquipmentProject.json",
                "{\"schemaVersion\":2,\"format\":\"MotionControlEquipmentProject\",\"machineId\":\"Source01\",\"equipmentId\":\"DeviceA\",\"name\":\"设备 A\"}");
            var source = new MachineProjectPackageService(new MachineConfigurationStore(sourceRoot), "Source01",
                new[] { "ZMotion" }, validateCard: CheckCard);
            string packagePath = Path.Combine(temporary, "DeviceA.mcpkg.json");
            source.Export(packagePath);
            JObject package = JObject.Parse(File.ReadAllText(packagePath));
            Require((int)package["version"] == 2 && (int)package["project"]["schemaVersion"] == 2
                && (string)package["project"]["equipmentId"] == "DeviceA"
                && (string)package["project"]["name"] == "设备 A", "导出包未携带 v2 工程身份快照。");
            Require(package["files"]["Parameters/Equipment.json"] == null,
                "工程包仍携带旧设备定义。");
            Require(package["files"]["Parameters/MaterialPositions.json"] != null
                && package["files"]["Parameters/Communication.json"] != null,
                "工程包没有携带物料位置或通讯配置。");

            string firstLoadRoot = Path.Combine(temporary, "FirstLoadWhileHostOpen");
            new MachineProjectCreationService().Create(firstLoadRoot,
                new MachineProjectCreationSettings { EquipmentId = "DeviceA", MachineName = "设备 A" });
            var firstLoadSession = new AlarmContinuityStore(new MachineConfigurationStore(firstLoadRoot), "Machine01");
            firstLoadSession.Open();
            Require(firstLoadSession.IsOwnedPendingCurrent(), "首次载入测试没有取得当前 Host 报警交接记录。");
            var firstLoadService = new MachineProjectPackageService(new MachineConfigurationStore(firstLoadRoot), "Machine01",
                new[] { "Virtual", "ZMotion" }, validateCard: CheckCard,
                resolveTaskCapabilities: backend => new TaskDeviceCapabilities(backend, true, true),
                isCurrentAlarmPendingOwned: firstLoadSession.IsOwnedPendingCurrent);
            var firstLoadPreview = firstLoadService.PreviewInitialLoad(packagePath);
            Require(firstLoadPreview.IsInitialLoad, "当前 Host 会话未得到首次载入专用预览。");
            string firstLoadBackup = firstLoadService.ApplyInitialLoad(firstLoadPreview, () => true);
            Require(Directory.Exists(firstLoadBackup) && firstLoadSession.IsOwnedPendingCurrent()
                && !firstLoadService.HasPendingApply,
                "当前 Host 会话的首次载入未应用完成或覆盖了报警交接记录。");

            string targetRoot = Path.Combine(temporary, "TargetProject");
            new MachineProjectCreationService().Create(targetRoot,
                new MachineProjectCreationSettings { EquipmentId = "DeviceA", MachineName = "设备 A" });
            var missingCapabilities = new MachineProjectPackageService(new MachineConfigurationStore(targetRoot), "Machine01",
                new[] { "Virtual", "ZMotion" }, validateCard: CheckCard);
            ExpectFailure(() => missingCapabilities.Preview(packagePath), "任务执行能力");
            var target = new MachineProjectPackageService(new MachineConfigurationStore(targetRoot), "Machine01",
                new[] { "Virtual", "ZMotion" }, validateCard: CheckCard,
                resolveTaskCapabilities: backend => backend == "ZMotion"
                    ? new TaskDeviceCapabilities("ZMotion", true, true) : new TaskDeviceCapabilities("Virtual", true, true, true));
            JObject invalidLocationPackage = (JObject)package.DeepClone();
            string materialPath = "Parameters/MaterialPositions.json";
            JObject invalidLocations = JObject.Parse((string)invalidLocationPackage["files"][materialPath]);
            invalidLocations["positions"][0]["stationId"] = "MissingStation";
            SetPackageFile(invalidLocationPackage, materialPath, invalidLocations.ToString());
            string invalidLocationPath = Path.Combine(temporary, "InvalidMaterial.mcpkg.json");
            File.WriteAllText(invalidLocationPath, invalidLocationPackage.ToString());
            ExpectFailure(() => target.Preview(invalidLocationPath), "所属工位不存在");
            MachineProjectPreview preview = target.Preview(packagePath);
            Require(preview.EquipmentName == "设备 A" && preview.ExecutionOwner == "TaskEngine",
                "v2 预览未从根工程身份确定名称和任务执行方式。");
            string targetMarker = Path.Combine(targetRoot, "EquipmentProject.json");
            byte[] markerBeforeEdit = File.ReadAllBytes(targetMarker);
            File.AppendAllText(targetMarker, " ");
            ExpectFailure(() => target.Apply(preview, () => true), "入口发生变化");
            File.WriteAllBytes(targetMarker, markerBeforeEdit);
            Require(!target.HasPendingApply, "工程身份变化时仍进入应用事务。");
            JObject actionPackage = (JObject)package.DeepClone();
            JObject task = JObject.Parse((string)actionPackage["files"]["Tasks/T1.json"]);
            ((JArray)task["root"]["children"]).Add(JObject.Parse(
                "{\"kind\":\"DeviceAction\",\"id\":\"action1\",\"name\":\"夹取\",\"timeoutMs\":1000,\"actionId\":\"tool.pick\",\"parameters\":{}}"));
            SetPackageFile(actionPackage, "Tasks/T1.json", task.ToString());
            string actionPackagePath = Path.Combine(temporary, "ActionProject.mcpkg.json");
            File.WriteAllText(actionPackagePath, actionPackage.ToString());
            ExpectFailure(() => target.Preview(actionPackagePath), "未登记");
            var actions = new DeviceActionRegistry();
            actions.Register(new DeviceActionDescriptor("tool.pick", "夹取", new DeviceActionParameterDescriptor[0],
                new string[0], new string[0]), (context, cancellationToken) => Task.FromResult(DeviceActionResult.Confirmed));
            var actionTarget = new MachineProjectPackageService(new MachineConfigurationStore(targetRoot), "Machine01",
                new[] { "Virtual", "ZMotion" }, validateCard: CheckCard,
                actionRegistry: actions, resolveTaskCapabilities: backend => new TaskDeviceCapabilities(backend, true, true));
            Require(actionTarget.Preview(actionPackagePath).Files.Contains("Tasks/T1.json"),
                "工程包预检没有使用 Host 登记的具名动作。");
            string targetMachine = Path.Combine(targetRoot, "Machine01");
            byte[] draft = File.ReadAllBytes(Path.Combine(targetMachine, "Drafts/TaskWorkspace.json"));
            Write(targetMachine, "Runtime/RecoverySnapshot.json", "现场待核查证据");
            string backup = target.Apply(preview, () => true);
            Require(Directory.Exists(backup) && !target.HasPendingApply,
                "v2 工程应用没有留下可核验备份或仍处于中断状态。");
            Require(File.ReadAllBytes(Path.Combine(targetMachine, "Drafts/TaskWorkspace.json")).SequenceEqual(draft)
                && File.ReadAllText(Path.Combine(targetMachine, "Runtime/RecoverySnapshot.json")) == "现场待核查证据",
                "工程应用覆盖了任务草稿或现场恢复证据。");
            Require((string)JObject.Parse(File.ReadAllText(Path.Combine(targetMachine, "Parameters/TaskMachine.json")))["machineId"] == "Machine01"
                && MachineProjectCreationService.ReadProjectIdentity(Path.Combine(targetRoot, "EquipmentProject.json")).EquipmentId == "DeviceA",
                "v2 应用没有重绑定运行清单或改写了根设备身份。");
            Require(File.Exists(Path.Combine(targetMachine, "Parameters/MaterialPositions.json"))
                && File.Exists(Path.Combine(targetMachine, "Parameters/Communication.json")),
                "工程应用没有安装物料位置或通讯配置。");
            target.ValidateTaskOnlyProject();
            actionTarget.Apply(actionTarget.Preview(actionPackagePath), () => true);
            actionTarget.ValidateTaskOnlyProject();
            ExpectFailure(() => target.ValidateTaskOnlyProject(), "未登记");

            string importedParent = Path.Combine(temporary, "I");
            Directory.CreateDirectory(importedParent);
            var creation = new MachineProjectCreationService();
            MachineProjectCreationResult imported = creation.Import(packagePath, importedParent,
                store => new MachineProjectPackageService(store, "Machine01", new[] { "ZMotion", "Virtual" }, validateCard: CheckCard,
                    resolveTaskCapabilities: backend => new TaskDeviceCapabilities(backend, true, true)), path => { });
            Require(MachineProjectCreationService.ReadProjectIdentity(imported.ProjectFilePath).EquipmentId == "DeviceA"
                && !File.Exists(Path.Combine(imported.MachineDirectory, "Parameters/Equipment.json")),
                "独立导入没有从 v2 包建立唯一根身份。");
            JObject legacy = (JObject)package.DeepClone();
            legacy["version"] = 1;
            string legacyPath = Path.Combine(temporary, "legacy.mcpkg.json");
            File.WriteAllText(legacyPath, legacy.ToString());
            ExpectFailure(() => target.Preview(legacyPath), "v1");
            string legacyParent = Path.Combine(temporary, "LegacyImport");
            Directory.CreateDirectory(legacyParent);
            ExpectFailure(() => creation.Import(legacyPath, legacyParent,
                store => new MachineProjectPackageService(store, "Machine01", new[] { "ZMotion", "Virtual" }, validateCard: CheckCard), path => { }), "v1");
            Require(!Directory.Exists(Path.Combine(legacyParent, "DeviceA")), "旧版工程包被自动迁移或发布。");
            Require(!target.HasPendingApply, "拒绝旧版工程包时创建了应用事务。");
            JObject wrongIdentity = (JObject)package.DeepClone();
            wrongIdentity["project"]["equipmentId"] = "AnotherDevice";
            using (var hash = System.Security.Cryptography.SHA256.Create())
                wrongIdentity["projectHash"] = Convert.ToBase64String(hash.ComputeHash(
                    System.Text.Encoding.UTF8.GetBytes(((JObject)wrongIdentity["project"]).ToString(Newtonsoft.Json.Formatting.None))));
            File.WriteAllText(legacyPath, wrongIdentity.ToString());
            ExpectFailure(() => target.Preview(legacyPath), "设备标识");
        }
    }
}
