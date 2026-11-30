using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.TaskEngine.Definitions;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    public partial class TaskConfigurationView
    {
        private string _selectedResourceName;
        private bool _refreshingResources;

        /// <summary>资源只在任务草稿里编辑；引用来自当前草稿任务树，不读取运行会话冒充已生效引用。</summary>
        private void RefreshResourceRows()
        {
            if (ResourcesGrid == null || _workspace == null || _resources == null) return;
            var names = ResourceNames();
            string query = ResourceSearchBox?.Text.Trim() ?? string.Empty;
            var rows = new List<ResourceRow>();
            foreach (string name in names)
            {
                var references = ResourceReferences(name);
                if (query.Length == 0 || name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                    || references.Any(item => item.Label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))
                    rows.Add(new ResourceRow(name, references.Count, T(references.Count == 0 ? "未引用" : "已引用")));
            }
            _refreshingResources = true;
            try
            {
                ResourcesGrid.ItemsSource = rows;
                ResourcesGrid.SelectedItem = rows.FirstOrDefault(item => string.Equals(item.Name, _selectedResourceName, StringComparison.OrdinalIgnoreCase));
            }
            finally { _refreshingResources = false; }
            ResourceMatchText.Text = rows.Count + " / " + names.Count;
            ResourceEmptyText.Text = names.Count == 0 ? T("当前没有共享资源；没有共用机构或区域时可留空。")
                : rows.Count == 0 ? T("没有匹配的资源。") : string.Empty;
            ShowSelectedResource();
        }

        private List<string> ResourceNames()
        {
            return (_resources?.Text ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(name => name.Trim()).Where(name => name.Length > 0).ToList();
        }

        private List<ResourceReferenceRow> ResourceReferences(string name)
        {
            var references = new List<ResourceReferenceRow>();
            foreach (var task in _workspace.Tasks)
            {
                if (task.Definition.Root == null) continue;
                CollectResourceReferences(task.Definition.Root, task.Definition.TaskId, task.Definition.Name, name, references);
            }
            return references;
        }

        private static void CollectResourceReferences(TaskNode node, string taskId, string taskName, string resourceName,
            ICollection<ResourceReferenceRow> references)
        {
            if (node is ResourceScopeNode scope && scope.Resources != null
                && scope.Resources.Any(item => string.Equals(item, resourceName, StringComparison.OrdinalIgnoreCase)))
                references.Add(new ResourceReferenceRow(taskId, node.Id, taskName + " / " + (node.Name ?? "资源范围")));
            foreach (var child in TaskEditorNodes.Children(node))
                CollectResourceReferences(child, taskId, taskName, resourceName, references);
        }

        private void ResourceSearchChanged(object sender, TextChangedEventArgs e) { RefreshResourceRows(); }
        private void ClearResourceSearch_Click(object sender, RoutedEventArgs e) { ResourceSearchBox.Clear(); }

        private void ResourceSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_refreshingResources) return;
            if (ResourcesGrid.SelectedItem is ResourceRow row) _selectedResourceName = row.Name;
            else if (!_loading) _selectedResourceName = null;
            ShowSelectedResource();
        }

        private void ShowSelectedResource()
        {
            if (SelectedResourceText == null || ResourceReferencesList == null) return;
            var row = ResourcesGrid?.SelectedItem as ResourceRow;
            if (row == null)
            {
                SelectedResourceText.Text = T("选择资源查看使用位置。");
                ResourceReferencesList.ItemsSource = null;
                RemoveResourceButton.IsEnabled = false;
                return;
            }
            var references = ResourceReferences(row.Name);
            SelectedResourceText.Text = row.Name + (references.Count == 0 ? " · " + T("暂无任务引用") : " · " + references.Count + " " + T("处任务引用"));
            ResourceReferencesList.ItemsSource = references;
            RemoveResourceButton.IsEnabled = references.Count == 0;
            RemoveResourceButton.ToolTip = references.Count == 0 ? null : T("该资源仍在任务中使用，请先解除对应引用。");
        }

        private void AddResource_Click(object sender, RoutedEventArgs e)
        {
            if (_workspace == null || !TryCaptureConfigurationIdentity(out long identityVersion, "taskResources") || !ReadSettings()) return;
            var name = AskResourceName();
            if (name == null) return;
            try
            {
                OperatorPermissionCheck.Ensure(OperatorIdentity, identityVersion, IdentityPermission.Configure, "taskResources");
                name = name.Trim();
                if (name.Length == 0 || name.Contains("\r") || name.Contains("\n"))
                    throw new InvalidOperationException(T("请输入一项资源名称。"));
                if (name.StartsWith("Axis:", StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith("Output:", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(T("共享资源请使用自定义名称，Axis: 和 Output: 是保留前缀。"));
                var names = ResourceNames();
                if (names.Any(item => string.Equals(item, name, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(T("此设备已有同名资源。"));
                names.Add(name);
                _resources.Text = string.Join(Environment.NewLine, names);
                _selectedResourceName = name;
                MarkDirty();
                RefreshResourceRows();
                SetActionStatusText(T("已添加共享资源") + "「" + name + "」。" + T("请保存并检查草稿，再更新任务文件。"));
            }
            catch (Exception error) { ShowError(error); }
        }

        private void RemoveResource_Click(object sender, RoutedEventArgs e)
        {
            var row = ResourcesGrid.SelectedItem as ResourceRow;
            if (_workspace == null || row == null || !TryCaptureConfigurationIdentity(out long identityVersion, "taskResources")) return;
            if (!ReadSettings()) return;
            try
            {
                var references = ResourceReferences(row.Name);
                if (references.Count != 0) throw new InvalidOperationException(T("该资源仍在任务中使用，请先解除对应引用。"));
                var names = ResourceNames();
                int index = names.FindIndex(item => string.Equals(item, row.Name, StringComparison.OrdinalIgnoreCase));
                if (index < 0) throw new InvalidOperationException(T("资源清单已变化，请重新选择。"));
                OperatorPermissionCheck.Ensure(OperatorIdentity, identityVersion, IdentityPermission.Configure, "taskResources");
                names.RemoveAt(index);
                _resources.Text = string.Join(Environment.NewLine, names);
                _selectedResourceName = null;
                MarkDirty();
                RefreshResourceRows();
                SetActionStatusText(T("已移除共享资源") + "「" + row.Name + "」。" + T("请保存并检查草稿，再更新任务文件。"));
            }
            catch (Exception error) { ShowError(error); }
        }

        private void OpenResourceReference_Click(object sender, RoutedEventArgs e)
        {
            var reference = (sender as Button)?.Tag as ResourceReferenceRow;
            if (reference == null || !OpenTaskById(reference.TaskId)) return;
            _editor?.FocusNode(reference.NodeId);
        }

        private string AskResourceName()
        {
            var name = new TextBox { MinWidth = 300, MinHeight = 32, Margin = new Thickness(0, 7, 0, 12) };
            var add = new Button { Content = T("添加"), IsDefault = true, MinWidth = 72, Margin = new Thickness(0, 0, 7, 0) };
            var cancel = new Button { Content = T("取消"), IsCancel = true, MinWidth = 72 };
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            actions.Children.Add(add); actions.Children.Add(cancel);
            var content = new StackPanel { Margin = new Thickness(18) };
            content.Children.Add(new TextBlock { Text = T("资源名称") }); content.Children.Add(name); content.Children.Add(actions);
            var dialog = new Window { Title = T("新增共享资源"), Owner = Window.GetWindow(this), Width = 360, Height = 155,
                WindowStartupLocation = WindowStartupLocation.CenterOwner, ResizeMode = ResizeMode.NoResize, Content = content };
            add.Click += (_, __) => { dialog.DialogResult = true; };
            dialog.Loaded += (_, __) => name.Focus();
            return dialog.ShowDialog() == true ? name.Text : null;
        }

        private sealed class ResourceRow
        {
            public ResourceRow(string name, int referenceCount, string state)
            { Name = name; ReferenceCount = referenceCount; State = state; }
            public string Name { get; }
            public int ReferenceCount { get; }
            public string State { get; }
        }

        private sealed class ResourceReferenceRow
        {
            public ResourceReferenceRow(string taskId, string nodeId, string label)
            { TaskId = taskId; NodeId = nodeId; Label = label; }
            public string TaskId { get; }
            public string NodeId { get; }
            public string Label { get; }
        }
    }
}
