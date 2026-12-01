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
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Operation;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.MachineDevice;
using MotionControl.TaskEngine.Resources;
using MotionControl.TaskEngine.Wpf.Simulation;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>检查运行页发布身份与准备页错误归属，不改变报警、恢复或实际资源证据。</summary>
    internal static class PublicationDisplayIsolationChecks
    {
        internal static async Task RunAsync()
        {
            var failures = new List<Exception>();
            await RunCaseAsync("发布失效撤下工位并按连接保留资源警示",
                BoundTaskLoadChecks.RunPublishedOverviewDisplayIsolationAsync, failures);
            await RunCaseAsync("同来源刷新保留准备错误与现场证据",
                BoundTaskLoadChecks.RunSamePreparationErrorContextAsync, failures);
            await RunCaseAsync("已显示准备错误随准备换代失效",
                BoundTaskLoadChecks.RunCompletedPreparationErrorReplacementAsync, failures);
            await RunCaseAsync("同 Runtime 重连拒绝迟到准备错误",
                () => BoundTaskLoadChecks.RunLatePreparationErrorAsync(true, false), failures);
            await RunCaseAsync("准备定义换代拒绝迟到准备错误",
                () => BoundTaskLoadChecks.RunLatePreparationErrorAsync(false, false), failures);
            await RunCaseAsync("更换 Runtime 拒绝迟到准备错误",
                () => BoundTaskLoadChecks.RunLatePreparationErrorAsync(false, true), failures);
            if (failures.Count != 0) throw new AggregateException("运行与准备页面来源隔离检查失败。", failures);
        }

        private static async Task RunCaseAsync(string name, Func<Task> check, List<Exception> failures)
        {
            try { await check(); Console.WriteLine("[来源隔离通过] " + name); }
            catch (Exception error)
            {
                Console.Error.WriteLine("[来源隔离失败] " + name + "：" + error);
                failures.Add(new InvalidOperationException(name, error));
            }
        }
    }

    /// <summary>复用正式装载检查的内存卡与禁止 IO 夹具，实际装载和运行任务生成资源证据。</summary>
    internal static partial class BoundTaskLoadChecks
    {
        internal static async Task RunPublishedOverviewDisplayIsolationAsync()
        {
            const string id = "PublicationDisplayIsolation";
            const string taskName = "来源隔离资源任务";
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var root = Path.Combine(Path.GetTempPath(), "PublicationDisplay-" + Guid.NewGuid().ToString("N"));
            var store = new MachineConfigurationStore(root);
            var window = new MainWindow();
            var cards = new MotionCardGroup(new[] { new LoadCard() });
            var runtime = new MachineRuntime(cards, new MachineAlarmService(), new SafeCheckSafety());
            runtime.OperatorIdentity = TestIdentity.Engineer();
            var otherRuntime = new MachineRuntime(new MotionCardGroup(new[] { new LoadCard() }),
                new MachineAlarmService(), new SafeCheckSafety());
            var type = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Tasks.TaskMonitorLauncher", true);
            var launcher = Activator.CreateInstance(type, flags, null,
                new object[] { store, id, window, new DeviceActionRegistry(), (Action)(() => { }), null }, null);
            Task Invoke(string name, params object[] arguments) => (Task)type.GetMethod(name, flags).Invoke(launcher, arguments);
            TaskMonitorSession Session() => (TaskMonitorSession)type.GetField("_session", flags).GetValue(launcher);
            var published = type.GetProperty("CurrentPublishedTaskSession", flags);
            Exception failure = null;
            Exception cleanupFailure = null;
            try
            {
                WritePublicationResourceMachine(store, id, taskName);
                await runtime.ConnectAsync(CancellationToken.None);
                await otherRuntime.ConnectAsync(CancellationToken.None);
                Require(runtime.ConnectionSessionId != otherRuntime.ConnectionSessionId,
                    "未建立两个独立控制器连接的检查前提。");
                await Invoke("SetMachineContextAsync", runtime, cards, new NoIo(),
                    new DeviceVariableStore(new DeviceVariableDefinition[0]), new IStationPreparation[0]);
                window.SetTaskMonitorPage((UserControl)launcher);
                window.SetMachineRuntime(runtime);
                window.SetMotionCardConnectionStatus(true);
                await Invoke("LoadTaskSessionAsync");
                var retained = Session();
                Require(retained != null && ReferenceEquals(published.GetValue(launcher), retained),
                    "没有通过正式 Host 装载入口建立有效发布会话。");
                await Invoke("ResetFromHostAsync", true, null);
                await Invoke("RunFromHostAsync", true, null);
                await WaitForPublicationResourceBodyAsync(retained);
                var operations = (TaskMachineOperations)type.GetField("_taskOperations", flags).GetValue(launcher);
                await operations.AbortAsync();
                var resource = retained.TaskDevice.ReadResources().Single();
                Require(resource.State == TaskResourceState.Blocked && resource.TaskName == taskName,
                    "实际资源正文终止后没有生成待核查资源，不能检查资源警示生命周期。");

                var page = (EquipmentOverviewView)typeof(MainWindow).GetField("_equipmentOverviewPage", flags).GetValue(window);
                var safety = (TextBlock)page.FindName("SafetySummaryText");
                var safetyPanel = (FrameworkElement)page.FindName("SafetySummaryPanel");
                IReadOnlyList<StationOverviewData> ReadStations() => (IReadOnlyList<StationOverviewData>)
                    type.GetMethod("ReadStationOverview", flags).Invoke(launcher, null);
                bool FocusStation() => (bool)type.GetMethod("FocusStationByName", flags)
                    .Invoke(launcher, new object[] { "Idle" });
                page.RefreshDisplay();
                // 正式工作台已使用摘要模式，不再重建隐藏工位表；核对供当前报警等页面消费的实际来源及定位入口。
                var stationRows = ReadStations();
                Require(stationRows?.Count == 1 && stationRows[0].Id == "Idle"
                    && safetyPanel.Visibility == Visibility.Visible && safety.Text.Contains(taskName),
                    "有效发布会话没有提供真实工位及资源警示。来源行数=" + (stationRows?.Count.ToString() ?? "null")
                    + "；警示=" + safety.Text + "；警示可见=" + safetyPanel.Visibility
                    + "；状态=" + runtime.State + "；控制入口=" + runtime.ControlOwner);
                Require(FocusStation(), "有效发布工位不能定位，未建立定位失效的检查前提。");

                runtime.ConfigurePreparations(new[] { new CheckPreparation("replacement") });
                Require(published.GetValue(launcher) == null, "准备版本变化没有撤销旧任务的发布资格。");
                page.RefreshDisplay();
                stationRows = ReadStations();
                bool oldStationsRemoved = stationRows == null || stationRows.Count == 0;
                bool oldLocationRejected = !FocusStation();
                bool warningRetained = safetyPanel.Visibility == Visibility.Visible && safety.Text.Contains(taskName);
                bool resourceRetained = retained.TaskDevice.ReadResources().Single().State == TaskResourceState.Blocked;

                // Host 查看另一个真实连接时，原会话仍保留资源；摘要不能跟到新设备。
                window.SetMachineRuntime(otherRuntime);
                page.RefreshDisplay();
                bool otherConnectionRejected = !safety.Text.Contains(taskName);
                window.SetMachineRuntime(runtime);
                page.RefreshDisplay();
                bool originalConnectionRestored = safetyPanel.Visibility == Visibility.Visible && safety.Text.Contains(taskName);
                Require(oldStationsRemoved && oldLocationRejected && warningRetained && resourceRetained
                    && otherConnectionRejected && originalConnectionRestored,
                    "RED: 发布与资源证据生命周期混用。旧工位撤下=" + oldStationsRemoved
                    + "；旧定位拒绝=" + oldLocationRejected + "；原连接资源警示保留=" + warningRetained
                    + "；真实隔离仍保留=" + resourceRetained + "；其他连接拒绝摘要=" + otherConnectionRejected
                    + "；切回原连接恢复警示=" + originalConnectionRestored);
            }
            catch (Exception error) { failure = error; }
            finally
            {
                try
                {
                    window.SetMachineRuntime(runtime);
                    var session = Session();
                    if (session != null)
                    {
                        await session.Machine.AbortAsync();
                        // 夹具只有命名区域与延时，未配置轴或输出；任务已退出后显式确认该测试资源。
                        foreach (var resource in session.TaskDevice.ReadResources().Where(item => item.State == TaskResourceState.Blocked).ToArray())
                            Require(session.TaskDevice.TryRecoverResources(resource.RequestId,
                                "隔离检查收尾：延时任务已退出，本命名区域没有轴、输出或物料，已核对实际测试资源。", out string reason), reason);
                        try { await Invoke("CloseTaskSessionAsync", false); }
                        catch (Exception error) when (Session() == null && error.ToString().Contains("准备配置"))
                        { /* 测试已安装新准备定义，正式关闭应保留它并报告旧定义未恢复。 */ }
                    }
                    window.SetMachineRuntime(null);
                    if (runtime.State != MachineRunState.Disconnected) await runtime.DisconnectAsync(CancellationToken.None);
                    if (otherRuntime.State != MachineRunState.Disconnected) await otherRuntime.DisconnectAsync(CancellationToken.None);
                    window.Close();
                    string temp = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    Require(Path.GetFullPath(root).StartsWith(temp, StringComparison.OrdinalIgnoreCase), "测试目录不在临时目录内，拒绝清理。");
                    if (Directory.Exists(root)) Directory.Delete(root, true);
                }
                catch (Exception error) { cleanupFailure = error; }
            }
            if (cleanupFailure != null) throw new AggregateException("来源隔离检查收尾未确认，保留证据目录：" + root,
                failure == null ? new[] { cleanupFailure } : new[] { failure, cleanupFailure });
            if (failure != null) throw new InvalidOperationException("正式发布总览来源隔离未通过。", failure);
        }

        internal static async Task RunSamePreparationErrorContextAsync()
        {
            const string marker = "同一准备来源的配置读取失败";
            var alarms = new MachineAlarmService();
            var runtime = CreatePreparationDisplayRuntime(alarms);
            await runtime.ConnectAsync(CancellationToken.None);
            var page = new EquipmentPreparationView(() => Task.FromException(new IOException(marker)), null);
            page.SetRuntime(runtime);
            try
            {
                await SubmitPreparationDisplayAsync(page);
                Require(PreparationDisplayContainsError(page, marker), "配置读取失败未显示在错误摘要和完整诊断中。");
                page.SetLanguage("en-US");
                page.SetLanguage("zh-CN");
                Require(PreparationDisplayContainsError(page, marker), "普通只读刷新清除了仍属于当前来源的准备错误。");
                await AssertPreparationEvidencePreservedAsync(page, runtime, alarms);
            }
            finally { page.SetRuntime(null); await runtime.DisconnectAsync(CancellationToken.None); }
        }

        internal static async Task RunCompletedPreparationErrorReplacementAsync()
        {
            const string marker = "上一准备版本已显示的配置错误";
            var alarms = new MachineAlarmService();
            var runtime = CreatePreparationDisplayRuntime(alarms);
            await runtime.ConnectAsync(CancellationToken.None);
            var page = new EquipmentPreparationView(() => Task.FromException(new IOException(marker)), null);
            page.SetRuntime(runtime);
            try
            {
                await SubmitPreparationDisplayAsync(page);
                Require(PreparationDisplayContainsError(page, marker), "没有建立已显示旧准备错误的检查前提。");
                runtime.ConfigurePreparations(new[] { new CheckPreparation("replacement") });
                page.SetLanguage("zh-CN");
                Require(!PreparationDisplayHasMarker(page, marker), "RED: 准备定义换代后仍显示上一版本的错误或完整诊断。");
                await AssertPreparationEvidencePreservedAsync(page, runtime, alarms);
            }
            finally { page.SetRuntime(null); await runtime.DisconnectAsync(CancellationToken.None); }
        }

        internal static async Task RunLatePreparationErrorAsync(bool reconnect, bool replaceRuntime)
        {
            const string marker = "旧准备命令的迟到读取失败";
            var alarms = new MachineAlarmService();
            var runtime = CreatePreparationDisplayRuntime(alarms);
            await runtime.ConnectAsync(CancellationToken.None);
            var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            bool entered = false;
            var page = new EquipmentPreparationView(() => { entered = true; return pending.Task; }, null);
            page.SetRuntime(runtime);
            Task command = SubmitPreparationDisplayAsync(page);
            MachineRuntime next = null;
            try
            {
                Require(entered && !command.IsCompleted, "没有挂起实际准备命令的配置读取，不能检查迟到错误。");
                if (replaceRuntime)
                {
                    next = CreatePreparationDisplayRuntime(new MachineAlarmService());
                    await next.ConnectAsync(CancellationToken.None);
                    page.SetRuntime(next);
                }
                else if (reconnect)
                {
                    Guid? original = runtime.ConnectionSessionId;
                    await runtime.DisconnectAsync(CancellationToken.None);
                    await runtime.ConnectAsync(CancellationToken.None);
                    Require(original != runtime.ConnectionSessionId, "重连没有建立新的连接身份。");
                }
                else runtime.ConfigurePreparations(new[] { new CheckPreparation("replacement") });
                page.SetLanguage("zh-CN");
                pending.SetException(new IOException(marker));
                await command;
                Require(!PreparationDisplayHasMarker(page, marker), "RED: 来源已经变化，旧准备命令的迟到异常仍进入当前摘要或诊断。");
                await AssertPreparationEvidencePreservedAsync(page, replaceRuntime ? next : runtime,
                    replaceRuntime ? (MachineAlarmService)next.AlarmService : alarms);
            }
            finally
            {
                pending.TrySetException(new IOException("结束隔离检查中的未完成读取。"));
                await command;
                page.SetRuntime(null);
                if (next != null) await next.DisconnectAsync(CancellationToken.None);
                await runtime.DisconnectAsync(CancellationToken.None);
            }
        }

        private static MachineRuntime CreatePreparationDisplayRuntime(MachineAlarmService alarms)
        {
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { new LoadCard() }), alarms, new SafeCheckSafety());
            runtime.OperatorIdentity = TestIdentity.Engineer();
            runtime.ConfigurePreparations(new[] { new CheckPreparation("original") });
            return runtime;
        }

        private static Task SubmitPreparationDisplayAsync(EquipmentPreparationView page)
            => (Task)typeof(EquipmentPreparationView).GetMethod("PrepareAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(page, new object[] { null });

        private static bool PreparationDisplayContainsError(EquipmentPreparationView page, string marker)
            => ((TextBlock)page.FindName("ErrorText")).Text.Contains(marker)
                && ((TextBox)page.FindName("DiagnosticText")).Text.Contains(marker);

        private static bool PreparationDisplayHasMarker(EquipmentPreparationView page, string marker)
            => ((TextBlock)page.FindName("ErrorText")).Text.Contains(marker)
                || ((TextBox)page.FindName("DiagnosticText")).Text.Contains(marker);

        private static async Task AssertPreparationEvidencePreservedAsync(EquipmentPreparationView page, MachineRuntime runtime,
            MachineAlarmService alarms)
        {
            const string recovery = "来源隔离检查保留的现场恢复原因";
            const string code = "DISPLAY_CONTEXT_STOP";
            alarms.ReportCondition(new MachineAlarmDefinition(code, "来源隔离检查停机条件",
                MachineAlarmKind.StopMachine, "核对现场", "解除后复位"), "准备显示检查", true, "保留报警记录");
            var record = alarms.Alarms.Single(alarm => alarm.Definition.Code == code);
            // 正式入口只允许在连接前建立恢复门禁；命令已结束且没有轴/IO 后先正常断连。
            await runtime.DisconnectAsync(CancellationToken.None);
            runtime.SetRecoveryBlockReason(recovery);
            page.SetLanguage("zh-CN");
            Require(runtime.RecoveryBlockReason == recovery && alarms.HasLatchedStopAlarm
                && alarms.Alarms.Any(alarm => ReferenceEquals(alarm, record)),
                "清理页面缓存时删除或替换了 Runtime 恢复原因或锁存报警证据。");
        }

        private static async Task WaitForPublicationResourceBodyAsync(TaskMonitorSession session)
        {
            var elapsed = Stopwatch.StartNew();
            while (elapsed.Elapsed < TimeSpan.FromSeconds(5))
            {
                if (session.TaskDevice.ReadResources().Any(resource => resource.State == TaskResourceState.Held)
                    && session.Machine.GetSnapshot().Stations.Any(station => station.Run?.Nodes
                        .Any(node => node.NodeId == "hold" && node.State == TaskNodeState.Waiting) == true)) return;
                await Task.Delay(10);
            }
            throw new InvalidOperationException("实际发布任务未在时限内进入资源持有正文。");
        }

        private static void WritePublicationResourceMachine(MachineConfigurationStore store, string id, string taskName)
        {
            WriteMachine(store, id);
            var definition = new TaskDefinition
            {
                TaskId = "Idle", Name = taskName, Revision = 2,
                Root = new SequenceNode { Id = "root", Name = "资源隔离显示检查", Children = new List<TaskNode>
                {
                    new ResourceScopeNode { Id = "scope", Name = "命名区域", Resources = new List<string> { "DisplayZone" },
                        Body = new SequenceNode { Id = "body", Name = "持有区域", Children = new List<TaskNode>
                        { new DelayNode { Id = "hold", Name = "等待终止", Milliseconds = 10000 } } } }
                } }
            };
            File.WriteAllText(Path.Combine(store.GetMachineDirectory(id), "Tasks", "Idle.json"), TaskDefinitionJson.Serialize(definition));
            var configuration = new TaskMachineConfiguration
            {
                MachineId = id, Name = "发布显示隔离检查", Revision = 2, NamedResources = new List<string> { "DisplayZone" },
                Stations = new List<StationTaskConfiguration>
                { new StationTaskConfiguration { StationId = "Idle", Name = taskName, TaskId = "Idle", Mode = StationTaskMode.Once } }
            };
            new TaskMachineConfigurationStore(store).Save(id, configuration, new[] { definition },
                new TaskResourceCatalogLoader(store).Load(id, configuration.NamedResources));
        }
    }
}
