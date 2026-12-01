using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Clearance;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.TaskEngine.Definitions;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    public partial class TaskConfigurationView
    {
        private string _selectedResourceName;
        private bool _refreshingResources;
        private IReadOnlyList<ControlledClearanceProfile> _clearanceProfiles = Array.Empty<ControlledClearanceProfile>();
        private string _clearanceLoadError;
        private bool _clearanceProfilesProvided;
        private Func<IReadOnlyList<ControlledClearanceProfile>> _clearanceProfileReader;

        /// <summary>移除资源时重读已应用清料方案，避免外部配置变化后依据旧页面快照删除。</summary>
        public void SetClearanceProfileReader(Func<IReadOnlyList<ControlledClearanceProfile>> reader)
        {
            _clearanceProfileReader = reader;
        }

        /// <summary>Host 注入当前设备工程的已应用清料方案；读取失败时保留错误并禁止移除资源。</summary>
        public void SetClearanceProfiles(IReadOnlyList<ControlledClearanceProfile> profiles, string loadError = null)
        {
            if (profiles == null && string.IsNullOrWhiteSpace(loadError))
                loadError = T("清场方案尚未核对，不能移除共享资源。");
            _clearanceProfiles = profiles?.Where(item => item != null).ToArray() ?? Array.Empty<ControlledClearanceProfile>();
            _clearanceLoadError = loadError;
            _clearanceProfilesProvided = true;
            RefreshResourceRows();
        }

        /// <summary>资源只在任务草稿里编辑；引用来自当前草稿任务树，不读取运行会话冒充已生效引用。</summary>
        private void RefreshResourceRows()
        {
            RefreshClearanceProfiles();
            if (ResourcesGrid == null || _workspace == null || _resources == null) return;
            var names = ResourceNames();
            string query = ResourceSearchBox?.Text.Trim() ?? string.Empty;
            var rows = new List<ResourceRow>();
            foreach (string name in names)
            {
                var references = ResourceReferences(name);
                var clearanceReferences = ClearanceReferences(name);
                if (query.Length == 0 || name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                    || references.Any(item => item.Label.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                        || item.TaskId.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0)
                    || clearanceReferences.Any(item => item.Id.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0))
                    rows.Add(new ResourceRow(name, references.Count,
                        T(references.Count == 0 && clearanceReferences.Count == 0 ? "未引用" : "已引用")));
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

        private void RefreshClearanceProfiles()
        {
            if (ClearanceProfilesGrid == null) return;
            bool failed = !_clearanceProfilesProvided || !string.IsNullOrWhiteSpace(_clearanceLoadError);
            ClearanceProfilesGrid.ItemsSource = failed ? null : _clearanceProfiles.Select(profile =>
                new ClearanceProfileRow(profile.Id, string.Join("、", profile.Plan.SharedResources),
                    profile.Plan.Actions.Count, T("在设备准备页执行"))).ToList();
            ClearanceProfilesGrid.Visibility = failed || _clearanceProfiles.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            ClearanceProfilesStatusText.Text = failed ? _clearanceLoadError ?? T("清场方案尚未核对，不能移除共享资源。") : string.Empty;
            ClearanceProfilesStatusText.Visibility = failed ? Visibility.Visible : Visibility.Collapsed;
            ClearanceProfilesEmptyText.Visibility = !failed && _clearanceProfiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            ClearanceProfilesEmptyText.Text = T("尚未配置清场方案。");
            ClearanceProfileCountText.Text = failed ? T("清场方案状态未知") : _clearanceProfiles.Count + " " + T("项清场方案");
        }

        private List<ControlledClearanceProfile> ClearanceReferences(string name)
        {
            return _clearanceProfiles.Where(profile => profile.Plan.SharedResources.Any(resource =>
                string.Equals(resource, name, StringComparison.OrdinalIgnoreCase))).ToList();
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
            string name = row?.Name ?? _selectedResourceName;
            if (name != null && !ResourceNames().Any(item => string.Equals(item, name, StringComparison.OrdinalIgnoreCase)))
                name = _selectedResourceName = null;
            if (name == null)
            {
                SelectedResourceText.Text = T("选择资源查看使用位置。");
                ResourceReferencesList.ItemsSource = null;
                ClearanceReferencesList.ItemsSource = null;
                ResourceUsesExpander.Visibility = Visibility.Collapsed;
                ResourceNoReferencesText.Visibility = Visibility.Collapsed;
                RemoveResourceButton.IsEnabled = false;
                RemoveResourceButton.Visibility = Visibility.Collapsed;
                ResourceFilterNoticeText.Visibility = Visibility.Collapsed;
                return;
            }
            var references = ResourceReferences(name);
            var clearanceReferences = ClearanceReferences(name);
            int total = references.Count + clearanceReferences.Count;
            SelectedResourceText.Text = name + " · " + (total == 0 ? T("暂无引用") : total + " " + T("处引用"));
            ResourceReferencesList.ItemsSource = references;
            ClearanceReferencesList.ItemsSource = clearanceReferences.Select(profile => T("清场方案引用") + " · " + profile.Id).ToList();
            ResourceUsesExpander.Visibility = total == 0 ? Visibility.Collapsed : Visibility.Visible;
            ResourceUsesExpander.Header = string.Format(T("查看引用数量格式"), total);
            ResourceNoReferencesText.Visibility = total == 0 ? Visibility.Visible : Visibility.Collapsed;
            bool visible = row != null && string.Equals(row.Name, name, StringComparison.OrdinalIgnoreCase);
            RemoveResourceButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            ResourceFilterNoticeText.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
            RemoveResourceButton.IsEnabled = total == 0 && _clearanceProfilesProvided && string.IsNullOrWhiteSpace(_clearanceLoadError);
            RemoveResourceButton.ToolTip = !_clearanceProfilesProvided || !string.IsNullOrWhiteSpace(_clearanceLoadError) ? T("清场方案未核对，不能移除共享资源。")
                : references.Count != 0 ? T("该资源仍在任务中使用，请先解除对应引用。")
                : clearanceReferences.Count != 0 ? T("该资源仍在清场方案中使用，请先解除对应引用。") : null;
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
            try
            {
                if (_clearanceProfileReader != null)
                {
                    try { SetClearanceProfiles(_clearanceProfileReader()); }
                    catch (Exception error)
                    {
                        SetClearanceProfiles(Array.Empty<ControlledClearanceProfile>(),
                            T("清场方案未核对，不能移除共享资源。") + " " + error.Message);
                    }
                }
                if (!ReadSettings()) return;
                if (!_clearanceProfilesProvided || !string.IsNullOrWhiteSpace(_clearanceLoadError))
                    throw new InvalidOperationException(T("清场方案未核对，不能移除共享资源。")
                        + (string.IsNullOrWhiteSpace(_clearanceLoadError) ? string.Empty : " " + _clearanceLoadError));
                if (!(ResourcesGrid.SelectedItem is ResourceRow visible) ||
                    !string.Equals(visible.Name, row.Name, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(T("筛选隐藏资源移除提示"));
                var references = ResourceReferences(row.Name);
                if (references.Count != 0) throw new InvalidOperationException(T("该资源仍在任务中使用，请先解除对应引用。"));
                if (ClearanceReferences(row.Name).Count != 0)
                    throw new InvalidOperationException(T("该资源仍在清场方案中使用，请先解除对应引用。"));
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

        private sealed class ClearanceProfileRow
        {
            public ClearanceProfileRow(string id, string sharedResources, int actionCount, string entry)
            { Id = id; SharedResources = sharedResources; ActionCount = actionCount; Entry = entry; }
            public string Id { get; }
            public string SharedResources { get; }
            public int ActionCount { get; }
            public string Entry { get; }
        }
    }
}
