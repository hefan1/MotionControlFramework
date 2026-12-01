using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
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
    /// <summary>使用窗口实际控件和内存会话验证流程调试点击。</summary>
    internal static partial class Program
    {
        /// <summary>浏览只改变查看步骤，执行当前授权，筛选隐藏及身份失效时不得提交命令。</summary>
        private static void ExerciseStepDebugControls(Application application)
        {
            var device = new InMemoryTaskDevice(new TaskResourceCatalog(new TaskAxisInfo[0], new string[0],
                new[] { "Clamp", "Blow" }, new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]));
            device.WriteOutput("Clamp", false);
            device.WriteOutput("Blow", false);
            var clamp = Definition("ClampTask", new SetOutputNode { Id = "close", Name = "夹紧", OutputName = "Clamp", Value = true },
                new SetOutputNode { Id = "open", Name = "松开", OutputName = "Clamp", Value = false });
            var blow = Definition("BlowTask", new SetOutputNode { Id = "blow", Name = "吹气", OutputName = "Blow", Value = true });
            var config = new TaskMachineConfiguration { MachineId = "DebugCheck", Name = "单步调试检查", Stations = {
                new StationTaskConfiguration { StationId = "clamp", Name = "夹紧工位", TaskId = clamp.TaskId, Mode = StationTaskMode.Once },
                new StationTaskConfiguration { StationId = "blow", Name = "吹气工位", TaskId = blow.TaskId, Mode = StationTaskMode.Once }
            } };
            var session = new TaskMonitorSession(config, new[] { clamp, blow }, device, "单步调试控件检查", false, null);
            var view = new TaskMonitorView(session);
            var window = new Window { Content = view, Width = 1100, Height = 740, Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                int submissions = 0;
                string submittedStation = null, submittedStep = null;
                bool sessionValid = true;
                view.SetSessionValidityProvider(() => sessionValid);
                view.SetStepDebugPage(true, (stationId, stepId) =>
                {
                    submissions++;
                    submittedStation = stationId;
                    submittedStep = stepId;
                    return Task.Run(() => session.Machine.ReleaseDebugStep(stationId, stepId));
                });
                window.Show();
                application.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.NeedsReset, "打开流程调试页改变了会话运行状态。");
                session.Machine.Reset();
                session.Machine.StartStepDebug();
                WaitWithDispatcher(() => session.Machine.GetSnapshot().Stations.All(station => station.PendingDebugStepId != null),
                    5000, "未采集到两个工位的待执行许可。");
                view.Refresh();

                Assert(view.FocusStationByName("clamp"), "未选中指定工位。");
                var tree = (TreeView)view.FindName("StepsTree");
                var previous = (Button)view.FindName("PreviousDebugViewButton");
                var current = (Button)view.FindName("CurrentDebugViewButton");
                var next = (Button)view.FindName("NextDebugViewButton");
                var execute = (Button)view.FindName("ExecuteDebugStepButton");
                var search = (TextBox)view.FindName("StationSearchBox");
                var hint = (TextBlock)view.FindName("StepDebugHint");
                var stationGrid = (DataGrid)view.FindName("StationsGrid");
                Assert(stationGrid.Items.Cast<TaskStationRow>().Any(row => row.Id == "clamp" && row.TaskName == clamp.Name)
                    && stationGrid.Items.Cast<TaskStationRow>().Any(row => row.Id == "blow" && row.TaskName == blow.Name),
                    "调试工位列表未保持各自的已加载任务名称。");
                string firstId = session.Machine.GetSnapshot().Stations.Single(station => station.StationId == "clamp").PendingDebugStepId;
                view.UpdateLayout();
                Assert((tree.SelectedItem as TaskStepRow)?.Node.Id == "close", "自动跟随没有定位实际等待的第一步。");
                ClickButton(next);
                Assert((tree.SelectedItem as TaskStepRow)?.Node.Id == "open" && hint.Text.Contains("夹紧"),
                    "浏览下一步时没有区分查看步骤和实际待执行步骤。");
                ClickButton(current);
                Assert((tree.SelectedItem as TaskStepRow)?.Node.Id == "close" && submissions == 0 && device.ReadOutput("Clamp") == false,
                    "回到当前没有定位实际待执行工步，或错误执行了设备动作。");
                ClickButton(next);
                ClickButton(previous);
                Assert((tree.SelectedItem as TaskStepRow)?.Node.Id == "close" && submissions == 0 && device.ReadOutput("Clamp") == false,
                    "浏览上一步意外授权了设备动作。");
                ClickButton(next);

                search.Text = "吹气工位";
                Assert(stationGrid.SelectedItem == null && hint.Text.Contains("筛除"), "筛选后没有提示原目标不可执行。");
                ClickButton(current);
                Assert((tree.SelectedItem as TaskStepRow)?.Node.Id == "open" && hint.Text.Contains("筛除") && submissions == 0,
                    "筛选隐藏工位后仍定位旧工位，或浏览提交了执行请求。");
                Assert(!execute.IsEnabled, "筛选隐藏目标工位后执行按钮仍可用。");
                execute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, execute));
                Assert(submissions == 0 && device.ReadOutput("Clamp") == false && device.ReadOutput("Blow") == false,
                    "筛选隐藏了选中工位仍提交了执行请求，或自动改为执行其他工位。");
                search.Clear();
                ClickButton(current);
                Assert((tree.SelectedItem as TaskStepRow)?.Node.Id == "close" && submissions == 0 && device.ReadOutput("Clamp") == false,
                    "恢复可见工位后未能只读定位当前步骤，或定位错误执行了设备动作。");
                // 从 Dispatcher 输入队列触发，和实际点击一样捕获 WPF 的同步上下文。仅在 STA 直接 RaiseEvent 不保证 await 回到界面。
                DispatcherOperation click = application.Dispatcher.InvokeAsync(() => ClickButton(execute), DispatcherPriority.Input);
                WaitWithDispatcher(() => click.Task.IsCompleted, 5000, "执行按钮未进入 WPF 消息队列。");
                click.Task.GetAwaiter().GetResult();
                WaitWithDispatcher(() => execute.IsEnabled && session.Machine.GetSnapshot().Stations
                    .Single(station => station.StationId == "clamp").PendingDebugNodeId == "open",
                    5000, "点击执行没有完成实际待执行步并等待下一步。");
                Assert(submissions == 1 && submittedStation == "clamp" && submittedStep == firstId
                    && device.ReadOutput("Clamp") == true && device.ReadOutput("Blow") == false,
                    "执行未提交当前工位的真实许可，或错误执行其他工位。");

                view.Refresh();
                view.UpdateLayout();
                var completedStatus = EnumerateVisualElements(tree).OfType<TextBlock>().Single(item =>
                    item.Name == "StepPositionText" && (item.DataContext as TaskStepRow)?.Node.Id == "close");
                Assert(completedStatus.Text == "已完成", "调试步骤未显示实际已完成状态。");

                sessionValid = false;
                view.Refresh();
                Assert(!execute.IsEnabled, "会话来源失效后执行按钮仍可用。");
                execute.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, execute));
                Assert(submissions == 1 && device.ReadOutput("Clamp") == true && hint.Text.Contains("未确认")
                    && completedStatus.Text == "—",
                    "刷新确认会话失效后仍允许提交调试请求。");
                view.SetStepDebugPage(false, null);
                Assert(!previous.IsVisible && !current.IsVisible && !next.IsVisible
                    && ((Border)view.FindName("StepDebugCard")).Visibility == Visibility.Collapsed,
                    "工位运行视图仍显示调试控件。");
                Console.WriteLine("[通过] 流程调试：浏览、实际许可、筛选和失效会话。");
            }
            finally
            {
                window.Close();
                CloseTestSession(session.Machine, "流程调试窗口会话");
            }
        }
    }
}
