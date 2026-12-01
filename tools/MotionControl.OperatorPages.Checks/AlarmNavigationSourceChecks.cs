using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Operation;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Wpf.Views;
using MotionControl.TaskEngine.Wpf.Monitoring;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Safety;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.TaskEngine.MachineDevice;
using MotionControl.TaskEngine.Device;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>真实任务超时产生调用证据；同名旧会话和同码多来源不能凭名称定向。</summary>
    internal static class AlarmNavigationSourceChecks
    {
        internal static async Task RunAsync()
        {
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            var alarms = new MachineAlarmService();
            var nextAlarms = new MachineAlarmService();
            var card = new GuardCard { IsConnected = true };
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }), alarms,
                new NavigationSafety(), controlOwner: MachineControlOwner.TaskEngine);
            runtime.OperatorIdentity = TestIdentity.Engineer();
            await runtime.ConnectAsync(CancellationToken.None);
            var nextCard = new GuardCard { IsConnected = true };
            var nextRuntime = new MachineRuntime(new MotionCardGroup(new[] { nextCard }), nextAlarms,
                new NavigationSafety(), controlOwner: MachineControlOwner.TaskEngine);
            nextRuntime.OperatorIdentity = TestIdentity.Engineer();
            await nextRuntime.ConnectAsync(CancellationToken.None);
            // Host 工位提供器只接受真正绑定控制器且已发布的会话；不再注入未发布的内存任务冒充正式来源。
            var session = CreateSession(alarms, catalog => new MachineTaskDevice(catalog, runtime.MotionCards,
                new NavigationIo(), new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value));
            var nextSession = CreateSession(nextAlarms, catalog => new MachineTaskDevice(catalog, nextRuntime.MotionCards,
                new NavigationIo(), new DeviceVariableStore(new DeviceVariableDefinition[0]), nextRuntime, nextRuntime.ConnectionSessionId.Value));
            session.Publish("Machine01");
            nextSession.Publish("Machine01");
            var host = new MainWindow();
            Type type = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Tasks.TaskMonitorLauncher", true);
            object launcher = Activator.CreateInstance(type, fields, null, new object[] {
                new MachineConfigurationStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "alarm-source-check")),
                "Machine01", host, new DeviceActionRegistry(), (Action)(() => { }), null }, null);
            type.GetField("_runtime", fields).SetValue(launcher, runtime);
            type.GetField("_motionCards", fields).SetValue(launcher, runtime.MotionCards);
            type.GetField("_session", fields).SetValue(launcher, session);
            type.GetField("_publishedPreparationVersion", fields).SetValue(launcher, runtime.PreparationConfigurationVersion);
            type.GetField("_monitor", fields).SetValue(launcher, new TaskMonitorView(session));
            var read = type.GetMethod("ReadStationOverview", fields);
            IReadOnlyList<StationOverviewData> Read() => (IReadOnlyList<StationOverviewData>)read.Invoke(launcher, null);
            try
            {
                await session.Machine.ResetAsync(); session.Machine.Start();
                await Until(() => alarms.Alarms.Any() && session.Machine.GetSnapshot().Stations[0].Run?.Nodes.Any(n => n.State == MotionControl.TaskEngine.Execution.TaskNodeState.Failed) == true);
                MachineAlarmRecord alarm = alarms.Alarms.Single();
                var node = session.Machine.GetSnapshot().Stations.Single().Run.Nodes.Single(n => n.NodeId == "wait-clamp");
                Require(alarm.SourceConditionKey == "task-node:" + node.ExecutionId && !alarm.ConditionActive,
                    "真实 WaitInput 超时没有保留本次唯一节点来源。");
                Require(Read().Single().NodeExecutionIds.Contains(node.ExecutionId), "Host 工位提供器没有暴露真实节点调用。");
                var page = new CurrentAlarmsView(); page.SetRuntime(runtime); page.SetTaskStationProvider(Read);
                OperatorNavigationEventArgs navigation = null;
                page.NavigationRequested += (sender, args) => navigation = args;
                var flow = (Button)page.FindName("StationButton"); var input = (Button)page.FindName("IoButton");
                flow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(navigation?.StationName == "press" && navigation.Page == "工位运行", "当前任务的真实超时不能定位报警工位。");
                navigation = null; input.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(navigation?.IoPointName == "ClampClosed", "当前任务的真实超时不能定位原等待输入。");

                // 换成另一个真实发布连接后，点击必须重读，不能沿用页面上一轮同名工位的关联。
                type.GetField("_runtime", fields).SetValue(launcher, nextRuntime);
                type.GetField("_motionCards", fields).SetValue(launcher, nextRuntime.MotionCards);
                type.GetField("_session", fields).SetValue(launcher, nextSession);
                type.GetField("_publishedPreparationVersion", fields).SetValue(launcher, nextRuntime.PreparationConfigurationVersion);
                type.GetField("_monitor", fields).SetValue(launcher, new TaskMonitorView(nextSession));
                navigation = null; flow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(navigation != null && navigation.StationName == null, "同名新会话接收了旧报警工位定位。");
                navigation = null; input.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(navigation != null && navigation.IoPointName == null, "新会话接收了旧报警输入定位。");
                await nextSession.Machine.ResetAsync(); nextSession.Machine.Start();
                await Until(() => nextAlarms.Alarms.Any());
                Require(nextAlarms.Alarms.Single().SourceConditionKey != alarm.SourceConditionKey,
                    "另一运行会话复用了旧节点调用编号。");
                type.GetField("_runtime", fields).SetValue(launcher, runtime);
                type.GetField("_motionCards", fields).SetValue(launcher, runtime.MotionCards);
                type.GetField("_session", fields).SetValue(launcher, session);
                type.GetField("_publishedPreparationVersion", fields).SetValue(launcher, runtime.PreparationConfigurationVersion);
                type.GetField("_monitor", fields).SetValue(launcher, new TaskMonitorView(session));
                string otherCondition = "task-node:" + Guid.NewGuid().ToString("N");
                alarms.ReportConditionGroup(new[] { alarm.Definition }, alarm.SourceName, true, "另一个条件",
                    otherCondition, "ClampClosed");
                Require(alarms.Alarms.Single().SourceConditionKey == null, "同输入的多来源同码聚合仍假定唯一调用。");
                page.RefreshDisplay(true);
                navigation = null; input.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(navigation != null && navigation.IoPointName == null, "歧义来源仍定向输入。");
                navigation = null; flow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(navigation != null && navigation.StationName == null && card.Calls == 0,
                    "歧义来源仍定向工位，或只读导航执行了设备生命周期。");
                alarms.ReportConditionGroup(new[] { alarm.Definition }, alarm.SourceName, false, "其他条件结束", otherCondition, "ClampClosed");
                Require(alarms.Alarms.Single().SourceConditionKey == null,
                    "部分聚合来源恢复后又猜测恢复了唯一调用。");
                runtime.InvalidateConnectionSessionOnLoss();
                navigation = null; input.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(navigation == null, "控制器会话失效后仍允许旧报警导航。");
            }
            finally
            {
                await session.Machine.CloseAsync(); await nextSession.Machine.CloseAsync();
                runtime.InvalidateConnectionSessionOnLoss(); nextRuntime.InvalidateConnectionSessionOnLoss(); host.Close();
            }
            await PublishedStepNavigationAsync();
        }

        /// <summary>真实绑定设备及发布身份贯穿报警页、Host 路由和原监控树；不执行任何导航目标步骤。</summary>
        private static async Task PublishedStepNavigationAsync()
        {
            const BindingFlags fields = BindingFlags.Instance | BindingFlags.NonPublic;
            var alarms = new MachineAlarmService();
            var card = new GuardCard { IsConnected = true };
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }), alarms,
                new NavigationSafety(), controlOwner: MachineControlOwner.TaskEngine);
            runtime.OperatorIdentity = TestIdentity.Engineer();
            await runtime.ConnectAsync(CancellationToken.None);
            var io = new NavigationIo();
            var session = CreateSession(alarms, catalog => new MachineTaskDevice(catalog, runtime.MotionCards, io,
                new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value));
            session.Publish("Machine01");
            var host = new MainWindow();
            Type type = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Tasks.TaskMonitorLauncher", true);
            object launcher = Activator.CreateInstance(type, fields, null, new object[] {
                new MachineConfigurationStore(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "published-alarm-step-check")),
                "Machine01", host, new DeviceActionRegistry(), (Action)(() => { }), null }, null);
            type.GetField("_runtime", fields).SetValue(launcher, runtime);
            type.GetField("_motionCards", fields).SetValue(launcher, runtime.MotionCards);
            type.GetField("_session", fields).SetValue(launcher, session);
            type.GetField("_publishedPreparationVersion", fields).SetValue(launcher, runtime.PreparationConfigurationVersion);
            var monitor = new TaskMonitorView(session);
            var current = type.GetProperty("CurrentPublishedTaskSession", fields);
            monitor.SetSessionValidityProvider(() => ReferenceEquals(current.GetValue(launcher), session));
            type.GetField("_monitor", fields).SetValue(launcher, monitor);
            ((ContentControl)type.GetField("_monitorContent", fields).GetValue(launcher)).Content = monitor;
            host.SetTaskMonitorPage((UserControl)launcher);
            host.SetIoMonitorPage(new UserControl());
            typeof(MainWindow).GetField("_machineRuntime", fields).SetValue(host, runtime);
            var read = type.GetMethod("ReadStationOverview", fields);
            IReadOnlyList<StationOverviewData> Read() => (IReadOnlyList<StationOverviewData>)read.Invoke(launcher, null);
            try
            {
                await session.Machine.ResetAsync(); session.Machine.Start();
                await Until(() => session.Machine.GetSnapshot().State == TaskMachineState.Faulted && session.Machine.IsPauseSettlementConfirmed);
                Require(ReferenceEquals(current.GetValue(launcher), session), "真实绑定任务没有形成当前发布会话。");
                var alarm = alarms.Alarms.Single();
                var node = session.Machine.GetSnapshot().Stations.Single().Run.Nodes.Single(item => item.NodeId == "wait-clamp");
                var location = Read().Single().ExecutedStepLocations.Single(item => item.ExecutionId == node.ExecutionId);
                Require(location.TaskId == "Clamp" && location.NodeId == "wait-clamp"
                    && location.PublishedSessionId == session.PublishedMetadata.SessionId, "Host 提供器没有发布同源步骤身份。");
                var page = (CurrentAlarmsView)typeof(MainWindow).GetField("_currentAlarmsPage", fields).GetValue(host);
                page.SetRuntime(runtime); page.SetTaskStationProvider(Read);
                typeof(MainWindow).GetMethod("NavigateToRelatedPage", fields).Invoke(host, new object[] { "当前报警", "MotionControl" });
                OperatorNavigationEventArgs navigation = null;
                page.NavigationRequested += (sender, request) => navigation = request;
                int reads = io.Reads;
                var beforeNavigation = session.Machine.GetSnapshot();
                var flow = (Button)page.FindName("FlowButton");
                Require((string)flow.Content == "定位报警步骤", "唯一发布来源没有给出精确步骤入口。");
                flow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(navigation?.Page == "流程调试" && navigation.TaskStep?.ExecutionId == node.ExecutionId
                    && navigation.TaskStep.TaskId == "Clamp" && navigation.TaskStep.NodeId == "wait-clamp",
                    "报警页没有携带发布身份及精确任务、节点和调用标识。");
                Require((string)typeof(MainWindow).GetField("_currentPageResourceKey", fields).GetValue(host) == "流程调试",
                    "Host 未进入现有流程调试页面。");
                var selected = (TaskStepRow)typeof(TaskMonitorView).GetField("_selected", fields).GetValue(monitor);
                Require(selected.Snapshot.ExecutionId == node.ExecutionId, "Host 未真正选中报警节点调用。");

                navigation = null; ((Button)page.FindName("StationButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(navigation?.Page == "工位运行" && navigation.StationName == "press" && navigation.TaskStep == null,
                    "普通工位定位被精确导航替代或丢失。");
                navigation = null; ((Button)page.FindName("IoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(navigation?.IoPointName == "ClampClosed", "精确步骤入口影响了关联 IO 导航。");

                object oldSelection = typeof(TaskMonitorView).GetField("_selected", fields).GetValue(monitor);
                string oldPage = (string)typeof(MainWindow).GetField("_currentPageResourceKey", fields).GetValue(host);
                var stale = new TaskStepNavigationRequest(Guid.NewGuid(), "press", "Clamp", "wait-clamp", node.ExecutionId);
                typeof(MainWindow).GetMethod("OperationNavigationRequested", fields).Invoke(host,
                    new object[] { page, new OperatorNavigationEventArgs("流程调试", "press", null, stale) });
                Require(oldPage == (string)typeof(MainWindow).GetField("_currentPageResourceKey", fields).GetValue(host)
                    && ReferenceEquals(oldSelection, typeof(TaskMonitorView).GetField("_selected", fields).GetValue(monitor)),
                    "接收端对旧发布身份进行了跳转或改选。");

                alarms.ReportConditionGroup(new[] { alarm.Definition }, alarm.SourceName, true, "另一同码来源",
                    "task-node:" + Guid.NewGuid().ToString("N"), "ClampClosed");
                page.RefreshDisplay(true); navigation = null; flow.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(navigation != null && navigation.TaskStep == null && navigation.StationName == null,
                    "同码多来源仍然给出精确步骤归属。");
                Require(io.Reads == reads && io.Writes == 0 && card.Calls == 0,
                    "只读导航读取了硬件、写输出或调用控制卡生命周期。");
                var afterNavigation = session.Machine.GetSnapshot();
                Require(afterNavigation.State == beforeNavigation.State
                    && afterNavigation.IsStepDebug == beforeNavigation.IsStepDebug
                    && afterNavigation.Stations.Single().Run.RunId == beforeNavigation.Stations.Single().Run.RunId,
                    "报警定位复位、启动了任务或改变了实际单步运行模式。");
            }
            finally
            {
                await session.Machine.CloseAsync();
                runtime.InvalidateConnectionSessionOnLoss(); host.Close();
            }
        }

        private sealed class NavigationIo : ILogicalIo
        {
            internal int Reads, Writes;
            public Task<bool> ReadInputAsync(string name, CancellationToken token)
            { if (name != "ClampClosed") throw new ArgumentException(name); Reads++; return Task.FromResult(false); }
            public Task<bool> ReadOutputAsync(string name, CancellationToken token) => throw new NotSupportedException();
            public Task WriteOutputAsync(string name, bool value, CancellationToken token)
            { Writes++; throw new NotSupportedException(); }
        }
        private sealed class NavigationSafety : IMachineSafetyStatus
        { public Task<bool> ReadEmergencyStopActiveAsync(CancellationToken token) => Task.FromResult(false); }

        private static TaskMonitorSession CreateSession(MachineAlarmService alarms, Func<TaskResourceCatalog, ITaskDevice> deviceFactory)
        {
            var catalog = new TaskResourceCatalog(new TaskAxisInfo[0], new[] { "ClampClosed" }, new string[0],
                new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0],
                alarmDefinitions: new[] { new TaskAlarmInfo("WAIT_TIMEOUT", "夹具等待超时", MachineAlarmKind.StopMachine) });
            ITaskDevice device = deviceFactory(catalog);
            var definition = new TaskDefinition { TaskId = "Clamp", Name = "等待夹具", Revision = 1,
                Root = new SequenceNode { Id = "root", Name = "等待", TimeoutMs = 2000,
                    Children = new List<TaskNode> { new WaitInputNode { Id = "wait-clamp", Name = "等待夹紧",
                        InputName = "ClampClosed", Expected = true, TimeoutMs = 80, TimeoutAlarmCodes = new List<string> { "WAIT_TIMEOUT" } } } } };
            var machine = new TaskMachineConfiguration { MachineId = "Machine01", Name = "报警来源检查", Revision = 1,
                Stations = new List<StationTaskConfiguration> { new StationTaskConfiguration { StationId = "press", Name = "压合工位", TaskId = "Clamp", Mode = StationTaskMode.Once } } };
            return new TaskMonitorSession(machine, new[] { definition }, device, "当前任务来源检查", false, alarms);
        }
        private static async Task Until(Func<bool> completed)
        {
            var until = DateTime.UtcNow.AddSeconds(3);
            while (!completed()) { if (DateTime.UtcNow > until) throw new TimeoutException("任务超时报警未在预期时间出现。"); await Task.Delay(5); }
        }
        private static void Require(bool value, string message)
        { if (!value) throw new InvalidOperationException(message); }
    }
}
