using System;
using System.Linq;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Wpf.Editing;
namespace MotionControl.TaskEditing.Checks
{
    /// <summary>任务库只读筛选检查，复用隔离工作区，不执行设备动作。</summary>
    internal static class V14TaskLibrarySearchChecks
    {
        /// <summary>验证名称/ID匹配、稳定选择、清除、空列表及工作区和引用门禁不变。</summary>
        internal static void Run()
        {
            using (var test = new Workspace())
            {
                var page = new TaskConfigurationView(test.Configuration, Workspace.Id, () => null);
                page.OperatorIdentity = TestIdentity.Engineer();
                var grid = (DataGrid)page.FindName("TasksGrid");
                var search = (TextBox)page.FindName("LibrarySearchBox");
                var count = (TextBlock)page.FindName("LibraryMatchText");
                var selection = (TextBlock)page.FindName("LibrarySelectionText");
                var empty = (TextBlock)page.FindName("LibraryEmptyText");
                var clear = (Button)page.FindName("ClearLibrarySearchButton");
                int total = grid.Items.Count;
                if (total < 2) throw new InvalidOperationException("隔离数据不足以验证筛选");
                var target = (TaskLibraryRow)grid.Items[1];
                grid.SelectedItem = target;
                if (!selection.Text.Contains(target.Definition.Name)) throw new InvalidOperationException("任务库没有显示当前选中任务。");
                string before = test.ActiveBytes();
                search.Text = target.Definition.TaskId.ToLowerInvariant();
                if (!grid.Items.Cast<TaskLibraryRow>().Any(row => row.Definition.TaskId == target.Definition.TaskId)
                    || ((TaskLibraryRow)grid.SelectedItem).Definition.TaskId != target.Definition.TaskId) throw new InvalidOperationException("ID搜索或稳定选择失败");
                double originalNameWidth = grid.Columns[0].Width.Value;
                string originalName = target.Definition.Name;
                target.Definition.Name = new string('长', 80);
                search.Text = target.Definition.TaskId + " ";
                if (grid.Columns[0].Width.Value <= originalNameWidth) throw new InvalidOperationException("任务列宽未根据筛选后可见内容扩大。");
                target.Definition.Name = originalName;
                search.Text = target.Definition.TaskId;
                if (grid.Columns[0].Width.Value >= originalNameWidth * 2) throw new InvalidOperationException("任务列宽未随内容缩短而恢复。");
                search.Text = "definitely-no-task";
                if (grid.Items.Count != 0 || !empty.Text.Contains("没有匹配") || grid.SelectedItem != null) throw new InvalidOperationException("无匹配与空任务库混淆或偷偷改选目标");
                if (!selection.Text.Contains(target.Definition.Name) || !selection.Text.Contains("不在筛选结果中"))
                    throw new InvalidOperationException("筛选隐藏选中项后没有说明保留的任务身份。");
                clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (grid.Items.Count != total || ((TaskLibraryRow)grid.SelectedItem).Definition.TaskId != target.Definition.TaskId || clear.IsEnabled)
                    throw new InvalidOperationException("清除筛选未恢复列表或原TaskId选择");
                search.Text = target.Definition.Name;
                if (!grid.Items.Cast<TaskLibraryRow>().Any(row => row.Definition.TaskId == target.Definition.TaskId)) throw new InvalidOperationException("名称搜索失败");
                if (test.ActiveBytes() != before) throw new InvalidOperationException("搜索改动运行文件");
                page.SetLanguage("en-US");
                if (!count.Text.StartsWith("Matches")) throw new InvalidOperationException("筛选数量未切英文");
                if (!selection.Text.StartsWith("Selected:") || !selection.Text.Contains(target.Definition.Name))
                    throw new InvalidOperationException("选中任务提示未随语言切换。");
                var workspaceField = typeof(TaskConfigurationView).GetField("_workspace", BindingFlags.Instance | BindingFlags.NonPublic);
                var workspace = (MotionControl.TaskEngine.Editing.TaskWorkspaceDocument)workspaceField.GetValue(page);
                if (workspace.Tasks.Count != total) throw new InvalidOperationException("筛选删改工作区定义集合");
                string referenced = workspace.Machine.Stations.First(station => !string.IsNullOrEmpty(station.TaskId)).TaskId;
                var references = typeof(TaskConfigurationView).GetMethod("References", BindingFlags.Instance | BindingFlags.NonPublic);
                var refs = (System.Collections.Generic.List<string>)references.Invoke(page, new object[] { referenced });
                if (refs.Count == 0) throw new InvalidOperationException("筛选遮蔽了真实工位引用");
                search.Text = referenced;
                grid.SelectedItem = grid.Items.Cast<TaskLibraryRow>().First(row => row.Definition.TaskId == referenced);
                typeof(TaskConfigurationView).GetMethod("RemoveTask_Click", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(page, new object[] { page, new RoutedEventArgs() });
                if (workspace.Tasks.Count != total) throw new InvalidOperationException("筛选绕过被引用任务删除门禁");
                // 保持旧任务筛选，从工位实际入口打开不匹配的另一任务；返回后清除必须定位刚编辑项。
                clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var old = (TaskLibraryRow)grid.Items[0];
                var next = (TaskLibraryRow)grid.Items[1];
                grid.SelectedItem = old;
                search.Text = old.Definition.TaskId;
                if (!page.OpenTaskById(next.Definition.TaskId)) throw new InvalidOperationException("工位按ID打开任务失败");
                var editingHost = (ContentControl)page.FindName("ContentHost");
                var editingView = (TaskEditorView)editingHost.Content;
                var navigator = editingView.FindName("EditorTaskList") as ListBox;
                var editorSearch = editingView.FindName("EditorTaskSearch") as TextBox;
                if (navigator == null || editorSearch == null || navigator.Items.Count != total
                    || ((MotionControl.TaskEngine.Editing.TaskWorkspaceTask)navigator.SelectedItem)?.Definition.TaskId != next.Definition.TaskId)
                    throw new InvalidOperationException("任务编辑时未显示当前工程的任务列表及当前任务。");
                // 模拟所属页面拒绝切换（包括人员取消或保存失败），未保存输入必须保留。
                var catalog = (MotionControl.TaskEngine.Catalog.TaskResourceCatalog)typeof(TaskConfigurationView)
                    .GetField("_catalog", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(page);
                var guardView = new TaskEditorView(next.Definition, catalog, () => catalog,
                    workspace.Tasks.Where(item => item != next.Source).Select(item => item.Definition));
                typeof(TaskEditorView).GetMethod("SetTaskNavigator", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(guardView, new object[] { workspace.Tasks, new Func<string, bool>(_ => false) });
                var guardList = (ListBox)guardView.FindName("EditorTaskList");
                var guardName = (TextBox)guardView.FindName("TaskNameBox");
                guardName.Text = "尚未保存的名称";
                guardView.DraftSaved += (sender, args) => { throw new InvalidOperationException("当前用户没有此操作权限，请先登录。"); };
                using (var traceText = new StringWriter())
                using (var listener = new TextWriterTraceListener(traceText))
                {
                    Trace.Listeners.Add(listener);
                    try
                    {
                        if (guardView.SaveDraft() || !guardView.IsDirty
                            || !((TextBlock)guardView.FindName("StatusText")).Text.Contains("当前用户没有此操作权限")
                            || ((TextBlock)guardView.FindName("StatusText")).Text.Contains("System.InvalidOperationException"))
                            throw new InvalidOperationException("保存被拒绝时应保留草稿并显示简洁原因。");
                        listener.Flush();
                        if (!traceText.ToString().Contains("System.InvalidOperationException"))
                            throw new InvalidOperationException("诊断 Trace 丢失了原始异常。");
                    }
                    finally { Trace.Listeners.Remove(listener); }
                }
                guardList.SelectedItem = workspace.Tasks.First(item => item.Definition.TaskId == old.Definition.TaskId);
                if (!guardView.IsDirty || guardName.Text != "尚未保存的名称"
                    || ((MotionControl.TaskEngine.Editing.TaskWorkspaceTask)guardList.SelectedItem)?.Definition.TaskId != next.Definition.TaskId)
                    throw new InvalidOperationException("任务切换被拒绝后丢失了当前任务或未保存输入。");
                editorSearch.Text = old.Definition.TaskId;
                if (navigator.Items.Count != 1 || editingView.IsDirty || test.ActiveBytes() != before)
                    throw new InvalidOperationException("编辑器内搜索不应修改草稿或运行文件。");
                navigator.SelectedItem = navigator.Items[0];
                var switchedView = (TaskEditorView)editingHost.Content;
                if (ReferenceEquals(switchedView, editingView) || switchedView.Definition.TaskId != old.Definition.TaskId
                    || test.ActiveBytes() != before)
                    throw new InvalidOperationException("任务列表没有安全切换到所选任务。");
                ((TextBox)switchedView.FindName("TaskNameBox")).Text = "已保存的任务名称";
                if (!switchedView.SaveDraft()) throw new InvalidOperationException("隔离任务草稿未保存。");
                var switchedList = (ListBox)switchedView.FindName("EditorTaskList");
                if (((MotionControl.TaskEngine.Editing.TaskWorkspaceTask)switchedList.SelectedItem)?.Definition.Name != "已保存的任务名称"
                    || test.ActiveBytes() != before) throw new InvalidOperationException("保存后任务列表未更新名称，或运行文件被更改。");
                if (!page.OpenTaskById(next.Definition.TaskId)) throw new InvalidOperationException("切回原任务失败。");
                typeof(TaskConfigurationView).GetMethod("EditorBack", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(page, new object[] { page, EventArgs.Empty });
                clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (((TaskLibraryRow)grid.SelectedItem)?.Definition.TaskId != next.Definition.TaskId)
                    throw new InvalidOperationException("筛选下编辑返回后清除仍定位旧任务");
                // 新增后保留原筛选并留在任务库；清除筛选恢复新增项，不能重新选中旧任务。
                search.Text = next.Definition.TaskId;
                grid.SelectedItem = grid.Items.Cast<TaskLibraryRow>().First(row => row.Definition.TaskId == next.Definition.TaskId);
                typeof(TaskConfigurationView).GetMethod("NewTask_Click", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(page, new object[] { page, new RoutedEventArgs() });
                var added = workspace.Tasks.Last();
                var host = (ContentControl)page.FindName("ContentHost");
                var tabs = (TabControl)page.FindName("MainTabs");
                if (!ReferenceEquals(host.Content, tabs) || tabs.SelectedIndex != 1 || search.Text != next.Definition.TaskId || grid.SelectedItem != null)
                    throw new InvalidOperationException("新增任务未保留任务库筛选或错误沿用旧选择");
                clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (((TaskLibraryRow)grid.SelectedItem)?.Definition.TaskId != added.Definition.TaskId)
                    throw new InvalidOperationException("清除筛选后未选中新增任务");
                ((Button)page.FindName("EditTaskButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!(host.Content is TaskEditorView editor) || editor.Definition.TaskId != added.Definition.TaskId)
                    throw new InvalidOperationException("任务库编辑入口未打开刚新增的任务");
                typeof(TaskConfigurationView).GetMethod("EditorBack", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(page, new object[] { page, EventArgs.Empty });
                // 复制仍走已有编辑返回路径，不因新增任务入口调整而丢失其实际任务身份。
                search.Text = next.Definition.TaskId;
                grid.SelectedItem = grid.Items.Cast<TaskLibraryRow>().First(row => row.Definition.TaskId == next.Definition.TaskId);
                typeof(TaskConfigurationView).GetMethod("CopyTask_Click", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(page, new object[] { page, new RoutedEventArgs() });
                var editing = (MotionControl.TaskEngine.Editing.TaskWorkspaceTask)typeof(TaskConfigurationView).GetField("_editingEntry", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(page);
                typeof(TaskConfigurationView).GetMethod("EditorBack", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(page, new object[] { page, EventArgs.Empty });
                clear.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (((TaskLibraryRow)grid.SelectedItem)?.Definition.TaskId != editing.Definition.TaskId)
                    throw new InvalidOperationException("复制返回丢失实际任务身份");
                if (test.ActiveBytes() != before) throw new InvalidOperationException("新增或复制草稿改动运行文件");
                // 仅改变隔离测试对象模拟空库，不调用保存或应用。
                workspace.Tasks.Clear();
                // 直接修改隔离集合不发送通知，实际改变查询以走真实列表刷新入口。
                search.Text = "empty-library-probe";
                search.Clear();
                if (grid.Items.Count != 0 || empty.Text.IndexOf("task library is empty", StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidOperationException("空库与无匹配混淆");
                if (selection.Text != "No task selected") throw new InvalidOperationException("空任务库保留了过期选中提示。");
                if (grid.Columns.Any(column => !column.Width.IsStar || column.Width.Value <= 0))
                    throw new InvalidOperationException("空任务库列宽无效。");
            }
        }
    }
}
