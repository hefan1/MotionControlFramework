using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Validation;
using Newtonsoft.Json.Linq;

namespace MotionControl.TaskEngine.Editing
{
    /// <summary>插补页的一次草稿读取凭证；工作区和原节点内容只供保存服务使用。</summary>
    public sealed class CoordinatedPathDraftSnapshot
    {
        internal TaskWorkspaceDocument Workspace;
        internal string OriginalNode;
        internal CoordinatedPathDraftSnapshot() { }
        public string TaskId { get; internal set; }
        public string NodeId { get; internal set; }
        public int Revision { get; internal set; }
        public string TaskName { get; internal set; }
        public CoordinatedPathNode Path { get; internal set; }
    }

    /// <summary>只保存可执行轨迹任务草稿；不应用文件，不装载或改变设备运行会话。</summary>
    public sealed class CoordinatedPathTaskDraftStore
    {
        private readonly TaskWorkspaceStore _workspace;
        private readonly MachineConfigurationStore _store;
        private readonly string _machineId;
        private readonly TaskDeviceCapabilities _capabilities;
        private readonly DeviceActionRegistry _actions;
        public CoordinatedPathTaskDraftStore(MachineConfigurationStore store, string machineId,
            TaskDeviceCapabilities capabilities, DeviceActionRegistry actions = null)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store)); _machineId = machineId;
            _capabilities = capabilities ?? throw new ArgumentNullException(nameof(capabilities), "控制器执行能力未确认，不能保存为可执行轨迹草稿。"); _actions = actions;
            _workspace = new TaskWorkspaceStore(store, capabilities, actions);
        }

        public CoordinatedPathDraftSnapshot ReadNew()
            => new CoordinatedPathDraftSnapshot { Workspace = _workspace.Load(_machineId) };

        /// <summary>从选定会话的原任务读取；修订或所选节点已经改变时拒绝建立旧更新凭证。</summary>
        public CoordinatedPathDraftSnapshot ReadLinked(TaskDefinition expectedTask, string nodeId)
        {
            if (expectedTask == null) throw new ArgumentNullException(nameof(expectedTask));
            var document = _workspace.Load(_machineId);
            var task = document.Tasks.SingleOrDefault(item => string.Equals(item.Definition.TaskId, expectedTask.TaskId, StringComparison.OrdinalIgnoreCase));
            var original = Find(expectedTask.Root, nodeId);
            var current = task == null ? null : Find(task.Definition.Root, nodeId);
            if (task == null || task.Definition.Revision != expectedTask.Revision || original == null || current == null
                || SerializeNode(original) != SerializeNode(current))
                throw new InvalidOperationException("所选任务修订或轨迹草稿已变化，请重新读取任务；旧页面不会覆盖新内容。");
            if (!(current is CoordinatedPathNode) && !(current is CoordinatedMoveNode))
                throw new InvalidOperationException("所选工步不是可更新的插补轨迹。");
            return Snapshot(document, task.Definition, current);
        }

        public CoordinatedPathDraftSnapshot SaveNew(CoordinatedPathDraftSnapshot snapshot, string name,
            CoordinatedPathNode path, Action ensureCurrent = null)
        {
            RequireName(name); RequireSnapshot(snapshot);
            var document = Copy(snapshot.Workspace);
            var node = CopyPath(path); node.Id = "path-" + Guid.NewGuid().ToString("N"); node.Name = "轨迹";
            var task = new TaskDefinition { TaskId = "path-" + Guid.NewGuid().ToString("N"), Name = name.Trim(), Revision = 1,
                Root = new SequenceNode { Id = "root-" + Guid.NewGuid().ToString("N"), Name = name.Trim(), TimeoutMs = 600000,
                    Children = new List<TaskNode> { node } } };
            ValidatePath(task.TaskId, node, document);
            document.Tasks.Add(new TaskWorkspaceTask { FileName = task.TaskId + ".json", Definition = task });
            _workspace.SaveDraftIfSourcesCurrent(document, ensureCurrent);
            return Snapshot(document, task, node);
        }

        public CoordinatedPathDraftSnapshot SaveUpdate(CoordinatedPathDraftSnapshot snapshot, string name,
            CoordinatedPathNode path, Action ensureCurrent = null)
        {
            RequireName(name); RequireSnapshot(snapshot);
            if (string.IsNullOrWhiteSpace(snapshot.TaskId) || string.IsNullOrWhiteSpace(snapshot.NodeId))
                throw new InvalidOperationException("未读取所选任务的轨迹更新凭证，请重新选择任务。");
            var document = Copy(snapshot.Workspace);
            var task = document.Tasks.SingleOrDefault(item => string.Equals(item.Definition.TaskId, snapshot.TaskId, StringComparison.OrdinalIgnoreCase));
            TaskNode previous = task == null ? null : Find(task.Definition.Root, snapshot.NodeId);
            if (task == null || task.Definition.Revision != snapshot.Revision || previous == null || SerializeNode(previous) != snapshot.OriginalNode)
                throw new InvalidOperationException("原任务修订或轨迹内容不一致，已拒绝覆盖。");
            var node = CopyPath(path); node.Id = previous.Id; node.Name = previous.Name; node.TimeoutMs = previous.TimeoutMs;
            // 插补页只修改轨迹参数；任务已有的超时报警关联与时限一并保留。
            node.TimeoutAlarmCodes = new List<string>((previous as CoordinatedPathNode)?.TimeoutAlarmCodes
                ?? (previous as CoordinatedMoveNode)?.TimeoutAlarmCodes ?? new List<string>());
            ValidatePath(task.Definition.TaskId, node, document);
            if (!Replace(task.Definition.Root, node)) throw new InvalidOperationException("无法定位原轨迹节点，原任务未改变。");
            RequireEnclosingResources(task.Definition.Root, node, null);
            task.Definition.Name = name.Trim();
            _workspace.SaveDraftIfSourcesCurrent(document, ensureCurrent);
            return Snapshot(document, task.Definition, node);
        }

        private void ValidatePath(string taskId, CoordinatedPathNode node, TaskWorkspaceDocument document)
        {
            var named = document.Machine.NamedResources ?? new List<string>();
            TaskResourceCatalog catalog = new TaskResourceCatalogLoader(_store).Load(_machineId, named);
            var issues = new List<TaskValidationIssue>();
            new TaskNodeValidator(taskId, catalog, issues, _actions).Check(node, "path", 0);
            var temporary = new TaskDefinition { TaskId = taskId, Name = "轨迹", Root = new SequenceNode { Id = "check-root", Name = "轨迹",
                Children = new List<TaskNode> { node } } };
            issues.AddRange(new TaskDeviceCapabilityValidator().Validate(new[] { temporary }, _capabilities));
            var errors = issues.Where(item => item.Severity == TaskIssueSeverity.Error).Select(item => item.Message).ToArray();
            if (errors.Length > 0) throw new InvalidOperationException(string.Join("\n", errors));
        }

        private static void RequireName(string name) { if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("请填写任务名称。"); }
        private void RequireSnapshot(CoordinatedPathDraftSnapshot snapshot)
        { if (snapshot?.Workspace == null || snapshot.Workspace.MachineId != _machineId) throw new InvalidOperationException("草稿凭证不属于当前设备。"); }
        private static string SerializeNode(TaskNode node) => JObject.FromObject(node, TaskDefinitionJson.CreateSerializer()).ToString();
        private static CoordinatedPathNode CopyPath(CoordinatedPathNode path)
        {
            if (path == null) throw new ArgumentNullException(nameof(path));
            return JObject.FromObject(path, TaskDefinitionJson.CreateSerializer()).ToObject<CoordinatedPathNode>(TaskDefinitionJson.CreateSerializer());
        }
        private static TaskWorkspaceDocument Copy(TaskWorkspaceDocument source)
        {
            var result = JObject.FromObject(source, TaskDefinitionJson.CreateSerializer()).ToObject<TaskWorkspaceDocument>(TaskDefinitionJson.CreateSerializer());
            result.DraftSignature = source.DraftSignature; return result;
        }
        private static CoordinatedPathDraftSnapshot Snapshot(TaskWorkspaceDocument document, TaskDefinition task, TaskNode node)
            => new CoordinatedPathDraftSnapshot { Workspace = document, TaskId = task.TaskId, NodeId = node.Id, Revision = task.Revision,
                TaskName = task.Name, OriginalNode = SerializeNode(node), Path = node is CoordinatedPathNode path ? CopyPath(path) : null };

        private static TaskNode Find(TaskNode root, string id)
        {
            if (root != null && string.Equals(root.Id, id, StringComparison.OrdinalIgnoreCase)) return root;
            foreach (var child in Children(root)) { var found = Find(child, id); if (found != null) return found; }
            return null;
        }
        private static bool Replace(TaskNode owner, CoordinatedPathNode replacement)
        {
            if (owner is SequenceNode sequence)
            {
                int index = sequence.Children.FindIndex(item => string.Equals(item.Id, replacement.Id, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) { sequence.Children[index] = replacement; return true; }
            }
            foreach (var child in Children(owner)) if (Replace(child, replacement)) return true;
            return false;
        }
        private static void RequireEnclosingResources(TaskNode current, CoordinatedPathNode path, List<string> enclosing)
        {
            if (current is ResourceScopeNode scope) enclosing = scope.Resources;
            if (ReferenceEquals(current, path) && enclosing != null)
            {
                string missing = string.Join("、", path.ResourceNames().Where(name => !enclosing.Contains(name, StringComparer.OrdinalIgnoreCase)));
                if (missing.Length != 0) throw new InvalidOperationException("原资源范围未声明轨迹所需资源：" + missing + "。请先在任务配置核对该范围。");
            }
            foreach (var child in Children(current)) RequireEnclosingResources(child, path, enclosing);
        }
        private static IEnumerable<TaskNode> Children(TaskNode node)
        {
            if (node is SequenceNode sequence) return sequence.Children ?? new List<TaskNode>();
            if (node is ParallelGroupNode parallel) return parallel.Branches ?? new List<TaskNode>();
            if (node is ResourceScopeNode scope) return new[] { scope.Body };
            if (node is ConditionBranchNode branch) return new[] { branch.WhenTrue, branch.WhenFalse }.Where(item => item != null);
            return new TaskNode[0];
        }
    }
}
