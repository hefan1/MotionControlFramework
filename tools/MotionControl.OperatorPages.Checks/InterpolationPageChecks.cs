using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Safety;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Host.Wpf;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Definitions;
using System.Collections.Generic;
using System.Reflection;

namespace MotionControl.OperatorPages.Checks
{
    internal static class InterpolationPageChecks
    {
        internal static async Task RunAsync()
        {
            Type type = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Operation.InterpolationMotionView");
            if (type == null) throw new InvalidOperationException("缺少插补运动页面。");
            var card = new Card();
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }),
                new MachineAlarmService(), new Safety(), controlOwner: MachineControlOwner.None);
            await runtime.ConnectAsync(CancellationToken.None);
            MachineRuntime currentRuntime = runtime;
            Func<MachineRuntime> getRuntime = () => currentRuntime;
            Func<TaskMonitorSession> getSession = () => null;
            var offlinePage = (UserControl)Activator.CreateInstance(type, (Func<MachineRuntime>)(() => null), getSession);
            await (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(offlinePage, null);
            var offlineHint = (TextBlock)offlinePage.FindName("InterpolationCommandHint");
            if (!offlineHint.Text.Contains("设备未连接") || ((Button)offlinePage.FindName("StartInterpolationButton")).IsEnabled)
                throw new InvalidOperationException("设备未连接时应显示真实原因并禁止启动。");
            var page = (UserControl)Activator.CreateInstance(type, getRuntime, getSession);
            var child = new TaskDefinition { TaskId = "child", Name = "工艺任务", Root = new SequenceNode { Id = "child-root", Children = new List<TaskNode> {
                new CoordinatedMoveNode { Id = "line", Name = "轨迹步骤", Targets = new List<AxisTarget> {
                    new AxisTarget { AxisName = "工程Y" }, new AxisTarget { AxisName = "工程X" } } } } } };
            var parent = new TaskDefinition { TaskId = "parent", Name = "工位任务", Root = new SequenceNode { Id = "root", Children = new List<TaskNode> {
                new CallTaskNode { Id = "call", TaskId = "child" } } } };
            var library = new Dictionary<string, TaskDefinition> { ["parent"] = parent, ["child"] = child };
            var stations = new[] { new KeyValuePair<string, string>("station", "parent") };
            MethodInfo groupsMethod = type.GetMethod("ReadTaskGroups", BindingFlags.NonPublic | BindingFlags.Static);
            var taskGroups = (Array)groupsMethod.Invoke(null, new object[] { runtime, library, stations });
            if (taskGroups.Length != 1 || !((string[])taskGroups.GetValue(0).GetType().GetProperty("AxisNames").GetValue(taskGroups.GetValue(0))).SequenceEqual(new[] { "工程Y", "工程X" }))
                throw new InvalidOperationException("任务组未按已保存工步中的轴顺序绑定。");
            ((SequenceNode)parent.Root).Children.Add(new CallTaskNode { Id = "second-call", TaskId = "child" });
            taskGroups = (Array)groupsMethod.Invoke(null, new object[] { runtime, library, stations });
            if (taskGroups.Length != 0) throw new InvalidOperationException("重复调用路径不应误定位到某个工步。");
            await (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(page, null);
            var group = (ComboBox)page.FindName("GroupSelector");
            if (group.Items.Count != 1) throw new InvalidOperationException("未展示实际控制卡绑定。");
            group.SelectedIndex = 0;
            await (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(page, null);
            if (((TextBlock)page.FindName("InterpolationCommandHint")).Text.Contains("正在读取轴反馈"))
                throw new InvalidOperationException("轴反馈读取结束后仍显示读取中。");
            var grid = (DataGrid)page.FindName("AxesGrid");
            var rows = ((ItemsControl)page.FindName("AxisChoices")).Items.Cast<object>().ToArray();
            if (rows.Length != 2) throw new InvalidOperationException("未展示映射到当前控制卡的轴。");
            foreach (object row in rows) row.GetType().GetProperty("Selected").SetValue(row, true);
            ((Button)page.FindName("CopyTargetButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (rows.Select(row => (string)row.GetType().GetProperty("Target").GetValue(row)).SequenceEqual(new[] { "12", "34" }) == false)
                throw new InvalidOperationException("取当前位置未使用实时轴反馈。");
            foreach (object row in rows) row.GetType().GetProperty("Unit").SetValue(row, "mm");
            rows[1].GetType().GetProperty("Target").SetValue(rows[1], "54");
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!((TextBlock)page.FindName("TrialStatusText")).Text.Contains("预演中"))
                throw new InvalidOperationException("有效直线路径未开始图形预演。");
            ((Button)page.FindName("StopTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!((TextBlock)page.FindName("TrialStatusText")).Text.Contains("已停止"))
                throw new InvalidOperationException("停止预演未结束图形运动。");
            rows[1].GetType().GetProperty("Target").SetValue(rows[1], "1e309");
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!((TextBlock)page.FindName("TrialStatusText")).Text.Contains("有效终点"))
                throw new InvalidOperationException("非有限坐标不得进入轨迹计算。");
            rows[1].GetType().GetProperty("Target").SetValue(rows[1], "54");
            var kind = (ComboBox)page.FindName("KindSelector");
            kind.SelectedIndex = 1;
            if (grid.Columns.Single(column => Equals(column.Header, "圆心坐标")).Visibility != Visibility.Visible)
                throw new InvalidOperationException("圆弧模式未显示圆心坐标。");
            rows[0].GetType().GetProperty("Center").SetValue(rows[0], "12");
            rows[1].GetType().GetProperty("Center").SetValue(rows[1], "44");
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!((TextBlock)page.FindName("TrialStatusText")).Text.Contains("预演中"))
                throw new InvalidOperationException("有效圆弧未开始图形预演。");
            type.GetMethod("StopPreview").Invoke(page, null);
            if (!((TextBlock)page.FindName("TrialStatusText")).Text.Contains("停止"))
                throw new InvalidOperationException("现场停止未终止图形预演。");
            rows[1].GetType().GetProperty("Center").SetValue(rows[1], "34");
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!((TextBlock)page.FindName("TrialStatusText")).Text.Contains("不构成有效圆弧"))
                throw new InvalidOperationException("无效圆弧不应开始预演。");
            // 多段预演的增量必须以前一段终点为基准，圆心仍使用工程坐标。
            var mode = (ComboBox)page.FindName("CoordinateModeSelector");
            var add = (Button)page.FindName("AddSegmentButton");
            var segments = (DataGrid)page.FindName("SegmentsGrid");
            if (mode == null || add == null || segments == null)
                throw new InvalidOperationException("缺少坐标模式或多段路径编辑入口。");
            kind.SelectedIndex = 0;
            rows[0].GetType().GetProperty("Target").SetValue(rows[0], "22");
            rows[1].GetType().GetProperty("Target").SetValue(rows[1], "34");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            mode.SelectedIndex = 1;
            rows[0].GetType().GetProperty("Target").SetValue(rows[0], "0");
            rows[1].GetType().GetProperty("Target").SetValue(rows[1], "10");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (segments.Items.Count != 2) throw new InvalidOperationException("路径未加入两段。");
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var plans = ((System.Collections.IEnumerable)type.GetField("_trialPlans", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(page)).Cast<object>().ToArray();
            var second = plans[1];
            var end = (Point)second.GetType().GetField("End", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(second);
            if (end != new Point(22, 44)) throw new InvalidOperationException("相对段没有以前段终点计算。");
            type.GetMethod("StopPreview").Invoke(page, null);
            kind.SelectedIndex = 1;
            ((ComboBox)page.FindName("DirectionSelector")).SelectedIndex = 1;
            rows[0].GetType().GetProperty("Target").SetValue(rows[0], "-10");
            rows[1].GetType().GetProperty("Target").SetValue(rows[1], "10");
            rows[0].GetType().GetProperty("Center").SetValue(rows[0], "-10");
            rows[1].GetType().GetProperty("Center").SetValue(rows[1], "0");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (segments.Items.Count != 3) throw new InvalidOperationException("相对圆弧未加入路径。");
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            plans = ((System.Collections.IEnumerable)type.GetField("_trialPlans", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(page)).Cast<object>().ToArray();
            var arc = plans[2];
            var center = (Point?)arc.GetType().GetField("Center", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(arc);
            var middle = (Point)arc.GetType().GetMethod("At", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(arc, new object[] { 0.5 });
            if (center != new Point(12, 44) || Math.Abs(middle.X - (12 + 10 / Math.Sqrt(2))) > 1e-6 || Math.Abs(middle.Y - (44 + 10 / Math.Sqrt(2))) > 1e-6)
                throw new InvalidOperationException("相对圆心或逆时针方向计算错误。");
            type.GetMethod("StopPreview").Invoke(page, null);
            segments.SelectedIndex = 2;
            ((ComboBox)page.FindName("DirectionSelector")).SelectedIndex = 0;
            ((Button)page.FindName("UpdateSegmentButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            plans = ((System.Collections.IEnumerable)type.GetField("_trialPlans", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(page)).Cast<object>().ToArray();
            arc = plans[2];
            middle = (Point)arc.GetType().GetMethod("At", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(arc, new object[] { 0.5 });
            if (Math.Abs(middle.X - (12 - 10 / Math.Sqrt(2))) > 1e-6 || Math.Abs(middle.Y - (44 - 10 / Math.Sqrt(2))) > 1e-6)
                throw new InvalidOperationException("修改后的顺时针圆弧方向错误。");
            type.GetMethod("StopPreview").Invoke(page, null);
            ((ComboBox)page.FindName("DirectionSelector")).SelectedIndex = 1;
            ((Button)page.FindName("UpdateSegmentButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            segments.SelectedIndex = 1;
            ((Button)page.FindName("MoveSegmentUpButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            plans = ((System.Collections.IEnumerable)type.GetField("_trialPlans", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(page)).Cast<object>().ToArray();
            end = (Point)plans[2].GetType().GetField("End", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(plans[2]);
            if (end != new Point(12, 44)) throw new InvalidOperationException("调整段顺序后未按新起点计算圆弧。");
            type.GetMethod("StopPreview").Invoke(page, null);
            ((Button)page.FindName("MoveSegmentDownButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            segments.SelectedIndex = 2;
            ((Button)page.FindName("DeleteSegmentButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (segments.Items.Count != 2) throw new InvalidOperationException("删除轨迹段失败。");
            segments.SelectedIndex = -1;
            mode.SelectedIndex = 1;
            ((Button)page.FindName("CopyTargetButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if ((string)rows[0].GetType().GetProperty("Target").GetValue(rows[0]) != "-10"
                || (string)rows[1].GetType().GetProperty("Target").GetValue(rows[1]) != "-10")
                throw new InvalidOperationException("相对示教没有使用前段终点作为起点。");
            kind.SelectedIndex = 2;
            rows[0].GetType().GetProperty("Target").SetValue(rows[0], "10");
            rows[1].GetType().GetProperty("Target").SetValue(rows[1], "-10");
            add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (segments.Items.Count != 3) throw new InvalidOperationException("空移段未加入路径。");
            var canvas = (Canvas)page.FindName("TrialCanvas");
            if (!canvas.Children.OfType<System.Windows.Shapes.Polyline>().Any(line => line.StrokeDashArray != null && line.StrokeDashArray.Count > 0))
                throw new InvalidOperationException("空移未使用虚线显示。");
            segments.SelectedIndex = 2;
            ((Button)page.FindName("CopySegmentButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (segments.Items.Count != 4) throw new InvalidOperationException("复制轨迹段失败。");
            ((Button)page.FindName("DeleteSegmentButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            mode.SelectedIndex = 0;
            var heldRead = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ((Axis)card.Axes.First()).HoldRead = heldRead.Task;
            Task pendingRead = (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(page, null);
            await Task.Delay(100);
            if (!((TextBlock)page.FindName("InterpolationCommandHint")).Text.Contains("正在读取轴反馈")
                || ((Button)page.FindName("StartInterpolationButton")).IsEnabled)
                throw new InvalidOperationException("轴反馈读取期间未提示读取中或未禁止启动。");
            currentRuntime = null;
            await (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(page, null);
            if (!((TextBlock)page.FindName("InterpolationCommandHint")).Text.Contains("设备未连接"))
                throw new InvalidOperationException("采样期间断开设备未显示连接原因。");
            if ((string)rows[0].GetType().GetProperty("Position").GetValue(rows[0]) != "未知")
                throw new InvalidOperationException("采样期间更换设备仍显示旧位置。");
            rows[0].GetType().GetProperty("Target").SetValue(rows[0], "77");
            ((Button)page.FindName("CopyTargetButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if ((string)rows[0].GetType().GetProperty("Target").GetValue(rows[0]) != "77")
                throw new InvalidOperationException("采样期间更换设备仍使用旧位置。");
            heldRead.SetResult(true); await pendingRead;
            ((Axis)card.Axes.First()).HoldRead = null;
            currentRuntime = runtime;
            await (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(page, null);
            var start = (Button)page.FindName("StartInterpolationButton");
            if (start.IsEnabled || string.IsNullOrWhiteSpace(start.ToolTip as string))
                throw new InvalidOperationException("未接入组级动作时不能允许执行插补。");
            rows[0].GetType().GetProperty("Target").SetValue(rows[0], "99");
            ((Axis)card.Axes.Last()).FailRead = true;
            await (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(page, null);
            if ((string)rows[1].GetType().GetProperty("Position").GetValue(rows[1]) != "未知")
                throw new InvalidOperationException("读取失败时仍显示旧位置。");
            ((Button)page.FindName("CopyTargetButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if ((string)rows[0].GetType().GetProperty("Target").GetValue(rows[0]) != "99")
                throw new InvalidOperationException("反馈失败时仍复制了位置。");
            kind.SelectedIndex = 0;
            if (grid.Columns.Single(column => Equals(column.Header, "圆心坐标")).Visibility != Visibility.Collapsed)
                throw new InvalidOperationException("直线模式仍显示圆心。");
            runtime.InvalidateConnectionSessionOnLoss();
            await (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(page, null);
            if (grid.Items.Count != 0) throw new InvalidOperationException("连接失效后保留了旧轴反馈。");
            await CheckOutputEventsAsync(type);
            await CheckTaskDraftAndFrozenPreviewAsync(type);
        }

        private static async Task CheckTaskDraftAndFrozenPreviewAsync(Type type)
        {
            string directory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "MotionControl.InterpolationDraftUi-" + Guid.NewGuid().ToString("N"));
            var card = new Card();
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }), new MachineAlarmService(), new Safety(), controlOwner: MachineControlOwner.None);
            await runtime.ConnectAsync(CancellationToken.None);
            var identity = new MotionControl.Framework.Runtime.Identity.LocalIdentityService(System.IO.Path.Combine(directory, "identity"));
            identity.Setup("check", "check-password", "check-recovery"); identity.Login("check", "check-password"); runtime.OperatorIdentity = identity;
            var configuration = new MotionControl.Framework.Runtime.Configuration.MachineConfigurationStore(directory);
            const string machineId = "PathUi";
            configuration.SaveJson(machineId, "HardwareConfig/AxisParameters.json", Newtonsoft.Json.Linq.JObject.FromObject(new { schemaVersion = 1,
                axes = new[] { new { name = "工程X", controllerId = "configured-card", axisNumber = 0, engineeringUnit = "mm", minimumPosition = -100, maximumPosition = 100, positionTolerance = .01 },
                    new { name = "工程Y", controllerId = "configured-card", axisNumber = 1, engineeringUnit = "mm", minimumPosition = -100, maximumPosition = 100, positionTolerance = .01 } } }));
            configuration.SaveJson(machineId, "HardwareConfig/IoMapping.json", Newtonsoft.Json.Linq.JObject.Parse("{\"schemaVersion\":1,\"digitalInputs\":[],\"digitalOutputs\":[]}"));
            var catalog = new MotionControl.TaskEngine.Catalog.TaskResourceCatalogLoader(configuration).Load(machineId);
            var capabilities = new MotionControl.TaskEngine.Device.TaskDeviceCapabilities("Virtual", false, false, true, true);
            var store = new MotionControl.TaskEngine.Editing.CoordinatedPathTaskDraftStore(configuration, machineId, capabilities);
            var page = (UserControl)Activator.CreateInstance(type, new Func<MachineRuntime>(() => runtime), new Func<TaskMonitorSession>(() => null), null,
                new Func<MotionControl.TaskEngine.Catalog.TaskResourceCatalog>(() => catalog), null,
                new Func<IReadOnlyList<MotionControl.Framework.Contracts.Configuration.DigitalIoHardwareDefinition>>(() => Array.Empty<MotionControl.Framework.Contracts.Configuration.DigitalIoHardwareDefinition>()),
                new Func<MotionControl.TaskEngine.Editing.CoordinatedPathTaskDraftStore>(() => store));
            await (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(page, null);
            ((ComboBox)page.FindName("GroupSelector")).SelectedIndex = 0;
            await (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(page, null);
            if (((Button)page.FindName("LoadLinkedPathButton")).Parent == null
                || ((FrameworkElement)page.FindName("SegmentsCard")).IsAncestorOf((DependencyObject)page.FindName("LoadLinkedPathButton")))
                throw new InvalidOperationException("读取任务轨迹被放进无段时隐藏的列表，首次读取不可达。");
            var rows = ((ItemsControl)page.FindName("AxisChoices")).Items.Cast<object>().ToArray();
            foreach (object row in rows) row.GetType().GetProperty("Selected").SetValue(row, true);
            rows[0].GetType().GetProperty("Target").SetValue(rows[0], "22"); rows[1].GetType().GetProperty("Target").SetValue(rows[1], "34");
            ((Button)page.FindName("AddSegmentButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((ComboBox)page.FindName("KindSelector")).SelectedIndex = 1;
            ((ComboBox)page.FindName("CoordinateModeSelector")).SelectedIndex = 1;
            ((ComboBox)page.FindName("DirectionSelector")).SelectedIndex = 1;
            rows[0].GetType().GetProperty("Target").SetValue(rows[0], "-10"); rows[1].GetType().GetProperty("Target").SetValue(rows[1], "10");
            rows[0].GetType().GetProperty("Center").SetValue(rows[0], "-10"); rows[1].GetType().GetProperty("Center").SetValue(rows[1], "0");
            ((Button)page.FindName("AddSegmentButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var segments = (DataGrid)page.FindName("SegmentsGrid");
            if (segments.Items.Count != 2) throw new InvalidOperationException("草稿页面没有创建两段有效轨迹。");
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            object frozen = type.GetMethod("CaptureDisplayedPlans", flags).Invoke(page, null);
            type.GetField("_lastExecutionPlans", flags).SetValue(page, frozen);
            type.GetField("_trialResult", flags).SetValue(page, "已执行完成");
            type.GetMethod("DrawPreview", flags).Invoke(page, null);
            var canvas = (Canvas)page.FindName("TrialCanvas");
            var firstPolyline = canvas.Children.OfType<System.Windows.Shapes.Polyline>().First().Points.ToArray();
            ((Axis)card.Axes.First()).Position = 12; ((Axis)card.Axes.Last()).Position = 44;
            await (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(page, null);
            if (!((TextBlock)page.FindName("TrialStatusText")).Text.Contains("上次执行路径")
                || !canvas.Children.OfType<System.Windows.Shapes.Polyline>().First().Points.SequenceEqual(firstPolyline))
                throw new InvalidOperationException("执行后实时坐标重建了上次路径起点。");
            segments.SelectedIndex = 1;
            if (!ReferenceEquals(type.GetField("_lastExecutionPlans", flags).GetValue(page), frozen))
                throw new InvalidOperationException("仅查看已有段就丢失了上次执行几何。");
            ((TextBox)page.FindName("PathTaskName")).Text = "页面保存的轨迹";
            ((Button)page.FindName("SavePathTaskButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForDraftUiAsync(type, page);
            string status = ((TextBlock)page.FindName("PathTaskDraftStatus")).Text;
            if (!status.StartsWith("已保存任务库草稿", StringComparison.Ordinal)) throw new InvalidOperationException("保存按钮没有真正落草稿：" + status);
            var workspace = new MotionControl.TaskEngine.Editing.TaskWorkspaceStore(configuration, capabilities);
            var document = workspace.Load(machineId);
            var path = (CoordinatedPathNode)((SequenceNode)document.Tasks.Single().Definition.Root).Children.Single();
            if (path.StartX != 12 || path.StartY != 34 || path.Segments.Count != 2 || path.Segments[1].Kind != TaskPathSegmentKind.Arc)
                throw new InvalidOperationException("页面保存丢失原起点或圆弧执行参数。");
            if (Convert.ToString(((Button)page.FindName("SavePathTaskButton")).Content) != "更新任务中的轨迹")
                throw new InvalidOperationException("新增草稿后未提供明确更新入口。");
            // 仍停留同一页面，外部编辑的新草稿必须保留。
            document.Tasks.Single().Definition.Name = "其他窗口的新内容"; workspace.SaveDraft(document);
            string draftFile = System.IO.Path.Combine(configuration.GetMachineDirectory(machineId), "Drafts/TaskWorkspace.json");
            string bytes = System.IO.File.ReadAllText(draftFile);
            ((Button)page.FindName("SavePathTaskButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await WaitForDraftUiAsync(type, page);
            if (!((TextBlock)page.FindName("PathTaskDraftStatus")).Text.StartsWith("草稿未保存", StringComparison.Ordinal)
                || System.IO.File.ReadAllText(draftFile) != bytes) throw new InvalidOperationException("旧插补页面覆盖了其他窗口的新草稿。");
            rows[0].GetType().GetProperty("Target").SetValue(rows[0], "-11");
            if (type.GetField("_lastExecutionPlans", flags).GetValue(page) != null) throw new InvalidOperationException("用户编辑后仍显示历史执行几何。");
            runtime.InvalidateConnectionSessionOnLoss();
        }

        private static async Task WaitForDraftUiAsync(Type type, UserControl page)
        {
            var began = DateTime.UtcNow;
            while ((bool)type.GetField("_savingTask", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(page))
            {
                if (DateTime.UtcNow - began > TimeSpan.FromSeconds(5)) throw new TimeoutException("插补草稿保存未结束。");
                await Task.Delay(10);
            }
        }

        private static async Task CheckOutputEventsAsync(Type type)
        {
            var card = new Card();
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }),
                new MachineAlarmService(), new Safety(), controlOwner: MachineControlOwner.None);
            await runtime.ConnectAsync(CancellationToken.None);
            var catalog = CreateOutputCatalog("胶阀", "其他卡");
            Func<MotionControl.TaskEngine.Catalog.TaskResourceCatalog> getCatalog = () => catalog;
            var outputs = new List<MotionControl.Framework.Contracts.Configuration.DigitalIoHardwareDefinition> {
                new MotionControl.Framework.Contracts.Configuration.DigitalIoHardwareDefinition { Name = "胶阀", ControllerId = "configured-card", Channel = 1, ActiveHigh = true },
                new MotionControl.Framework.Contracts.Configuration.DigitalIoHardwareDefinition { Name = "其他卡", ControllerId = "other-card", Channel = 2, ActiveHigh = true } };
            var page = (UserControl)Activator.CreateInstance(type, new Func<MachineRuntime>(() => runtime),
                new Func<TaskMonitorSession>(() => null), null, getCatalog, null,
                new Func<IReadOnlyList<MotionControl.Framework.Contracts.Configuration.DigitalIoHardwareDefinition>>(() => outputs));
            await (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(page, null);
            ((ComboBox)page.FindName("GroupSelector")).SelectedIndex = 0;
            await (Task)type.GetMethod("RefreshFeedbackAsync").Invoke(page, null);
            var rows = ((ItemsControl)page.FindName("AxisChoices")).Items.Cast<object>().ToArray();
            foreach (object row in rows) { row.GetType().GetProperty("Selected").SetValue(row, true); row.GetType().GetProperty("Unit").SetValue(row, "mm"); }
            var startOutput = (ComboBox)page.FindName("StartOutputSelector");
            var endOutput = (ComboBox)page.FindName("EndOutputSelector");
            var startState = (ComboBox)page.FindName("StartOutputStateSelector");
            var endState = (ComboBox)page.FindName("EndOutputStateSelector");
            var log = (TextBlock)page.FindName("OutputEventLog");
            if (startOutput == null || endOutput == null || startState == null || endState == null || log == null)
                throw new InvalidOperationException("缺少段起止输出事件配置和预演记录。");
            if (startOutput.Items.Cast<object>().Any(item => Equals(item, "其他卡")))
                throw new InvalidOperationException("不同控制器的输出不应出现在轴组输出候选中。");
            var add = (Button)page.FindName("AddSegmentButton");
            var segments = (DataGrid)page.FindName("SegmentsGrid");
            for (int i = 1; i <= 6; i++)
            {
                bool rapid = i == 1 || i == 4;
                ((ComboBox)page.FindName("KindSelector")).SelectedIndex = rapid ? 2 : 1;
                ((ComboBox)page.FindName("CoordinateModeSelector")).SelectedIndex = rapid ? 0 : 1;
                ((ComboBox)page.FindName("DirectionSelector")).SelectedIndex = i == 2 || i == 5 ? 1 : 0;
                rows[0].GetType().GetProperty("Target").SetValue(rows[0], rapid ? (i == 1 ? "10" : "35") : "0");
                rows[1].GetType().GetProperty("Target").SetValue(rows[1], "10");
                rows[0].GetType().GetProperty("Center").SetValue(rows[0], "0");
                rows[1].GetType().GetProperty("Center").SetValue(rows[1], "5");
                startOutput.SelectedItem = (i == 2 || i == 5) ? "胶阀" : null;
                endOutput.SelectedItem = (i == 3 || i == 6) ? "胶阀" : null;
                startState.SelectedIndex = 0; endState.SelectedIndex = 1;
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            if (segments.Items.Count != 6) throw new InvalidOperationException("六段输出示例未能创建。");
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var plans = ((System.Collections.IEnumerable)type.GetField("_trialPlans", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(page)).Cast<object>().ToArray();
            var final = (Point)plans[5].GetType().GetField("End", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(plans[5]);
            var canvas = (Canvas)page.FindName("TrialCanvas");
            var lines = canvas.Children.OfType<System.Windows.Shapes.Polyline>().ToArray();
            if (final != new Point(35, 30) || lines.Length != 6 || lines.Count(line => line.StrokeDashArray != null && line.StrokeDashArray.Count > 0) != 2)
                throw new InvalidOperationException("双 S 的终点、段数或两段虚线空移不正确。");
            if (canvas.Children.OfType<System.Windows.Shapes.Ellipse>().Count(dot => dot.Fill == System.Windows.Media.Brushes.DarkViolet) != 2
                || canvas.Children.OfType<System.Windows.Shapes.Ellipse>().Count(dot => dot.Fill == System.Windows.Media.Brushes.MediumVioletRed) != 2)
                throw new InvalidOperationException("双 S 的四个输出触发标记未同时显示。");
            string evidencePath = Environment.GetEnvironmentVariable("INTERPOLATION_EVIDENCE_PATH");
            if (!string.IsNullOrWhiteSpace(evidencePath))
            {
                canvas.Measure(new Size(240, 160)); canvas.Arrange(new Rect(0, 0, 240, 160)); canvas.UpdateLayout();
                var image = new System.Windows.Media.Imaging.RenderTargetBitmap(480, 320, 192, 192, System.Windows.Media.PixelFormats.Pbgra32);
                image.Render(canvas);
                var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                using (var stream = System.IO.File.Create(evidencePath)) encoder.Save(stream);
            }
            type.GetField("_trialStarted", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(page, DateTime.UtcNow - TimeSpan.FromSeconds(20));
            type.GetMethod("TrialTimer_Tick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(page, new object[] { null, EventArgs.Empty });
            string events = log.Text;
            int a = events.IndexOf("第 2 段起点", StringComparison.Ordinal), b = events.IndexOf("第 3 段终点", StringComparison.Ordinal);
            int c = events.IndexOf("第 5 段起点", StringComparison.Ordinal), d = events.IndexOf("第 6 段终点", StringComparison.Ordinal);
            if (a < 0 || b <= a || c <= b || d <= c || !events.Contains("ON") || !events.Contains("OFF") || events.Split('\n').Length != 4)
                throw new InvalidOperationException("预演输出事件顺序或状态错误：" + events);
            segments.SelectedIndex = 3;
            startOutput.SelectedItem = "胶阀"; startState.SelectedIndex = 0;
            endOutput.SelectedItem = "胶阀"; endState.SelectedIndex = 1;
            ((Button)page.FindName("UpdateSegmentButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            type.GetField("_trialStarted", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(page, DateTime.UtcNow - TimeSpan.FromSeconds(20));
            type.GetMethod("TrialTimer_Tick", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(page, new object[] { null, EventArgs.Empty });
            events = log.Text;
            if (events.IndexOf("第 3 段终点", StringComparison.Ordinal) >= events.IndexOf("第 4 段起点", StringComparison.Ordinal)
                || !events.Contains("第 4 段起点") || !events.Contains("第 4 段终点"))
                throw new InvalidOperationException("相邻段同一位置的输出事件顺序错误。");
            outputs[0].Channel = 7;
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!((TextBlock)page.FindName("TrialStatusText")).Text.Contains("输出") || !((TextBlock)page.FindName("TrialStatusText")).Text.Contains("变化"))
                throw new InvalidOperationException("输出物理通道变化后仍可预演旧事件引用。");
            outputs[0].Channel = 1;
            outputs[0].ActiveHigh = false;
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!((TextBlock)page.FindName("TrialStatusText")).Text.Contains("变化"))
                throw new InvalidOperationException("输出极性变化后仍可预演旧事件引用。");
            outputs[0].ActiveHigh = true;
            var removed = outputs[0]; outputs.RemoveAt(0);
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!((TextBlock)page.FindName("TrialStatusText")).Text.Contains("变化"))
                throw new InvalidOperationException("输出被删除后仍可预演旧事件引用。");
            outputs.Insert(0, removed);
            outputs.Add(new MotionControl.Framework.Contracts.Configuration.DigitalIoHardwareDefinition
                { Name = "胶阀", ControllerId = "configured-card", Channel = 9, ActiveHigh = true });
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!((TextBlock)page.FindName("TrialStatusText")).Text.Contains("重复"))
                throw new InvalidOperationException("重复输出映射未阻止预演。");
            outputs.RemoveAt(outputs.Count - 1);
            catalog = CreateOutputCatalog("胶阀", "其他卡");
            ((Button)page.FindName("StartTrialButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (!((TextBlock)page.FindName("TrialStatusText")).Text.Contains("输出") || !((TextBlock)page.FindName("TrialStatusText")).Text.Contains("变化"))
                throw new InvalidOperationException("输出目录变化后仍可预演旧事件引用。");
            runtime.InvalidateConnectionSessionOnLoss();
        }

        private static MotionControl.TaskEngine.Catalog.TaskResourceCatalog CreateOutputCatalog(params string[] outputs)
        {
            return new MotionControl.TaskEngine.Catalog.TaskResourceCatalog(
                Array.Empty<MotionControl.TaskEngine.Catalog.TaskAxisInfo>(), Array.Empty<string>(), outputs,
                new Dictionary<string, MotionControl.Framework.Contracts.Variables.DeviceVariableType>(),
                Array.Empty<MotionControl.TaskEngine.Catalog.TaskTeachPoint>());
        }

        private sealed class Safety : IMachineSafetyStatus
        { public Task<bool> ReadEmergencyStopActiveAsync(CancellationToken token) => Task.FromResult(false); }

        private sealed class Card : IMotionCard
        {
            public string ControllerId => "configured-card";
            public bool IsConnected { get; private set; }
            public System.Collections.Generic.IReadOnlyCollection<IAxis> Axes { get; } = new IAxis[] { new Axis("工程X", 12), new Axis("工程Y", 34) };
            public Task ConnectAsync(CancellationToken token) { IsConnected = true; return Task.CompletedTask; }
            public Task DisconnectAsync(CancellationToken token) { IsConnected = false; return Task.CompletedTask; }
        }
        private sealed class Axis : IAxis
        {
            public double Position { get; set; }
            public Axis(string name, double position) { Name = name; Position = position; }
            public string Name { get; }
            public bool FailRead { get; set; }
            public Task HoldRead { get; set; }
            public async Task<AxisStatus> ReadStatusAsync(CancellationToken token)
            {
                if (HoldRead != null) await HoldRead;
                if (FailRead) throw new InvalidOperationException("位置读取失败");
                return new AxisStatus(Position, 0, true, false, true, false, false, false, false, false, null, false);
            }
            public Task EnableServoAsync(CancellationToken token) => throw new InvalidOperationException("预览不得发动作");
            public Task DisableServoAsync(CancellationToken token) => throw new InvalidOperationException("预览不得发动作");
            public Task HomeAsync(CancellationToken token) => throw new InvalidOperationException("预览不得发动作");
            public Task MoveAbsoluteAsync(double value, AxisMotionProfile profile, CancellationToken token) => throw new InvalidOperationException("预览不得发动作");
            public Task MoveRelativeAsync(double value, AxisMotionProfile profile, CancellationToken token) => throw new InvalidOperationException("预览不得发动作");
            public Task StartJogAsync(MotionDirection direction, AxisMotionProfile profile, CancellationToken token) => throw new InvalidOperationException("预览不得发动作");
            public Task StopAsync(AxisStopMode mode, CancellationToken token) => throw new InvalidOperationException("预览不得发动作");
            public Task ResetAlarmAsync(CancellationToken token) => throw new InvalidOperationException("预览不得发动作");
        }
    }
}
