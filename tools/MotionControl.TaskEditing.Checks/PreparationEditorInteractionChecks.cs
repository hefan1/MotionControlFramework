using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Preparation;
using MotionControl.TaskEngine.Wpf.Editing;

namespace MotionControl.TaskEditing.Checks
{
    /// <summary>准备配置的选择、展开状态和任务打开反馈，全部使用隔离文件与控件事件。</summary>
    internal static class PreparationEditorInteractionChecks
    {
        private sealed class TestGate : IDisposable
        {
            private readonly bool _throwOnDispose;
            internal TestGate(bool throwOnDispose) { _throwOnDispose = throwOnDispose; }
            public void Dispose() { if (_throwOnDispose) throw new InvalidOperationException("门释放失败测试"); }
        }

        /// <summary>写入完成后即使通知或门释放失败也保留真实写入状态。</summary>
        internal static void WrittenWarning()
        {
            CheckWrittenWarning(false);
            CheckWrittenWarning(true);
        }

        private static void CheckWrittenWarning(bool throwOnDispose)
        {
            using (var test = new Workspace())
            {
                typeof(Program).GetMethod("CreatePreparationWorkspace", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new object[] { test });
                var page = new TaskConfigurationView(test.Configuration, Workspace.Id, () => null);
                page.OperatorIdentity = TestIdentity.Engineer();
                page.SetPreparationUpdateGuard(() => null, () => Task.FromResult<IDisposable>(new TestGate(throwOnDispose)));
                var tabs = (TabControl)page.FindName("MainTabs");
                tabs.SelectedItem = page.FindName("PreparationTab");
                var prep = (FrameworkElement)page.FindName("PreparationEditor");
                var fields = (StackPanel)prep.FindName("DetailFields");
                var name = fields.Children.OfType<Grid>().First().Children.OfType<StackPanel>().First().Children.OfType<TextBox>().Single();
                name.Text = "写入成功验证";
                var eventInfo = prep.GetType().GetEvent("Applied", BindingFlags.Instance | BindingFlags.NonPublic);
                if (!throwOnDispose) eventInfo.GetAddMethod(true).Invoke(prep, new object[] { new Action(() => throw new InvalidOperationException("通知失败测试")) });
                prep.GetType().GetMethod("Check_Click", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(prep, new object[] { prep, new RoutedEventArgs() });
                if (((TextBlock)prep.FindName("StateText")).Text != "检查通过") throw new InvalidOperationException("准备配置未通过写入前检查");
                prep.GetType().GetMethod("Update_Click", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(prep, new object[] { prep, new RoutedEventArgs() });
                string state = ((TextBlock)prep.FindName("StateText")).Text;
                string notice = ((TextBlock)prep.FindName("NoticeText")).Text;
                if (state != "准备文件已更新" || !notice.Contains(throwOnDispose ? "门释放失败测试" : "通知失败测试"))
                    throw new InvalidOperationException("写入成功后的异常被误报为更新失败：" + state + " / " + notice);
                if (new TaskStationPreparationStore(test.Configuration).Load(Workspace.Id).Stations[0].Name != "写入成功验证" || page.HasUnsavedChanges)
                    throw new InvalidOperationException("页面状态与实际已写入内容不一致");
            }
        }

        internal static void Run()
        {
            using (var test = new Workspace())
            {
                var active = test.Store.Load(Workspace.Id, false);
                string taskId = active.Tasks.First().Definition.TaskId;
                test.Configuration.SaveJson(Workspace.Id, TaskStationPreparationStore.RelativePath,
                    new TaskStationPreparationConfiguration { SchemaVersion = 1, Stations = new List<TaskStationPreparationDefinition>
                    {
                        new TaskStationPreparationDefinition { Id = "First", Name = "第一项", TaskId = taskId },
                        new TaskStationPreparationDefinition { Id = "Second", Name = "第二项", TaskId = taskId }
                    }});
                string before = test.ActiveBytes();
                string preparationPath = Path.Combine(test.Configuration.GetMachineDirectory(Workspace.Id), TaskStationPreparationStore.RelativePath);
                string preparationBefore = File.ReadAllText(preparationPath);
                var page = new TaskConfigurationView(test.Configuration, Workspace.Id, () => null);
                var tabs = (TabControl)page.FindName("MainTabs");
                tabs.SelectedItem = page.FindName("PreparationTab");
                var prep = (FrameworkElement)page.FindName("PreparationEditor");
                var list = (ListBox)prep.FindName("ItemsList");
                var fields = (StackPanel)prep.FindName("DetailFields");
                if (list.Items.Count != 2) throw new InvalidOperationException("准备测试数据未载入");
                list.SelectedIndex = 1;
                var disclosure = fields.Children.OfType<Expander>().Single();
                disclosure.IsExpanded = true;
                list.SelectedIndex = 0;
                if (fields.Children.OfType<Expander>().Single().IsExpanded) throw new InvalidOperationException("不同准备项共用了展开状态");
                list.SelectedIndex = 1;
                if (!fields.Children.OfType<Expander>().Single().IsExpanded) throw new InvalidOperationException("切换准备项丢失展开状态");
                tabs.SelectedIndex = 1;
                tabs.SelectedItem = page.FindName("PreparationTab");
                var selected = list.SelectedItem;
                var item = (TaskStationPreparationDefinition)selected.GetType().GetProperty("Item").GetValue(selected);
                if (item.Id != "Second" || !fields.Children.OfType<Expander>().Single().IsExpanded)
                    throw new InvalidOperationException("重载后未按 ID 恢复选择与展开状态");

                var workspace = (TaskWorkspaceDocument)typeof(TaskConfigurationView).GetField("_workspace", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(page);
                workspace.Tasks.RemoveAll(task => task.Definition.TaskId == taskId);
                fields.Children.OfType<Button>().Single(button => (string)button.Content == "打开准备任务").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!((TextBlock)prep.FindName("NoticeText")).Text.Contains("不在当前任务草稿中"))
                    throw new InvalidOperationException("已发布但草稿缺失的任务没有解释不能打开");
                if (test.ActiveBytes() != before || File.ReadAllText(preparationPath) != preparationBefore)
                    throw new InvalidOperationException("浏览和打开反馈改变了已发布配置文件");

                // 真实任务草稿存在时仍调用原入口，而非一律提示无法打开。
                var availablePage = new TaskConfigurationView(test.Configuration, Workspace.Id, () => null);
                var availableTabs = (TabControl)availablePage.FindName("MainTabs");
                availableTabs.SelectedItem = availablePage.FindName("PreparationTab");
                var availablePrep = (FrameworkElement)availablePage.FindName("PreparationEditor");
                var availableFields = (StackPanel)availablePrep.FindName("DetailFields");
                availableFields.Children.OfType<Button>().Single(button => (string)button.Content == "打开准备任务").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!(((ContentControl)availablePage.FindName("ContentHost")).Content is TaskEditorView))
                    throw new InvalidOperationException("有效准备任务没有调用原任务编辑入口");
            }
        }
    }
}
