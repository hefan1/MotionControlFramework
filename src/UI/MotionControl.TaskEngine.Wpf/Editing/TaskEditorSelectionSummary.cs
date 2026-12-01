using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.TaskEngine.Definitions;
namespace MotionControl.TaskEngine.Wpf.Editing
{
    /// <summary>从当前草稿对象派生只读选择说明，不读取运行时或更改节点。</summary>
    internal static class TaskEditorSelectionSummary
    {
        /// <summary>完整对象路径、直接结构子项数和已提供参数；未解析表单输入不冒充已接受草稿。</summary>
        internal static string Build(TaskDefinition task, TaskNode selected, bool english)
        {
            var path = new List<TaskNode>();
            bool found = Find(task.Root, selected, path, new HashSet<TaskNode>(), 0);
            string location = found ? string.Join(" > ", path.Select(node => node.Name + " [" + node.Id + "]")) : (english ? "Not found in current draft" : "未在当前草稿中找到");
            string parameters = (english ? "Type: " : "类型：") + selected.Kind + "; "
                + (english ? "Timeout (ms): " : "超时(ms)：") + selected.TimeoutMs;
            if (selected is WaitInputNode input) parameters += "; DI=" + input.InputName + "; " + (english ? "Expected=" : "期望逻辑值=") + input.Expected + "; " + string.Join(", ", input.TimeoutAlarmCodes ?? new List<string>());
            else if (selected is SetOutputNode output) parameters += "; DO=" + output.OutputName + "; " + (english ? "Value=" : "逻辑值=") + output.Value
                + CommandInterlockSummary(output.CommandInterlock, english);
            else if (selected is DeviceActionNode action) parameters += "; actionId=" + action.ActionId + "; "
                + string.Join(", ", (action.Parameters ?? new Dictionary<string, string>()).Select(item => item.Key + "=" + item.Value));
            else if (selected is DelayNode delay) parameters += "; " + (english ? "Delay(ms)=" : "延时(ms)=") + delay.Milliseconds;
            else if (selected is MoveAxisNode axis) parameters += "; " + (english ? "Axis=" : "轴=") + axis.AxisName + "; " + axis.Mode + "; " + Binding(axis.Target, english)
                + CommandInterlockSummary(axis.CommandInterlock, english);
            else parameters += english ? "; Other parameters: see the type-specific form." : "；其他参数见下方类型专用表单。";
            return (english ? "Current draft objects only; not runtime state. Unaccepted form edits are not included.\nPath: " : "仅当前草稿对象，不是运行状态；未接受的表单输入不计入摘要。\n路径：")
                + task.Name + " [" + task.TaskId + "] > " + location + "\n"
                + (english ? "Direct structural children: " : "直接结构子项数：") + TaskEditorNodes.Children(selected).Count() + "\n" + parameters;
        }
        /// <summary>按已有新增规则说明实际插入范围，只读且不提前创建节点。</summary>
        internal static string InsertionContext(TaskDefinition task, TaskNode selected, bool english)
        {
            var path = new List<TaskNode>();
            bool found = Find(task.Root, selected, path, new HashSet<TaskNode>(), 0);
            string location = task.Name + " > " + (found
                ? string.Join(" > ", path.Where(node => !ReferenceEquals(node, task.Root)).Select(node => node.Name))
                : (english ? "Object not in current draft" : "对象不在当前草稿中"));
            string rule;
            if (!found) rule = english ? "Insertion target unavailable." : "插入目标不可用。";
            else if (selected is SequenceNode) rule = english ? "Append to the end of the selected sequence." : "追加到所选顺序结构末尾。";
            else if (selected is ResourceScopeNode scope && scope.Body is SequenceNode) rule = english ? "Append to the end of the selected resource body's sequence." : "追加到所选资源范围内部顺序结构末尾。";
            else if (selected is ParallelGroupNode) rule = english ? "Add a sequence branch under the selected parallel group; the existing direct-add rule is unchanged." : "在所选并行组内新增顺序分支；仍按原规则直接添加。";
            else if (TaskEditorNodes.ParentList(task.Root, selected) == null) rule = english ? "Select a sequence or an internal branch step first; this target cannot accept insertion." : "请先选择顺序段或分支内部步骤；此目标不能接受插入。";
            else rule = english ? "Append to the end of the selected step's existing parent list." : "追加到所选步骤所在的原父列表末尾。";
            return (english ? "Insertion: " : "插入位置：") + location + "\n" + rule;
        }

        /// <summary>显示真实目标来源，不解析变量当前值或替代示教位置。</summary>
        private static string Binding(TaskValueBinding value, bool english)
        {
            if (value == null) return english ? "Target not provided" : "目标未提供";
            return value.Source + ": " + (value.Source == TaskValueSource.Constant ? value.Constant : value.Source == TaskValueSource.Variable ? value.VariableName : value.AxisName + "/" + value.PointId);
        }
        /// <summary>只显示草稿中的命令复核规模；条件详情在下方表单编辑。</summary>
        private static string CommandInterlockSummary(TaskInterlock interlock, bool english)
        {
            if (interlock == null) return english ? "; Check before command: none" : "；下发前复核：未配置";
            int axes = interlock.Axes?.Count ?? 0;
            int inputs = interlock.Inputs?.Count ?? 0;
            return english
                ? "; Check before command: " + axes + " axis, " + inputs + " input, variable condition " + (interlock.Condition == null ? "no" : "yes")
                : "；下发前复核：" + axes + " 轴、" + inputs + " 输入、变量条件" + (interlock.Condition == null ? "无" : "有");
        }
        /// <summary>按对象身份查祖先，限制深度且防循环，不按重名或节点ID猜路径。</summary>
        private static bool Find(TaskNode current, TaskNode target, List<TaskNode> path, HashSet<TaskNode> ancestors, int depth)
        {
            if (current == null || depth > 128 || !ancestors.Add(current)) return false;
            path.Add(current);
            if (ReferenceEquals(current, target)) return true;
            foreach (var child in TaskEditorNodes.Children(current)) if (Find(child, target, path, ancestors, depth + 1)) return true;
            path.RemoveAt(path.Count - 1); ancestors.Remove(current); return false;
        }
    }
}
