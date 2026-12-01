using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Monitoring;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Wpf.Views;

namespace MotionControl.Workbench.Checks
{
    /// <summary>仅核对正式工位行和工作台筛选，不连接控制器或执行任务。</summary>
    internal static class Program
    {
        [STAThread]
        private static int Main()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                StationActionsChecks.Run();
                var session = TaskMonitorExample.Create();
                try
                {
                    var freshView = new TaskMonitorView(session);
                    freshView.Refresh();
                    var emptyRunHeading = (TextBlock)freshView.FindName("StationStepPositionLabel");
                    Require(emptyRunHeading.Text == "当前步骤", "从未运行的工位被误称为保留步骤。");
                    typeof(TaskMonitorView).GetField("_viewedStation", BindingFlags.Instance | BindingFlags.NonPublic)
                        .SetValue(freshView, null);
                    typeof(TaskMonitorView).GetMethod("ShowDetails", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(freshView, new object[] { null });
                    SetMachineState(session.Machine, TaskMachineState.Faulted);
                    SetStation(session.Machine, "load", StationTaskState.WaitingReset,
                        "夹具反馈超时", "夹具反馈超时", TaskNodeState.Failed);
                    SetStation(session.Machine, "transfer", StationTaskState.WaitingRequest,
                        "等待移载许可", "等待传送输入", TaskNodeState.Waiting);
                    SetStation(session.Machine, "inspect", StationTaskState.Completed,
                        "检测已完成", "检测已完成", TaskNodeState.Completed);
                    var snapshot = session.Machine.GetSnapshot();
                    var rows = snapshot.Stations.ToDictionary(station => station.StationId,
                        station => CreateRow(station, snapshot.State));
                    Require(rows["load"].State.Contains("故障") && NeedsAttention(rows["load"]),
                        "真正故障的工位未显示故障和需处理状态。");
                    Require(rows["transfer"].State != "Faulted" && !rows["transfer"].State.Contains("故障")
                        && !NeedsAttention(rows["transfer"])
                        && rows["transfer"].Action.Contains("等待传送输入")
                        && rows["transfer"].Detail.Contains("等待移载许可"),
                        $"整机故障把等待请求的其他工位误标为故障，或丢失其步骤与等待说明：State={rows["transfer"].State}; Attention={NeedsAttention(rows["transfer"])}; Action={rows["transfer"].Action}; Detail={rows["transfer"].Detail}");
                    Require(rows["inspect"].State.Contains("完成") && !NeedsAttention(rows["inspect"]),
                        "整机故障把已完成工位误标为故障。");
                    Require(rows["disabled"].State.Contains("未启用") && !NeedsAttention(rows["disabled"]),
                        "整机故障把未启用工位误标为故障。");
                    SetStation(session.Machine, "transfer", StationTaskState.Executing,
                        "旧运动中", "搬运动作", TaskNodeState.Moving, TaskPauseStatus.Confirmed);
                    var settled = CreateRow(session.Machine.GetSnapshot().Stations.Single(station => station.StationId == "transfer"),
                        TaskMachineState.Faulted);
                    Require(settled.State == "随整机停机" && settled.Detail == "等待整机恢复"
                        && settled.Action.Contains("搬运动作") && !NeedsAttention(settled),
                        "已确认停稳的其他工位仍显示旧运动描述或自身故障。");
                    SetStation(session.Machine, "transfer", StationTaskState.Executing,
                        "停止尚未确认", "搬运动作", TaskNodeState.Moving, TaskPauseStatus.Pending);
                    var unsettled = CreateRow(session.Machine.GetSnapshot().Stations.Single(station => station.StationId == "transfer"),
                        TaskMachineState.Faulted);
                    Require(NeedsAttention(unsettled), "整机故障期间尚未确认停稳的工位未进入需处理筛选。");
                    SetStation(session.Machine, "transfer", StationTaskState.WaitingRequest,
                        "等待移载许可", "等待传送输入", TaskNodeState.Waiting);

                    var view = new TaskMonitorView(session);
                    view.Refresh();
                    var filters = (Panel)view.FindName("StationFilters");
                    var attention = filters.Children.OfType<RadioButton>()
                        .Single(button => button.Content.ToString().StartsWith("需处理", StringComparison.Ordinal));
                    attention.IsChecked = true;
                    view.Refresh();
                    var grid = (DataGrid)view.FindName("StationsGrid");
                    Require(grid.Items.Count == 1 && ((TaskStationRow)grid.Items[0]).Id == "load",
                        "需处理筛选混入没有故障的工位。");
                    CheckRetainedStep(view, session.Machine, TaskMachineState.Faulted,
                        StationTaskState.WaitingReset, "夹具反馈超时", TaskNodeState.Failed);
                    CheckRetainedStep(view, session.Machine, TaskMachineState.Paused,
                        StationTaskState.Executing, "焊接等待许可", TaskNodeState.Waiting);
                    CheckRetainedStep(view, session.Machine, TaskMachineState.Stopped,
                        StationTaskState.Stopped, "搬运停止位置", TaskNodeState.Cancelled);
                    CheckRetainedStep(view, session.Machine, TaskMachineState.Running,
                        StationTaskState.Completed, "检测完成步骤", TaskNodeState.Completed);
                    SetMachineState(session.Machine, TaskMachineState.Running);
                    SetStation(session.Machine, "load", StationTaskState.Executing,
                        "本周期已完成。", "上个周期步骤", TaskNodeState.Completed);
                    Require(view.FocusStationByName("load"), "无法定位周期工位。");
                    view.Refresh();
                    Require(((TextBlock)view.FindName("StationStepPositionLabel")).Text == "当前步骤"
                        && ((TextBlock)view.FindName("ExecutingNodesText")).Text.Contains("本周期已完成"),
                        "循环间隔被错误显示为保留步骤或丢失周期状态。");
                    SetStation(session.Machine, "load", StationTaskState.Executing,
                        "运动中：等待轴到位", "定位", TaskNodeState.Moving, TaskPauseStatus.Confirmed);
                    var pausedRow = CreateRow(session.Machine.GetSnapshot().Stations.Single(s => s.StationId == "load"), TaskMachineState.Paused);
                    Require(pausedRow.Detail.StartsWith("暂停前", StringComparison.Ordinal),
                        "已停稳后旧的运动说明未标明是暂停前记录。");
                    var readyRow = CreateRow(session.Machine.GetSnapshot().Stations.Single(s => s.StationId == "load"), TaskMachineState.Ready);
                    Require(readyRow.Detail.StartsWith("暂停前", StringComparison.Ordinal),
                        "复位后、继续前仍将旧运动说明当成实时反馈。");
                    Console.WriteLine("PASS: 整机故障下各工位独立状态、保留步骤和需处理筛选");
                    return 0;
                }
                finally { session.Machine.CloseAsync().GetAwaiter().GetResult(); }
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
            finally { app.Shutdown(); }
        }

        private static TaskStationRow CreateRow(StationTaskSnapshot station, TaskMachineState machineState)
        {
            var row = new TaskStationRow(station.StationId);
            row.Update(station, machineState, key => key);
            return row;
        }

        private static void CheckRetainedStep(TaskMonitorView view, TaskMachineController machine,
            TaskMachineState machineState, StationTaskState stationState, string stepName, TaskNodeState nodeState)
        {
            SetMachineState(machine, machineState);
            SetStation(machine, "load", stationState, stepName, stepName, nodeState);
            Require(view.FocusStationByName("load"), "无法在正式任务工作台定位保留工位。");
            view.Refresh();
            var retained = (TextBlock)view.FindName("ExecutingNodesText");
            var heading = ((Panel)retained.Parent).Children.OfType<TextBlock>().First();
            Require(heading.Text == "保留步骤" && retained.Text.Contains(stepName)
                && !retained.Text.Contains("留存运行快照"),
                machineState + " 的工位右栏没有展示保留步骤标题和实际步骤名：标题="
                    + heading.Text + "；内容=" + retained.Text);
        }

        private static bool NeedsAttention(TaskStationRow row)
        {
            return (bool)typeof(TaskStationRow).GetProperty("NeedsAttention",
                BindingFlags.Instance | BindingFlags.NonPublic).GetValue(row);
        }

        private static void SetMachineState(TaskMachineController machine, TaskMachineState state)
        {
            typeof(TaskMachineController).GetField("_state", BindingFlags.Instance | BindingFlags.NonPublic)
                .SetValue(machine, state);
        }

        private static void SetStation(TaskMachineController machine, string stationId, StationTaskState state,
            string detail, string stepName, TaskNodeState nodeState,
            TaskPauseStatus pauseStatus = TaskPauseStatus.NotPaused)
        {
            object control = GetStationControl(machine, stationId);
            Type type = control.GetType();
            type.GetMethod("TransitionTo", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(control, new object[] { state, detail });
            var node = (TaskNodeSnapshot)typeof(TaskNodeSnapshot)
                .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
                .Invoke(new object[] { "step-1", null, "task", "step", stepName, nodeState, detail, null });
            var run = (TaskRunSnapshot)typeof(TaskRunSnapshot)
                .GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single()
                .Invoke(new object[] { "run-1", "task", 1,
                    nodeState == TaskNodeState.Failed ? TaskRunState.Failed
                        : nodeState == TaskNodeState.Completed ? TaskRunState.Completed : TaskRunState.Paused,
                    DateTime.UtcNow, 0d, new[] { node }, null, pauseStatus, null });
            type.GetProperty("LastRun", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(control, run);
        }

        private static object GetStationControl(TaskMachineController machine, string stationId)
        {
            var controls = (IEnumerable)typeof(TaskMachineController)
                .GetField("_stations", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(machine);
            return controls.Cast<object>().Single(item =>
                (string)item.GetType().GetProperty("Configuration", BindingFlags.Instance | BindingFlags.NonPublic)
                    .GetValue(item).GetType().GetProperty("StationId").GetValue(
                        item.GetType().GetProperty("Configuration", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(item))
                == stationId);
        }

        private static void Require(bool condition, string failure)
        { if (!condition) throw new InvalidOperationException(failure); }
    }
}
