using System;
using System.IO;
using System.Linq;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Editing;
using Newtonsoft.Json.Linq;

namespace MotionControl.MachineProject.Checks
{
    internal static partial class Program
    {
        /// <summary>新建工程才拥有首次载入证据，旧工程不能据空任务或固定目录标识取得资格。</summary>
        private static void CheckInitialProjectLoad(string temporary)
        {
            string root = Path.Combine(temporary, "InitialLoadTarget");
            new MachineProjectCreationService().Create(root, new MachineProjectCreationSettings { EquipmentId = "LoadTarget" });
            JObject marker = JObject.Parse(File.ReadAllText(Path.Combine(root, MachineProjectCreationService.ProjectFileName)));
            Require(marker["initialLoad"] is JObject, "新建工程未保存首次载入资格证据。");
            var target = InitialLoadService(root);
            Require(target.GetInitialLoadBlockedReason() == null, "原始新建工程不能取得首次载入资格。");
            string markerPath = Path.Combine(root, MachineProjectCreationService.ProjectFileName);
            string markerText = File.ReadAllText(markerPath);
            marker.Remove("initialLoad"); File.WriteAllText(markerPath, marker.ToString());
            Require(target.GetInitialLoadBlockedReason() != null, "旧工程仅凭空任务取得了首次载入资格。");
            File.WriteAllText(markerPath, markerText);
            string sessionPath = Path.Combine(root, "ProjectSession.id");
            string originalSession = File.ReadAllText(sessionPath);
            File.WriteAllText(sessionPath, Guid.NewGuid().ToString("N"));
            Require(target.GetInitialLoadBlockedReason() != null, "更换控制器会话后仍取得原工程载入资格。");
            File.WriteAllText(sessionPath, originalSession);

            string machine = Path.Combine(root, "Machine01");
            string draftPath = Path.Combine(machine, "Drafts/TaskWorkspace.json");
            byte[] initialDraft = File.ReadAllBytes(draftPath);
            string equipmentPath = Path.Combine(machine, "Parameters/Equipment.json");
            byte[] initialEquipment = File.ReadAllBytes(equipmentPath);
            File.AppendAllText(equipmentPath, " ");
            Require(target.GetInitialLoadBlockedReason() != null, "修改后的配置仍被当作原始工程。");
            File.WriteAllBytes(equipmentPath, initialEquipment);
            File.AppendAllText(draftPath, " ");
            Require(target.GetInitialLoadBlockedReason() != null, "修改后的任务草稿仍被当作原始工程。");
            File.WriteAllBytes(draftPath, initialDraft);
            Write(machine, "Tasks/Unexpected.json", "{}");
            Require(target.GetInitialLoadBlockedReason() != null, "新增正式文件没有取消首次载入资格。");
            File.Delete(Path.Combine(machine, "Tasks/Unexpected.json"));

            string emptyShutdown = "{\"schemaVersion\":1,\"machineId\":\"Machine01\",\"configurationSignature\":\"" + new string('A', 64)
                + "\",\"savedAt\":\"2026-11-15T00:00:00+08:00\",\"canResume\":false,\"equipmentInitializationCompleted\":false,"
                + "\"resumeBlockedReason\":\"尚无受控暂停时保存的流程断点。\",\"deviceVariables\":[],\"stationFlows\":[]}";
            Write(machine, "Runtime/RecoverySnapshot.json", emptyShutdown);
            Require(target.GetInitialLoadBlockedReason() == null, "正常离线关窗的空快照错误取消了载入资格。");
            foreach (string evidence in new[] { "AutomaticRun.pending", "AlarmContinuity.pending", "ControlledClearance.pending", "EquipmentProjectApplyPending.json" })
            {
                Write(machine, "Runtime/" + evidence, "现场证据");
                Require(target.GetInitialLoadBlockedReason() != null, "运行或恢复证据没有阻止首次载入：" + evidence);
                File.Delete(Path.Combine(machine, "Runtime", evidence));
            }
            Write(machine, "Runtime/RecoverySnapshot.json", emptyShutdown.Replace("\"canResume\":false", "\"canResume\":true"));
            Require(target.GetInitialLoadBlockedReason() != null, "包含运行断点的快照仍取得首次载入资格。");
            Write(machine, "Runtime/RecoverySnapshot.json", emptyShutdown);

            string sourceRoot = Path.Combine(temporary, "InitialLoadSource");
            CreateFixture(Path.Combine(sourceRoot, "Source01"), "Source01", "载入轴", "TaskEngine");
            Write(Path.Combine(sourceRoot, "Source01"), "Parameters/Equipment.json",
                "{\"schemaVersion\":1,\"definition\":\"ConfiguredTaskMachine\",\"equipmentId\":\"LoadTarget\",\"name\":\"已配置设备\",\"executionOwner\":\"TaskEngine\"}");
            var source = new MachineProjectPackageService(new MachineConfigurationStore(sourceRoot), "Source01",
                new[] { "ConfiguredTaskMachine" }, new[] { "ZMotion", "Virtual" }, validateCard: CheckCard);
            string packagePath = Path.Combine(temporary, "InitialLoad.mcpkg.json"); source.Export(packagePath);
            string packageText = File.ReadAllText(packagePath);
            JObject package = JObject.Parse(packageText);
            JObject selection = JObject.Parse((string)package["files"]["Parameters/Equipment.json"]);
            selection["equipmentId"] = "Machine01";
            SetPackageFile(package, "Parameters/Equipment.json", selection.ToString());
            File.WriteAllText(packagePath, package.ToString());
            ExpectFailure(() => target.PreviewInitialLoad(packagePath), "设备标识");
            ExpectFailure(() => target.PreviewInitialLoadText(package.ToString()), "设备标识");
            selection.Remove("equipmentId"); SetPackageFile(package, "Parameters/Equipment.json", selection.ToString());
            File.WriteAllText(packagePath, package.ToString());
            ExpectFailure(() => target.PreviewInitialLoad(packagePath), "设备标识");
            File.WriteAllText(packagePath, packageText);
            JObject draftPackage = JObject.Parse(packageText);
            SetPackageFile(draftPackage, "Drafts/TaskWorkspace.json", "{}");
            File.WriteAllText(packagePath, draftPackage.ToString());
            ExpectAnyFailure(() => target.Preview(packagePath));
            File.WriteAllText(packagePath, packageText);
            var ordinaryPreview = target.Preview(packagePath);
            ExpectFailure(() => target.ApplyInitialLoad(ordinaryPreview, () => true), "专用预览");
            var otherDefinition = JObject.Parse(packageText);
            JObject otherSelection = JObject.Parse((string)otherDefinition["files"]["Parameters/Equipment.json"]);
            otherSelection["definition"] = "Demo";
            SetPackageFile(otherDefinition, "Parameters/Equipment.json", otherSelection.ToString());
            File.WriteAllText(packagePath, otherDefinition.ToString());
            var mixedDefinitions = new MachineProjectPackageService(new MachineConfigurationStore(root), "Machine01",
                new[] { "Demo", "ConfiguredTaskMachine" }, new[] { "ZMotion", "Virtual" }, validateCard: CheckCard);
            ExpectFailure(() => mixedDefinitions.PreviewInitialLoad(packagePath), "通用任务设备");
            File.WriteAllText(packagePath, packageText);

            MachineProjectPreview preview = target.PreviewInitialLoad(packagePath);
            MachineProjectPreview pasted = target.PreviewInitialLoadText(packageText);
            Require(pasted.IsInitialLoad && pasted.Files.SequenceEqual(preview.Files)
                && pasted.GetFileContent("Parameters/TaskMachine.json") == preview.GetFileContent("Parameters/TaskMachine.json"),
                "粘贴与文件入口未得到相同的已校验配置。");
            ExpectFailure(() => target.PreviewInitialLoadText(packageText.Replace("LoadTarget", "OtherTarget")), "完整性");
            ExpectAnyFailure(() => target.PreviewInitialLoadText(packageText + "{}"));
            ExpectAnyFailure(() => target.PreviewInitialLoadText("\ud800"));
            ExpectFailure(() => target.PreviewInitialLoadText(new string('\u4e00', 64 * 1024 * 1024 / 3 + 1)), "大小限制");
            Require(preview.IsInitialLoad && preview.SourceMachineId == "Source01" && preview.TargetMachineId == "Machine01",
                "首次载入用运行实例标识替代了显示设备标识。");
            Require(File.ReadAllBytes(draftPath).SequenceEqual(initialDraft), "预览改变了原始草稿。");
            using (var editLock = new FileStream(Path.Combine(machine, "Drafts/TaskWorkspace.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                ExpectAnyFailure(() => target.ApplyInitialLoad(preview, () => true));
            Require(!Directory.Exists(Path.Combine(machine, "Backups")), "编辑锁忙时仍开始备份或应用。");
            ExpectAnyFailure(() => target.ApplyInitialLoad(preview, () => false));
            Require(!Directory.Exists(Path.Combine(machine, "Backups")) && File.ReadAllBytes(draftPath).SequenceEqual(initialDraft),
                "断连/恢复门禁拒绝后仍改写了工程。");
            File.AppendAllText(draftPath, " ");
            ExpectAnyFailure(() => target.ApplyInitialLoad(preview, () => true));
            File.WriteAllBytes(draftPath, initialDraft);
            string backup = target.ApplyInitialLoad(preview, () => true);
            Require(File.ReadAllBytes(Path.Combine(backup, "Drafts/TaskWorkspace.json")).SequenceEqual(initialDraft), "初始草稿未原字节备份。");
            var workspace = new TaskWorkspaceStore(new MachineConfigurationStore(root));
            var loaded = workspace.Load("Machine01");
            Require(loaded.Tasks.Count == 1 && loaded.Machine.Stations.Count == 1
                && loaded.Machine.Stations[0].TaskId == "T1" && loaded.BaseSignature == workspace.ComputeSignature("Machine01"),
                "载入后仍读取旧空草稿，或新草稿基准签名与实际配置不一致。");
            Require(target.GetInitialLoadBlockedReason() != null && target.ListBackups().Single() == backup, "成功载入后未取消资格或草稿备份不可验证。");
            Require(File.ReadAllText(Path.Combine(machine, "Runtime/RecoverySnapshot.json")) == emptyShutdown, "载入改写了旧恢复证据。");
            ExpectAnyFailure(() => target.ApplyInitialLoad(preview, () => true));

            string rollbackRoot = Path.Combine(temporary, "InitialLoadRollback");
            new MachineProjectCreationService().Create(rollbackRoot, new MachineProjectCreationSettings { EquipmentId = "LoadTarget" });
            var rollback = InitialLoadService(rollbackRoot);
            string rollbackDraft = Path.Combine(rollbackRoot, "Machine01/Drafts/TaskWorkspace.json");
            byte[] rollbackBytes = File.ReadAllBytes(rollbackDraft);
            var rollbackPreview = rollback.PreviewInitialLoad(packagePath);
            int calls = 0;
            ExpectFailure(() => rollback.ApplyInitialLoad(rollbackPreview, () => ++calls < 4), "已恢复");
            Require(File.ReadAllBytes(rollbackDraft).SequenceEqual(rollbackBytes)
                && !File.Exists(Path.Combine(rollbackRoot, "Machine01/Parameters/TaskMachine.json")) && !rollback.HasPendingApply,
                "写入草稿后失败未恢复原字节及运行配置。");
            Require(!rollback.ListBackups().Single().Contains("损坏"), "含初始草稿的回滚备份无法验证。");
            Require(rollback.GetInitialLoadBlockedReason() == null, "完整回滚后的原始工程因保留备份而永久丧失重试资格。");
            string completedBackup = rollback.ApplyInitialLoad(rollback.PreviewInitialLoad(packagePath), () => true);
            // 模拟最后一份配置已写入、尚未来得及删除 pending 的进程中断。
            string pendingPath = Path.Combine(rollbackRoot, "Machine01", MachineProjectPackageService.PendingRelativePath);
            File.Copy(Path.Combine(completedBackup, "BackupManifest.json"), pendingPath);
            var restarted = InitialLoadService(rollbackRoot);
            using (var editLock = new FileStream(Path.Combine(rollbackRoot, "Machine01/Drafts/TaskWorkspace.lock"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                ExpectAnyFailure(() => restarted.RecoverPendingApply(() => true));
            Require(restarted.HasPendingApply, "编辑锁忙时中断恢复丢弃了 pending 证据。");
            restarted.RecoverPendingApply(() => true);
            Require(File.ReadAllBytes(rollbackDraft).SequenceEqual(rollbackBytes) && !restarted.HasPendingApply
                && restarted.GetInitialLoadBlockedReason() == null, "中断恢复未还原原始草稿、配置与重试资格。");
            string raceRoot = Path.Combine(temporary, "InitialLoadRace");
            new MachineProjectCreationService().Create(raceRoot, new MachineProjectCreationSettings { EquipmentId = "LoadTarget" });
            var race = InitialLoadService(raceRoot);
            var racePreview = race.PreviewInitialLoad(packagePath);
            string raceDraft = Path.Combine(raceRoot, "Machine01/Drafts/TaskWorkspace.json");
            byte[] raceOriginal = File.ReadAllBytes(raceDraft);
            int raceCalls = 0;
            ExpectFailure(() => race.ApplyInitialLoad(racePreview, () =>
            {
                if (++raceCalls == 2) File.AppendAllText(raceDraft, " ");
                return true;
            }), "草稿已经变化");
            Require(File.ReadAllBytes(raceDraft).Length == raceOriginal.Length + 1 && !race.HasPendingApply
                && !File.Exists(Path.Combine(raceRoot, "Machine01/Parameters/TaskMachine.json")),
                "备份前外部草稿更改被覆盖，或不应开始的事务改变了正式配置。");
            Console.WriteLine("首次载入：原始资格、旧工程拒绝、显示标识、空关窗快照、门禁、草稿事务替换及回滚通过。");
        }

        /// <summary>测试服务只登记通用设备及现有卡校验，不连接任何控制器。</summary>
        private static MachineProjectPackageService InitialLoadService(string root)
        { return new MachineProjectPackageService(new MachineConfigurationStore(root), "Machine01", new[] { "ConfiguredTaskMachine" }, new[] { "ZMotion", "Virtual" }, validateCard: CheckCard); }
    }
}
