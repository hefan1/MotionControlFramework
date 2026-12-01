using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Host.Wpf;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device.InMemory;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Resources;
using MotionControl.TaskEngine.Wpf.Monitoring;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>机构只是已冻结工位操作的分组：验证持久化、引用、原执行互斥/资源/停止与实际控件分发。</summary>
    internal static class SharedMechanismChecks
    {
        internal static async Task RunAsync()
        {
            var catalog = new TaskResourceCatalog(new[] { new TaskAxisInfo("X", "Card", "mm", -40, 40) },
                new[] { "Origin" }, new[] { "Tool" }, new Dictionary<string, DeviceVariableType>(),
                new[] { new TaskTeachPoint("X", "zero", "起点", 0) }, new[] { "SharedArea" });
            var tasks = new[]
            {
                new TaskDefinition { TaskId = "Auto", Name = "自动待机", Revision = 1,
                    Root = new SequenceNode { Id = "auto", Name = "待机", Children = new List<TaskNode> { new DelayNode { Id = "auto-delay", Name = "待机", Milliseconds = 20 } } } },
                new TaskDefinition { TaskId = "Action", Name = "机构任务", Revision = 1,
                    Root = new SequenceNode { Id = "action", Name = "机构任务", TimeoutMs = 4000,
                        Children = new List<TaskNode> { new ResourceScopeNode { Id = "area", Name = "取得共用区域", Resources = new List<string> { "SharedArea", "Output:Tool" },
                            Body = new SequenceNode { Id = "body", Name = "动作", Children = new List<TaskNode>
                            {
                                new SetOutputNode { Id = "on", Name = "打开测试输出", OutputName = "Tool", Value = true },
                                new DelayNode { Id = "delay", Name = "等待动作反馈", Milliseconds = 160 },
                                new SetOutputNode { Id = "off", Name = "关闭测试输出", OutputName = "Tool", Value = false }
                            } } } } } }
            };
            var mechanism = new TaskSharedMechanismConfiguration { Id = "Shared", Name = "共用机构", StationIds = new List<string> { "Station" },
                AxisNames = new List<string> { "X" }, InputNames = new List<string> { "Origin" }, OutputNames = new List<string> { "Tool" },
                ResourceNames = new List<string> { "SharedArea" }, Actions = new List<TaskSharedMechanismAction> { new TaskSharedMechanismAction { StationId = "Station", ActionId = "Check" } },
                TeachPoints = new List<TaskSharedMechanismTeachPoint> { new TaskSharedMechanismTeachPoint { AxisName = "X", PointId = "zero" } } };
            var configuration = new TaskMachineConfiguration { MachineId = "Machine01", Name = "机构检查", SharedMechanisms = new List<TaskSharedMechanismConfiguration> { mechanism },
                NamedResources = new List<string> { "SharedArea" }, Stations = new List<StationTaskConfiguration> {
                    new StationTaskConfiguration { StationId = "Station", Name = "所属工位", TaskId = "Auto", Mode = StationTaskMode.Once,
                        OperatorActions = new List<StationOperatorActionConfiguration> { new StationOperatorActionConfiguration { ActionId = "Check", Name = "机构动作", TaskId = "Action" } } } } };
            var validation = TaskMachineConfigurationValidator.Validate(configuration, tasks, catalog);
            Require(validation.Count == 0, "正确机构引用未通过校验：" + string.Join(Environment.NewLine, validation));
            string root = Path.Combine(Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "../../../../..")), "artifacts", "shared-mechanism-checks", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var store = new TaskMachineConfigurationStore(new MachineConfigurationStore(root));
            store.Save("Machine01", configuration, tasks, catalog);
            var loaded = store.Load("Machine01", tasks, catalog);
            Require(loaded.SharedMechanisms.Single().Actions.Single().ActionId == "Check" && loaded.SharedMechanisms.Single().TeachPoints.Single().PointId == "zero",
                "正式配置存储丢失机构动作或示教点引用。");
            loaded.SharedMechanisms.Single().Actions[0].ActionId = "missing";
            Require(TaskMachineConfigurationValidator.Validate(loaded, tasks, catalog).Any(error => error.Contains("动作必须")), "机构允许不存在的工位动作。");
            loaded.SharedMechanisms.Single().Actions[0].ActionId = "Check";
            loaded.SharedMechanisms.Single().PreparationIds.Add("missing");
            Require(TaskSharedMechanismValidator.ValidatePreparations(loaded, new string[0]).Count == 1, "机构允许失效准备项。");

            var device = new InMemoryTaskDevice(catalog); device.ConfigureAxis("X", 0, true, true); device.SetInput("Origin", true); device.WriteOutput("Tool", false);
            var machine = new TaskMachineController(configuration, tasks, device, new MachineAlarmService());
            try
            {
                mechanism.Name = "外部草稿修改";
                Require(machine.GetSharedMechanisms().Single().Name == "共用机构", "草稿修改了当前机构清单。");
                var returned = machine.GetSharedMechanisms(); returned.Single().Actions[0].ActionId = "missing";
                Require(machine.GetSharedMechanisms().Single().Actions.Single().ActionId == "Check", "只读返回值暴露了会话内可变对象。");
                await machine.ResetAsync();
                var reference = machine.GetSharedMechanisms().Single().Actions.Single();
                Task<TaskRunSnapshot> execution = machine.ExecuteOperatorActionAsync(reference.StationId, reference.ActionId, publish => publish(), null, CancellationToken.None);
                await Until(() => device.ReadOutput("Tool") == true);
                Require(ActivityIssue(machine.GetOperatorActionSnapshot()).Contains("正在执行"), "已执行操作被准备失效提示覆盖。");
                bool rejected = false;
                try { await machine.ExecuteOperatorActionAsync("Station", "Check", publish => publish(), null, CancellationToken.None); }
                catch (InvalidOperationException) { rejected = true; }
                Require(rejected, "机构按钮绕过既有独立操作互斥。");
                var completed = await execution;
                Require(completed.State == TaskRunState.Completed && device.ReadOutput("Tool") == false && device.ReadResources().Count == 0,
                    "机构动作未通过原任务执行器完成输出与资源收尾。");
                Require(ActivityIssue(machine.GetOperatorActionSnapshot()) == null, "完成后仍显示正在执行。");
                execution = machine.ExecuteOperatorActionAsync("Station", "Check", publish => publish(), null, CancellationToken.None);
                await Until(() => device.ReadOutput("Tool") == true);
                machine.RequestOperatorActionStop();
                await machine.StopOperatorActionAsync(); await execution;
                Require(machine.OperatorActionReviewRequired && ActivityIssue(machine.GetOperatorActionSnapshot()).Contains("待核查"), "停止后未保留机构核查责任。");
                Require(device.ReadOutput("Tool") == true && device.ReadResources().Any(resource => resource.State == TaskResourceState.Blocked),
                    "停止时擅自关闭输出或把占用区域当成已经释放。");
            }
            finally
            {
                // 仅核查本检查的内存区域，不改变输出；验证结束后显式解除隔离才能正常归还测试设备。
                foreach (var blocked in device.ReadResources().Where(resource => resource.State == TaskResourceState.Blocked))
                {
                    bool recovered = device.TryRecoverResources(blocked.RequestId, "本检查已核对内存区域和保留输出", out string reason);
                    Require(recovered, "检查结束的资源核查失败：" + reason);
                }
                await machine.CloseAsync();
            }
            CheckConfigurationEditor(configuration, catalog);
            SharedMechanismNullConfigurationChecks.Run();
            await RunSelectionNamesAsync();
            await CheckPageAsync();
        }

        internal static async Task RunSelectionNamesAsync()
        {
            var page = new StationOperatorActionsView(new PageActions());
            Click(page, "共用机构动作"); await Task.Delay(5);
            var choice = Elements<ComboBox>(page).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "选择共用机构");
            choice.ApplyTemplate();
            Require(choice.SelectionBoxItem is string && (string)choice.SelectionBoxItem == "共用机构",
                "机构选择框的显示契约仍是对象/类型名，没有提供机构名称文本。");
            var machine = new TaskMachineConfiguration { MachineId = "Machine01", Name = "名称显示检查",
                SharedMechanisms = new List<TaskSharedMechanismConfiguration> {
                    new TaskSharedMechanismConfiguration { Id = "Shared", Name = "双轴共用平台" },
                    new TaskSharedMechanismConfiguration { Id = "Other", Name = "另一个机构" } } };
            var catalog = new TaskResourceCatalog(new TaskAxisInfo[0], new string[0], new string[0], new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
            Type type = typeof(MotionControl.TaskEngine.Wpf.Editing.TaskConfigurationView).Assembly.GetType("MotionControl.TaskEngine.Wpf.Editing.SharedMechanismConfigurationEditor", true);
            var editor = (UserControl)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic, null,
                new object[] { machine, catalog, new Dictionary<string, string>(), (Func<Action, bool>)(action => false) }, null);
            var configuredChoice = Elements<ComboBox>(editor).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "选择共用机构配置");
            configuredChoice.ApplyTemplate();
            Require(configuredChoice.SelectionBoxItem is string && (string)configuredChoice.SelectionBoxItem == "双轴共用平台",
                "机构配置选择框仍显示配置类型名。");
            configuredChoice.SelectedIndex = 1;
            Require((string)configuredChoice.SelectionBoxItem == "另一个机构", "切换机构时上一个名称覆盖了新选择的显示名。");
        }

        private static void CheckConfigurationEditor(TaskMachineConfiguration machine, TaskResourceCatalog catalog)
        {
            Type type = typeof(MotionControl.TaskEngine.Wpf.Editing.TaskConfigurationView).Assembly.GetType(
                "MotionControl.TaskEngine.Wpf.Editing.SharedMechanismConfigurationEditor", true);
            bool allowed = true;
            Func<Action, bool> change = action => { if (!allowed) return false; action(); return true; };
            var editor = (UserControl)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic, null,
                new object[] { machine, catalog, new Dictionary<string, string>(), change }, null);
            var newName = Elements<TextBox>(editor).Single(box => System.Windows.Automation.AutomationProperties.GetName(box) == "新共用机构名称");
            newName.Text = "新机构"; Click(editor, "新增共用机构");
            Require(machine.SharedMechanisms.Count == 2 && machine.SharedMechanisms.Last().Name == "新机构", "实际配置控件不能新增机构。");
            Elements<CheckBox>(editor).Single(box => Equals(box.Content, "所属工位 · 机构动作")).IsChecked = true;
            Elements<CheckBox>(editor).Single(box => Equals(box.Content, "X")).IsChecked = true;
            type.GetMethod("Capture", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(editor, null);
            var configured = machine.SharedMechanisms.Last();
            Require(configured.Actions.Single().ActionId == "Check" && configured.StationIds.Single() == "Station" && configured.AxisNames.Single() == "X",
                "实际配置控件丢失动作归属或轴关联。");
            allowed = false; newName.Text = "无权新增"; Click(editor, "新增共用机构");
            Require(machine.SharedMechanisms.Count == 2, "配置控件绕过调用方权限门禁。");
        }

        private static string ActivityIssue(TaskOperatorActionSnapshot operation)
        {
            Type launcher = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Tasks.TaskMonitorLauncher", true);
            return (string)launcher.GetMethod("ReadOperatorActionActivityIssue", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { operation });
        }

        private static async Task CheckPageAsync()
        {
            var source = new PageActions();
            var page = new StationOperatorActionsView(source);
            Click(page, "共用机构动作");
            await Task.Delay(30);
            Require(Elements<TextBlock>(page).Any(text => text.Text == "共用机构动作"), "机构分组没有显示。");
            Click(page, "配置共用机构"); Require(source.ConfigureCalls == 1, "机构配置未使用明确的配置入口。");
            Click(page, "所属工位 · 机构动作");
            await Task.Delay(5);
            Require(source.LastStation == "Station" && source.LastAction == "Check", "机构按钮未沿用原工位/动作标识。");
            source.Active = true; Refresh(page); Click(page, "停止设备（所有工位）");
            await Task.Delay(5); Require(source.StopCalls == 1, "机构分组没有走同一整机停止入口。");
            source.Active = false; source.CanStart = false; Refresh(page);
            Require(!Elements<Button>(page).Single(button => Equals(button.Content, "所属工位 · 机构动作")).IsEnabled, "机构分组忽略了共同准入拒绝。");
        }

        private static void Refresh(StationOperatorActionsView page) => typeof(StationOperatorActionsView).GetMethod("Refresh", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(page, new object[] { true });
        private static void Click(DependencyObject root, string content) => Elements<Button>(root).Single(button => Equals(button.Content, content)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        private static IEnumerable<T> Elements<T>(DependencyObject root) where T : DependencyObject
        {
            if (root is T item) yield return item;
            foreach (object child in LogicalTreeHelper.GetChildren(root))
                if (child is DependencyObject dependency)
                    foreach (T descendant in Elements<T>(dependency)) yield return descendant;
        }
        private static async Task Until(Func<bool> done) { var deadline = DateTime.UtcNow.AddSeconds(3); while (!done()) { if (DateTime.UtcNow > deadline) throw new TimeoutException("机构检查等待超时。"); await Task.Delay(2); } }
        private static void Require(bool result, string message) { if (!result) throw new InvalidOperationException(message); }

        private sealed class PageActions : IStationOperatorActions, ISharedMechanismOperatorActions
        {
            internal bool Active, CanStart = true;
            internal int ConfigureCalls, StopCalls;
            internal string LastStation, LastAction;
            public bool CanConfigure => true;
            public StationOperatorActionPageState ReadState() => new StationOperatorActionPageState(new[] {
                new StationOperatorStationDisplay("Station", "所属工位", true, new[] { new StationOperatorButtonDisplay("Check", "机构动作") }) },
                Active ? new StationOperatorRunDisplay("Station", "Check", true, false, "执行中", "等待反馈") : null,
                CanStart && !Active, Active ? "正在执行" : "当前状态", "无操作", CanStart ? null : "当前不能执行");
            public Task LoadCurrentFlowAsync() => Task.CompletedTask;
            public Task RunAsync(string stationId, string actionId, Action progress) { LastStation = stationId; LastAction = actionId; return Task.CompletedTask; }
            public Task StopAsync() { StopCalls++; Active = false; return Task.CompletedTask; }
            public void OpenConfiguration(string stationId = null) { }
            public void OpenSharedMechanismConfiguration(string id = null) { ConfigureCalls++; }
            public void OpenSharedMechanismFeedback(string page, string name = null) { }
            public Task<IReadOnlyList<SharedMechanismDisplay>> ReadSharedMechanismsAsync() => Task.FromResult<IReadOnlyList<SharedMechanismDisplay>>(new[] {
                new SharedMechanismDisplay("Shared", "共用机构", new[] { new SharedMechanismActionDisplay("Station", "Check", "所属工位 · 机构动作", true) },
                    new[] { new SharedMechanismFeedbackDisplay("输入 Origin", "未知", false) }) });
        }
    }
}
