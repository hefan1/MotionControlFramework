using System;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Editing;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    public partial class TaskConfigurationView
    {
        /// <summary>任务库常用区仅保留原型的文件更新与备份入口；其余区域继续保留现有操作。</summary>
        private void UpdateTaskLibraryActions()
        {
            if (MainTabs == null || SaveAndCheckButton == null) return;
            bool library = _editor == null && ReferenceEquals(MainTabs.SelectedItem, LibraryTab);
            SaveAndCheckButton.Visibility = library ? Visibility.Collapsed : Visibility.Visible;
            CurrentFlowButton.Visibility = library ? Visibility.Collapsed : Visibility.Visible;
            if (!library) LibraryBackupActions.Visibility = Visibility.Collapsed;
        }

        private void LibraryExportBackup_Click(object sender, RoutedEventArgs e) { ExportWorkspaceBackup(null); }
        private void LibraryRestoreBackup_Click(object sender, RoutedEventArgs e) { RestoreWorkspaceBackup(); }
        private void LibraryLoadLatestDraft_Click(object sender, RoutedEventArgs e) { LoadLatestDraft(); }
        private void LibraryReloadRuntime_Click(object sender, RoutedEventArgs e) { ReloadRuntimeFiles(); }
        private void LibraryCloseBackup_Click(object sender, RoutedEventArgs e) { LibraryBackupActions.Visibility = Visibility.Collapsed; }

        /// <summary>只读展开任务引用；删除保护仍由同一个工作区查询负责。</summary>
        private void ShowLibraryReferences(TaskWorkspaceTask task)
        {
            ClearLibraryReferences();
            if (task == null || _workspace == null) return;

            var references = _store.FindTaskReferences(_workspace, task.Definition.TaskId);
            LibraryReferencesExpander.Header = T("引用位置") + " · " + references.Count;
            LibraryReferencesTargetText.Text = task.Definition.Name + " [" + task.Definition.TaskId + "]";
            if (references.Count == 0)
                LibraryReferencesList.Children.Add(new TextBlock { Text = T("当前没有引用。"), Foreground = System.Windows.Media.Brushes.SlateGray });

            foreach (TaskWorkspaceTaskReference reference in references)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var navigate = new Button { Content = T("定位引用"), Tag = reference, MinWidth = 76,
                    Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Top };
                navigate.Click += OpenLibraryReference_Click;
                DockPanel.SetDock(navigate, Dock.Right);
                row.Children.Add(navigate);
                row.Children.Add(new TextBlock { Text = ReferenceText(reference), TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Center, Foreground = System.Windows.Media.Brushes.DarkSlateGray });
                LibraryReferencesList.Children.Add(row);
            }
            LibraryReferencesExpander.IsExpanded = true;
            LibraryReferencesExpander.Visibility = Visibility.Visible;
        }

        /// <summary>切换任务或工作区时收起旧任务的引用，避免误认引用仍属于当前选择。</summary>
        private void ClearLibraryReferences()
        {
            if (LibraryReferencesExpander == null) return;
            LibraryReferencesExpander.Visibility = Visibility.Collapsed;
            LibraryReferencesList.Children.Clear();
            LibraryReferencesTargetText.Text = string.Empty;
        }

        /// <summary>只导航到引用的配置位置，不应用草稿或执行设备动作。</summary>
        private void OpenLibraryReference_Click(object sender, RoutedEventArgs e)
        {
            var reference = (sender as Button)?.Tag as TaskWorkspaceTaskReference;
            if (reference == null) return;
            try
            {
                if (_workspace == null || !ReadSettings()) return;
                bool stillReferenced = false;
                foreach (TaskWorkspaceTaskReference current in _store.FindTaskReferences(_workspace, reference.TaskId))
                {
                    if (current.Kind == reference.Kind
                        && string.Equals(current.OwnerId, reference.OwnerId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(current.NodeId, reference.NodeId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(current.FieldPath, reference.FieldPath, StringComparison.OrdinalIgnoreCase))
                    {
                        stillReferenced = true;
                        break;
                    }
                }
                if (!stillReferenced)
                {
                    ClearLibraryReferences();
                    SetActionStatusText(T("引用已变化，请重新查看引用"));
                    return;
                }
                bool found;
                switch (reference.Kind)
                {
                    case TaskWorkspaceReferenceKind.ProductionStation:
                        found = FocusStationConfiguration(reference.OwnerId);
                        break;
                    case TaskWorkspaceReferenceKind.OperatorAction:
                        found = FocusStationOperatorAction(reference.OwnerId, reference.NodeId);
                        break;
                    case TaskWorkspaceReferenceKind.Initialization:
                        found = SelectConfigurationArea(TaskConfigurationArea.Stations);
                        if (found) { MachineSettingsExpander.IsExpanded = true; _initialization?.Focus(); }
                        break;
                    case TaskWorkspaceReferenceKind.Preparation:
                        if (_preparationEditorDetached)
                        {
                            found = PreparationConfigurationRequested != null;
                            PreparationConfigurationRequested?.Invoke();
                        }
                        else
                        {
                            MainTabs.SelectedItem = PreparationTab;
                            found = true;
                        }
                        if (found) found = PreparationEditor.FocusPreparationItem(reference.OwnerId);
                        break;
                    case TaskWorkspaceReferenceKind.SubTask:
                        found = OpenTaskById(reference.OwnerId);
                        if (found) _editor?.FocusNode(reference.NodeId);
                        break;
                    default:
                        found = false;
                        break;
                }
                if (!found) SetActionStatusText(T("定位引用失败") + "：" + ReferenceText(reference));
            }
            catch (Exception error) { ShowError(error); }
        }
    }
}
