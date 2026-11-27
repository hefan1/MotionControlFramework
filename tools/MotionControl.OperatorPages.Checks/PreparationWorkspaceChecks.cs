using System;
using System.Linq;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using MotionControl.Host.Wpf;
using MotionControl.TaskEngine.Wpf.Editing;
using MotionControl.TaskEngine.Preparation;

/// <summary>设备准备的运行与配置共用入口，沿用同一个草稿和更新门禁。</summary>
internal static class PreparationWorkspaceChecks
{
    internal static void Run()
    {
        using (var files = new MotionControl.OperatorPages.Checks.PreviewFiles())
        {
            var source = files.Store.Load("TaskEditorPreview", false);
            files.Configuration.SaveJson("TaskEditorPreview", TaskStationPreparationStore.RelativePath,
                new TaskStationPreparationConfiguration { SchemaVersion = 1, Stations = new List<TaskStationPreparationDefinition>
                { new TaskStationPreparationDefinition { Id = "prepare-1", Name = "设备准备", TaskId = source.Tasks[0].Definition.TaskId } } });
            var configuration = new TaskConfigurationView(files.Configuration, "TaskEditorPreview", () => "更新条件未满足");
            var oldTabs = (TabControl)configuration.FindName("MainTabs");
            var editor = (UserControl)configuration.FindName("PreparationEditor");
            var window = new MainWindow();
            try
            {
                window.SetTaskConfigurationPage(configuration);
                if (oldTabs.Items.Contains(configuration.FindName("PreparationTab"))) throw new InvalidOperationException("准备配置仍重复放在任务配置中。");
                var navigation = (StackPanel)window.FindName("PrimaryNavigation");
                navigation.Children.OfType<ToggleButton>().Single(b => Equals(b.Tag, "MotionControl")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var sidebar = (StackPanel)window.FindName("SidebarNavigation");
                sidebar.Children.OfType<ToggleButton>().Single(b => Equals(b.Tag, "设备准备")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var host = (ContentControl)window.FindName("ManualDebugContent");
                var workspace = host.Content as UserControl;
                var tabs = workspace?.FindName("PreparationWorkspaceTabs") as TabControl;
                if (tabs == null || tabs.Items.Count != 2 || tabs.SelectedIndex != 0) throw new InvalidOperationException("设备准备缺少运行与配置页签。");
                tabs.SelectedIndex = 1;
                if (!ReferenceEquals(tabs.SelectedContent, editor) || editor.FindName("ItemsList") == null) throw new InvalidOperationException("准备配置没有复用原有编辑器。");
                configuration.SetLanguage("en-US");
                if (!Equals(((TextBlock)editor.FindName("ListHeading")).Text, "Preparation items"))
                    throw new InvalidOperationException("准备配置移入独立页面后未切换语言。");
                configuration.SetLanguage("zh-CN");
                var fields = (StackPanel)editor.FindName("DetailFields");
                var name = fields.Children.OfType<Grid>().First().Children.OfType<StackPanel>().First().Children.OfType<TextBox>().Single();
                name.Text = "尚未保存的准备项";
                tabs.SelectedIndex = 0;
                tabs.SelectedIndex = 1;
                fields = (StackPanel)editor.FindName("DetailFields");
                name = fields.Children.OfType<Grid>().First().Children.OfType<StackPanel>().First().Children.OfType<TextBox>().Single();
                if (!ReferenceEquals(tabs.SelectedContent, editor) || name.Text != "尚未保存的准备项" || !configuration.HasUnsavedChanges)
                    throw new InvalidOperationException("页签切换替换了准备草稿或丢失输入。");
                string axisFile = Path.Combine(files.Configuration.GetMachineDirectory("TaskEditorPreview"), "HardwareConfig", "AxisParameters.json");
                using (var locked = new FileStream(axisFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    configuration.LoadWorkspace();
                    tabs.SelectedIndex = 0;
                    tabs.SelectedIndex = 1;
                    if (!((TextBlock)editor.FindName("NoticeText")).Text.Contains("读取失败")
                        || ((Button)editor.FindName("UpdateButton")).IsEnabled || !configuration.HasUnsavedChanges)
                        throw new InvalidOperationException("来源读取失败时未保留草稿或未阻止更新。");
                }
                configuration.LoadWorkspace();
                tabs.SelectedIndex = 0;
                tabs.SelectedIndex = 1;
                fields = (StackPanel)editor.FindName("DetailFields");
                name = fields.Children.OfType<Grid>().First().Children.OfType<StackPanel>().First().Children.OfType<TextBox>().Single();
                if (name.Text != "尚未保存的准备项" || ((TextBlock)editor.FindName("StateText")).Text.Contains("读取失败")
                    || !configuration.HasUnsavedChanges)
                    throw new InvalidOperationException("来源恢复后未保留草稿或仍显示读取失败。");
                fields.Children.OfType<Button>().Single(button => Equals(button.Content, "打开准备任务"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if (!ReferenceEquals(host.Content, configuration)) throw new InvalidOperationException("打开准备任务未进入原任务编辑器。");
                using (var locked = new FileStream(axisFile, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    configuration.LoadWorkspace();
                    ((Button)window.FindName("OperationReturnButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    workspace.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                    if (((Button)editor.FindName("UpdateButton")).IsEnabled
                        || !((TextBlock)editor.FindName("NoticeText")).Text.Contains("读取失败"))
                        throw new InvalidOperationException("返回准备页时没有重新核对配置来源。");
                }
                configuration.LoadWorkspace();
                workspace.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                if (!ReferenceEquals(host.Content, workspace) || tabs.SelectedIndex != 1 || !configuration.HasUnsavedChanges)
                    throw new InvalidOperationException("返回准备配置后丢失页签或未保存内容。");
                typeof(TaskConfigurationView).GetField("_preparationClosePrompt", BindingFlags.Instance | BindingFlags.NonPublic)
                    .SetValue(configuration, new Func<MessageBoxResult>(() => MessageBoxResult.Yes));
                if (configuration.ConfirmClose() || !ReferenceEquals(host.Content, workspace) || tabs.SelectedIndex != 1)
                    throw new InvalidOperationException("关闭时未返回待保存的准备配置。");
            }
            finally { window.Close(); }
        }
        using (var files = new MotionControl.OperatorPages.Checks.PreviewFiles())
        {
            string axes = Path.Combine(files.Configuration.GetMachineDirectory("TaskEditorPreview"), "HardwareConfig", "AxisParameters.json");
            TaskConfigurationView configuration;
            UserControl editor;
            using (var locked = new FileStream(axes, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                configuration = new TaskConfigurationView(files.Configuration, "TaskEditorPreview", () => null);
                editor = configuration.TakePreparationEditor();
                configuration.ShowPreparationConfiguration();
                if (!((TextBlock)editor.FindName("NoticeText")).Text.Contains("读取失败")
                    || ((Button)editor.FindName("UpdateButton")).IsEnabled)
                    throw new InvalidOperationException("任务来源读取失败时，准备配置应显示原因并阻止更新。");
            }
            configuration.LoadWorkspace();
            configuration.ShowPreparationConfiguration();
            if (!((Button)editor.FindName("UpdateButton")).IsEnabled)
                throw new InvalidOperationException("任务来源恢复后，准备配置未恢复显示。");
        }
    }
}
