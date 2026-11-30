using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Validation;

namespace MotionControl.TaskEngine.Editing
{
    public sealed partial class TaskWorkspaceStore
    {
        /// <summary>普通草稿仍可保留未完成的旧节点；具名动作保存前必须有 handler、合法参数和可用资源能力。</summary>
        private void RequireDeviceActionDraftValid(TaskWorkspaceDocument draft)
        {
            var actionTasks = draft.Tasks.Select(item => item.Definition)
                .Where(item => ContainsDeviceAction(item?.Root, new HashSet<TaskNode>())).ToList();
            if (actionTasks.Count == 0) return;
            var catalog = LoadCatalog(draft);
            var issues = new List<TaskValidationIssue>();
            foreach (TaskDefinition task in actionTasks)
                issues.AddRange(new TaskDefinitionValidator(_actions).Validate(task, catalog)
                    .Where(issue => issue.Severity == TaskIssueSeverity.Error
                        && (issue.Field.EndsWith(".actionId", StringComparison.Ordinal)
                            || issue.Field.EndsWith(".parameters", StringComparison.Ordinal))));
            if (issues.Count != 0)
                throw new InvalidOperationException("具名动作草稿不能保存：" + Environment.NewLine
                    + string.Join(Environment.NewLine, issues.Select(issue => issue.ToString())));
        }

        /// <summary>仅决定是否启动具名动作预检，循环或坏对象留给原定义校验处理。</summary>
        private static bool ContainsDeviceAction(TaskNode node, HashSet<TaskNode> visited)
        {
            if (node == null || !visited.Add(node)) return false;
            if (node is DeviceActionNode) return true;
            if (node is SequenceNode sequence) return sequence.Children != null
                && sequence.Children.Any(child => ContainsDeviceAction(child, visited));
            if (node is ParallelGroupNode parallel) return parallel.Branches != null
                && parallel.Branches.Any(child => ContainsDeviceAction(child, visited));
            if (node is ConditionBranchNode branch)
                return ContainsDeviceAction(branch.WhenTrue, visited) || ContainsDeviceAction(branch.WhenFalse, visited);
            if (node is ResourceScopeNode scope) return ContainsDeviceAction(scope.Body, visited);
            return false;
        }
    }
}
