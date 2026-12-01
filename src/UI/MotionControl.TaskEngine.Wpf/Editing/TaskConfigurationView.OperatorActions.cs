using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    public partial class TaskConfigurationView
    {
        private readonly List<OperatorActionEditorRow> _operatorActionEditors = new List<OperatorActionEditorRow>();
        private TextBox _newOperatorActionName;
        private ComboBox _newOperatorActionTask;

        /// <summary>工位操作是单次任务绑定，草稿复用工位清单的保存和应用入口。</summary>
        private void BuildStationOperatorActions(StationTaskConfiguration station)
        {
            _operatorActionEditors.Clear();
            StationOperatorActionsDetails.Children.Clear();
            if (station == null) return;
            var panel = StationOperatorActionsDetails;
            panel.Children.Add(new TextBlock { Text = T("工位操作按钮") + " · " + station.Name,
                FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Brushes.DarkSlateGray,
                Margin = new Thickness(0, 0, 0, 8) });
            panel.Children.Add(new TextBlock { Text = T("工位操作说明"), TextWrapping = TextWrapping.Wrap,
                Foreground = Brushes.SlateGray, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) });
            _newOperatorActionName = TaskEditingUi.Text(string.Empty);
            _newOperatorActionTask = OperatorActionTaskChoices(string.Empty);
            panel.Children.Add(StationFieldPair("按钮名称", _newOperatorActionName, "绑定任务", _newOperatorActionTask));
            var add = new Button { Content = T("添加按钮"), HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 10), IsEnabled = (station.OperatorActions?.Count ?? 0) < 32 };
            add.Click += AddOperatorAction_Click;
            panel.Children.Add(add);
            if (station.OperatorActions == null || station.OperatorActions.Count == 0)
                panel.Children.Add(new TextBlock { Text = T("暂无工位操作按钮"), Foreground = Brushes.SlateGray,
                    Margin = new Thickness(0, 3, 0, 0) });
            foreach (var action in station.OperatorActions ?? new List<StationOperatorActionConfiguration>())
            {
                if (action == null) continue;
                var editor = new OperatorActionEditorRow(action, TaskEditingUi.Text(action.Name), OperatorActionTaskChoices(action.TaskId));
                _operatorActionEditors.Add(editor);
                var fields = new UniformGrid { Columns = 2 };
                fields.Children.Add(StationField("操作名称", editor.Name, new Thickness(0, 0, 7, 0)));
                fields.Children.Add(StationField("执行任务", editor.Task, new Thickness(7, 0, 0, 0)));
                var remove = new Button { Content = T("移除操作"), Tag = action, Margin = new Thickness(0, 7, 0, 0),
                    HorizontalAlignment = HorizontalAlignment.Left };
                remove.Click += RemoveOperatorAction_Click;
                var row = new StackPanel();
                row.Children.Add(fields);
                row.Children.Add(remove);
                panel.Children.Add(new Border { Child = row, BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 7) });
            }
            BuildSharedMechanismEditor(panel);
        }

        /// <summary>由任务引用定位具体工位按钮，避免同工位多个按钮时只停在工位标题。</summary>
        private bool FocusStationOperatorAction(string stationId, string actionId)
        {
            if (string.IsNullOrWhiteSpace(actionId) || !FocusStationConfiguration(stationId)) return false;
            var editor = _operatorActionEditors.FirstOrDefault(item =>
                string.Equals(item.Action.ActionId, actionId, StringComparison.OrdinalIgnoreCase));
            if (editor == null) return false;
            editor.Task.BringIntoView();
            editor.Task.Focus();
            return true;
        }

        /// <summary>按钮只列出独立任务；旧配置若引用了自动或初始化任务，保留原值供工程师识别并修正。</summary>
        private ComboBox OperatorActionTaskChoices(string selectedId)
        {
            var reserved = ReservedOperatorActionTaskIds();
            var box = new ComboBox { MinHeight = 30, SelectedValuePath = "Tag" };
            box.Items.Add(new ComboBoxItem { Content = "", Tag = "" });
            foreach (var task in _workspace.Tasks.Where(item => !reserved.Contains(item.Definition.TaskId)))
                box.Items.Add(new ComboBoxItem
                {
                    Content = task.Definition.Name + " [" + task.Definition.TaskId + "]",
                    Tag = task.Definition.TaskId
                });
            if (!string.IsNullOrWhiteSpace(selectedId)
                && !_workspace.Tasks.Any(item => !reserved.Contains(item.Definition.TaskId)
                    && string.Equals(item.Definition.TaskId, selectedId, StringComparison.OrdinalIgnoreCase)))
                box.Items.Add(new ComboBoxItem { Content = selectedId + "（不可用于工位操作）", Tag = selectedId });
            box.SelectedValue = selectedId ?? "";
            return box;
        }

        private HashSet<string> ReservedOperatorActionTaskIds()
        {
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var station in _workspace.Machine.Stations ?? new List<StationTaskConfiguration>())
            {
                if (station == null) continue;
                if (!string.IsNullOrWhiteSpace(station.TaskId)) reserved.Add(station.TaskId);
                foreach (var binding in station.AutomaticTasks ?? new List<StationAutomaticTaskConfiguration>())
                    if (!string.IsNullOrWhiteSpace(binding?.TaskId)) reserved.Add(binding.TaskId);
            }
            if (!string.IsNullOrWhiteSpace(_workspace.Machine.InitializationTaskId))
                reserved.Add(_workspace.Machine.InitializationTaskId);
            return reserved;
        }

        private void SaveStationOperatorActions()
        {
            foreach (var editor in _operatorActionEditors)
            {
                editor.Action.Name = editor.Name.Text;
                editor.Action.TaskId = editor.Task.SelectedValue as string ?? string.Empty;
            }
            _sharedMechanismEditor?.Capture();
        }

        private void AddOperatorAction_Click(object sender, RoutedEventArgs e)
        {
            if (_station == null || !TryCaptureConfigurationIdentity(out long version, "taskOperations") || !ReadSettings()) return;
            try
            {
                OperatorPermissionCheck.Ensure(OperatorIdentity, version, IdentityPermission.Configure, "taskOperations");
                if (_station.OperatorActions == null) _station.OperatorActions = new List<StationOperatorActionConfiguration>();
                if (_station.OperatorActions.Count >= 32) throw new InvalidOperationException(T("工位操作最多32项"));
                string name = _newOperatorActionName.Text.Trim();
                string taskId = _newOperatorActionTask.SelectedValue as string;
                if (name.Length == 0 || string.IsNullOrWhiteSpace(taskId))
                    throw new InvalidOperationException(T("请填写按钮名称并选择绑定任务"));
                if (_workspace.Tasks.All(item => !string.Equals(item.Definition.TaskId, taskId, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(T("绑定任务引用失效"));
                if (ReservedOperatorActionTaskIds().Contains(taskId))
                    throw new InvalidOperationException(T("自动任务不可作为工位操作"));
                _station.OperatorActions.Add(new StationOperatorActionConfiguration
                {
                    ActionId = "Action_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                    Name = name,
                    TaskId = taskId
                });
                MarkDirty();
                BuildStation(_station);
            }
            catch (Exception error) { ShowError(error); }
        }

        private void RemoveOperatorAction_Click(object sender, RoutedEventArgs e)
        {
            var action = (sender as Button)?.Tag as StationOperatorActionConfiguration;
            if (_station == null || action == null || !TryCaptureConfigurationIdentity(out long version, "taskOperations") || !ReadSettings()) return;
            try
            {
                OperatorPermissionCheck.Ensure(OperatorIdentity, version, IdentityPermission.Configure, "taskOperations");
                if (_station.OperatorActions == null || !_station.OperatorActions.Remove(action))
                    throw new InvalidOperationException(T("操作配置已变化，请重新选择"));
                MarkDirty();
                BuildStation(_station);
            }
            catch (Exception error) { ShowError(error); }
        }

        private sealed class OperatorActionEditorRow
        {
            internal OperatorActionEditorRow(StationOperatorActionConfiguration action, TextBox name, ComboBox task)
            { Action = action; Name = name; Task = task; }
            internal StationOperatorActionConfiguration Action { get; }
            internal TextBox Name { get; }
            internal ComboBox Task { get; }
        }
    }
}
