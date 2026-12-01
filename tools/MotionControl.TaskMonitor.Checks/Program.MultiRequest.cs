using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device.InMemory;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Monitoring;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Wpf.Views;

namespace MotionControl.TaskMonitor.Checks
{
    internal static partial class Program
    {
        /// <summary>同工位切换自动任务时，监控列表与步骤树必须显示实际任务。</summary>
        private static void MultiRequestTaskDisplay()
        {
            var catalog = new TaskResourceCatalog(new TaskAxisInfo[0], new string[0], new string[0],
                new Dictionary<string, DeviceVariableType>
                {
                    { "A.Request", DeviceVariableType.Boolean }, { "A.Completed", DeviceVariableType.Boolean },
                    { "B.Request", DeviceVariableType.Boolean }, { "B.Completed", DeviceVariableType.Boolean }
                }, new TaskTeachPoint[0]);
            var device = new InMemoryTaskDevice(catalog);
            foreach (string name in catalog.Variables.Keys) device.SetVariable(name, "false");
            var first = Definition("TaskA", Delay("a-step", 10)); first.Name = "首任务";
            var second = Definition("TaskB", Delay("b-step", 70)); second.Name = "第二任务";
            var station = new StationTaskConfiguration
            {
                StationId = "station", Name = "双任务工位", TaskId = first.TaskId,
                Mode = StationTaskMode.OnRequest, CycleIntervalMs = 1,
                RequestVariable = "A.Request", CompletedVariable = "A.Completed",
                AutomaticTasks = new List<StationAutomaticTaskConfiguration>
                {
                    new StationAutomaticTaskConfiguration { BindingId = "A", Name = "首任务", TaskId = first.TaskId,
                        RequestVariable = "A.Request", CompletedVariable = "A.Completed" },
                    new StationAutomaticTaskConfiguration { BindingId = "B", Name = "第二任务", TaskId = second.TaskId,
                        RequestVariable = "B.Request", CompletedVariable = "B.Completed" }
                }
            };
            var configuration = new TaskMachineConfiguration { MachineId = "MonitorMulti", Name = "双任务监控检查",
                Stations = new List<StationTaskConfiguration> { station } };
            var session = new TaskMonitorSession(configuration, new[] { first, second }, device,
                "内存双任务监控检查", false, null);
            try
            {
                var view = new TaskMonitorView(session);
                view.Measure(new Size(1200, 700)); view.Arrange(new Rect(0, 0, 1200, 700)); view.UpdateLayout();
                session.Machine.Reset(); session.Machine.Start();
                device.SetVariable("A.Request", "true");
                WaitWithDispatcher(() => device.ReadVariables().Any(item => item.Name == "A.Completed"
                    && item.CurrentValue == "True"), 5000, "首任务没有完成。");
                view.Refresh();
                Assert(view.FocusStationByName("station"), "监控页未选中双任务工位。");
                var tree = (TreeView)view.FindName("StepsTree");
                Assert(tree.ItemsSource != null
                    && TaskStepTree.Flatten(tree.ItemsSource.Cast<TaskStepRow>()).Any(stepRow => stepRow.Node.Id == "a-step"),
                    "首任务完成后步骤树没有显示首任务定义。");

                // 首项完成仍保持请求，第二项应独立执行并替换工位的实际任务视图。
                device.SetVariable("B.Request", "true");
                WaitWithDispatcher(() => device.ReadVariables().Any(item => item.Name == "B.Completed"
                    && item.CurrentValue == "True"), 5000, "第二任务没有完成。");
                view.Refresh();
                var grid = (DataGrid)view.FindName("StationsGrid");
                var row = grid.Items.Cast<TaskStationRow>().Single(item => item.Id == "station");
                var steps = TaskStepTree.Flatten(tree.ItemsSource.Cast<TaskStepRow>()).ToArray();
                Assert(row.TaskName == second.Name && steps.Any(item => item.Node.Id == "b-step")
                    && !steps.Any(item => item.Node.Id == "a-step")
                    && ((TextBlock)view.FindName("StepsTitle")).Text.Contains(second.Name),
                    "第二请求完成后，工位任务名或步骤树仍显示首任务。");
            }
            finally { session.Machine.CloseAsync().GetAwaiter().GetResult(); }
        }
    }
}
