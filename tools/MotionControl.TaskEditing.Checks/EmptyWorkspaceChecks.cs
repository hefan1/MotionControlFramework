using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Validation;
using MotionControl.TaskEngine.Wpf.Editing;

namespace MotionControl.TaskEditing.Checks
{
    /// <summary>检查从空设备建立草稿的入口，不建立控制卡或正式任务会话。</summary>
    internal static partial class Program
    {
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
                var host = (ContentControl)page.FindName("ContentHost");
                Assert(host.IsEnabled && ((DataGrid)page.FindName("StationsGrid")).Items.Count == 0, "没有运行任务文件时无法编辑空草稿。");
                typeof(TaskConfigurationView).GetMethod("AddStation_Click", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(page, new object[] { null, new RoutedEventArgs() });
                ((Button)page.FindName("SaveAndCheckButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                TaskWorkspaceDocument saved = test.Store.Load(machineId);
                Assert(saved.Machine.Stations.Count == 1 && !saved.Machine.Stations[0].Enabled,
                    "新增草稿工位没有保存，或被默认启用。");
                Assert(saved.Machine.Stations[0].Mode == StationTaskMode.OnRequest
                    && string.IsNullOrEmpty(saved.Machine.Stations[0].RequestVariable)
                    && string.IsNullOrEmpty(saved.Machine.Stations[0].CompletedVariable), "新工位未保持待配置的请求触发草稿。");
                Assert(test.Store.Check(saved).Any(issue => issue.Severity == TaskIssueSeverity.Error), "空任务与未绑定工位被错误判为可运行。");
                Throws(() => { string warning; test.Store.Apply(saved, out warning); });
                test.Configuration.SaveJson(machineId, "Parameters/DeviceVariables.json", new
                {
                    schemaVersion = 1,
                    variables = new[]
                    {
                        new { name = "Station.Request", dataType = "Boolean", initialValue = "false" },
                        new { name = "Station.Completed", dataType = "Boolean", initialValue = "false" }
                    }
                });
                ((Button)page.FindName("SaveAndCheckButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var request = (ComboBox)typeof(TaskConfigurationView).GetField("_request", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(page);
                Assert(request.Items.Cast<string>().Contains("Station.Request"), "新建变量后保存并检查没有刷新请求变量选项。");
                Assert(((Button)page.FindName("RebaseDraftButton")).Visibility == Visibility.Visible
                    && !((Button)page.FindName("ApplyButton")).IsEnabled, "刷新目录后错误地绕过了来源同步。");
                typeof(TaskConfigurationView).GetMethod("NewTask_Click", BindingFlags.NonPublic | BindingFlags.Instance)
                    .Invoke(page, new object[] { null, new RoutedEventArgs() });
                var tasks = (DataGrid)page.FindName("TasksGrid");
                var tabs = (TabControl)page.FindName("MainTabs");
                Assert(ReferenceEquals(host.Content, tabs) && tabs.SelectedIndex == 1 && tasks.SelectedItem is TaskLibraryRow,
                    "新增任务没有留在任务库并选中新增行。");
                ((Button)page.FindName("EditTaskButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var editor = host.Content as TaskEditorView;
                Assert(editor != null && editor.SaveDraft(), "空任务库无法新建并保存任务草稿。");
                Assert(test.Store.Load(machineId).Tasks.Count == 1, "新增任务未保存到当前设备草稿。");
                string directory = test.Configuration.GetMachineDirectory(machineId);
                Assert(!File.Exists(Path.Combine(directory, "Parameters/TaskMachine.json"))
                    && (!Directory.Exists(Path.Combine(directory, "Tasks")) || !Directory.EnumerateFiles(Path.Combine(directory, "Tasks")).Any()),
                    "草稿编辑或失败应用生成了运行任务文件。");
            }
        }
    }
}
