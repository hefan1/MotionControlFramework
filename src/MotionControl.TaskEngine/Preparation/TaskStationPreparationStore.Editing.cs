using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Validation;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MotionControl.TaskEngine.Preparation
{
    /// <summary>准备配置独立检查和更新，只提交准备文件，不提交任务草稿或更换运行会话。</summary>
    public sealed partial class TaskStationPreparationStore
    {
        /// <summary>专项检查可包装锁以模拟真实的释放异常；正式路径不替换锁。</summary>
        private Func<IDisposable, IDisposable> _wrapApplyLockForTest = null;
        /// <summary>专项检查可在原子安装后模拟异常；正式路径为空。</summary>
        private Action _afterInstallForTest = null;
        /// <summary>读取当前准备文件；缺文件时提供空的版本 1 编辑内容，不自动保存。</summary>
        public TaskStationPreparationEditDocument LoadForEditing(string machineId)
        {
            var workspace = new TaskWorkspaceStore(_store);
            RequireEditableFiles(machineId, workspace);
            string signature = workspace.ComputeSignature(machineId);
            string preparationSignature = workspace.ComputePreparationSignature(machineId);
            TaskStationPreparationConfiguration configuration = Load(machineId)
                ?? new TaskStationPreparationConfiguration { SchemaVersion = 1 };
            var document = new TaskStationPreparationEditDocument(this, machineId, configuration, signature, preparationSignature);
            RequireEditableFiles(machineId, workspace);
            RequireCurrentSources(document, workspace);
            return document;
        }

        /// <summary>只使用已发布任务和工位检查准备定义，并记录本次检查通过的冻结内容。</summary>
        public IReadOnlyList<TaskValidationIssue> Check(TaskStationPreparationEditDocument document)
        {
            RequireOwnedDocument(document);
            document.CheckedContent = null;
            var workspace = new TaskWorkspaceStore(_store);
            try
            {
                if (document.RequiresReload) throw new InvalidOperationException("准备文件写入后的来源未确认，请重新打开准备配置。");
                RequireEditableFiles(document.MachineId, workspace);
                RequireCurrentPreparation(document, workspace);
                string signature = workspace.ComputeSignature(document.MachineId);
                string content = SerializeConfiguration(document.Configuration);
                TaskStationPreparationConfiguration frozen = Deserialize(content);
                IReadOnlyList<TaskValidationIssue> issues = CheckPublishedDefinitions(document.MachineId, frozen, workspace);
                RequireEditableFiles(document.MachineId, workspace);
                RequireCurrentPreparation(document, workspace);
                if (!string.Equals(signature, workspace.ComputeSignature(document.MachineId), StringComparison.Ordinal))
                    throw new InvalidOperationException("检查期间正式配置发生变化，请重新检查准备配置。");
                if (!issues.Any(issue => issue.Severity == TaskIssueSeverity.Error))
                {
                    document.BaseSignature = signature;
                    document.CheckedContent = content;
                }
                return issues;
            }
            catch (Exception error) when (error is IOException || error is UnauthorizedAccessException
                || error is JsonException || error is InvalidOperationException)
            {
                return new List<TaskValidationIssue> { new TaskValidationIssue(TaskIssueSeverity.Error, null, null,
                    RelativePath, "准备配置检查失败：" + error.Message) }.AsReadOnly();
            }
        }

        /// <summary>断开设备后更新已检查的准备文件；共用任务编辑锁、复查来源和门禁，不改运行会话。</summary>
        public TaskStationPreparationEditDocument Apply(TaskStationPreparationEditDocument document, Func<bool> canApply,
            TaskWorkspaceDocument taskDraft = null)
        {
            RequireOwnedDocument(document);
            if (canApply == null) throw new ArgumentNullException(nameof(canApply));
            string content = SerializeConfiguration(document.Configuration);
            if (!string.Equals(content, document.CheckedContent, StringComparison.Ordinal))
                throw new InvalidOperationException("请先检查当前准备配置；检查后的编辑不能直接更新文件。");
            TaskStationPreparationConfiguration frozen = Deserialize(content);
            var workspace = new TaskWorkspaceStore(_store);
            bool installed = false;
            try
            {
                IDisposable editLock = workspace.AcquireEditLock(document.MachineId);
                if (_wrapApplyLockForTest != null)
                {
                    try { editLock = _wrapApplyLockForTest(editLock) ?? throw new InvalidOperationException("准备编辑锁包装失败。"); }
                    catch { editLock.Dispose(); throw; }
                }
                using (editLock)
                {
                RequireCanApply(canApply);
                RequireEditableFiles(document.MachineId, workspace);
                RequireCurrentSources(document, workspace);
                var errors = CheckPublishedDefinitions(document.MachineId, frozen, workspace)
                    .Where(issue => issue.Severity == TaskIssueSeverity.Error).ToList();
                if (errors.Count > 0) throw new InvalidOperationException(string.Join(Environment.NewLine, errors));

                // 冻结内容完成校验后再核对实时门禁及来源；仅安装准备文件，不提交任务草稿。
                RequireCanApply(canApply);
                RequireEditableFiles(document.MachineId, workspace);
                RequireCurrentSources(document, workspace);
                string draftWarning = null;
                string otherSources = null;
                if (taskDraft != null)
                {
                    try
                    {
                        workspace.RequireDraftForPreparationUpdate(taskDraft, document.MachineId, document.BaseSignature);
                        otherSources = workspace.ComputeSignatureWithoutPreparation(document.MachineId);
                    }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is InvalidOperationException || error is JsonException)
                    {
                        draftWarning = error.Message;
                    }
                }
                // 先捕获其他来源再核对完整旧签名，避免同步接受中途发生的外部改动。
                RequireCurrentSources(document, workspace);
                _store.SaveJson(document.MachineId, RelativePath, JObject.Parse(content));
                installed = true;
                document.CheckedContent = null;
                _afterInstallForTest?.Invoke();
                TaskStationPreparationEditDocument applied;
                try
                {
                    applied = new TaskStationPreparationEditDocument(this, document.MachineId, frozen,
                        workspace.ComputeSignature(document.MachineId), workspace.ComputePreparationSignature(document.MachineId));
                    TaskStationPreparationConfiguration saved = Load(document.MachineId);
                    if (saved == null || !string.Equals(content, SerializeConfiguration(saved), StringComparison.Ordinal)
                        || !string.Equals(applied.PreparationSignature, workspace.ComputePreparationSignature(document.MachineId), StringComparison.Ordinal)
                        || !string.Equals(applied.BaseSignature, workspace.ComputeSignature(document.MachineId), StringComparison.Ordinal))
                        throw new InvalidOperationException("准备写入后来源再次变化。");
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is InvalidOperationException || error is JsonException)
                {
                    applied = new TaskStationPreparationEditDocument(this, document.MachineId, frozen, null, null);
                    applied.RequiresReload = true;
                    applied.TaskDraftSyncWarning = "准备文件已写入，但更新后来源读取失败，请重新打开并核查：" + error.Message;
                    return applied;
                }
                if (taskDraft != null && draftWarning == null)
                {
                    try { workspace.SynchronizeDraftAfterPreparation(taskDraft, applied.BaseSignature, otherSources); }
                    catch (Exception error) when (error is IOException || error is UnauthorizedAccessException || error is InvalidOperationException || error is JsonException)
                    {
                        draftWarning = error.Message;
                    }
                }
                applied.TaskDraftSyncWarning = draftWarning;
                return applied;
                }
            }
            catch (Exception error) when (installed)
            {
                // 原子安装已经完成，不能把后续来源检查或锁释放故障报告成写入失败。
                var applied = new TaskStationPreparationEditDocument(this, document.MachineId, frozen, null, null);
                applied.RequiresReload = true;
                applied.TaskDraftSyncWarning = "准备文件已写入，但后续核查或锁释放失败，请重新打开并核查：" + error.Message;
                return applied;
            }
        }

        /// <summary>切换工程或存储实例后必须重新读取，签名相同也不能接收另一个页面的编辑文档。</summary>
        private void RequireOwnedDocument(TaskStationPreparationEditDocument document)
        {
            if (document == null) throw new ArgumentNullException(nameof(document));
            if (!ReferenceEquals(document.Owner, this))
                throw new InvalidOperationException("准备编辑内容不属于当前工程存储，请在当前工程重新读取后检查。");
        }

        /// <summary>使用正式文件中的任务、工位和资源目录；草稿尚未发布的任务不能满足准备引用。</summary>
        private static IReadOnlyList<TaskValidationIssue> CheckPublishedDefinitions(string machineId,
            TaskStationPreparationConfiguration configuration, TaskWorkspaceStore workspace)
        {
            TaskWorkspaceDocument active = workspace.Load(machineId, false);
            return TaskStationPreparationValidator.Validate(configuration, workspace.LoadCatalog(active),
                active.Tasks.Select(task => task.Definition), active.Machine.Stations.Where(station => station != null).Select(station => station.StationId));
        }

        /// <summary>完整正式来源变化时保留本地编辑内容，要求重新读取并核对，不能自动更换基线。</summary>
        private static void RequireCurrentSources(TaskStationPreparationEditDocument document, TaskWorkspaceStore workspace)
        {
            if (!string.Equals(document.BaseSignature, workspace.ComputeSignature(document.MachineId), StringComparison.Ordinal))
                throw new InvalidOperationException("准备文件、已发布任务或关联配置已经变化，请重新读取准备配置后检查；本次未覆盖任何文件。");
        }

        /// <summary>准备文件变化需要重新读取，其他正式引用可由用户重新检查后更新基线。</summary>
        private static void RequireCurrentPreparation(TaskStationPreparationEditDocument document, TaskWorkspaceStore workspace)
        {
            if (!string.Equals(document.PreparationSignature, workspace.ComputePreparationSignature(document.MachineId), StringComparison.Ordinal))
                throw new InvalidOperationException("准备文件已经变化，请重新读取准备配置后检查；本次未覆盖任何文件。");
        }

        /// <summary>调用方应在整个更新期间持有工程动作门；这里在开始和最终落盘前复核断开及收尾条件。</summary>
        private static void RequireCanApply(Func<bool> canApply)
        {
            if (!canApply()) throw new InvalidOperationException("设备仍连接、正在收尾或现场待确认，不能更新准备文件。");
        }

        /// <summary>拒绝待恢复任务/工程和链接路径；既有标记损坏或被替换成目录也不能视为不存在。</summary>
        private void RequireEditableFiles(string machineId, TaskWorkspaceStore workspace)
        {
            workspace.RequireNoPendingApply(machineId);
            string root = _store.GetMachineDirectory(machineId);
            RequirePlainPath(root, true);
            RequirePlainPath(Path.Combine(root, "Parameters"), true);
            RequirePlainPath(Path.Combine(root, RelativePath), false);
            RequirePlainPath(Path.Combine(root, "Runtime"), true);
            string projectPending = Path.Combine(root, "Runtime/EquipmentProjectApplyPending.json");
            try { File.GetAttributes(projectPending); }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
            throw new InvalidOperationException("上次设备工程应用未完成，请先恢复原配置，再编辑准备配置。");
        }

        /// <summary>只允许普通目录或文件；不存在由首次原子保存建立，读取错误必须向上传递。</summary>
        private static void RequirePlainPath(string path, bool directory)
        {
            try
            {
                FileAttributes attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || ((attributes & FileAttributes.Directory) != 0) != directory)
                    throw new InvalidDataException("准备配置路径不是普通" + (directory ? "目录：" : "文件：") + path);
            }
            catch (FileNotFoundException) { return; }
            catch (DirectoryNotFoundException) { return; }
        }

        /// <summary>使用正式严格格式冻结编辑内容，检查和最终保存比较同一份内容。</summary>
        private static string SerializeConfiguration(TaskStationPreparationConfiguration configuration)
        {
            JsonSerializer serializer = TaskDefinitionJson.CreateSerializer();
            // 显式 null 保留到冻结内容中，交给共享校验拒绝，不能悄悄变为默认空列表。
            serializer.NullValueHandling = NullValueHandling.Include;
            return JObject.FromObject(configuration, serializer).ToString(Formatting.Indented);
        }
    }
}
