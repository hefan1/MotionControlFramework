using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Definitions;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    /// <summary>任务草稿的步骤浏览与搜索。继续使用原有步骤选择事件校验表单。</summary>
    public partial class TaskEditorView
    {
        /// <summary>按草稿对象定位当前树行，避免按重名或可见序号定位。</summary>
        private readonly Dictionary<TaskNode, TreeViewItem> _stepItems = new Dictionary<TaskNode, TreeViewItem>();
        /// <summary>搜索临时展开匹配分支。清除搜索时恢复进入搜索前的折叠状态。</summary>
        private readonly Dictionary<TreeViewItem, bool> _unfilteredExpansion = new Dictionary<TreeViewItem, bool>();

        /// <summary>按名称、类型、使用对象或标识筛选，不提交当前表单。</summary>
        private void StepSearchChanged(object sender, TextChangedEventArgs e) { ApplyStepSearch(); }
        /// <summary>回到完整流程，继续查看原选中步骤。</summary>
        private void ClearStepSearch_Click(object sender, RoutedEventArgs e) { StepSearchBox.Clear(); }

        /// <summary>保留匹配项的祖先，以及当前编辑对象，避免把编辑目标藏在筛选结果外。</summary>
        private void ApplyStepSearch()
        {
            if (StepsTree == null || StepSearchBox == null || StepSearchFeedback == null) return;
            string query = StepSearchBox.Text.Trim();
            int count = 0;
            foreach (TreeViewItem item in StepsTree.Items) ApplyStepSearch(item, query, ref count);
            ClearStepSearchButton.Visibility = StepSearchBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            int total = Math.Max(0, _stepItems.Count - (Definition.Root is SequenceNode ? 1 : 0));
            int mainSteps = Definition.Root is SequenceNode sequence ? sequence.Children.Count : 1;
            StepCountText.Text = query.Length == 0 ? (_language == "en-US" ? mainSteps + " main steps" : mainSteps + " 主步骤")
                : string.Format(T("步骤筛选数量格式"), count, total);
            StepCountText.ToolTip = _language == "en-US" ? "Including nested steps: " + total : "包含段内步骤共 " + total + " 步";

            if (query.Length == 0)
            {
                _unfilteredExpansion.Clear();
                StepSearchFeedback.Visibility = Visibility.Collapsed;
                return;
            }
            StepSearchFeedback.Text = string.Format(T("匹配 {0} 步 · 保留当前选择与所属分支"), count);
            StepSearchFeedback.Visibility = Visibility.Visible;
        }

        /// <summary>只在展示层更新树行可见性。返回该分支是否需要显示。</summary>
        private bool ApplyStepSearch(TreeViewItem item, string query, ref int count)
        {
            bool descendantVisible = false;
            foreach (TreeViewItem child in item.Items)
                descendantVisible |= ApplyStepSearch(child, query, ref count);

            if (query.Length == 0)
            {
                item.Visibility = Visibility.Visible;
                if (_unfilteredExpansion.TryGetValue(item, out bool expanded)) item.IsExpanded = expanded || descendantVisible;
                return descendantVisible || ReferenceEquals(item, _selectedItem);
            }
            var node = (TaskNode)item.Tag;
            bool matched = MatchesStepSearch(node.Name, query) || MatchesStepSearch(node.Id, query)
                || MatchesStepSearch(node.Kind, query) || MatchesStepSearch(StepDescription(node), query);
            if (matched && !(ReferenceEquals(node, Definition.Root) && node is SequenceNode)) count++;
            bool visible = matched || descendantVisible || ReferenceEquals(item, _selectedItem);
            item.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (item.HasItems && !_unfilteredExpansion.ContainsKey(item)) _unfilteredExpansion.Add(item, item.IsExpanded);
            if (descendantVisible) item.IsExpanded = true;
            return visible;
        }

        /// <summary>对用户名称和固定步骤标识使用同一大小写无关匹配。</summary>
        private static bool MatchesStepSearch(string value, string query)
        {
            return value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>步骤标题、列表和搜索使用同一可读类型；轴命令细分为回零或停轴。</summary>
        private string StepTypeName(TaskNode node)
        {
            return T(TaskEditorNodes.KindName(node is AxisCommandNode command ? command.Command.ToString() : node.Kind));
        }
        /// <summary>步骤行和搜索采用草稿类型、关键对象和已配置目标值。</summary>
        private string StepDescription(TaskNode node)
        {
            string kind = StepTypeName(node);
            string reference = null;
            if (node is MoveAxisNode move)
            {
                reference = move.AxisName;
                if (!string.IsNullOrWhiteSpace(reference) && move.Mode == TaskMoveMode.Absolute
                    && move.Target?.Source == TaskValueSource.Constant && !string.IsNullOrWhiteSpace(move.Target.Constant))
                {
                    _catalog.Axes.TryGetValue(reference, out var axisInfo);
                    reference += " → " + move.Target.Constant;
                    if (!string.IsNullOrWhiteSpace(axisInfo?.EngineeringUnit)) reference += " " + axisInfo.EngineeringUnit;
                }
            }
            else if (node is MoveAxisGroupNode group && group.Targets != null)
                reference = string.Join(" / ", group.Targets.Where(target => target != null).Select(target => target.AxisName));
            else if (node is CoordinatedMoveNode coordinated && coordinated.Targets != null)
                reference = string.Join(" / ", coordinated.Targets.Where(target => target != null).Select(target => target.AxisName));
            else if (node is CoordinatedPathNode path) reference = path.FirstAxis + " / " + path.SecondAxis + " · " + path.Segments.Count + " 段";
            else if (node is AxisCommandNode axis) reference = axis.AxisName;
            else if (node is WaitAxisPositionNode position) reference = position.AxisName;
            else if (node is WaitInputNode input) reference = SignalStepTarget(input.InputName, input.Expected);
            else if (node is WaitOutputNode output) reference = SignalStepTarget(output.OutputName, output.Expected);
            else if (node is SetOutputNode write) reference = SignalStepTarget(write.OutputName, write.Value);
            else if (node is DeviceActionNode action) reference = action.ActionId;
            else if (node is ReadInputNode read) reference = read.InputName + " → " + read.VariableName;
            else if (node is SetVariableNode variable) reference = variable.VariableName;
            else if (node is CallTaskNode call) reference = _others.FirstOrDefault(task => task.TaskId == call.TaskId)?.Name ?? call.TaskId;
            else if (node is DelayNode delay) reference = delay.Milliseconds + " ms";
            string description = string.IsNullOrWhiteSpace(reference) ? kind : kind + " · " + reference;
            if (node is MoveAxisNode guardedMove && guardedMove.CommandInterlock != null
                || node is SetOutputNode guardedOutput && guardedOutput.CommandInterlock != null)
                description += _language == "en-US" ? " · Check before command" : " · 下发前复核";
            return description;
        }
        /// <summary>将草稿信号与期望或写入状态并列显示，未选择对象时保留类型提示。</summary>
        private string SignalStepTarget(string signal, bool value)
        { return string.IsNullOrWhiteSpace(signal) ? signal : signal + " → " + T(value ? "有效" : "无效"); }

        /// <summary>仅按实际同级列表显示前后项，分支根仍保留结构标记。</summary>
        private void RefreshStepNavigation(IReadOnlyList<TaskNode> siblings, int index)
        {
            SelectedStepTypeText.Text = StepTypeName(_selected);
            StepNavigationPanel.Visibility = index < 0 ? Visibility.Collapsed : Visibility.Visible;
            if (index < 0)
            {
                StepPositionText.Text = T(ReferenceEquals(_selected, Definition.Root) ? "任务根节点" : "段内步骤");
                PreviousStepButton.IsEnabled = NextStepButton.IsEnabled = false;
                return;
            }
            var previous = index > 0 ? siblings[index - 1] : null;
            var next = index + 1 < siblings.Count ? siblings[index + 1] : null;
            StepPositionText.Text = string.Format(T("步骤位置格式"), index + 1);
            SelectedStepText.Text = string.Format(T("同级步骤位置格式"), index + 1, siblings.Count);
            string previousName = AdjacentStepName(previous);
            string nextName = AdjacentStepName(next);
            PreviousStepText.Text = string.Format(T("前一项格式"), previousName);
            NextStepText.Text = string.Format(T("后一项格式"), nextName);
            PreviousStepButton.ToolTip = previousName;
            NextStepButton.ToolTip = nextName;
            PreviousStepButton.IsEnabled = previous != null;
            NextStepButton.IsEnabled = next != null;
        }
        /// <summary>邻项名称为空时展示其稳定标识，边界使用短划线。</summary>
        private static string AdjacentStepName(TaskNode node)
        { return node == null ? "—" : string.IsNullOrWhiteSpace(node.Name) ? node.Id : node.Name; }

        /// <summary>查看同一结构内的上一步，不改变步骤顺序。</summary>
        private void PreviousStep_Click(object sender, RoutedEventArgs e) { SelectSibling(-1); }
        /// <summary>查看同一结构内的下一步，不跨入其他分支。</summary>
        private void NextStep_Click(object sender, RoutedEventArgs e) { SelectSibling(1); }

        /// <summary>让原选择事件先接受旧表单。校验失败时仍停在原步骤。</summary>
        private void SelectSibling(int offset)
        {
            var siblings = TaskEditorNodes.ParentList(Definition.Root, _selected);
            if (siblings == null) return;
            int index = siblings.IndexOf(_selected) + offset;
            if (index < 0 || index >= siblings.Count) return;
            var row = _stepItems[siblings[index]];
            row.IsSelected = true;
            if (ReferenceEquals(_selectedItem, row)) row.BringIntoView();
        }
    }
}
