using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Preparation;
using MotionControl.TaskEngine.Validation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MotionControl.TaskEngine.Editing
{
    public sealed partial class TaskWorkspaceStore
    {
        /// <summary>准备文件只在检查时读取，不写入任务草稿，也不会热更新正在运行的会话。</summary>
        private IReadOnlyList<TaskValidationIssue> CheckPreparation(TaskWorkspaceDocument draft, TaskResourceCatalog catalog,
            IEnumerable<TaskDefinition> definitions)
        {
            try
            {
                TaskStationPreparationConfiguration configuration = new TaskStationPreparationStore(_store).Load(draft.MachineId);
                var issues = configuration == null ? new List<TaskValidationIssue>()
                    : TaskStationPreparationValidator.Validate(configuration, catalog, definitions,
                        draft.Machine.Stations?.Where(station => station != null).Select(station => station.StationId), _actions).ToList();
                foreach (string error in TaskSharedMechanismValidator.ValidatePreparations(draft.Machine,
                    configuration?.Stations?.Where(item => item != null).Select(item => item.Id)))
                    issues.Add(new TaskValidationIssue(TaskIssueSeverity.Error, "设备清单", null, "sharedMechanisms", error));
                return issues.AsReadOnly();
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is JsonException)
            {
                return new List<TaskValidationIssue>
                {
                    new TaskValidationIssue(TaskIssueSeverity.Error, null, null, TaskStationPreparationStore.RelativePath,
                        "准备配置读取或解析失败，不能确认引用完整性：" + error.Message)
                }.AsReadOnly();
            }
        }

        /// <summary>供页面发现外部准备文件变化；明确不存在时返回 null，读取失败必须由页面显示。</summary>
        public string ComputePreparationSignature(string machineId)
        {
            string path = Path.Combine(_store.GetMachineDirectory(machineId), TaskStationPreparationStore.RelativePath);
            try { return HashBytes(File.ReadAllBytes(path)); }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }

        /// <summary>调用方持有编辑锁，核对内存草稿的来源和磁盘草稿，避免把其他更改当成本次准备更新。</summary>
        internal void RequireDraftForPreparationUpdate(TaskWorkspaceDocument draft, string machineId, string oldSignature)
        {
            RequireDraftShape(machineId, draft);
            RequireCurrentDraft(draft);
            if (!string.Equals(draft.BaseSignature, oldSignature, StringComparison.Ordinal))
                throw new InvalidOperationException("任务草稿来源此前已变化，需要核查后同步。");
        }

        /// <summary>调用方持有编辑锁，仅修改磁盘草稿来源签名，内存里的未保存内容不写盘。</summary>
        internal void SynchronizeDraftAfterPreparation(TaskWorkspaceDocument draft, string newSignature, string unchangedSignature)
        {
            RequireCurrentDraft(draft);
            if (!string.Equals(ComputeSignatureWithoutPreparation(draft.MachineId), unchangedSignature, StringComparison.Ordinal)
                || !string.Equals(ComputeSignature(draft.MachineId), newSignature, StringComparison.Ordinal))
                throw new InvalidOperationException("准备更新期间其他来源发生变化，需要核查任务草稿。");
            if (draft.DraftSignature != null)
            {
                string path = Path.Combine(_store.GetMachineDirectory(draft.MachineId), DraftPath);
                string json = File.ReadAllText(path);
                TaskWorkspaceDocument saved = ReadDraft(json);
                RequireDraftShape(draft.MachineId, saved);
                if (!string.Equals(saved.BaseSignature, draft.BaseSignature, StringComparison.Ordinal))
                    throw new InvalidOperationException("磁盘草稿来源与当前窗口不同，需要核查。");
                JObject content = JObject.Parse(json);
                content["baseSignature"] = newSignature;
                RequireCurrentDraft(draft);
                if (!string.Equals(ComputeSignature(draft.MachineId), newSignature, StringComparison.Ordinal))
                    throw new InvalidOperationException("同步草稿期间来源发生变化，需要核查。");
                _store.SaveJson(draft.MachineId, DraftPath, content);
                draft.DraftSignature = CurrentDraftSignature(draft.MachineId);
            }
            draft.BaseSignature = newSignature;
        }
    }
}
