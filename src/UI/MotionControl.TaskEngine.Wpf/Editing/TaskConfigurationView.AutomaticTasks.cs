using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    public partial class TaskConfigurationView
    {
        private StackPanel _automaticTasksPanel;
        private TextBox _newAutomaticTaskName;
        private ComboBox _newAutomaticTaskTask;
        private ComboBox _newAutomaticTaskRequest;
        private ComboBox _newAutomaticTaskComplete;

        /// <summary>其他自动任务属于同一请求工位，按列表顺序逐项接收请求并单独反馈。</summary>
        private void BuildStationAutomaticTasks(StationTaskConfiguration station)
        {
            _automaticTasksPanel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
            _automaticTasksPanel.Children.Add(new TextBlock { Text = T("其他自动任务"), FontWeight = FontWeights.SemiBold,
                Foreground = Brushes.DarkSlateGray, Margin = new Thickness(0, 0, 0, 6) });
            var others = station.AutomaticTasks?.Skip(1).Where(binding => binding != null).ToList()
                ?? new List<StationAutomaticTaskConfiguration>();
            if (others.Count == 0)
                _automaticTasksPanel.Children.Add(new TextBlock { Text = T("暂无其他自动任务"),
                    Foreground = Brushes.SlateGray, Margin = new Thickness(0, 0, 0, 7) });
            foreach (StationAutomaticTaskConfiguration binding in others)
            {
                var entry = new StackPanel();
                entry.Children.Add(new TextBlock { Text = binding.Name, FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = binding.Name });
                string taskName = _workspace.Tasks.FirstOrDefault(item =>
                    string.Equals(item.Definition.TaskId, binding.TaskId, StringComparison.OrdinalIgnoreCase))?.Definition.Name
                    ?? T("任务引用失效") + "（" + binding.TaskId + "）";
                entry.Children.Add(new TextBlock { Text = taskName + " · " + binding.RequestVariable + " → " + binding.CompletedVariable,
                    TextWrapping = TextWrapping.Wrap, Foreground = Brushes.SlateGray, FontSize = 12,
                    Margin = new Thickness(0, 3, 0, 5) });
                var actions = new StackPanel { Orientation = Orientation.Horizontal };
                var edit = new Button { Content = T("编辑任务"), Tag = binding.TaskId,
                    IsEnabled = _workspace.Tasks.Any(item => string.Equals(item.Definition.TaskId, binding.TaskId, StringComparison.OrdinalIgnoreCase)) };
                edit.Click += EditStationAutomaticTask_Click;
                actions.Children.Add(edit);
                var remove = new Button { Content = T("移除"), Tag = binding, Margin = new Thickness(5, 0, 0, 0) };
                remove.Click += RemoveStationAutomaticTask_Click;
                actions.Children.Add(remove);
                entry.Children.Add(actions);
                _automaticTasksPanel.Children.Add(new Border { Child = entry, BorderBrush = Brushes.LightGray,
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8),
                    Margin = new Thickness(0, 0, 0, 7) });
            }

            var booleans = _catalog.Variables.Where(item => item.Value == DeviceVariableType.Boolean)
                .Select(item => item.Key).ToList();
            _newAutomaticTaskName = TaskEditingUi.Text(string.Empty);
            _newAutomaticTaskTask = TaskChoices(string.Empty);
            _newAutomaticTaskRequest = HandshakeVariableChoices(booleans, string.Empty);
            _newAutomaticTaskComplete = HandshakeVariableChoices(booleans, string.Empty);
            _automaticTasksPanel.Children.Add(StationFieldPair("自动任务名称", _newAutomaticTaskName,
                "选择自动任务", _newAutomaticTaskTask));
            _automaticTasksPanel.Children.Add(StationFieldPair("自动任务请求变量", _newAutomaticTaskRequest,
                "自动任务完成变量", _newAutomaticTaskComplete));
            var add = new Button { Content = T("添加自动任务"), HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 0), IsEnabled = others.Count < 31 };
            add.Click += AddStationAutomaticTask_Click;
            _automaticTasksPanel.Children.Add(add);
            StationDetails.Children.Add(_automaticTasksPanel);
        }

        /// <summary>首项始终跟随上方主任务与交接字段；单任务继续采用旧 JSON 结构。</summary>
        private void SyncPrimaryAutomaticTask()
        {
            if (_station.AutomaticTasks == null) return;
            if (_station.Mode != StationTaskMode.OnRequest || _station.AutomaticTasks.Count <= 1)
            {
                _station.AutomaticTasks = null;
                return;
            }
            StationAutomaticTaskConfiguration first = _station.AutomaticTasks[0];
            if (first == null) throw new InvalidOperationException(T("自动任务首项无效"));
            first.TaskId = _station.TaskId;
            first.RequestVariable = _station.RequestVariable;
            first.CompletedVariable = _station.CompletedVariable;
            first.Name = _workspace.Tasks.FirstOrDefault(item =>
                string.Equals(item.Definition.TaskId, first.TaskId, StringComparison.OrdinalIgnoreCase))?.Definition.Name
                ?? first.TaskId;
        }

        private void AddStationAutomaticTask_Click(object sender, RoutedEventArgs e)
        {
            if (_station == null || !TryCaptureConfigurationIdentity(out long version, "taskStations") || !ReadSettings()) return;
            try
            {
                OperatorPermissionCheck.Ensure(OperatorIdentity, version, IdentityPermission.Configure, "taskStations");
                if (_station.Mode != StationTaskMode.OnRequest)
                    throw new InvalidOperationException(T("其他自动任务仅支持请求触发"));
                if (string.IsNullOrWhiteSpace(_station.TaskId) || string.IsNullOrWhiteSpace(_station.RequestVariable)
                    || string.IsNullOrWhiteSpace(_station.CompletedVariable))
                    throw new InvalidOperationException(T("请先配置首个自动任务及交接变量"));
                string name = _newAutomaticTaskName.Text.Trim();
                string taskId = _newAutomaticTaskTask.SelectedValue as string;
                string request = _newAutomaticTaskRequest.SelectedValue as string;
                string complete = _newAutomaticTaskComplete.SelectedValue as string;
                if (name.Length == 0 || name.Length > 40 || string.IsNullOrWhiteSpace(taskId))
                    throw new InvalidOperationException(T("请填写自动任务名称并选择任务"));
                if (!_workspace.Tasks.Any(item => string.Equals(item.Definition.TaskId, taskId, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(T("任务引用失效"));
                if (string.Equals(taskId, _workspace.Machine.InitializationTaskId, StringComparison.OrdinalIgnoreCase)
                    || (_workspace.Machine.Stations ?? new List<StationTaskConfiguration>()).Any(item =>
                        item?.OperatorActions?.Any(action => string.Equals(action?.TaskId, taskId,
                            StringComparison.OrdinalIgnoreCase)) == true))
                    throw new InvalidOperationException(T("自动任务须选择独立生产任务"));
                if (!IsBooleanSignal(request) || !IsBooleanSignal(complete) || string.Equals(request, complete, StringComparison.OrdinalIgnoreCase)
                    || IsHandshakeSignalUsed(request) || IsHandshakeSignalUsed(complete))
                    throw new InvalidOperationException(T("自动任务交接变量须为未占用的不同布尔变量"));
                string firstName = _workspace.Tasks.FirstOrDefault(item =>
                    string.Equals(item.Definition.TaskId, _station.TaskId, StringComparison.OrdinalIgnoreCase))?.Definition.Name ?? _station.TaskId;
                if (string.Equals(name, firstName, StringComparison.OrdinalIgnoreCase)
                    || _station.AutomaticTasks?.Any(item => string.Equals(item?.Name, name, StringComparison.OrdinalIgnoreCase)) == true)
                    throw new InvalidOperationException(T("自动任务名称已存在"));
                if (_station.AutomaticTasks == null)
                    _station.AutomaticTasks = new List<StationAutomaticTaskConfiguration>
                    {
                        new StationAutomaticTaskConfiguration
                        {
                            BindingId = "Auto_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                            Name = firstName, TaskId = _station.TaskId,
                            RequestVariable = _station.RequestVariable,
                            CompletedVariable = _station.CompletedVariable
                        }
                    };
                if (_station.AutomaticTasks.Count >= 32)
                    throw new InvalidOperationException(T("其他自动任务最多31项"));
                _station.AutomaticTasks.Add(new StationAutomaticTaskConfiguration
                {
                    BindingId = "Auto_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                    Name = name, TaskId = taskId, RequestVariable = request, CompletedVariable = complete
                });
                MarkDirty();
                Rebuild();
            }
            catch (Exception error) { ShowError(error); }
        }

        private void RemoveStationAutomaticTask_Click(object sender, RoutedEventArgs e)
        {
            var binding = (sender as Button)?.Tag as StationAutomaticTaskConfiguration;
            if (_station == null || binding == null || !TryCaptureConfigurationIdentity(out long version, "taskStations") || !ReadSettings()) return;
            try
            {
                OperatorPermissionCheck.Ensure(OperatorIdentity, version, IdentityPermission.Configure, "taskStations");
                if (_station.AutomaticTasks == null || _station.AutomaticTasks.Count < 2
                    || ReferenceEquals(_station.AutomaticTasks[0], binding) || !_station.AutomaticTasks.Remove(binding))
                    throw new InvalidOperationException(T("工位配置已变化，请重新选择"));
                if (_station.AutomaticTasks.Count == 1) _station.AutomaticTasks = null;
                MarkDirty();
                Rebuild();
            }
            catch (Exception error) { ShowError(error); }
        }

        private void EditStationAutomaticTask_Click(object sender, RoutedEventArgs e)
        {
            string taskId = (sender as Button)?.Tag as string;
            if (!string.IsNullOrWhiteSpace(taskId)) OpenTaskById(taskId);
        }

        private bool IsBooleanSignal(string name)
        { return !string.IsNullOrWhiteSpace(name) && _catalog.Variables.TryGetValue(name, out DeviceVariableType type)
            && type == DeviceVariableType.Boolean; }

        private bool IsHandshakeSignalUsed(string name)
        {
            foreach (StationTaskConfiguration station in _workspace.Machine.Stations)
            {
                if (station.Mode != StationTaskMode.OnRequest) continue;
                if (station.AutomaticTasks == null)
                {
                    if (string.Equals(name, station.RequestVariable, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, station.CompletedVariable, StringComparison.OrdinalIgnoreCase)) return true;
                }
                else if (station.AutomaticTasks.Any(binding => binding != null
                    && (string.Equals(name, binding.RequestVariable, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, binding.CompletedVariable, StringComparison.OrdinalIgnoreCase)))) return true;
            }
            return false;
        }

    }
}
