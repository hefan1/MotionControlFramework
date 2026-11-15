using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Editing;
using Newtonsoft.Json.Linq;

namespace MotionControl.EquipmentProjects
{
    public sealed partial class MachineProjectPackageService
    {
        /// <summary>首次载入仅替换这个已确认的初始草稿；普通工程包仍不能携带草稿路径。</summary>
        private const string InitialLoadDraftPath = "Drafts/TaskWorkspace.json";

        /// <summary>返回首次载入的资格阻断原因；null 表示配置仍为原始新建内容，不表示控制器或现场安全。</summary>
        public string GetInitialLoadBlockedReason()
        {
            try
            {
                using (AcquireProjectLock()) { RequireNoPending(); RequireInitialLoadTarget(); }
                return null;
            }
            catch (Exception error) { return "不能载入配置到此设备：" + error.Message; }
        }

        /// <summary>复用正式工程包校验，并按显示设备标识限制载入；预览不改变当前配置或草稿。</summary>
        public MachineProjectPreview PreviewInitialLoad(string filePath)
        {
            using (AcquireProjectLock())
            {
                RequireNoPending();
                string equipmentId = RequireInitialLoadTarget();
                return CompleteInitialLoadPreview(Preview(filePath), equipmentId);
            }
        }

        /// <summary>校验人员粘贴的完整设备工程包；与文件入口共用解析和资格规则，不创建临时包文件。</summary>
        public MachineProjectPreview PreviewInitialLoadText(string text)
        {
            using (AcquireProjectLock())
            {
                RequireNoPending();
                string equipmentId = RequireInitialLoadTarget();
                return CompleteInitialLoadPreview(PreviewPackageText(text), equipmentId);
            }
        }

        /// <summary>冻结同设备候选及新草稿，预检期间发生变化则拒绝返回可应用预览。</summary>
        private MachineProjectPreview CompleteInitialLoadPreview(MachineProjectPreview preview, string equipmentId)
        {
            RequireMatchingEquipmentId(preview, equipmentId);
            preview.InitialDraftBytes = File.ReadAllBytes(ProjectPath(InitialLoadDraftPath));
            preview.InitialDraftContent = BuildInitialLoadDraft(preview);
            if (!string.Equals(equipmentId, RequireInitialLoadTarget(), StringComparison.Ordinal))
                throw new InvalidOperationException("预览期间设备标识已改变，请重新检查。");
            preview.IsInitialLoad = true;
            return preview;
        }

        /// <summary>调用方持有 Host 应用门并持续提供原有安全门禁；事务内仍会复核资格及同设备标识。</summary>
        public string ApplyInitialLoad(MachineProjectPreview preview, Func<bool> canApply)
        {
            if (preview == null || !preview.IsInitialLoad)
                throw new ArgumentException("请先取得载入到当前设备的专用预览。", nameof(preview));
            return Apply(preview, canApply);
        }

        /// <summary>资格只能来自独立工程的原始证据，固定运行目录名不能代替显示设备身份。</summary>
        private string RequireInitialLoadTarget()
        {
            if (!string.Equals(_machineId, MachineProjectCreationService.DefaultMachineId, StringComparison.Ordinal))
                throw new InvalidOperationException("当前运行实例不是新建设备工程。");
            string equipmentId = MachineProjectCreationService.RequireInitialLoadEquipmentId(Path.GetDirectoryName(_store.GetMachineDirectory(_machineId)));
            string backups = Path.Combine(_store.GetMachineDirectory(_machineId), "Backups");
            if (Directory.Exists(backups))
                foreach (string entry in Directory.GetFileSystemEntries(backups))
                {
                    if ((File.GetAttributes(entry) & FileAttributes.Directory) == 0)
                        throw new InvalidDataException("工程备份目录包含无法核验的记录。");
                    VerifyListedBackup(entry);
                }
            return equipmentId;
        }

        /// <summary>沿用任务编辑器的同一锁文件，阻止核对之后正常 SaveDraft 覆盖或被覆盖；锁忙时不创建文件。</summary>
        private IDisposable AcquireInitialDraftLock()
        {
            string directory = Path.Combine(_store.GetMachineDirectory(_machineId), "Drafts");
            string path = Path.Combine(directory, "TaskWorkspace.lock");
            RejectReparsePoint(directory); RejectReparsePoint(path);
            return new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }

        /// <summary>包的 sourceMachineId 可以重绑定运行实例；这里必须比较设备配置中明确保存的显示标识。</summary>
        private static void RequireMatchingEquipmentId(MachineProjectPreview preview, string equipmentId)
        {
            JObject equipment = ReadStrictObject(preview.GetFileContent("Parameters/Equipment.json"), "设备定义");
            if (equipment["equipmentId"]?.Type != JTokenType.String
                || !string.Equals((string)equipment["equipmentId"], equipmentId, StringComparison.Ordinal))
                throw new InvalidDataException("配置中的设备标识与当前设备不同，请选择当前设备的配置。当前设备：" + equipmentId);
            if ((string)equipment["definition"] != "ConfiguredTaskMachine")
                throw new InvalidDataException("新建设备工程只能载入通用任务设备定义，不能改变工程入口的设备类型。");
        }

        /// <summary>在普通临时目录用现有工作区 API 从合并后的正式文件建立草稿，不沿用旧空工位。</summary>
        private string BuildInitialLoadDraft(MachineProjectPreview preview)
        {
            string temporary = Path.Combine(Path.GetTempPath(), "MotionControlInitialLoad-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new MachineConfigurationStore(temporary);
                string machine = store.GetMachineDirectory(_machineId);
                var files = new Dictionary<string, byte[]>(preview.CurrentBytes, StringComparer.OrdinalIgnoreCase);
                foreach (var item in preview.Contents) files[item.Key] = new UTF8Encoding(false).GetBytes(item.Value);
                foreach (var item in files)
                {
                    string path = Path.Combine(machine, RequireAllowedPath(item.Key).Replace('/', Path.DirectorySeparatorChar));
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    File.WriteAllBytes(path, item.Value);
                }
                var workspace = new TaskWorkspaceStore(store);
                workspace.SaveDraft(workspace.Load(_machineId, false));
                return File.ReadAllText(Path.Combine(machine, InitialLoadDraftPath), new UTF8Encoding(false, true));
            }
            finally { if (Directory.Exists(temporary)) Directory.Delete(temporary, true); }
        }

        /// <summary>应用和备份之后都检查初始草稿未被其他窗口改写。</summary>
        private void RequireInitialDraftUnchanged(MachineProjectPreview preview)
        {
            if (preview.InitialDraftBytes == null || preview.InitialDraftContent == null
                || !string.Equals(CurrentTargetHash(ProjectPath(InitialLoadDraftPath)), HashBytes(preview.InitialDraftBytes), StringComparison.Ordinal))
                throw new InvalidOperationException("初始任务草稿已经变化，请重新预览。");
        }

        /// <summary>仅内部事务额外接受固定工作区草稿；外部包路径白名单保持不变。</summary>
        private static string RequireTransactionPath(string relativePath)
        { return relativePath == InitialLoadDraftPath ? relativePath : RequireAllowedPath(relativePath); }
    }
}
