using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Definitions;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    /// <summary>顺序、并行、分支、子任务与资源的具体字段。</summary>
    public partial class TaskEditorView
    {
        /// <summary>容器显示结构操作说明，其余类型显示明确字段。</summary>
        private void BuildFlow()
        {
            if (_selected is SequenceNode sequence)
            {
                AddFlowStructure(sequence.Children, _language == "en-US" ? "Execute in order" : "按以下顺序执行");
                Details.Children.Add(TaskEditingUi.Label(this, "选中顺序段后新增步骤，子步骤按列表顺序执行"));
            }
            else if (_selected is ParallelGroupNode parallel)
            {
                AddFlowStructure(parallel.Branches, _language == "en-US" ? "Start together · join when all finish" : "各分支同时开始 · 全部完成后继续");
                Details.Children.Add(TaskEditingUi.Label(this, "新增步骤会建立一个顺序分支，全部分支完成后汇合"));
            }
            else if (_selected is ConditionBranchNode branch)
            {
                AddField("Condition", "条件判断", new TaskConditionEditor(_catalog, branch.Condition, _language));
                AddFlowDestination(branch.WhenTrue, _language == "en-US" ? "When true" : "条件成立时");
                AddFlowDestination(branch.WhenFalse, _language == "en-US" ? "When false" : "条件不成立时");
                var alarms = new TaskAlarmSelector(_catalog.AlarmDefinitions, branch.WhenFalseAlarmCodes,
                        code => T("报警库不存在") + code, T("当前设备报警库为空，请先维护报警代码"),
                        T("已关联 {0} 条报警"), T("停机报警"), T("非停机报警"), T("检查："), T("恢复："));
                _fields.Add("FalseAlarms", alarms);
                Details.Children.Add(new Expander { Header = T("条件不成立关联报警（可多选）"), Content = alarms,
                    Style = (Style)FindResource("编辑披露"), Margin = new Thickness(0, 8, 0, 0) });
            }
            else if (_selected is WaitConditionNode wait)
            {
                AddField("Condition", "等待成立的条件", new TaskConditionEditor(_catalog, wait.Condition, _language));
                AddTimeoutAlarmField(wait.TimeoutAlarmCodes);
                Details.Children.Add(TaskEditingUi.Label(this, "任务报警关联规则"));
            }
            else if (_selected is CallTaskNode call)
            {
                BuildTaskCall(call);
            }
            else if (_selected is ResourceScopeNode scope)
            {
                var resources = new StackPanel();
                foreach (string name in _catalog.Resources.Concat(scope.Resources).Distinct(System.StringComparer.OrdinalIgnoreCase))
                    resources.Children.Add(new CheckBox { Content = name, Tag = name, IsChecked = scope.Resources.Contains(name, System.StringComparer.OrdinalIgnoreCase), Margin = new Thickness(3) });
                AddField("Resources", "整组申请的资源", resources);
                AddField("Entry", "进入联锁", new TaskInterlockEditor(_catalog, scope.EntryInterlock, _language));
                AddField("Exit", "退出联锁", new TaskInterlockEditor(_catalog, scope.ExitInterlock, _language));
                if (scope.ExitCondition != null)
                {
                    var useLegacy = new CheckBox { Content = T("使用旧版退出变量条件"), IsChecked = true, Margin = new Thickness(0, 8, 0, 4) };
                    AddField("UseLegacy", "旧版兼容", useLegacy);
                    AddField("Legacy", "旧版退出条件", new TaskConditionEditor(_catalog, scope.ExitCondition, _language));
                    useLegacy.Checked += LegacyVisibility; useLegacy.Unchecked += LegacyVisibility;
                }
                Details.Children.Add(TaskEditingUi.Label(this, "进入条件不等于持续防碰撞；退出确认后才让出区域"));
            }
            else if (_selected is CoordinatedPathNode path)
            {
                Details.Children.Add(new TextBlock { Text = path.FirstAxis + " / " + path.SecondAxis + " · " + path.Segments.Count
                    + " 段\n起点：" + path.StartX + ", " + path.StartY + " mm；允许误差 " + path.StartTolerance
                    + " mm\n在插补运动页选择本任务，读取轨迹后修改并更新草稿。各段到位停稳；中断后不可自动重放输出。", TextWrapping = TextWrapping.Wrap });
            }
            else Details.Children.Add(TaskEditingUi.Label(this, "当前节点未提供编辑入口，原定义保留。"));
        }
        /// <summary>旧版退出条件保留兼容，不要求新任务使用。</summary>
        private void LegacyVisibility(object sender, RoutedEventArgs e)
        { _fields["Legacy"].Visibility = ((CheckBox)sender).IsChecked == true ? Visibility.Visible : Visibility.Collapsed; }
        /// <summary>具体读回各容器参数，子步骤结构由列表操作处理。</summary>
        private void ReadFlow()
        {
            if (_selected is ConditionBranchNode branch)
            {
                branch.Condition = ((TaskConditionEditor)_fields["Condition"]).Read();
                branch.WhenFalseAlarmCodes = ((TaskAlarmSelector)_fields["FalseAlarms"]).SelectedCodes.ToList();
            }
            else if (_selected is WaitConditionNode wait)
            {
                wait.Condition = ((TaskConditionEditor)_fields["Condition"]).Read();
                wait.TimeoutAlarmCodes = ((TaskAlarmSelector)_fields["TimeoutAlarms"]).SelectedCodes.ToList();
            }
            else if (_selected is CallTaskNode call) call.TaskId = ((ComboBox)_fields["Task"]).SelectedValue as string ?? "";
            else if (_selected is ResourceScopeNode scope)
            {
                var entry = ((TaskInterlockEditor)_fields["Entry"]).Read(); var exit = ((TaskInterlockEditor)_fields["Exit"]).Read();
                FrameworkElement legacyCheck;
                var legacy = _fields.TryGetValue("UseLegacy", out legacyCheck) && ((CheckBox)legacyCheck).IsChecked == true ? ((TaskConditionEditor)_fields["Legacy"]).Read() : null;
                scope.Resources = ((StackPanel)_fields["Resources"]).Children.OfType<CheckBox>().Where(box => box.IsChecked == true).Select(box => (string)box.Tag).ToList();
                scope.EntryInterlock = entry; scope.ExitInterlock = exit; scope.ExitCondition = legacy;
            }
        }

        /// <summary>给结构步骤提供与左侧同一稳定对象的可见入口，只切换草稿查看位置。</summary>
        private void AddFlowStructure(System.Collections.Generic.IEnumerable<TaskNode> children, string heading)
        {
            Details.Children.Add(new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 4) });
            int index = 0;
            foreach (var child in children) AddFlowDestination(child, (++index).ToString());
            if (index == 0) Details.Children.Add(TaskEditingUi.Label(this, "暂无步骤，请点击新增步骤"));
        }

        /// <summary>显示分支去向、动作数量和查看按钮，点击不会启动或跳转运行步骤。</summary>
        private void AddFlowDestination(TaskNode node, string label)
        {
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = System.Windows.Media.Brushes.SlateGray });
            text.Children.Add(new TextBlock { Text = node?.Name ?? (_language == "en-US" ? "Continue" : "继续后续步骤"), FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
            if (node != null) text.Children.Add(new TextBlock { Text = StepDescription(node), FontSize = 11,
                Foreground = System.Windows.Media.Brushes.SlateGray, TextWrapping = TextWrapping.Wrap });
            var row = new DockPanel();
            if (node != null)
            {
                var open = TaskEditingUi.Button(this, _language == "en-US" ? "View steps" : "查看步骤", StructureStep_Click);
                open.Tag = node;
                open.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(open, Dock.Right);
                row.Children.Add(open);
            }
            row.Children.Add(text);
            Details.Children.Add(new Border { Child = row, Margin = new Thickness(0, 6, 0, 0), Padding = new Thickness(10, 8, 10, 8),
                CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1),
                Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#F7F9FC"),
                BorderBrush = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString("#DBE3ED") });
        }

        /// <summary>沿稳定步骤对象打开对应分支，原参数先经过现有读取校验。</summary>
        private void StructureStep_Click(object sender, RoutedEventArgs e)
        {
            if (!(((Button)sender).Tag is TaskNode node)) return;
            FocusNode(node.Id);
            if (ReferenceEquals(_selected, node)) _selectedItem.IsExpanded = true;
        }

        /// <summary>子任务按名称选择、按稳定标识保存，并持续显示步骤数及未找到的旧引用。</summary>
        private void BuildTaskCall(CallTaskNode call)
        {
            var box = new ComboBox { SelectedValuePath = "Tag", MinHeight = 32 };
            box.Items.Add(new ComboBoxItem { Content = _language == "en-US" ? "Choose a task" : "请选择任务", Tag = "" });
            foreach (var task in _others)
                box.Items.Add(new ComboBoxItem { Content = task.Name + " · " + task.TaskId,
                    Tag = string.Equals(task.TaskId, call.TaskId, System.StringComparison.OrdinalIgnoreCase) ? call.TaskId : task.TaskId });
            if (!string.IsNullOrEmpty(call.TaskId) && !_others.Any(task => string.Equals(task.TaskId, call.TaskId, System.StringComparison.OrdinalIgnoreCase)))
                box.Items.Add(new ComboBoxItem { Content = call.TaskId + (_language == "en-US" ? " · missing" : " · 引用失效"), Tag = call.TaskId });
            box.SelectedValue = call.TaskId ?? "";
            AddField("Task", "执行任务", box);
            var summary = new TextBlock { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap, FontSize = 12 };
            // 参数区只显示草稿定义；不把任务调用当作正在运行的会话。
            void RefreshCallSummary()
            {
                var task = _others.FirstOrDefault(item => string.Equals(item.TaskId, box.SelectedValue as string, System.StringComparison.OrdinalIgnoreCase));
                summary.Text = task == null ? (_language == "en-US" ? "Select an existing task from this project." : "选择当前工程任务库中的任务。")
                    : (_language == "en-US" ? "Task: " : "调用任务：") + task.Name + " · " + TaskEditorNodes.Children(task.Root).Count()
                        + (_language == "en-US" ? " top-level steps · return when complete" : " 个主步骤 · 完成后返回当前流程");
            }
            box.SelectionChanged += (sender, args) => RefreshCallSummary();
            RefreshCallSummary();
            Details.Children.Add(summary);
        }
    }
}
