using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Device.InMemory;
using MotionControl.TaskEngine.Resources;
using MotionControl.TaskEngine.Wpf.Monitoring;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Wpf.Views;

namespace MotionControl.TaskMonitor.Checks
{
    /// <summary>验证监控关联与 WPF 构造；不把这些内部检查当作屏幕验收。</summary>
    internal static partial class Program
    {
        /// <summary>运行独立内存用例，失败时返回非零状态。</summary>
        [STAThread]
        private static int Main(string[] args)
        {
            int failures = 0;
            if (args.Length == 1 && args[0] == "--preview-resources")
            {
                var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Check("外部预览窗口样式与中英文资源", PreviewResources, ref failures);
                application.Shutdown();
                return failures == 0 ? 0 : 1;
            }
            if (args.Length == 1 && args[0] == "--memory-motion-details")
            {
                var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Check("正式轴命令详情与双语引用", AxisCommandDetails, ref failures);
                application.Shutdown();
                return failures == 0 ? 0 : 1;
            }
            if (args.Length == 1 && args[0] == "--station-multi-monitor")
            {
                var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                Check("第二请求任务切换监控步骤树", MultiRequestTaskDisplay, ref failures);
                application.Shutdown();
                return failures == 0 ? 0 : 1;
            }
            var suiteApplication = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                Check("示例任务与未知输入、整机暂停、恢复和关闭", () => ExampleLifecycle().GetAwaiter().GetResult(), ref failures);
                Check("重复子任务调用与未选择分支", () => TreeAssociations().GetAwaiter().GetResult(), ref failures);
                Check("同工位多条并行活动行及暂停覆盖", () => ParallelRows().GetAwaiter().GetResult(), ref failures);
                Check("正式装载缺少设备时禁止内存回退", RequireDeviceForFormalLoad, ref failures);
                Check("WPF 监控页面、关联详情与操作按钮生产流程", ConstructViews, ref failures);
                Check("第二请求任务切换监控步骤树", MultiRequestTaskDisplay, ref failures);
                Console.WriteLine("任务监控内部检查完成：6 组，失败 " + failures + "。不代表实际屏幕验证。");
                return failures == 0 ? 0 : 1;
            }
            finally { suiteApplication.Shutdown(); }
        }

        /// <summary>逐项报告，保留完整原始异常。</summary>
        private static void Check(string name, Action action, ref int failures)
        {
            try { action(); Console.WriteLine("[通过] " + name); }
            catch (Exception error) { failures++; Console.Error.WriteLine("[失败] " + name + "\n" + error); }
        }

        /// <summary>缺少当前设备端口时，正式装载应在读取任务文件前拒绝；不建立假轴或控制器。</summary>
        private static void RequireDeviceForFormalLoad()
        {
            // 此目录仅作构造参数，不会装载配置或连接控制器。
            var store = new MachineConfigurationStore(Path.GetTempPath());
            bool rejected = false;
            try { TaskMonitorSession.LoadMachine(store, "UnavailableDevice", null, null); }
            catch (ArgumentNullException error) { rejected = error.ParamName == "device"; }
            Assert(rejected, "正式任务加载缺少实际设备时没有明确拒绝，可能隐式使用内存执行器。");
        }

        /// <summary>示例由实际引擎运行，暂停时保留步骤，输入恢复后继续生产。</summary>
        private static async Task ExampleLifecycle()
        {
            var session = TaskMonitorExample.Create();
            bool requireBlockedClose = false;
            try
            {
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.NeedsReset, "构造自动启动了任务。");
                session.Machine.Reset(); session.Machine.Start();
                await Until(() => session.Machine.GetSnapshot().Stations.Any(station => station.Run?.Nodes.Any(node => node.NodeId == "clamped" && node.Diagnostics != null) == true));
                MemoryTaskDeviceAccess.Require(session).SetInput("夹紧到位", null);
                await Until(() => session.Machine.GetSnapshot().Stations.Single(station => station.StationId == "inspect").Run.Nodes.Single(node => node.NodeId == "clamped").Diagnostics.Values[0].Satisfied == null);
                session.Machine.Pause();
                var stationSnapshot = session.Machine.GetSnapshot().Stations.Single(station => station.StationId == "inspect");
                CheckPauseProjection(stationSnapshot, session.Library);
                var tree = TaskStepTree.Build("Inspect", session.Library);
                TaskStepTree.Update(tree, stationSnapshot.Run, TaskMachineState.Paused, text => text);
                Assert(TaskStepTree.Flatten(tree).Single(row => row.Node.Id == "clamped").StateText == "Paused", "暂停未覆盖活动节点。");
                TaskStepTree.Update(tree, stationSnapshot.Run, TaskMachineState.Ready, text => text);
                Assert(TaskStepTree.Flatten(tree).Single(row => row.Node.Id == "clamped").StateText == "Ready", "复位后仍把活动步骤显示成暂停。");
                TaskStepTree.Update(tree, stationSnapshot.Run, TaskMachineState.Faulted, text => text);
                Assert(TaskStepTree.Flatten(tree).Single(row => row.Node.Id == "clamped").StateText == "Faulted", "整机故障时没有区分故障暂停状态。");
                MemoryTaskDeviceAccess.Require(session).SetInput("上料机构安全位", true);
                MemoryTaskDeviceAccess.Require(session).SetInput("夹紧到位", true);
                session.Machine.Reset(); session.Machine.Start();
                await Until(() => session.Machine.GetSnapshot().Stations.Single(station => station.StationId == "inspect").CompletedCycles > 0, 25000);
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.Running, "示例恢复后出现故障。");
                await Until(() => MemoryTaskDeviceAccess.Require(session).ReadResources().Any(item => item.State == TaskResourceState.Held));
                requireBlockedClose = true;
            }
            finally { await CloseExampleSessionAsync(session, requireBlockedClose); }
            Assert(session.Machine.GetSnapshot().State == TaskMachineState.Closed, "会话没有收尾。");
        }

        /// <summary>暂停状态只能在停止已确认后显示为已暂停，失败时保留原始原因。</summary>
        private static void CheckPauseProjection(StationTaskSnapshot original, IReadOnlyDictionary<string, TaskDefinition> library)
        {
            foreach (var status in new[] { TaskPauseStatus.NotPaused, TaskPauseStatus.Pending, TaskPauseStatus.Failed, TaskPauseStatus.Confirmed })
            {
              foreach (var runState in new[] { TaskRunState.Paused, TaskRunState.Cancelling })
              {
               foreach (var stationState in status == TaskPauseStatus.Pending || status == TaskPauseStatus.Failed
                   ? new[] { StationTaskState.Executing, StationTaskState.WaitingReset, StationTaskState.Stopped }
                   : new[] { StationTaskState.Executing })
               {
                var run = (TaskRunSnapshot)Activator.CreateInstance(typeof(TaskRunSnapshot), BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new object[] { "run", original.TaskId, 1, runState, DateTime.UtcNow, 0d,
                        original.Run.Nodes, null, status, status == TaskPauseStatus.Failed ? "控制器断开" : null }, null);
                var station = (StationTaskSnapshot)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(StationTaskSnapshot));
                foreach (var entry in new[] { new KeyValuePair<string, object>("StationId", original.StationId), new KeyValuePair<string, object>("Name", original.Name),
                    new KeyValuePair<string, object>("TaskId", original.TaskId), new KeyValuePair<string, object>("State", stationState),
                    new KeyValuePair<string, object>("Mode", original.Mode), new KeyValuePair<string, object>("Run", run) })
                    typeof(StationTaskSnapshot).GetField("<" + entry.Key + ">k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(station, entry.Value);
                var projection = TaskStationOperationProjection.Read(station);
                var row = new TaskStationRow(station.StationId); row.Update(station, TaskMachineState.Paused, text => text);
                var tree = TaskStepTree.Build(station.TaskId, library);
                TaskStepTree.Update(tree, run, TaskMachineState.Paused, text => text);
                string step = TaskStepTree.Flatten(tree).Single(item => item.Node.Id == "clamped").StateText;
                if (status == TaskPauseStatus.Confirmed && runState == TaskRunState.Paused)
                    Assert(projection.State == StationOperationState.Paused && row.State == "Paused" && step == "Paused", "已确认暂停没有显示暂停。");
                else
                {
                    string expected = status == TaskPauseStatus.Failed ? "暂停失败" : status == TaskPauseStatus.Pending || runState == TaskRunState.Paused ? "暂停中" : "停止中";
                    Assert(projection.State != StationOperationState.Paused && projection.Description.Contains(expected)
                        && row.State.Contains(expected) && step.Contains(expected), "停止未确认却显示已暂停或缺少原因。");
                    if (status == TaskPauseStatus.Failed) Assert(row.Detail.Contains("控制器断开"), "未显示停止失败原因。");
                }
               }
              }
            }
        }

        /// <summary>关闭示例时保留隔离，核实内存设备的停止及报警状态后才显式恢复。</summary>
        private static async Task CloseExampleSessionAsync(TaskMonitorSession session, bool requireBlockedClose)
        {
            InvalidOperationException closeFailure = null;
            try { await session.Machine.CloseAsync(); }
            catch (InvalidOperationException error) { closeFailure = error; }
            if (closeFailure == null)
            {
                Assert(!requireBlockedClose, "资源被占用时关闭未保留待确认状态。");
                return;
            }
            var blocked = MemoryTaskDeviceAccess.Require(session).ReadResources().Where(item => item.State == TaskResourceState.Blocked).ToArray();
            if (blocked.Length == 0) throw closeFailure;
            Assert(session.Machine.GetSnapshot().State != TaskMachineState.Closed, "资源待确认时错误关闭了整机会话。");
            ConfirmMemoryResources(session, blocked);
            await session.Machine.CloseAsync();
        }

        /// <summary>模拟人员清理内存场景；无退出位置配置时只验证示例实际定义的条件，不推断现场安全。</summary>
        private static void ConfirmMemoryResources(TaskMonitorSession session, TaskResourceSnapshot[] blocked)
        {
            foreach (string output in MemoryTaskDeviceAccess.Require(session).Catalog.Outputs)
            {
                MemoryTaskDeviceAccess.Require(session).WriteOutput(output, false);
                Assert(MemoryTaskDeviceAccess.Require(session).ReadOutput(output) == false, "内存输出未复位：" + output);
            }
            var axes = blocked.SelectMany(item => item.Resources)
                .Where(name => name.StartsWith("Axis:", StringComparison.OrdinalIgnoreCase))
                .Select(name => name.Substring(5)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            Assert(axes.Length > 0, "示例资源没有用于确认的轴。");
            foreach (string axisName in axes)
            {
                var axis = MemoryTaskDeviceAccess.Require(session).ReadAxis(axisName);
                Assert(!axis.IsBusy && axis.Enabled && axis.Homed && string.IsNullOrEmpty(axis.Alarm),
                    "内存轴未停止、未就绪或有报警：" + axisName);
            }
            // 验证确认入口会拒绝仍有轴报警的区域，然后才模拟修复该报警。
            var first = blocked.First(item => item.Resources.Any(name => name.StartsWith("Axis:", StringComparison.OrdinalIgnoreCase)));
            string firstAxis = first.Resources.First(name => name.StartsWith("Axis:", StringComparison.OrdinalIgnoreCase)).Substring(5);
            MemoryTaskDeviceAccess.Require(session).SetAxisAlarm(firstAxis, "测试报警");
            string reason;
            Assert(!MemoryTaskDeviceAccess.Require(session).TryRecoverResources(first.RequestId, "已核实内存场景", out reason), "存在轴报警时错误解除资源隔离。");
            MemoryTaskDeviceAccess.Require(session).SetAxisAlarm(firstAxis, null);
            foreach (var resource in blocked)
                Assert(MemoryTaskDeviceAccess.Require(session).TryRecoverResources(resource.RequestId, "内存检查：已复位输出并核对轴停止", out reason),
                    "确认内存资源失败：" + reason);
        }

        /// <summary>两次同名子任务必须匹配不同父调用；条件不选中的子树标记未选择。</summary>
        private static async Task TreeAssociations()
        {
            var child = Definition("Child", Delay("childDelay", 5));
            var branch = new ConditionBranchNode { Id = "branch", Name = "条件判断", Condition = new TaskCondition {
                Kind = TaskConditionKind.Compare, Comparison = TaskComparison.Equal, Left = Boolean("false"), Right = Boolean("true") },
                WhenTrue = Sequence("yes", Delay("yesDelay", 5)), WhenFalse = Sequence("no", Delay("noDelay", 5)) };
            var parent = Definition("Parent", new CallTaskNode { Id = "first", Name = "第一次", TaskId = "Child" },
                new CallTaskNode { Id = "second", Name = "第二次", TaskId = "Child" }, branch);
            var library = new Dictionary<string, TaskDefinition> { { "Parent", parent }, { "Child", child } };
            var run = new TaskExecutionEngine().Start(parent, Device(), new[] { child });
            try
            {
                var snapshot = await run.Completion;
                Assert(snapshot.Error == null, snapshot.Error?.ToString());
                var tree = TaskStepTree.Build("Parent", library);
                TaskStepTree.Update(tree, snapshot, TaskMachineState.Running, text => text);
                var children = TaskStepTree.Flatten(tree).Where(row => row.Node.Id == "childDelay").ToArray();
                Assert(children.Length == 2 && children.All(row => row.StateText == "已完成")
                    && children[0].Snapshot.ExecutionId != children[1].Snapshot.ExecutionId, "重复调用串行错配。");
                Assert(TaskStepTree.Flatten(tree).Single(row => row.Node.Id == "yesDelay").NotSelected, "未选择分支被显示为未执行或故障。");
                TaskStepTree.Update(tree, null, TaskMachineState.Running, text => text);
                Assert(TaskStepTree.Flatten(tree).All(row => row.Snapshot == null && !row.NotSelected), "新轮仍残留旧调用状态。");
            }
            finally { run.Cancel(); await run.Completion; }
        }

        /// <summary>并行组两个活动末端都显示，暂停不会把步骤显示成仍在运动。</summary>
        private static async Task ParallelRows()
        {
            var task = Definition("Parallel", new ParallelGroupNode { Id = "both", Name = "并行", Branches = new List<TaskNode> {
                Sequence("a", Delay("waitA", 20000)), Sequence("b", Delay("waitB", 20000)) } });
            var run = new TaskExecutionEngine().Start(task, Device());
            try
            {
                await Until(() => run.GetSnapshot().Nodes.Count(node => node.NodeId.StartsWith("wait") && node.State == TaskNodeState.Waiting) == 2);
                run.Pause();
                var paused = run.GetSnapshot();
                Assert(paused.State == TaskRunState.Paused
                    && paused.Nodes.Count(node => node.NodeId.StartsWith("wait") && node.State == TaskNodeState.Waiting) == 2,
                    "源任务暂停前已失去并行活动分支，不能用于检查页面投影。");
                var tree = TaskStepTree.Build(task.TaskId, new Dictionary<string, TaskDefinition> { { task.TaskId, task } });
                TaskStepTree.Update(tree, paused, TaskMachineState.Paused, text => text);
                Assert(TaskStepTree.Flatten(tree).Count(row => row.Node.Id.StartsWith("wait") && row.StateText == "Paused") == 2, "并行进度被折成一个当前步。");
            }
            finally { run.Cancel(); await run.Completion; }
        }

        /// <summary>离屏验证语言资源、工位切换跟随、循环待执行提示和监控页面布局。</summary>
        private static void ConstructViews()
        {
            // 本组会开关多个隔离窗口，Application 由整套入口持有到最后一组结束。
            var application = Application.Current;
            PreviewResources();
            AxisCommandDetails();
            var session = TaskMonitorExample.Create();
            TaskMonitorSession pendingSession = null;
            Window pendingWindow = null;
            try
            {
                var view = new TaskMonitorView(session);
                TaskReferenceEventArgs requestedReference = null;
                view.ReferenceRequested += (sender, args) => requestedReference = args;
                view.Refresh(); view.SetLanguage("en-US");
                Assert(view.T("步骤详情") == "Step details", "英文资源未加载。");
                // 当前运行页显示工位、状态、步骤和等待原因，核对双语表头及工位稳定标识。
                var stationGrid = view.FindName("StationsGrid") as DataGrid;
                Assert(stationGrid != null && stationGrid.HeadersVisibility == DataGridHeadersVisibility.Column
                    && stationGrid.Columns.Select(column => column.Header as string)
                        .SequenceEqual(new[] { "Station", "State", "Step", "Wait / reason" })
                    && stationGrid.Items.OfType<TaskStationRow>().Any(row => row.Id == "inspect"),
                    "工位清单缺少状态和步骤列，或丢失了真实工位数据。");
                view.SetLanguage("zh-CN");
                Assert(view.T("步骤详情") == "步骤详情"
                    && stationGrid.Items.OfType<TaskStationRow>().Any(row => row.Id == "inspect"),
                    "切换中文后资源或原工位身份丢失。");
                Assert(view.FocusStationByName("inspect")
                    && ((TaskStationRow)((DataGrid)view.FindName("StationsGrid")).SelectedItem).Id == "inspect",
                    "来自报警的稳定工位标识没有直接定位工位。");
                Assert(!view.FocusStationByName("不存在的工位")
                    && ((TaskStationRow)((DataGrid)view.FindName("StationsGrid")).SelectedItem).Id == "inspect"
                    && session.Machine.GetSnapshot().State == TaskMachineState.NeedsReset,
                    "未知工位改变了选择，或定位启动了设备。");

                const string sharedSignalName = "ClampSignal";
                var ambiguousCatalog = new TaskResourceCatalog(
                    new[] { new TaskAxisInfo(sharedSignalName, "ControllerA", "mm", 0, 100) },
                    new[] { sharedSignalName }, new[] { sharedSignalName },
                    new Dictionary<string, DeviceVariableType> { { sharedSignalName, DeviceVariableType.Boolean } },
                    new TaskTeachPoint[0]);
                var diReference = new TaskCatalogReferenceWindow(ambiguousCatalog, "IO映射", sharedSignalName, "DI", view.T);
                var diFields = ((DataGrid)diReference.Content).ItemsSource.Cast<TaskDetailField>().ToArray();
                Assert(diReference.Title.Contains("DI")
                    && diFields.Count(field => field.Name == view.T("方向") && field.Value == "DI") == 1
                    && !diFields.Any(field => field.Name == view.T("方向") && field.Value == "DO")
                    && !diFields.Any(field => field.Name == view.T("单位") || field.Name == view.T("类型")),
                    "DI 关联把同名 DO、轴或变量显示成当前对象。");
                var doReference = new TaskCatalogReferenceWindow(ambiguousCatalog, "IO映射", sharedSignalName, "DO", view.T);
                var doFields = ((DataGrid)doReference.Content).ItemsSource.Cast<TaskDetailField>().ToArray();
                Assert(doReference.Title.Contains("DO")
                    && doFields.Count(field => field.Name == view.T("方向") && field.Value == "DO") == 1
                    && !doFields.Any(field => field.Name == view.T("方向") && field.Value == "DI"),
                    "DO 关联把同名 DI 显示成当前对象。");
                var axisReference = new TaskCatalogReferenceWindow(ambiguousCatalog, "轴映射配置", sharedSignalName, null, view.T);
                var axisFields = ((DataGrid)axisReference.Content).ItemsSource.Cast<TaskDetailField>().ToArray();
                Assert(axisFields.Any(field => field.Name == view.T("单位"))
                    && !axisFields.Any(field => field.Name == view.T("方向") || field.Name == view.T("类型")),
                    "轴映射关联混入同名 IO 或变量字段。");
                var variableReference = new TaskCatalogReferenceWindow(ambiguousCatalog, "设备变量", sharedSignalName, null, view.T);
                var variableFields = ((DataGrid)variableReference.Content).ItemsSource.Cast<TaskDetailField>().ToArray();
                Assert(variableFields.Any(field => field.Name == view.T("类型"))
                    && !variableFields.Any(field => field.Name == view.T("方向") || field.Name == view.T("单位")),
                    "变量关联混入同名 IO 或轴字段。");

                view.Measure(new Size(1360, 720)); view.Arrange(new Rect(0, 0, 1360, 720)); view.UpdateLayout();
                var stationsGrid = view.FindName("StationsGrid") as System.Windows.Controls.DataGrid;
                var followBox = view.FindName("FollowBox") as System.Windows.Controls.CheckBox;
                var stepsTree = view.FindName("StepsTree") as TreeView;
                var causeButton = view.FindName("LocateCurrentCauseButton") as Button;
                var window = new Window { Content = view, Width = 1360, Height = 720, Opacity = 0, ShowInTaskbar = false };
                window.Show();
                application.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                Assert(stationsGrid != null && stationsGrid.Items.Count > 1 && followBox != null && stepsTree != null && causeButton != null,
                    "工位列表、步骤树、跟随选项或原因定位按钮未加载。");
                Assert(!causeButton.IsEnabled, "没有运行步骤或停机故障时仍允许点击原因定位。");
                ExerciseMultipleStationFaultSelection(view, session, stationsGrid, causeButton);
                ExerciseFiveStationLayout(application);
                ExerciseStepDebugControls(application);
                Console.WriteLine("[阶段] 验证多工位超时报警定位。");
                ExerciseTimeoutAlarmLocation(application);
                Console.WriteLine("[阶段] 验证等待诊断的中英文说明。");
                ExerciseOperatorWaitDescriptions(application);
                ExerciseOperatorControls(application);
                ExerciseFaultRecoveryFromOperatorInput(application);
                ExerciseIoMappingFocus(application);
                ((Expander)view.FindName("TaskFlowExpander")).IsExpanded = true;
                var stepListCard = (Border)view.FindName("TaskStepsCard");
                var stepDetailCard = (Border)view.FindName("TaskStepDetailsCard");
                var stepDetails = (Expander)view.FindName("TaskStepDetailsExpander");
                view.UpdateLayout();
                Assert(ReferenceEquals(stepListCard.Parent, stepDetails.Parent)
                    && Grid.GetColumn(stepListCard) == Grid.GetColumn(stepDetails)
                    && Grid.GetRow(stepDetails) > Grid.GetRow(stepListCard)
                    && stepDetails.IsExpanded && stepDetailCard.ActualHeight > 0,
                    "查看步骤时，详情没有显示在步骤列表下方。");
                followBox.IsChecked = false;
                stationsGrid.SelectedIndex = 2;
                view.UpdateLayout();
                application.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                Assert(followBox.IsChecked == true, "切换工位后没有恢复当前步骤跟随。");

                var firstStep = stepsTree.Items[0] as MotionControl.TaskEngine.Wpf.Monitoring.TaskStepRow;
                Assert(firstStep != null, "切换工位后没有生成步骤。");
                firstStep.IsSelected = false;
                view.UpdateLayout();
                firstStep.IsSelected = true;
                view.UpdateLayout();
                Assert(followBox.IsChecked == true, "界面绑定导致的步骤选择错误关闭了跟随。");

                var secondStep = stepsTree.Items.Count > 1
                    ? stepsTree.Items[1] as MotionControl.TaskEngine.Wpf.Monitoring.TaskStepRow : null;
                var firstContainer = stepsTree.ItemContainerGenerator.ContainerFromItem(firstStep) as TreeViewItem;
                Assert(secondStep != null && firstContainer != null, "没有生成可验证的步骤行。");
                var firstStepText = EnumerateVisualElements(firstContainer).OfType<TextBlock>().ToArray();
                Assert(firstStepText.Any(text => text.Name == "StepKindText" && !string.IsNullOrWhiteSpace(text.Text))
                    && firstStepText.Any(text => text.Name == "StepPositionText")
                    && firstStepText.Any(text => text.Name == "StepViewedText" && text.Text == view.T("查看中")),
                    "步骤行未显示类型、执行位置和当前查看状态。");
                var mouseInput = new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                { RoutedEvent = UIElement.PreviewMouseDownEvent };
                firstContainer.RaiseEvent(mouseInput);
                secondStep.IsSelected = true;
                view.UpdateLayout();
                Assert(followBox.IsChecked == false, "现场人员选择其他步骤后没有暂停自动跟随。");
                session.Machine.Reset();
                session.Machine.Start();
                Until(() => session.Machine.GetSnapshot().Stations.Any(station => station.Run?.Nodes.Any(node => node.State == TaskNodeState.Waiting) == true))
                    .GetAwaiter().GetResult();
                view.Refresh();
                Assert(causeButton.IsEnabled, "存在等待步骤时原因定位按钮仍被禁用。");
                causeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, causeButton));
                view.UpdateLayout();
                var selectedStation = stationsGrid.SelectedItem as TaskStationRow;
                Assert(selectedStation?.Snapshot?.Run?.Nodes.Any(node => node.State == TaskNodeState.Waiting) == true,
                    "原因定位没有选中含等待步骤的工位。");
                Assert(stepsTree.SelectedItem is MotionControl.TaskEngine.Wpf.Monitoring.TaskStepRow selectedStep
                    && selectedStep.Snapshot?.State == TaskNodeState.Waiting, "原因定位没有选中具体等待步骤。");

                var inspectStation = stationsGrid.Items.OfType<TaskStationRow>().Single(row => row.Id == "inspect");
                stationsGrid.SelectedItem = inspectStation;
                view.UpdateLayout();
                view.Refresh();
                var clampStep = MotionControl.TaskEngine.Wpf.Monitoring.TaskStepTree
                    .Flatten(stepsTree.Items.OfType<MotionControl.TaskEngine.Wpf.Monitoring.TaskStepRow>())
                    .Single(row => row.Node.Id == "clamped");
                Assert(clampStep.Snapshot?.State == TaskNodeState.Waiting, "夹紧 DI 步骤没有保持为等待态供操作员诊断。");
                clampStep.IsSelected = true;
                view.UpdateLayout();
                var referencesPanel = view.FindName("ReferencesPanel") as WrapPanel;
                var clampInputReference = referencesPanel?.Children.OfType<Button>()
                    .SingleOrDefault(button => (button.Content as string)?.Contains("IO映射 · 夹紧到位") == true);
                Assert(clampInputReference != null && ((string)clampInputReference.Content).EndsWith("(DI)"),
                    "夹紧到位步骤没有显示明确的 DI 关联入口。");
                var stateBeforeReference = session.Machine.GetSnapshot().State;
                clampInputReference.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, clampInputReference));
                Assert(requestedReference?.Page == "IO映射" && requestedReference.Name == "夹紧到位"
                    && requestedReference.Direction == "DI"
                    && session.Machine.GetSnapshot().State == stateBeforeReference,
                    "点击夹紧关联没有定位到 DI，或意外改变了整机状态。");
                Console.WriteLine("[通过] 故障详情：夹紧到位入口指向 DI，点击不触发设备动作");

                var pendingTask = Definition("CyclePending", Delay("first", 250), Delay("next", 250));
                var pendingConfiguration = new TaskMachineConfiguration
                {
                    MachineId = "CyclePendingCheck",
                    Name = "循环待执行提示检查",
                    Stations = new List<StationTaskConfiguration> { new StationTaskConfiguration
                    {
                        StationId = "cycle", Name = "循环工位", TaskId = pendingTask.TaskId,
                        Enabled = true, Mode = StationTaskMode.Cyclic, CycleIntervalMs = 1
                    } }
                };
                pendingSession = new TaskMonitorSession(pendingConfiguration, new[] { pendingTask }, Device(), "内部检查配置", false, null);
                var pendingView = new TaskMonitorView(pendingSession);
                ((Expander)pendingView.FindName("TaskFlowExpander")).IsExpanded = true;
                pendingWindow = new Window { Content = pendingView, Width = 1360, Height = 720, Opacity = 0, ShowInTaskbar = false };
                pendingWindow.Show();
                application.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                pendingSession.Machine.Reset();
                pendingSession.Machine.Start();
                Until(() =>
                {
                    var cycle = pendingSession.Machine.GetSnapshot().Stations.Single();
                    return cycle.CompletedCycles > 0 && cycle.State == StationTaskState.Executing
                        && cycle.Run?.Nodes.Any(node => node.NodeId == "first" && node.State == TaskNodeState.Waiting) == true
                        && !cycle.Run.Nodes.Any(node => node.NodeId == "next");
                }).GetAwaiter().GetResult();
                pendingView.Refresh();
                var pendingStations = pendingView.FindName("StationsGrid") as System.Windows.Controls.DataGrid;
                var pendingFollow = pendingView.FindName("FollowBox") as System.Windows.Controls.CheckBox;
                var pendingTree = pendingView.FindName("StepsTree") as TreeView;
                var pendingDetail = pendingView.FindName("DetailSummary") as System.Windows.Controls.TextBlock;
                pendingStations.SelectedIndex = 0;
                pendingView.UpdateLayout();
                pendingFollow.IsChecked = false;
                var notEnteredThisCycle = pendingTree.Items[1] as MotionControl.TaskEngine.Wpf.Monitoring.TaskStepRow;
                Assert(notEnteredThisCycle != null && notEnteredThisCycle.Snapshot == null && !notEnteredThisCycle.NotSelected,
                    "循环下一步没有保持为当前周期的待执行步骤。");
                notEnteredThisCycle.IsSelected = true;
                pendingView.UpdateLayout();
                pendingView.Refresh();
                Assert(notEnteredThisCycle.Detail == "本周期尚未进入此步骤"
                    && pendingDetail.Text == "本周期尚未进入此步骤", "监控页没有说明选中步骤尚未进入当前周期。");
                window.Close();
                Assert(view.ActualWidth > 0 && view.T("步骤详情") == "步骤详情", "页面资源或布局构造失败。");
            }
            finally
            {
                pendingWindow?.Close();
                if (pendingSession != null) CloseTestSession(pendingSession.Machine, "循环工位监控会话");
                CloseExampleSessionAsync(session, false).GetAwaiter().GetResult();
            }
        }

        /// <summary>不显示窗口，核对迁出后仍能加载正式页面程序集的样式与双语资源。</summary>
        private static void PreviewResources()
        {
            var session = TaskMonitorExample.Create();
            TaskSimulationWindow window = null;
            try
            {
                window = new TaskSimulationWindow(session);
                Assert(typeof(TaskSimulationWindow).Assembly != typeof(TaskMonitorView).Assembly, "预览窗口仍位于正式页面程序集。");
                Assert((string)window.FindResource("任务监控.启动") == "启动", "预览窗口未加载中文资源。");
                typeof(TaskSimulationWindow).GetMethod("Language_Click", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(window, new object[] { window, new RoutedEventArgs() });
                Assert((string)window.FindResource("任务监控.启动") == "Start", "预览窗口未加载英文资源。");
            }
            finally
            {
                session.Machine.CloseAsync().GetAwaiter().GetResult();
                if (window != null)
                {
                    ((DispatcherTimer)typeof(TaskSimulationWindow).GetField("_timer", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(window)).Stop();
                    typeof(TaskSimulationWindow).GetField("_closed", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(window, true);
                    window.Close();
                }
            }
        }

        /// <summary>正式监控页按逻辑轴显示回零、确认停止与原配置入口，不依赖已迁出的内存提示补丁。</summary>
        private static void AxisCommandDetails()
        {
            var session = TaskMonitorExample.Create(false);
            try
            {
                Assert(ReferenceEquals(MemoryTaskDeviceAccess.Require(session), session.TaskDevice), "验证入口没有取得会话原有的设备。");
                var view = new TaskMonitorView(session);
                var method = typeof(TaskMonitorView).GetMethod("AddMotionDetails", BindingFlags.Instance | BindingFlags.NonPublic);
                foreach (string language in new[] { "zh-CN", "en-US" })
                {
                    view.SetLanguage(language);
                    foreach (var command in new[] { TaskAxisCommand.Home, TaskAxisCommand.Stop })
                    {
                        var fields = new List<TaskDetailField>();
                        var parameters = new List<TaskDetailField>();
                        var references = new List<TaskReferenceEventArgs>();
                        method.Invoke(view, new object[] { new AxisCommandNode { AxisName = "搬运X", Command = command }, fields,
                            parameters, references });
                        string expected = language == "zh-CN" ? (command == TaskAxisCommand.Home ? "回零" : "确认停止")
                            : command == TaskAxisCommand.Home ? "Home" : "Confirm stopped";
                        Assert(parameters.Any(field => field.Value == "搬运X") && parameters.Any(field => field.Value == expected),
                            "轴命令详情缺少逻辑轴或双语动作：" + language + " / " + command);
                        Assert(references.Count == 2 && references.All(item => item.Name == "搬运X")
                            && references.Any(item => item.Page == "轴映射配置") && references.Any(item => item.Page == "轴手动"),
                            "轴命令没有复用原轴映射与轴手动入口。");
                    }
                }
            }
            finally { session.Machine.CloseAsync().GetAwaiter().GetResult(); }
        }

        /// <summary>在透明的离屏窗口中走操作员按钮和自动工艺信号，验证真实三工位循环可暂停并续跑。</summary>
        private static void ExerciseOperatorControls(Application application)
        {
            var session = TaskMonitorExample.Create();
            TaskSimulationWindow window = null;
            bool requireBlockedClose = false;
            try
            {
                window = new TaskSimulationWindow(session)
                {
                    Opacity = 0,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -2000,
                    Top = -2000
                };
                window.Show();
                application.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);

                var reset = (Button)window.FindName("ResetButton");
                var start = (Button)window.FindName("StartButton");
                var pause = (Button)window.FindName("PauseButton");
                var automaticSignals = (CheckBox)window.FindName("AutomaticProductionSignalsCheckBox");
                Assert(reset != null && start != null && pause != null && automaticSignals?.IsChecked == true,
                    "操作页的复位、启动、暂停按钮或自动工艺信号未就绪。");
                Assert(!ReadPresentedText(window).Contains("仿真"), "操作页可见文字或操作提示出现了禁止显示的词语。");

                ClickButton(reset);
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.Ready && start.IsEnabled,
                    "复位按钮没有将整机带入就绪状态。");
                ClickButton(start);
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.Running && pause.IsEnabled,
                    "启动按钮没有启动整机循环。");

                WaitWithDispatcher(() => ProductionCycleCounts(session).All(count => count >= 2), 45000,
                    "自动工艺信号未能带动上料、搬运、检测三个工位连续完成两个生产周期。");
                ClickButton(pause);
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.Paused && reset.IsEnabled && !start.IsEnabled,
                    "暂停按钮没有锁存整机状态或刷新复位权限。");
                long[] pausedCounts = ProductionCycleCounts(session);
                PumpFor(TimeSpan.FromMilliseconds(700));
                Assert(ProductionCycleCounts(session).SequenceEqual(pausedCounts), "整机暂停后仍有工位完成新的生产周期。");

                ClickButton(reset);
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.Ready && start.IsEnabled,
                    "暂停后整机复位没有恢复启动权限。");
                ClickButton(start);
                WaitWithDispatcher(() => ProductionCycleCounts(session).Zip(pausedCounts,
                    (current, prior) => current - prior >= 2).All(value => value),
                    45000, "暂停后复位并启动，三个工位没有各自连续完成两个追加生产周期。");
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.Running,
                    "续跑期间整机没有保持运行状态。");
                Console.WriteLine("[通过] 操作界面：复位、启动、三工位连续循环、暂停、复位续跑");

                var inputButtons = ((WrapPanel)window.FindName("InputsPanel")).Children.OfType<Button>();
                var physicalStart = inputButtons.Single(button => (string)button.Tag == "启动按钮");
                var physicalPause = inputButtons.Single(button => (string)button.Tag == "停止按钮");
                var physicalReset = inputButtons.Single(button => (string)button.Tag == "复位按钮");
                long[] beforePhysicalButtons = ProductionCycleCounts(session);
                ClickButton(physicalPause);
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.Paused
                    && MemoryTaskDeviceAccess.Require(session).ReadInput("停止按钮") == false,
                    "停止 DI 没有暂停整机或信号未自动释放。");
                ClickButton(physicalReset);
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.Ready
                    && MemoryTaskDeviceAccess.Require(session).ReadInput("复位按钮") == false,
                    "复位 DI 没有将整机复位就绪或信号未自动释放。");
                ClickButton(physicalStart);
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.Running
                    && MemoryTaskDeviceAccess.Require(session).ReadInput("启动按钮") == false,
                    "启动 DI 没有开始运行或信号未自动释放。");
                WaitWithDispatcher(() => ProductionCycleCounts(session).Zip(beforePhysicalButtons, (current, prior) => current > prior).All(value => value),
                    30000, "实体 DI 按钮启动后，三个工位没有全部继续生产。");
                Console.WriteLine("[通过] 操作界面：停止、复位、启动 DI 按钮按瞬时信号执行并自动释放");
                WaitWithDispatcher(() => MemoryTaskDeviceAccess.Require(session).ReadResources().Any(item => item.State == TaskResourceState.Held),
                    5000, "未观察到示例占用资源，无法验证关闭保护。");
                requireBlockedClose = true;
            }
            finally
            {
                if (window != null && window.IsVisible)
                {
                    window.Close();
                    if (requireBlockedClose)
                    {
                        var feedback = (TextBlock)window.FindName("CommandFeedback");
                        WaitWithDispatcher(() => window.IsVisible && window.IsEnabled
                            && MemoryTaskDeviceAccess.Require(session).ReadResources().Any(item => item.State == TaskResourceState.Blocked)
                            && feedback.Text.Contains("待确认"), 10000, "资源待确认时窗口没有保留并显示原因。");
                        Assert(session.Machine.GetSnapshot().State != TaskMachineState.Closed,
                            "资源待确认时窗口错误关闭了整机会话。");
                        ConfirmMemoryResources(session, MemoryTaskDeviceAccess.Require(session).ReadResources().Where(item => item.State == TaskResourceState.Blocked).ToArray());
                        window.Close();
                    }
                    WaitWithDispatcher(() => !window.IsVisible
                        && session.Machine.GetSnapshot().State == TaskMachineState.Closed,
                        30000, "操作员关闭窗口后，整机会话或窗口没有完成收尾。");
                }
                else CloseExampleSessionAsync(session, false).GetAwaiter().GetResult();
            }
        }

        /// <summary>读取三个启用工位已经完成的周期数。</summary>
        private static long[] ProductionCycleCounts(TaskMonitorSession session)
        {
            var stations = session.Machine.GetSnapshot().Stations;
            return new[] { "load", "transfer", "inspect" }
                .Select(id => stations.Single(station => station.StationId == id).CompletedCycles).ToArray();
        }

        /// <summary>
        /// 在 WPF 检查中有界等待内存任务会话关闭；不阻塞界面线程的 Dispatcher。
        /// 超过时限必须报告失败，不能让 CI 一直挂起，也不能当作设备安全收尾成功。
        /// </summary>
        private static void CloseTestSession(TaskMachineController machine, string source)
        {
            // CloseAsync 可能在第一次 await 之前同步触发取消回调、报警或资源收尾。
            // 不能在 STA UI 线程直接调用后才进入 Dispatcher 等待，否则若同步阶段阻塞就无法超时。
            Console.WriteLine("[检查收尾] 开始关闭：" + source);
            Task closing = Task.Run(() => machine.CloseAsync());
            WaitWithDispatcher(() => closing.IsCompleted, 15000, source + "在 15 秒内未能关闭；保留原始未收尾状态。");
            closing.GetAwaiter().GetResult();
            Console.WriteLine("[检查收尾] 已确认完成：" + source);
        }

        /// <summary>用 WPF Dispatcher 推进窗口计时器和后台 UI 刷新。</summary>
        private static void WaitWithDispatcher(Func<bool> condition, int timeoutMs, string timeoutMessage)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!condition())
            {
                if (DateTime.UtcNow >= deadline) throw new TimeoutException(timeoutMessage);
                var frame = new DispatcherFrame();
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(20) };
                timer.Tick += (sender, args) => { timer.Stop(); frame.Continue = false; };
                timer.Start();
                Dispatcher.PushFrame(frame);
            }
        }

        /// <summary>保持 WPF 消息泵运行一段时间，检查暂停期间周期数不会变化。</summary>
        private static void PumpFor(TimeSpan duration)
        {
            DateTime deadline = DateTime.UtcNow.Add(duration);
            WaitWithDispatcher(() => DateTime.UtcNow >= deadline, (int)duration.TotalMilliseconds + 1000,
                "WPF Dispatcher 在等待期间没有继续处理消息。");
        }

        /// <summary>通过真实 WPF Click 路由触发操作按钮。</summary>
        private static void ClickButton(Button button)
        {
            Assert(button.IsEnabled, "操作按钮当前不可用：" + (button.Content ?? button.Name));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
        }

        /// <summary>收集运行窗口呈现的标题、文本、按钮内容、列表项和提示文字。</summary>
        private static string ReadPresentedText(DependencyObject root)
        {
            var values = new List<string>();
            foreach (DependencyObject element in EnumerateVisualElements(root))
            {
                if (element is Window window) values.Add(window.Title);
                if (element is TextBlock textBlock) values.Add(textBlock.Text);
                if (element is ContentControl contentControl && contentControl.Content is string content)
                    values.Add(content);
                if (element is HeaderedContentControl headeredControl && headeredControl.Header is string header)
                    values.Add(header);
                if (element is FrameworkElement frameworkElement && frameworkElement.ToolTip is string toolTip)
                    values.Add(toolTip);
                if (element is ItemsControl itemsControl)
                {
                    foreach (object item in itemsControl.Items)
                        if (item is string itemText) values.Add(itemText);
                }
            }

            return string.Join("\n", values.Where(value => !string.IsNullOrWhiteSpace(value)));
        }

        /// <summary>遍历已加载窗口的视觉子树，读取控件模板实际生成的可见文本元素。</summary>
        private static IEnumerable<DependencyObject> EnumerateVisualElements(DependencyObject root)
        {
            if (root == null) yield break;
            yield return root;
            if (!(root is Visual)) yield break;

            int childCount = VisualTreeHelper.GetChildrenCount(root);
            for (int index = 0; index < childCount; index++)
            {
                foreach (DependencyObject child in EnumerateVisualElements(VisualTreeHelper.GetChild(root, index)))
                    yield return child;
            }
        }

        /// <summary>用同名 DI/DO 配置验证关联跳转分别选中各自的物理行。</summary>
        private static void ExerciseIoMappingFocus(Application application)
        {
            string configurationRoot = Path.Combine(Path.GetTempPath(), "MotionControl.TaskMonitor.Checks",
                "IoMappingFocus-" + Guid.NewGuid().ToString("N"));
            Window host = null;
            try
            {
                var store = new MachineConfigurationStore(configurationRoot);
                application.Resources["IO映射读取完成"] = "映射已读取";
                application.Resources["IO映射请先连接控制卡"] = "未连接控制卡";
                application.Resources["控制卡Io数量未连接"] = "未连接控制卡，尚未读取 I/O 能力。";
                const string machineId = "IoMappingFocus";
                var document = new IoMappingConfigurationDocument();
                document.DigitalInputs.Add(new DigitalIoHardwareDefinition
                    { Name = "夹紧到位", ControllerId = "ControllerA", Channel = 3, ActiveHigh = true });
                document.DigitalOutputs.Add(new DigitalIoHardwareDefinition
                    { Name = "夹紧到位", ControllerId = "ControllerA", Channel = 5, ActiveHigh = true });
                store.SaveJson(machineId, "HardwareConfig/IoMapping.json", document);

                var view = new IoMappingConfigurationView(store, machineId, new NoOpCardConnection());
                host = new Window
                {
                    Content = view,
                    Width = 900,
                    Height = 650,
                    Opacity = 0,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -2000,
                    Top = -2000
                };
                host.Show();
                application.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                view.UpdateLayout();
                var inputs = (DataGrid)view.FindName("DigitalInputsGrid");
                var outputs = (DataGrid)view.FindName("DigitalOutputsGrid");
                Assert(inputs != null && outputs != null, "IO 映射页没有加载 DI/DO 表格。");

                Assert(view.FocusPointByLogicalName("夹紧到位", false)
                    && ReferenceEquals(inputs.SelectedItem, view.DigitalInputs.Single())
                    && ((DigitalIoHardwareDefinition)inputs.SelectedItem).Channel == 3
                    && outputs.SelectedItem == null,
                    "DI 关联没有选中正确的 DI 物理通道，或串到了同名 DO。");
                Assert(view.FocusPointByLogicalName("夹紧到位", true)
                    && ReferenceEquals(outputs.SelectedItem, view.DigitalOutputs.Single())
                    && ((DigitalIoHardwareDefinition)outputs.SelectedItem).Channel == 5,
                    "DO 关联没有选中正确的 DO 物理通道。");
                Assert(!view.FocusPointByLogicalName("不存在的信号", false)
                    && ReferenceEquals(inputs.SelectedItem, view.DigitalInputs.Single()),
                    "找不到逻辑信号时错误地移动了 DI 行选择。");
                Console.WriteLine("[通过] IO 映射页面：DI/DO 同名时仍分别定位物理通道 3/5");
            }
            finally
            {
                host?.Close();
                if (Directory.Exists(configurationRoot)) Directory.Delete(configurationRoot, true);
            }
        }

        /// <summary>用真实 WPF 输入选择器修复超时 DI，再按复位和启动恢复故障步骤。</summary>
        private static void ExerciseFaultRecoveryFromOperatorInput(Application application)
        {
            var catalog = new TaskResourceCatalog(new TaskAxisInfo[0], new[] { "夹紧到位" }, new string[0],
                new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0],
                alarmDefinitions: new[] { new TaskAlarmInfo("CLAMP_TIMEOUT", "夹紧等待超时", MachineAlarmKind.StopMachine) });
            var device = new InMemoryTaskDevice(catalog);
            device.SetInput("夹紧到位", false);
            var task = Definition("ClampRecovery", new WaitInputNode
            {
                Id = "clamped",
                Name = "等待夹紧到位",
                InputName = "夹紧到位",
                Expected = true,
                TimeoutMs = 400,
                TimeoutAlarmCodes = new List<string> { "CLAMP_TIMEOUT" }
            });
            var machineConfiguration = new TaskMachineConfiguration
            {
                MachineId = "ClampRecoveryUiCheck",
                Name = "夹紧输入故障恢复检查",
                Stations = new List<StationTaskConfiguration>
                {
                    new StationTaskConfiguration
                    {
                        StationId = "inspect",
                        Name = "夹紧工位",
                        TaskId = task.TaskId,
                        Enabled = true,
                        Mode = StationTaskMode.Once
                    }
                }
            };
            var session = new TaskMonitorSession(machineConfiguration, new[] { task }, device, "内存故障恢复检查", false, null);
            TaskSimulationWindow window = null;
            try
            {
                window = new TaskSimulationWindow(session)
                {
                    Opacity = 0,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -2000,
                    Top = -2000
                };
                window.Show();
                application.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                Assert(((CheckBox)window.FindName("AutomaticProductionSignalsCheckBox")).Visibility == Visibility.Collapsed,
                    "本机配置会话仍显示内置示例的自动工艺信号控件。");

                var reset = (Button)window.FindName("ResetButton");
                var start = (Button)window.FindName("StartButton");
                ClickButton(reset);
                ClickButton(start);
                WaitWithDispatcher(() => session.Machine.GetSnapshot().State == TaskMachineState.Faulted,
                    5000, "夹紧 DI 超时没有使整机进入故障暂停。");

                var monitor = (TaskMonitorView)((ContentControl)window.FindName("MonitorContent")).Content;
                monitor.Refresh();
                var locateCause = (Button)monitor.FindName("LocateCurrentCauseButton");
                Assert(locateCause.IsEnabled, "DI 超时后故障原因定位按钮没有启用。");
                locateCause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, locateCause));
                monitor.UpdateLayout();
                var detailTitle = (TextBlock)monitor.FindName("DetailTitle");
                var detailNotice = (TextBlock)monitor.FindName("DetailNotice");
                Assert(detailTitle.Text.Contains("等待夹紧到位")
                    && detailNotice.Text.Contains("整机复位") && detailNotice.Text.Contains("启动"),
                    "故障定位没有显示夹紧 DI 步骤或恢复顺序。");

                var selector = ((WrapPanel)window.FindName("InputsPanel")).Children.OfType<StackPanel>()
                    .SelectMany(row => row.Children.OfType<ComboBox>())
                    .Single(input => (string)input.Tag == "夹紧到位");
                Assert(selector.IsEnabled && selector.SelectedIndex == 1,
                    "故障时夹紧 DI 手动选择器未显示当前无效状态或不可操作。");
                selector.SelectedIndex = 0;
                var feedback = (TextBlock)window.FindName("CommandFeedback");
                Assert(device.ReadInput("夹紧到位") == true
                    && session.Machine.GetSnapshot().State == TaskMachineState.Faulted
                    && feedback.Text.Contains("故障暂停"),
                    "输入修复没有保持故障锁存或没有提示先复位再启动。");

                ClickButton(reset);
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.Ready,
                    "输入修复后整机复位没有清除故障锁存。");
                ClickButton(start);
                WaitWithDispatcher(() => session.Machine.GetSnapshot().Stations.Single().Run?.Nodes
                        .Any(node => node.NodeId == "clamped" && node.State == TaskNodeState.Completed) == true,
                    5000, "夹紧 DI 修复后没有从故障步骤恢复并完成任务。");
                Assert(session.Machine.GetSnapshot().State != TaskMachineState.Faulted,
                    "夹紧 DI 修复后整机仍处于故障状态。");
                Console.WriteLine("[通过] 故障恢复：DI 超时定位、输入修复、故障锁存、复位启动后继续");
            }
            finally
            {
                if (window != null && window.IsVisible)
                {
                    window.Close();
                    WaitWithDispatcher(() => !window.IsVisible
                        && session.Machine.GetSnapshot().State == TaskMachineState.Closed,
                        30000, "故障恢复检查窗口关闭后，整机会话没有完成收尾。");
                }
                else CloseTestSession(session.Machine, "输入超时恢复检查会话");
            }
        }

        /// <summary>验证小窗口的生产工位、筛选和步骤区；初始化仅在流程调试中列出。</summary>
        private static void ExerciseFiveStationLayout(Application application)
        {
            var task = Definition("LayoutCheck", Delay("delay", 10));
            var initializationTask = Definition("LayoutInitialization", Delay("initialize", 10));
            var configuration = new TaskMachineConfiguration
            {
                MachineId = "LayoutCheck", Name = "四工位布局检查", InitializationTaskId = initializationTask.TaskId,
                Stations = new[] { "上料", "压装", "检测", "下料" }.Select((name, index) =>
                    new StationTaskConfiguration { StationId = "station" + index, Name = name, TaskId = task.TaskId,
                        Enabled = true, Mode = StationTaskMode.Cyclic }).ToList()
            };
            var session = new TaskMonitorSession(configuration, new[] { initializationTask, task }, Device(), "布局检查", false, null);
            var view = new TaskMonitorView(session);
            var window = new Window { Content = view, Width = 1360, Height = 430, Opacity = 0, ShowInTaskbar = false };
            try
            {
                window.Show();
                application.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                view.Refresh();
                view.UpdateLayout();
                var grid = (DataGrid)view.FindName("StationsGrid");
                Assert(grid.Items.OfType<TaskStationRow>().Select(row => row.Id)
                    .SequenceEqual(new[] { "station0", "station1", "station2", "station3" }) && grid.ActualHeight > 0,
                    "运行页没有列出四个真实生产工位，或把独立初始化任务计入生产工位。");
                // 工位行现在包含更完整的动作与来源信息；小窗口允许滚动，但末工位必须能定位。
                var lastStation = grid.Items[3];
                grid.ScrollIntoView(lastStation);
                view.UpdateLayout();
                application.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                var lastRow = grid.ItemContainerGenerator.ContainerFromItem(lastStation) as DataGridRow;
                Assert(lastRow != null && lastRow.IsVisible,
                    "小窗口滚动后仍无法定位最后一个工位。");
                double rowTop = lastRow.TranslatePoint(new Point(0, 0), grid).Y;
                double rowBottom = lastRow.TranslatePoint(new Point(0, lastRow.ActualHeight), grid).Y;
                Assert(rowTop >= -1 && rowBottom <= grid.ActualHeight + 1,
                    "滚动定位后最后一个工位仍被裁切。");
                // 筛选只改变列表，右侧保留正在查看的工位，不能把所选行偷加进匹配结果。
                grid.SelectedItem = lastStation;
                var search = (TextBox)view.FindName("StationSearchBox");
                var selectedTitle = (TextBlock)view.FindName("StationDetailsTitle");
                var count = (TextBlock)view.FindName("StationMatchCount");
                search.Text = "上料";
                view.Refresh();
                Assert(grid.Items.Count == 1 && ((TaskStationRow)grid.Items[0]).Name == "上料"
                    && selectedTitle.Text == "下料" && count.Text.StartsWith("1 / 4")
                    && ((TextBlock)view.FindName("StationFilterNotice")).Visibility == Visibility.Visible,
                    "筛选把不匹配的所选工位混入结果，或刷新丢失了筛选外工位详情。");
                grid.SelectedItem = grid.Items[0];
                Assert(selectedTitle.Text == "上料", "选择筛选结果后右侧仍显示旧工位。");
                search.Text = "不存在的工位";
                view.Refresh();
                Assert(grid.Items.Count == 0 && selectedTitle.Text == "上料"
                    && ((TextBlock)view.FindName("StationEmptyText")).Visibility == Visibility.Visible,
                    "零匹配时未显示空态，或查看工位被改写。");
                search.Clear();
                view.Refresh();
                Assert(grid.Items.Count == 4 && ((TaskStationRow)grid.SelectedItem).Name == "上料"
                    && ((TextBlock)view.FindName("StationFilterNotice")).Visibility == Visibility.Collapsed
                    && session.Machine.GetSnapshot().State == TaskMachineState.NeedsReset,
                    "清除筛选未恢复所查看工位，或只读筛选改变了执行状态。");
                var tree = (TreeView)view.FindName("StepsTree");
                var cause = (Button)view.FindName("LocateCurrentCauseButton");
                var executing = (TextBlock)view.FindName("ExecutingNodesText");
                var viewing = (TextBlock)view.FindName("ViewedNodeText");
                var disclosure = (Expander)view.FindName("TaskFlowExpander");
                Assert(!disclosure.IsExpanded && executing.ActualHeight > 0, "默认工位页未优先显示运行状态。");
                disclosure.IsExpanded = true;
                view.UpdateLayout();
                var workspace = (ScrollViewer)view.FindName("TaskWorkspaceScroll");
                disclosure.BringIntoView();
                view.UpdateLayout();
                Assert(tree.ActualHeight >= 40 && cause.IsVisible,
                    $"步骤树实际高度 {tree.ActualHeight:0.#}，原因定位可见 {cause.IsVisible}。");
                Assert(viewing.ActualHeight > 0 && workspace.ScrollableHeight > 0,
                    "小窗口展开任务步骤后无法滚动查看定义。");
                Console.WriteLine($"四生产工位布局（DIP）：工位表 {grid.ActualHeight:0.#}，步骤树 {tree.ActualHeight:0.#}，"
                    + $"原因定位 {cause.ActualHeight:0.#}，执行/查看摘要 {executing.ActualHeight:0.#}/{viewing.ActualHeight:0.#}。");
                view.SetStepDebugPage(true, null);
                view.UpdateLayout();
                Assert(grid.Items.Count == 5 && grid.Items.OfType<TaskStationRow>().Any(row => row.Id == "__initialization")
                    && grid.Items.OfType<TaskStationRow>().Count(row => row.Id.StartsWith("station", StringComparison.Ordinal)) == 4
                    && session.Machine.GetSnapshot().State == TaskMachineState.NeedsReset,
                    "流程调试没有同时列出独立初始化与四个生产工位，或仅切换查看就改变了执行状态。");
            }
            finally
            {
                window.Close();
                CloseTestSession(session.Machine, "任务监控窗口会话");
            }
        }

        /// <summary>注入两个工位故障快照，验证现场选择与无匹配工位时的回退；不启动设备。</summary>
        private static void ExerciseMultipleStationFaultSelection(TaskMonitorView view, TaskMonitorSession session,
            DataGrid stationsGrid, Button locateCause)
        {
            // 通过故障列表注入稳定快照，避免依赖多个工位同时报错的线程时序。
            var field = typeof(TaskMachineController).GetField("_faults", BindingFlags.Instance | BindingFlags.NonPublic);
            var faults = (List<TaskMachineFault>)field.GetValue(session.Machine);
            var constructor = typeof(TaskMachineFault).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic,
                null, new[] { typeof(string), typeof(string), typeof(TaskExecutionException) }, null);
            faults.Add((TaskMachineFault)constructor.Invoke(new object[] { "EXTERNAL_STOP", "外部停机", null }));
            faults.Add((TaskMachineFault)constructor.Invoke(new object[] { "LOAD", "上料工位故障", null }));
            faults.Add((TaskMachineFault)constructor.Invoke(new object[] { "INSPECT", "检测工位故障", null }));
            try
            {
                view.Refresh();
                var inspect = stationsGrid.Items.OfType<TaskStationRow>().Single(row => row.Id == "inspect");
                stationsGrid.SelectedItem = inspect;
                locateCause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, locateCause));
                Assert(((TaskStationRow)stationsGrid.SelectedItem).Id == "inspect"
                    && ((TextBlock)view.FindName("DetailNotice")).Text.Contains("检测工位故障"),
                    "多工位故障时没有优先定位当前选中工位。 ");

                stationsGrid.SelectedItem = stationsGrid.Items.OfType<TaskStationRow>().Single(row => row.Id == "transfer");
                locateCause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, locateCause));
                Assert(((TaskStationRow)stationsGrid.SelectedItem).Id == "load"
                    && ((TextBlock)view.FindName("DetailNotice")).Text.Contains("上料工位故障"),
                    "全局报警先于工位故障时，没有回退到可定位的工位。 ");
                faults.RemoveRange(1, faults.Count - 1);
                view.Refresh();
                stationsGrid.SelectedItem = inspect;
                locateCause.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, locateCause));
                Assert(((TaskStationRow)stationsGrid.SelectedItem).Id == "inspect"
                    && ((TextBlock)view.FindName("DetailNotice")).Text.Contains("未关联具体工位"),
                    "全局报警没有明确提示无法定位到工位。 ");
                view.Refresh();
                Assert(((TextBlock)view.FindName("DetailNotice")).Text.Contains("未关联具体工位"),
                    "全局报警提示被定时刷新覆盖。 ");
                Assert(session.Machine.GetSnapshot().State == TaskMachineState.NeedsReset,
                    "查看故障意外改变了设备运行状态。 ");
            }
            finally
            {
                faults.Clear();
                view.Refresh();
                stationsGrid.SelectedIndex = 0;
            }
        }

        /// <summary>执行实际输入超时和报警事件，验证先产生报警代码时仍定位故障工位与步骤。</summary>
        private static void ExerciseTimeoutAlarmLocation(Application application)
        {
            var catalog = new TaskResourceCatalog(new TaskAxisInfo[0], new[] { "压装到位" }, new string[0],
                new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0],
                alarmDefinitions: new[] { new TaskAlarmInfo("PRESS_TIMEOUT", "压装到位超时", MachineAlarmKind.StopMachine) });
            var device = new InMemoryTaskDevice(catalog);
            device.SetInput("压装到位", false);
            var initialization = Definition("FaultInitialization", Delay("initialize", 10));
            var load = Definition("FaultLoad", Delay("load", 10000));
            var press = Definition("FaultPress", new WaitInputNode { Id = "pressInput", Name = "等待压装到位",
                InputName = "压装到位", Expected = true, TimeoutMs = 400,
                TimeoutAlarmCodes = new List<string> { "PRESS_TIMEOUT" } });
            var configuration = new TaskMachineConfiguration
            {
                MachineId = "FaultLocation", Name = "多工位报警定位检查", InitializationTaskId = initialization.TaskId,
                Stations = new List<StationTaskConfiguration> {
                    new StationTaskConfiguration { StationId = "load", Name = "上料工位", TaskId = load.TaskId, Enabled = true, Mode = StationTaskMode.Once },
                    new StationTaskConfiguration { StationId = "press", Name = "压装工位", TaskId = press.TaskId, Enabled = true, Mode = StationTaskMode.Once } }
            };
            var session = new TaskMonitorSession(configuration, new[] { initialization, load, press }, device, "多工位故障检查", false, null);
            var view = new TaskMonitorView(session);
            var window = new Window { Content = view, Width = 1360, Height = 720, Opacity = 0, ShowInTaskbar = false };
            try
            {
                window.Show();
                application.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                session.Machine.Reset();
                session.Machine.Start();
                WaitWithDispatcher(() => session.Machine.GetSnapshot().Faults.Any(fault => fault.Source == "press"),
                    5000, "压装超时没有写入工位故障。 ");
                var snapshot = session.Machine.GetSnapshot();
                Assert(snapshot.Faults.Count >= 2 && snapshot.Faults[0].Source == "PRESS_TIMEOUT",
                    "测试没有复现报警代码先于工位故障的快照顺序。 ");
                view.Refresh();
                var grid = (DataGrid)view.FindName("StationsGrid");
                grid.SelectedItem = grid.Items.OfType<TaskStationRow>().Single(row => row.Id == "load");
                var locate = (Button)view.FindName("LocateCurrentCauseButton");
                locate.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, locate));
                application.Dispatcher.Invoke(new Action(() => { }), DispatcherPriority.ApplicationIdle);
                var selectedStep = ((TreeView)view.FindName("StepsTree")).SelectedItem as TaskStepRow;
                Assert(((TaskStationRow)grid.SelectedItem).Id == "press" && selectedStep?.Node.Id == "pressInput",
                    "从初始化工位定位压装超时时，没有跳到故障工位和步骤。 ");
            }
            finally
            {
                window.Close();
                CloseTestSession(session.Machine, "任务监控窗口会话");
            }
        }

        /// <summary>由真实快照核对完整等待集合、交接原因及采样质量，并核对中英文提示和原始工程诊断。</summary>
        private static void ExerciseOperatorWaitDescriptions(Application application)
        {
            var catalog = new TaskResourceCatalog(new TaskAxisInfo[0], new string[0], new string[0],
                new Dictionary<string, DeviceVariableType> { { "Press.Request", DeviceVariableType.Boolean },
                    { "Press.Complete", DeviceVariableType.Boolean }, { "Load.Ready", DeviceVariableType.Boolean } },
                new TaskTeachPoint[0], alarmDefinitions: new[] { new TaskAlarmInfo("WAIT_TIMEOUT", "等待超时",
                    MachineAlarmKind.StopMachine, "检查条件。", "恢复后复位。") });
            var device = new InMemoryTaskDevice(catalog);
            device.SetVariable("Press.Request", "false"); device.SetVariable("Press.Complete", "false");
            device.SetVariable("Load.Ready", "false");
            var press = Definition("Press", Delay("work", 200));
            var load = Definition("Load", new WaitConditionNode { Id = "wait", Name = "等待压装工位完成", TimeoutMs = 30000,
                TimeoutAlarmCodes = new List<string> { "WAIT_TIMEOUT" }, Condition = new TaskCondition {
                    Kind = TaskConditionKind.Compare, Comparison = TaskComparison.Equal,
                    Left = new TaskValueBinding { Source = TaskValueSource.Variable, VariableName = "Load.Ready" }, Right = Boolean("true") } });
            var config = new TaskMachineConfiguration { MachineId = "OperatorWait", Name = "等待提示检查",
                Stations = new List<StationTaskConfiguration> {
                    new StationTaskConfiguration { StationId = "press", Name = "压装工位", TaskId = "Press", Mode = StationTaskMode.OnRequest,
                        RequestVariable = "Press.Request", CompletedVariable = "Press.Complete" },
                    new StationTaskConfiguration { StationId = "load", Name = "上料工位", TaskId = "Load", Mode = StationTaskMode.Once } } };
            var session = new TaskMonitorSession(config, new[] { press, load }, device, "等待提示检查", false, null);
            var view = new TaskMonitorView(session);
            try
            {
                Console.WriteLine("[等待诊断] 启动隔离任务");
                session.Machine.Reset(); session.Machine.Start();
                WaitWithDispatcher(() =>
                {
                    var snapshot = session.Machine.GetSnapshot();
                    return snapshot.Stations.Any(station => station.StationId == "press"
                        && station.State == StationTaskState.WaitingRequest && station.Diagnostics?.ReasonCode == "handshake.wait_request")
                        && snapshot.Stations.Any(station => station.StationId == "load"
                            && station.Run?.Nodes.Any(node => node.NodeId == "wait" && node.State == TaskNodeState.Waiting
                                && node.Diagnostics?.WaitKind == StationWaitKind.Condition) == true);
                }, 5000, "工位未进入等待状态。");
                Console.WriteLine("[等待诊断] 两工位均已进入等待，开始刷新中文快照");
                view.Refresh();
                var grid = (DataGrid)view.FindName("StationsGrid");
                var pressRow = grid.Items.OfType<TaskStationRow>().Single(row => row.Id == "press");
                var loadRow = grid.Items.OfType<TaskStationRow>().Single(row => row.Id == "load");
                var handshake = pressRow.Snapshot.Diagnostics;
                Assert(handshake.WaitKind == StationWaitKind.Handshake && handshake.HasWaitInformation
                    && handshake.ReasonCode == "handshake.wait_request" && handshake.WaitItems.Count == 2,
                    "请求等待没有提供完整的双信号交接诊断。");
                var request = handshake.WaitItems.Single(item => item.ObjectId == "Press.Request");
                var completed = handshake.WaitItems.Single(item => item.ObjectId == "Press.Complete");
                Assert(request.Kind == StationWaitKind.Handshake && request.ObjectKind == StationObjectKind.Variable
                    && request.Expected == "True" && request.Actual == "False" && request.Quality == StationValueQuality.Good && request.Satisfied == false
                    && completed.Kind == StationWaitKind.Handshake && completed.ObjectKind == StationObjectKind.Variable
                    && completed.Expected == "False" && completed.Actual == "False" && completed.Quality == StationValueQuality.Good && completed.Satisfied == true,
                    "请求与完成信号的期望、实际值或质量不匹配。");
                Assert(pressRow.Detail.StartsWith("等待请求信号；", StringComparison.Ordinal)
                    && pressRow.Detail.Contains("Press.Request：期望 有效；实际 无效")
                    && pressRow.Detail.Contains("Press.Complete：期望 无效；实际 无效")
                    && pressRow.EngineeringDetail == pressRow.Snapshot.Detail
                    && pressRow.EngineeringDetail.Contains("Press.Request=False") && pressRow.EngineeringDetail.Contains("Press.Complete=False"),
                    "工位请求提示没有保留完整等待对象，或原始双信号采样丢失。");
                var conditionNode = loadRow.Snapshot.Run.Nodes.Single(node => node.NodeId == "wait");
                var condition = conditionNode.Diagnostics;
                Assert(condition.WaitKind == StationWaitKind.Condition && condition.HasWaitInformation
                    && condition.ReasonCode == "condition.evaluate" && condition.Decision == false && condition.WaitItems.Count == 1,
                    "条件等待的结构化类别、结论或完整性错误。");
                var conditionItem = condition.WaitItems.Single();
                Assert(conditionItem.ObjectKind == StationObjectKind.Variable && conditionItem.ObjectId == "Load.Ready"
                    && conditionItem.Expected == "Equal True" && conditionItem.Actual == "False"
                    && conditionItem.Quality == StationValueQuality.Good && conditionItem.Satisfied == false,
                    "条件等待没有保留原变量、比较目标和已采样值。");
                Assert(loadRow.Detail.StartsWith("等待条件；", StringComparison.Ordinal) && loadRow.Detail.Contains("Load.Ready")
                    && loadRow.EngineeringDetail == conditionNode.Detail && loadRow.EngineeringDetail.Contains("Load.Ready Equal"),
                    "条件提示没有显示等待对象，或原始比较诊断丢失。");
                grid.SelectedItem = loadRow; view.Refresh();
                Assert(((TextBlock)view.FindName("DetailSummary")).Text == loadRow.Detail
                    && ((TextBlock)view.FindName("DetailSummary")).Text.Contains("Load.Ready")
                    && ((DataGrid)view.FindName("ObservationTable")).Items.Count > 0,
                    "步骤详情未同步完整等待提示，或维护采样表丢失。");
                Console.WriteLine("[等待诊断] 中文快照检查完成，注入未知采样");
                device.SetVariable("Press.Request", null); device.SetVariable("Load.Ready", null);
                WaitWithDispatcher(() =>
                {
                    var snapshot = session.Machine.GetSnapshot();
                    var pressDiagnostic = snapshot.Stations.Single(station => station.StationId == "press").Diagnostics;
                    var loadDiagnostic = snapshot.Stations.Single(station => station.StationId == "load").Run.Nodes.Single(node => node.NodeId == "wait").Diagnostics;
                    return pressDiagnostic.ReasonCode == "handshake.unknown"
                        && pressDiagnostic.WaitItems.Single(item => item.ObjectId == "Press.Request").Quality == StationValueQuality.Unknown
                        && loadDiagnostic.Decision == null && loadDiagnostic.WaitItems.Single().Quality == StationValueQuality.Unknown;
                }, 5000, "未知信号没有反映到运行快照。");
                Console.WriteLine("[等待诊断] 未知采样已写入，开始验证英文显示");
                view.Refresh();
                Assert(pressRow.Snapshot.Diagnostics.WaitItems.Single(item => item.ObjectId == "Press.Request").Actual == null
                    && pressRow.Snapshot.Diagnostics.WaitItems.Single(item => item.ObjectId == "Press.Complete").Quality == StationValueQuality.Good,
                    "请求未知时补造了实际值，或同时丢弃了已知的完成信号。");
                Assert(pressRow.Detail.Contains("Press.Request") && pressRow.Detail.Contains("Press.Complete")
                    && pressRow.Detail.Contains("未知") && loadRow.Detail.Contains("Load.Ready") && loadRow.Detail.Contains("未知")
                    && pressRow.EngineeringDetail.Contains("Press.Request=未知"), "未知信号被误显示为有效信号，或等待对象及原始采样丢失。");
                view.SetLanguage("en-US"); view.Refresh();
                Assert(pressRow.Detail.StartsWith("Handshake status unknown; check the related signals；", StringComparison.Ordinal)
                    && pressRow.Detail.Contains("Press.Request: expected ON; actual Unknown; Unknown sample")
                    && pressRow.Detail.Contains("Press.Complete: expected OFF; actual OFF; Valid sample"),
                    "英文交接提示未显示未知请求、已知完成信号或正确阶段。");
                Assert(loadRow.Detail.StartsWith("Wait condition；", StringComparison.Ordinal)
                    && loadRow.Detail.Contains("Load.Ready: expected Equal true; actual Unknown; Unknown sample")
                    && ((TextBlock)view.FindName("DetailSummary")).Text == loadRow.Detail,
                    "英文条件等待提示未显示未知采样，或步骤详情没有同步语言。");
                Assert(pressRow.EngineeringDetail == pressRow.Snapshot.Detail
                    && pressRow.EngineeringDetail.Contains("Press.Request=未知")
                    && loadRow.EngineeringDetail == loadRow.Snapshot.Run.Nodes.Single(node => node.NodeId == "wait").Detail,
                    "切换显示语言改变了原始工程诊断。");
                Console.WriteLine("[等待诊断] 英文显示完成，继续验证握手复位阶段");
                view.SetLanguage("zh-CN"); device.SetVariable("Press.Request", "true");
                WaitWithDispatcher(() => session.Machine.GetSnapshot().Stations.Single(station => station.StationId == "press")
                    .Diagnostics?.ReasonCode == "handshake.wait_request_reset_after_completion",
                    5000, "工位完成后没有进入等待请求复位阶段。");
                grid.SelectedItem = pressRow; view.Refresh();
                var completionWait = pressRow.Snapshot.Diagnostics;
                Assert(completionWait.HasWaitInformation && completionWait.WaitKind == StationWaitKind.Handshake
                    && completionWait.WaitItems.Count == 2
                    && completionWait.WaitItems.All(item => item.Actual == "True" && item.Quality == StationValueQuality.Good),
                    "完成后的复归等待应取得请求和完成信号的两路真实值。");
                Assert(pressRow.Detail.StartsWith("本工位已完成，等待请求方复位信号；", StringComparison.Ordinal)
                    && pressRow.Detail.Contains("Press.Request") && pressRow.Detail.Contains("Press.Complete")
                    && pressRow.Detail.Contains("实际 有效") && pressRow.EngineeringDetail == pressRow.Snapshot.Detail
                    && pressRow.EngineeringDetail.Contains("Press.Request"), "完成后的交接提示不准确或原始信号丢失。");
                Assert(((Border)view.FindName("HandshakeCard")).Visibility == Visibility.Visible
                    && ((TextBlock)view.FindName("RequestFeedbackText")).Text.EndsWith("ON")
                    && ((TextBlock)view.FindName("CompletedFeedbackText")).Text.EndsWith("ON"),
                    "所选工位的交接详情没有反映完成后的有效反馈。");
                Console.WriteLine("[等待诊断] 所有断言完成");
            }
            finally
            {
                Console.WriteLine("[等待诊断] 开始有界关闭会话");
                CloseTestSession(session.Machine, "等待诊断会话");
            }
        }

        /// <summary>用于只读定位检查的未连接控制卡替身。</summary>
        private sealed class NoOpCardConnection : IAxisMappingCardConnection
        {
            public IReadOnlyList<MotionCardSelectionOption> SupportedMotionCards => new MotionCardSelectionOption[0];
            public bool IsConnected => false;
            public string ActualControllerType => null;
            public string ActualControllerVersion => null;
            public Task ConnectAsync(MotionCardSettingsDocument settings, CancellationToken cancellationToken) => Task.CompletedTask;
            public Task DisconnectAsync(CancellationToken cancellationToken) => Task.CompletedTask;
            public Task ReconnectAsync(MotionCardSettingsDocument settings, CancellationToken cancellationToken) => Task.CompletedTask;
            public Task<AxisMappingCardParameters> ReadAxisParametersAsync(int axisNumber, CancellationToken cancellationToken)
                => Task.FromResult<AxisMappingCardParameters>(null);
            public IReadOnlyList<AxisHomeModeOption> GetSupportedHomeModes(MotionCardSelectionOption motionCard, int axisNumber)
                => new AxisHomeModeOption[0];
        }

        /// <summary>创建没有硬件对象的空目录设备。</summary>
        private static InMemoryTaskDevice Device()
        { return new InMemoryTaskDevice(new TaskResourceCatalog(new TaskAxisInfo[0], new string[0], new string[0], new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0])); }
        /// <summary>创建合法任务根节点。</summary>
        private static TaskDefinition Definition(string id, params TaskNode[] nodes)
        { return new TaskDefinition { TaskId = id, Name = id, Root = Sequence(id + "Root", nodes) }; }
        /// <summary>创建普通顺序节点。</summary>
        private static SequenceNode Sequence(string id, params TaskNode[] nodes)
        { return new SequenceNode { Id = id, Name = id, Children = new List<TaskNode>(nodes) }; }
        /// <summary>创建有明确时限的延时节点。</summary>
        private static DelayNode Delay(string id, int milliseconds) { return new DelayNode { Id = id, Name = id, Milliseconds = milliseconds }; }
        /// <summary>创建布尔常量。</summary>
        private static TaskValueBinding Boolean(string value)
        { return new TaskValueBinding { Source = TaskValueSource.Constant, DataType = DeviceVariableType.Boolean, Constant = value }; }
        /// <summary>有界等待可观察状态，不无限挂起检查器。</summary>
        private static async Task Until(Func<bool> condition, int timeout = 5000)
        {
            var clock = Stopwatch.StartNew();
            while (!condition()) { if (clock.ElapsedMilliseconds > timeout) throw new TimeoutException("监控条件等待超时。"); await Task.Delay(10); }
        }
        /// <summary>失败时输出能定位原因的说明。</summary>
        private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
    }
}
