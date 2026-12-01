using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Contracts.Safety;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Operation;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device.InMemory;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Monitoring;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Wpf.Views;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>多模组准备定位和独立机构并行等待的只读呈现检查，不执行真实轴或 IO。</summary>
    internal static class MultiDeviceOperatorGuidanceChecks
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        internal static async Task RunAsync()
        {
            var failures = new List<Exception>();
            await CaseAsync("共用机构按准备标识定位且不执行", PreparationNavigationAsync, failures);
            await CaseAsync("并行独立操作保留全部等待及未知", ParallelOperationAsync, failures);
            await CaseAsync("首次准备后提示普通复位", () => StartGuidanceAsync(0), failures);
            await CaseAsync("手动已复位仍要求切自动", () => StartGuidanceAsync(1), failures);
            await CaseAsync("自动且真正就绪才显示通过", () => StartGuidanceAsync(2), failures);
            await CaseAsync("真实报警优先于模式提示", () => StartGuidanceAsync(3), failures);
            await CaseAsync("同连接停稳保步复位免重复确认", RetainedStopResetChecks.SameSessionAsync, failures);
            await CaseAsync("资源未知与换连接保留核查", RetainedStopResetChecks.UnknownAndReconnectAsync, failures);
            await CaseAsync("停止失败不自动确认复位", RetainedStopResetChecks.FailedStopAsync, failures);
            if (failures.Count != 0) throw new AggregateException("多设备操作员提示检查失败。", failures);
        }

        private static async Task CaseAsync(string name, Func<Task> check, List<Exception> failures)
        {
            try { await check(); Console.WriteLine("[操作员通过] " + name); }
            catch (Exception error) { failures.Add(new InvalidOperationException(name, error)); }
        }

        private static Task PreparationNavigationAsync()
        {
            var card = new GuardCard { IsConnected = true };
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }), new MachineAlarmService(), new GuardSafety());
            var feeder = new Preparation("FeedReady", "上料机械手准备");
            var clamp = new Preparation("ClampReady", "夹具气路准备");
            var window = new MainWindow();
            try
            {
                runtime.ConfigurePreparations(new[] { feeder, clamp });
                runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
                window.SetMachineRuntime(runtime);
                var page = (EquipmentPreparationView)typeof(MainWindow).GetField("_equipmentPreparationPage", Private).GetValue(window);
                var grid = (DataGrid)page.FindName("StationsGrid");
                var search = (TextBox)page.FindName("PreparationSearchBox");
                grid.SelectedItem = grid.Items.Cast<object>().Single(row => Id(row) == feeder.StationId);
                search.Text = feeder.StationName;
                typeof(MainWindow).GetMethod("ShowSharedMechanismFeedback", Private)
                    .Invoke(window, new object[] { "设备准备", clamp.StationId });
                Require(((TextBlock)page.FindName("PreparationDetailHeadingText")).Text == clamp.StationName,
                    "关联准备标识被丢弃，仍显示原模组而非共用机构关联项。");
                Require(grid.SelectedItem == null && ((TextBlock)page.FindName("PreparationSelectionOutsideFilterText")).Visibility == Visibility.Visible,
                    "关联项在筛选之外时未明确提示，或暗改了操作员筛选。");
                search.Clear();
                Require(Id(grid.SelectedItem) == clamp.StationId, "清除筛选后未恢复关联准备项的选中状态。");
                var focus = typeof(EquipmentPreparationView).GetMethod("FocusPreparationById", BindingFlags.Public | BindingFlags.Instance);
                Require(focus != null, "没有清晰的只读准备定位入口。");
                Require(!(bool)focus.Invoke(page, new object[] { "已删除的准备项" }) && Id(grid.SelectedItem) == clamp.StationId,
                    "失效准备引用改选了另一个模组。");
                runtime.InvalidateConnectionSessionOnLoss();
                Require(!(bool)focus.Invoke(page, new object[] { feeder.StationId }), "断连后仍按旧准备记录定位。");
                Require(feeder.ExecuteCalls == 0 && clamp.ExecuteCalls == 0 && card.Calls == 0,
                    "只读导航执行了准备或硬件动作。");
            }
            finally
            {
                window.SetMachineRuntime(null); window.Close();
                card.IsConnected = false;
                runtime.DisconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            }
            return Task.CompletedTask;
        }

        private static string Id(object row) => row == null ? null : (string)row.GetType().GetProperty("Id").GetValue(row);

        /// <summary>用正式 Host 的 readiness 与顶栏提示入口核对同一份当前来源；无轴、无输出。</summary>
        private static async Task StartGuidanceAsync(int stage)
        {
            var card = new GuardCard { IsConnected = true };
            var alarms = new MachineAlarmService();
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }), alarms, new IdleSafety());
            runtime.OperatorIdentity = TestIdentity.Engineer();
            var window = new MainWindow();
            TaskMonitorSession session = null;
            try
            {
                runtime.ConfigurePreparations(new[] { new Preparation("PneumaticReady", "夹具气路准备") });
                runtime.ConfigurePanelMode("screen", "both");
                await runtime.ConnectAsync(CancellationToken.None);
                await runtime.SelectPanelModeAsync(PanelMode.Manual, runtime.CaptureOperatorPermission(IdentityPermission.Run), CancellationToken.None);
                await runtime.PrepareAsync(null, CancellationToken.None);
                session = (TaskMonitorSession)typeof(TaskStationProviderChecks).GetMethod("CreatePublishedSession", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { runtime });
                Type type = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Tasks.TaskMonitorLauncher", true);
                object launcher = Activator.CreateInstance(type, Private, null, new object[] {
                    new MachineConfigurationStore(Path.Combine(Path.GetTempPath(), "ReadinessGuidance-" + Guid.NewGuid().ToString("N"))),
                    "Machine01", window, new DeviceActionRegistry(), (Action)(() => { }), null }, null);
                type.GetField("_runtime", Private).SetValue(launcher, runtime);
                type.GetField("_motionCards", Private).SetValue(launcher, runtime.MotionCards);
                type.GetField("_session", Private).SetValue(launcher, session);
                type.GetField("_publishedPreparationVersion", Private).SetValue(launcher, runtime.PreparationConfigurationVersion);
                type.GetField("_monitor", Private).SetValue(launcher, new TaskMonitorView(session));
                window.SetTaskMonitorPage((UserControl)launcher);
                window.SetMachineRuntime(runtime); window.SetMotionCardConnectionStatus(true);
                if (stage > 0) await session.Machine.ResetAsync();
                if (stage == 2)
                {
                    // 从正式面板切模式，检查点击返回时已同步页面；不能等待时钟刷新才纠正。
                    var selectMode = typeof(MainWindow).GetMethod("SelectPanelModeAsync", Private);
                    var preparation = (EquipmentPreparationView)typeof(MainWindow).GetField("_equipmentPreparationPage", Private).GetValue(window);
                    await (Task)selectMode.Invoke(window, new object[] { PanelMode.Auto });
                    Require(((TextBlock)preparation.FindName("SummaryText")).Text.Contains("通过"),
                        "切到自动后未立即同步准备页启动条件。");
                    await (Task)selectMode.Invoke(window, new object[] { PanelMode.Manual });
                    Require(!((TextBlock)preparation.FindName("SummaryText")).Text.Contains("通过")
                        && ((TextBlock)preparation.FindName("GuidanceText")).Text.Contains("自动"),
                        "切回手动后仍保留可启动的旧准备结论。");
                    await (Task)selectMode.Invoke(window, new object[] { PanelMode.Auto });
                }
                if (stage == 3)
                    alarms.ReportCondition(new MotionControl.Framework.Contracts.Alarms.MachineAlarmDefinition(
                        "DOOR_OPEN", "安全门打开", MotionControl.Framework.Contracts.Alarms.MachineAlarmKind.StopMachine), "门禁", true, "当前门禁反馈有效");
                await (Task)typeof(MainWindow).GetMethod("RefreshAutomaticStartReadinessAsync", Private).Invoke(window, null);
                var page = (EquipmentPreparationView)typeof(MainWindow).GetField("_equipmentPreparationPage", Private).GetValue(window);
                string summary = ((TextBlock)page.FindName("SummaryText")).Text;
                string guidance = ((TextBlock)page.FindName("GuidanceText")).Text;
                string panel = (string)typeof(MainWindow).GetMethod("PanelStartIssue", Private).Invoke(window, null);
                if (stage == 0)
                    Require(runtime.State == MachineRunState.Ready && session.Machine.GetSnapshot().State == TaskMachineState.NeedsReset
                        && alarms.Alarms.Count == 0 && guidance.Contains("复位") && !guidance.Contains("报警") && panel == guidance,
                        "首次准备后仍用报警处理指导普通复位，或页内与顶栏提示不一致：" + summary + " / " + guidance + " / " + panel);
                else if (stage == 1)
                    Require(runtime.PanelMode == PanelMode.Manual && session.Machine.GetSnapshot().State == TaskMachineState.Ready
                        && !summary.Contains("通过") && guidance.Contains("自动") && panel == guidance,
                        "Manual模式已复位却将准备页显示为启动通过，或提示不一致：" + summary + " / " + guidance + " / " + panel);
                else if (stage == 2)
                    Require(runtime.PanelMode == PanelMode.Auto && string.IsNullOrWhiteSpace(panel) && summary.Contains("通过"),
                        "Auto且任务和设备就绪时未显示通过：" + summary + " / " + panel);
                else
                    Require(runtime.State == MachineRunState.Alarmed && alarms.HasLatchedStopAlarm && summary.Contains("报警")
                        && !summary.Contains("通过") && panel != null && !panel.Contains("切到自动") && (panel.Contains("报警") || panel.Contains("故障")),
                        "真实停机报警被切换模式提示遮盖：" + summary + " / " + panel);
                Require(card.Calls == 0, "启动提示观察调用了真实卡入口。");
            }
            finally
            {
                if (session != null) await session.Machine.CloseAsync();
                window.SetMachineRuntime(null); window.Close();
                card.IsConnected = false;
                await runtime.DisconnectAsync(CancellationToken.None);
            }
        }

        private sealed class IdleSafety : IMachineSafetyStatus
        { public Task<bool> ReadEmergencyStopActiveAsync(CancellationToken token) => Task.FromResult(false); }

        private static async Task ParallelOperationAsync()
        {
            var catalog = new TaskResourceCatalog(new TaskAxisInfo[0], new[] { "夹紧到位", "真空到位" }, new string[0],
                new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0], alarmCodes: new[] { "WAIT_CLAMP", "WAIT_VACUUM" });
            var device = new InMemoryTaskDevice(catalog);
            device.SetInput("夹紧到位", false); device.SetInput("真空到位", null);
            var definition = new TaskDefinition
            {
                TaskId = "ClampAndVacuum", Name = "夹具和吸盘准备", Revision = 1,
                Root = new SequenceNode { Id = "root", Name = "准备任务", Children = new List<TaskNode>
                { new ParallelGroupNode { Id = "both", Name = "同时确认两种夹持", Branches = new List<TaskNode>
                {
                    new SequenceNode { Id = "clamp-branch", Name = "夹具支路", Children = new List<TaskNode>
                    { new WaitInputNode { Id = "clamp", Name = "等待夹紧到位", InputName = "夹紧到位", Expected = true, TimeoutMs = 30000,
                        TimeoutAlarmCodes = new List<string> { "WAIT_CLAMP" } } } },
                    new SequenceNode { Id = "vacuum-branch", Name = "吸盘支路", Children = new List<TaskNode>
                    { new WaitInputNode { Id = "vacuum", Name = "等待真空到位", InputName = "真空到位", Expected = true, TimeoutMs = 30000,
                        TimeoutAlarmCodes = new List<string> { "WAIT_VACUUM" } } } }
                } } } }
            };
            TaskRun run = new TaskExecutionEngine().Start(definition, device);
            try
            {
                await UntilAsync(() => run.GetSnapshot().Nodes.Count(node => node.State == TaskNodeState.Waiting
                    && (node.NodeId == "clamp" || node.NodeId == "vacuum") && node.Diagnostics != null) == 2);
                var project = typeof(TaskStationOperationProjection).GetMethod("ReadOperatorAction", BindingFlags.Public | BindingFlags.Static);
                Require(project != null, "独立工位操作没有复用完整等待投影，仍只能显示最后一个节点。");
                StationOperationStatus Read() => (StationOperationStatus)project.Invoke(null, new object[] { "Pneumatic", "夹具气路", run.GetSnapshot() });
                var status = Read();
                Require(status.WaitItems.Count == 2 && status.StepId == null && status.StepName.Contains("夹紧") && status.StepName.Contains("真空"),
                    "并行独立操作被缩成唯一工步或丢失了一个等待对象。");
                Require(status.WaitItems.Single(item => item.ObjectId == "夹紧到位").Actual != null
                    && status.WaitItems.Single(item => item.ObjectId == "真空到位").Actual == null
                    && status.WaitItems.Single(item => item.ObjectId == "真空到位").Quality == StationValueQuality.Unknown,
                    "未知采样被当成无效反馈，或有效采样被丢失。");
                device.SetInput("夹紧到位", true);
                await UntilAsync(() => run.GetSnapshot().Nodes.Any(node => node.NodeId == "clamp" && node.State == TaskNodeState.Completed));
                status = Read();
                Require(status.WaitItems.Count == 1 && status.WaitItems[0].ObjectId == "真空到位" && status.StepId == "vacuum",
                    "一支完成后仍显示旧等待，或剩余独立等待的唯一工步丢失。");
                device.SetInput("真空到位", true);
                await run.Completion;
                Require(Read().State == StationOperationState.Completed, "独立任务完成后状态投影不一致。");
            }
            finally { run.Cancel(); await run.Completion; }
        }

        private static async Task UntilAsync(Func<bool> done)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(4);
            while (!done()) { if (DateTime.UtcNow > deadline) throw new TimeoutException("等待实际任务节点超时。"); await Task.Delay(5); }
        }

        private static void Require(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        private sealed class Preparation : IStationPreparation, IPreparationActionPreview
        {
            internal Preparation(string id, string name) { StationId = id; StationName = name; }
            public string StationId { get; }
            public string StationName { get; }
            public IReadOnlyCollection<string> Dependencies => new string[0];
            public IReadOnlyList<string> PreparationActions => new[] { StationName + "：核对机构反馈" };
            internal int ExecuteCalls;
            public Task ValidateStartAsync(CancellationToken token) => Task.CompletedTask;
            public Task ValidateReadyAsync(CancellationToken token) => Task.CompletedTask;
            public Task ExecuteAsync(IProgress<StationPreparationProgress> progress, CancellationToken token)
            { ExecuteCalls++; return Task.CompletedTask; }
        }
    }
}
