using System.IO;
using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Validation;
using MotionControl.TaskEngine.Wpf.Editing;

namespace MotionControl.TaskEditing.Checks
{
    /// <summary>检查从空设备建立草稿的入口，不建立控制卡或正式任务会话。</summary>
    internal static partial class Program
    {
        /// <summary>准备修改只有明确放弃才允许关闭，取消后内存编辑与已保存文件保持原样。</summary>
        private static void PreparationCloseProtection()
        {
            using (var test = new Workspace())
            {
                var page = new TaskConfigurationView(test.Configuration, Workspace.Id, () => null);
                var tabs = (TabControl)page.FindName("MainTabs");
                tabs.SelectedItem = page.FindName("PreparationTab");
                var editor = (UserControl)page.FindName("PreparationEditor");
                var add = (Button)editor.FindName("AddItemButton");
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(page.HasUnsavedChanges, "新增准备项没有标记为未保存。");
                string preparationPath = Path.Combine(test.Configuration.GetMachineDirectory(Workspace.Id), "Parameters/StationPreparation.json");
                byte[] previous = File.Exists(preparationPath) ? File.ReadAllBytes(preparationPath) : null;
                var prompt = typeof(TaskConfigurationView).GetField("_preparationClosePrompt", BindingFlags.Instance | BindingFlags.NonPublic);
                prompt.SetValue(page, (Func<MessageBoxResult>)(() => MessageBoxResult.Cancel));
                Assert(!page.ConfirmClose() && page.HasUnsavedChanges, "取消关闭丢失了准备草稿。");
                prompt.SetValue(page, (Func<MessageBoxResult>)(() => MessageBoxResult.Yes));
                Assert(!page.ConfirmClose() && page.HasUnsavedChanges, "选择返回编辑仍允许关闭。");
                typeof(TaskConfigurationView).GetField("_dirty", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(page, true);
                prompt.SetValue(page, (Func<MessageBoxResult>)(() => MessageBoxResult.Cancel));
                Assert(!page.ConfirmClose() && page.HasUnsavedChanges, "准备和任务同时修改时取消没有阻止关闭。");
                typeof(TaskConfigurationView).GetField("_dirty", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(page, false);
                prompt.SetValue(page, (Func<MessageBoxResult>)(() => MessageBoxResult.No));
                Assert(page.ConfirmClose() && page.HasUnsavedChanges, "明确放弃时关闭结果错误或提前清除了页面草稿。");
                Assert(previous == null ? !File.Exists(preparationPath) : previous.SequenceEqual(File.ReadAllBytes(preparationPath)),
                    "关闭确认修改了运行准备文件。");
            }
        }

        /// <summary>无运行任务时仍可新增工位和任务；缺失绑定只保存在草稿中，不能应用。</summary>
        private static void EmptyWorkspaceEditing()
        {
            using (var test = new Workspace())
            {
                const string machineId = "EmptyEquipment";
                test.Configuration.SaveJson(machineId, "HardwareConfig/AxisParameters.json", new { schemaVersion = 1, axes = new object[0] });
                test.Configuration.SaveJson(machineId, "HardwareConfig/IoMapping.json", new { schemaVersion = 1, digitalInputs = new object[0], digitalOutputs = new object[0] });
                var empty = test.Store.Load(machineId, false);
                Assert(empty.Tasks.Count == 0 && empty.Machine.Stations.Count == 0, "空设备读取时被自动填入示例任务或工位。");
                test.Store.SaveDraft(empty);
                var page = new TaskConfigurationView(test.Configuration, machineId, () => null);
                page.OperatorIdentity = TestIdentity.Engineer();
                var host = (ContentControl)page.FindName("ContentHost");
                Assert(host.IsEnabled && ((DataGrid)page.FindName("StationsGrid")).Items.Count == 0, "没有运行任务文件时无法编辑空草稿。");
                typeof(TaskConfigurationView).GetMethod("AddStation_Click", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(page, new object[] { null, new RoutedEventArgs() });
                ((Button)page.FindName("SaveAndCheckButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TaskWorkspaceDocument saved = test.Store.Load(machineId);
                Assert(saved.Machine.Stations.Count == 1 && !saved.Machine.Stations[0].Enabled,
                    "新增草稿工位没有保存，或被默认启用。");
                Assert(saved.Machine.Stations[0].Mode == StationTaskMode.Once
                    && string.IsNullOrEmpty(saved.Machine.Stations[0].RequestVariable)
                    && string.IsNullOrEmpty(saved.Machine.Stations[0].CompletedVariable), "新工位未保持待配置的单次执行草稿。");
                Assert(saved.Machine.Stations[0].CycleIntervalMs == 20, "新工位的默认间隔未与浏览器原型一致。");
                Assert(test.Store.Check(saved).Any(issue => issue.Severity == TaskIssueSeverity.Error), "空任务与未绑定工位被错误判为可运行。");
                Throws(() => { string warning; test.Store.Apply(saved, out warning); });
                // 后续检查请求/完成变量编辑，明确从原型默认的单次执行切换到请求触发。
                var modeField = typeof(TaskConfigurationView).GetField("_mode", BindingFlags.NonPublic | BindingFlags.Instance);
                ((ComboBox)modeField.GetValue(page)).SelectedValue = StationTaskMode.OnRequest;
                var requestField = typeof(TaskConfigurationView).GetField("_request", BindingFlags.NonPublic | BindingFlags.Instance);
                var completeField = typeof(TaskConfigurationView).GetField("_complete", BindingFlags.NonPublic | BindingFlags.Instance);
                var request = (ComboBox)requestField.GetValue(page);
                Assert(request.SelectedItem is ComboBoxItem unconfigured && (string)unconfigured.Content == "未配置"
                    && (string)unconfigured.Tag == "", "请求变量空项没有显示未配置或改变了空引用值。");
                var signals = (StackPanel)typeof(TaskConfigurationView).GetField("_signals", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(page);
                var pair = (Panel)signals.Children[0];
                Assert(((TextBlock)((StackPanel)pair.Children[0]).Children[0]).Text == "请求变量"
                    && ((TextBlock)((StackPanel)pair.Children[1]).Children[0]).Text == "完成变量", "请求触发字段标签未对齐原型。");
                Assert(signals.Children.OfType<TextBlock>().Any(text => text.Text.Contains("当前没有布尔变量")), "空变量配置指引被移除。");
                test.Configuration.SaveJson(machineId, "Parameters/DeviceVariables.json", new
                {
                    schemaVersion = 1,
                    variables = new[]
                    {
                        new { name = "Station.Request", displayName = "工位请求", dataType = "Boolean", initialValue = "false" },
                        new { name = "Station.Completed", displayName = "工位完成", dataType = "Boolean", initialValue = "false" },
                        new { name = "Station.Count", displayName = "完成次数", dataType = "Number", initialValue = "0" }
                    }
                });
                ((Button)page.FindName("SaveAndCheckButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                request = (ComboBox)requestField.GetValue(page);
                var complete = (ComboBox)completeField.GetValue(page);
                Assert(request.Items.Cast<ComboBoxItem>().Any(item => (string)item.Tag == "Station.Request" && (string)item.Content == "工位请求（Station.Request）")
                    && !request.Items.Cast<ComboBoxItem>().Any(item => (string)item.Tag == "Station.Count"),
                    "刷新后布尔变量显示名不正确或允许选择数值变量。");
                request.SelectedValue = "Station.Request"; complete.SelectedValue = "Station.Completed";
                ((Button)page.FindName("SaveAndCheckButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                saved = test.Store.Load(machineId);
                Assert(saved.Machine.Stations[0].RequestVariable == "Station.Request" && saved.Machine.Stations[0].CompletedVariable == "Station.Completed",
                    "请求触发保存了显示文字而非稳定变量名。");
                saved.Machine.Stations[0].RequestVariable = "station.request";
                saved.Machine.Stations[0].CompletedVariable = "Removed.Completed";
                test.Store.SaveDraft(saved); page.LoadWorkspace();
                request = (ComboBox)requestField.GetValue(page); complete = (ComboBox)completeField.GetValue(page);
                Assert((string)request.SelectedValue == "station.request" && (string)complete.SelectedValue == "Removed.Completed",
                    "读取旧草稿时改写了引用大小写或丢弃了失效引用。");
                ((Button)page.FindName("SaveAndCheckButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                saved = test.Store.Load(machineId);
                Assert(saved.Machine.Stations[0].RequestVariable == "station.request" && saved.Machine.Stations[0].CompletedVariable == "Removed.Completed",
                    "保存旧草稿时将原引用替换成其他选项。");
                Assert(((Button)page.FindName("RebaseDraftButton")).Visibility == Visibility.Visible
                    && !((Button)page.FindName("ApplyButton")).IsEnabled, "刷新目录后错误地绕过了来源同步。");
                typeof(TaskConfigurationView).GetMethod("NewTask_Click", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(page, new object[] { null, new RoutedEventArgs() });
                var tasks = (DataGrid)page.FindName("TasksGrid");
                var tabs = (TabControl)page.FindName("MainTabs");
                Assert(ReferenceEquals(host.Content, tabs) && tabs.SelectedIndex == 1 && tasks.SelectedItem is TaskLibraryRow,
                    "新增任务没有留在任务库并选中新增行。");
                var initialStep = ((SequenceNode)((TaskLibraryRow)tasks.SelectedItem).Definition.Root).Children.Single() as DelayNode;
                Assert(initialStep != null && initialStep.Milliseconds == 100 && initialStep.Name == "延时",
                    "新任务初始步骤没有保留原型的延时名称和 100 ms 默认值。");
                ((Button)page.FindName("EditTaskButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var editor = host.Content as TaskEditorView;
                Assert(editor != null && editor.SaveDraft(), "空任务库无法新建并保存任务草稿。");
                Assert(test.Store.Load(machineId).Tasks.Count == 1, "新增任务未保存到当前设备草稿。");
                // 模拟预建后尚未打开详情的停用工位，其未绑定任务仍为 null。
                var reservedDraft = test.Store.Load(machineId);
                reservedDraft.Machine.Stations.Add(new StationTaskConfiguration { StationId = "ReservedStation", Name = "预留工位",
                    TaskId = null, Enabled = false, Mode = StationTaskMode.OnRequest });
                test.Store.SaveDraft(reservedDraft);
                var reservedIssues = test.Store.Check(test.Store.Load(machineId));
                Assert(reservedIssues.Any(issue => issue.Message.Contains("ReservedStation") && issue.Message.Contains("任务未加载"))
                    && reservedIssues.Any(issue => issue.Message.Contains("ReservedStation") && issue.Message.Contains("bool")),
                    "保存后的停用工位缺少任务或握手变量却通过检查。");
                Assert(!reservedIssues.Any(issue => issue.Message.Contains("不能把初始化任务")), "空草稿中不存在初始化任务却报重复绑定。");
                string directory = test.Configuration.GetMachineDirectory(machineId);
                Assert(!File.Exists(Path.Combine(directory, "Parameters/TaskMachine.json"))
                    && (!Directory.Exists(Path.Combine(directory, "Tasks")) || !Directory.EnumerateFiles(Path.Combine(directory, "Tasks")).Any()),
                    "草稿编辑或失败应用生成了运行任务文件。");
            }
        }
    }
}
