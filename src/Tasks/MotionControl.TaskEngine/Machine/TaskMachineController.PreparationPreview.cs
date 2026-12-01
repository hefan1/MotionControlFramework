using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Configuration;

namespace MotionControl.TaskEngine.Machine
{
    public sealed partial class TaskMachineController
    {
        /// <summary>复制实际执行器的任务定义，供只读界面生成可核对的定位信息。</summary>
        public IReadOnlyDictionary<string, TaskDefinition> ReadTaskLibrarySnapshot()
        {
            return _library.ToDictionary(item => item.Key,
                item => TaskDefinitionJson.Deserialize(TaskDefinitionJson.Serialize(item.Value)), StringComparer.OrdinalIgnoreCase);
        }
        /// <summary>读取当前会话冻结的准备任务步骤；不读取设备或运行任务。</summary>
        public IReadOnlyList<string> ReadPreparationTaskActions(string taskId)
        {
            var result = new List<string>();
            var path = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string Target(TaskValueBinding binding)
            {
                if (binding == null) return "目标未提供";
                if (binding.Source == TaskValueSource.Constant) return binding.Constant;
                if (binding.Source == TaskValueSource.Variable) return "变量 " + binding.VariableName + "（执行时取值）";
                return "示教点 " + binding.PointId + "（执行时解析位置）";
            }
            string Condition(TaskCondition condition)
            {
                if (condition == null) return "条件未提供";
                if (condition.Kind == TaskConditionKind.Compare)
                    return Target(condition.Left) + " " + condition.Comparison + " " + Target(condition.Right);
                return condition.Kind + " (" + string.Join("；", (condition.Conditions ?? new List<TaskCondition>()).Select(Condition)) + ")";
            }
            void VisitTask(string id)
            {
                if (!_library.TryGetValue(id, out TaskDefinition task) || !path.Add(id))
                    throw new InvalidOperationException("准备任务不存在或存在循环调用：" + id);
                result.Add("任务 " + (task.Name ?? task.TaskId));
                VisitNode(task.Root);
                path.Remove(id);
            }
            void VisitNode(TaskNode node)
            {
                if (node == null) return;
                if (node is SequenceNode sequence) { foreach (var child in sequence.Children) VisitNode(child); return; }
                string detail = node.Name ?? node.Kind;
                if (node is AxisCommandNode command) detail += " · " + command.AxisName + (command.Command == TaskAxisCommand.Home ? " 回零" : " 停止");
                else if (node is MoveAxisNode move) detail += " · " + move.AxisName + (move.Mode == TaskMoveMode.Relative ? " 相对移动 " : " 定位 ") + Target(move.Target);
                else if (node is MoveAxisGroupNode group) detail += " · " + string.Join("、", group.Targets.Select(target => target.AxisName
                    + (target.Mode == TaskMoveMode.Relative ? " 相对移动 " : " 绝对定位 ") + Target(target.Target)));
                else if (node is CoordinatedMoveNode coordinated) detail += " · " + string.Join("、", coordinated.Targets.Select(target => target.AxisName + " → " + Target(target.Target)));
                else if (node is CoordinatedPathNode trajectory) detail += " · " + trajectory.FirstAxis + " / " + trajectory.SecondAxis + "，" + trajectory.Segments.Count + " 段（逐段停稳）";
                else if (node is SetOutputNode output) detail += " · " + output.OutputName + (output.Value ? " 开" : " 关");
                else if (node is SetVariableNode variable) detail += " · " + variable.VariableName + " ← " + Target(variable.Value);
                else if (node is ConditionBranchNode condition) detail += " · " + Condition(condition.Condition);
                result.Add(detail);
                if (node is CallTaskNode call) VisitTask(call.TaskId);
                else if (node is ResourceScopeNode scope) VisitNode(scope.Body);
                else if (node is ParallelGroupNode parallel) foreach (var branch in parallel.Branches) VisitNode(branch);
                else if (node is ConditionBranchNode conditional)
                { result.Add("条件成立时可能执行："); VisitNode(conditional.WhenTrue); result.Add("条件不成立时可能执行："); VisitNode(conditional.WhenFalse); }
            }
            VisitTask(taskId);
            if (result.Count < 2) throw new InvalidOperationException("准备任务没有可核对的动作：" + taskId);
            return result.AsReadOnly();
        }
    }
}
