using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Safety;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.Host.Wpf;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.MachineDevice;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Wpf.Views;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>以真实停止、复位和正式面板入口检查保步复位；设备端口拒绝所有 IO，目录无轴。</summary>
    internal static class RetainedStopResetChecks
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

        internal static async Task SameSessionAsync()
        {
            var card = new GuardCard { IsConnected = true };
            var runtime = CreateRuntime(card);
            var host = new MainWindow();
            TaskMonitorSession session = null;
            try
            {
                await runtime.ConnectAsync(CancellationToken.None);
                await runtime.ResetAsync(CancellationToken.None);
                var catalog = new TaskResourceCatalog(new TaskAxisInfo[0], new string[0], new string[0],
                    new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
                var device = new MachineTaskDevice(catalog, runtime.MotionCards, new NoIo(),
                    new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value);
                var task = new TaskDefinition { TaskId = "Hold", Name = "保留当前等待", Revision = 1,
                    Root = new SequenceNode { Id = "root", Name = "等待", TimeoutMs = 120000, Children = new List<TaskNode>
                    { new DelayNode { Id = "retained-wait", Name = "保留的工艺等待", Milliseconds = 60000, TimeoutMs = 120000 } } } };
                var machine = new TaskMachineConfiguration { MachineId = "Machine01", Name = "保步复位", Revision = 1,
                    Stations = new List<StationTaskConfiguration> { new StationTaskConfiguration {
                        StationId = "Clamp", Name = "夹具气路工位", TaskId = task.TaskId, Mode = StationTaskMode.Once } } };
                session = new TaskMonitorSession(machine, new[] { task }, device, "无轴无IO的正式绑定会话", false, runtime.AlarmService);
                session.Publish("Machine01");
                var operations = device.CreateOperations(session.Machine);
                SetLauncher(host, runtime, session, operations);
                await operations.ResetAsync();
                await operations.StartAsync();
                await UntilAsync(() => session.Machine.GetSnapshot().Stations[0].Run != null);
                await runtime.StopPanelAsync(CancellationToken.None);
                var before = session.Machine.GetSnapshot();
                string runId = before.Stations[0].Run.RunId;
                Require(runtime.State == MachineRunState.Stopped && before.State == TaskMachineState.Paused,
                    "前置条件未形成同会话已停稳且保留工步的状态。");
                bool askedAgain = await ClickResetAsync(host);
                var after = session.Machine.GetSnapshot();
                Require(!askedAgain, "同连接已确认停稳、任务暂停及资源可确认的普通复位仍要求重复确认。");
                Require(runtime.State == MachineRunState.Ready && !runtime.ProductionStopReviewRequired
                    && after.State == TaskMachineState.Ready && after.Stations[0].Run.RunId == runId
                    && after.Stations[0].CompletedCycles == before.Stations[0].CompletedCycles,
                    "普通复位启动了任务、清除了原工步或没有完成原复位入口：Runtime=" + runtime.State
                    + "，Task=" + after.State + "，提示=" + ((TextBlock)host.FindName("PanelNotice")).Text);
                Require(card.Calls == 0, "普通复位触发了卡连接或断开。");
            }
            finally
            {
                if (session != null) await session.Machine.CloseAsync();
                host.SetMachineRuntime(null); host.Close(); card.IsConnected = false;
                await runtime.DisconnectAsync(CancellationToken.None);
            }
        }

        internal static async Task UnknownAndReconnectAsync()
        {
            var card = new GuardCard { IsConnected = true };
            var runtime = CreateRuntime(card);
            var owner = new PauseOwner();
            var host = new MainWindow();
            try
            {
                await StartOwnerAsync(runtime, owner);
                await runtime.StopPanelAsync(CancellationToken.None);
                host.SetMachineRuntime(runtime); host.SetMotionCardConnectionStatus(true);
                owner.Resources = TaskResourceRecoveryState.Unknown;
                typeof(MainWindow).GetMethod("UpdateMachineStateDisplay", Private).Invoke(host, null);
                var header = (TextBlock)host.FindName("HeaderMessage");
                Require(header.Text.Contains("已停止") && header.Text.Contains("资源待核查")
                    && (header.ToolTip as string)?.Contains("轴停稳") == true,
                    "停止后资源未知时，顶部仍错误宣称资源已收尾或未提示轴停稳与资源核查。");
                Require(!ReadStopFact(runtime), "资源未知仍被视为当前已确认停止。");
                Require(await ClickResetAsync(host) && runtime.State == MachineRunState.Stopped,
                    "资源未知的停止被自动确认并复位。");
                owner.Resources = TaskResourceRecoveryState.Clear;
                typeof(MainWindow).GetMethod("UpdateMachineStateDisplay", Private).Invoke(host, null);
                Require(header.Text.Contains("已停止") && !header.Text.Contains("资源待核查")
                    && !(runtime.StateReason ?? "").Contains("资源已收尾"),
                    "资源已清后顶部仍显示待核查，或 Runtime 继续宣称未核验的资源已收尾。");
                owner.ThrowPauseRead = true;
                Require(!ReadStopFact(runtime), "暂停确认读取失败被当成成功。");
                owner.ThrowPauseRead = false;
                runtime.ReleaseTaskEngineControl(owner);
                Guid? previous = runtime.ConnectionSessionId;
                card.IsConnected = false;
                await runtime.DisconnectAsync(CancellationToken.None);
                card.IsConnected = true;
                await runtime.ConnectAsync(CancellationToken.None);
                Require(runtime.ConnectionSessionId != previous && runtime.ProductionStopReviewRequired && !ReadStopFact(runtime),
                    "重连沿用了旧会话已确认停止的事实。");
                Require(await ClickResetAsync(host) && runtime.State == MachineRunState.ResetRequired,
                    "换连接后的核查要求被普通复位自动解除。");
                Require(card.Calls == 0, "核查场景意外访问卡生命周期。");
            }
            finally
            {
                if (runtime.IsTaskEngineControlClaimed) runtime.ReleaseTaskEngineControl(owner);
                host.SetMachineRuntime(null); host.Close(); card.IsConnected = false;
                await runtime.DisconnectAsync(CancellationToken.None);
            }
        }

        internal static async Task FailedStopAsync()
        {
            var card = new GuardCard { IsConnected = true };
            var runtime = CreateRuntime(card);
            var owner = new PauseOwner { StopError = new InvalidOperationException("设备动作停止失败") };
            var host = new MainWindow();
            try
            {
                await StartOwnerAsync(runtime, owner);
                bool failed = false;
                try { await runtime.StopPanelAsync(CancellationToken.None); }
                catch (Exception error) when (error.ToString().Contains("设备动作停止失败")) { failed = true; }
                Require(failed && runtime.State == MachineRunState.Alarmed && runtime.ProductionStopReviewRequired,
                    "停止失败前置条件未成立。");
                host.SetMachineRuntime(runtime); host.SetMotionCardConnectionStatus(true);
                Require(!ReadStopFact(runtime), "停止失败被当成已确认停稳。");
                Require(await ClickResetAsync(host) && runtime.State == MachineRunState.Alarmed,
                    "停止失败后自动确认复位或错误进入就绪。");
            }
            finally
            {
                // 故障已留证后再次走真实停止入口，解除测试中的顶栏停止未收尾标志。
                await runtime.StopPanelAsync(CancellationToken.None);
                if (runtime.IsTaskEngineControlClaimed) runtime.ReleaseTaskEngineControl(owner);
                host.SetMachineRuntime(null); host.Close(); card.IsConnected = false;
                await runtime.DisconnectAsync(CancellationToken.None);
            }
        }

        private static MachineRuntime CreateRuntime(GuardCard card)
        {
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }), new MachineAlarmService(), new IdleSafety());
            runtime.OperatorIdentity = TestIdentity.Engineer();
            return runtime;
        }

        private static async Task StartOwnerAsync(MachineRuntime runtime, PauseOwner owner)
        {
            await runtime.ConnectAsync(CancellationToken.None);
            await runtime.ResetAsync(CancellationToken.None);
            await runtime.AcquireTaskEngineControlAsync(owner, CancellationToken.None);
            await runtime.BeginTaskEngineRunAsync(CancellationToken.None);
            runtime.ConfirmTaskEngineProductionStarted();
        }

        private static bool ReadStopFact(MachineRuntime runtime)
        {
            var property = typeof(MachineRuntime).GetProperty("IsCurrentProductionStopConfirmed");
            Require(property != null, "缺少由Runtime现有停止状态提供的只读确认事实。");
            return (bool)property.GetValue(runtime);
        }

        /// <summary>触发实际复位事件，观察是否打开确认；打开时取消，避免测试替操作员核查未知状态。</summary>
        private static async Task<bool> ClickResetAsync(MainWindow host)
        {
            var confirmation = (UIElement)host.FindName("PanelConfirmation");
            typeof(MainWindow).GetMethod("MachineResetButton_Click", Private).Invoke(host,
                new object[] { host.FindName("MachineResetButton"), new RoutedEventArgs() });
            bool Busy() => (bool)typeof(MainWindow).GetField("_isResetting", Private).GetValue(host);
            await UntilAsync(() => !Busy() || confirmation.Visibility == Visibility.Visible);
            bool asked = confirmation.Visibility == Visibility.Visible;
            if (asked) typeof(MainWindow).GetMethod("FinishPanelConfirmation", Private).Invoke(host, new object[] { false, false });
            await UntilAsync(() => !Busy());
            return asked;
        }

        private static void SetLauncher(MainWindow host, MachineRuntime runtime, TaskMonitorSession session, TaskMachineOperations operations)
        {
            Type type = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Tasks.TaskMonitorLauncher", true);
            object launcher = Activator.CreateInstance(type, Private, null, new object[] {
                new MachineConfigurationStore(Path.Combine(Path.GetTempPath(), "RetainedReset-" + Guid.NewGuid().ToString("N"))),
                "Machine01", host, new DeviceActionRegistry(), (Action)(() => { }), null }, null);
            type.GetField("_runtime", Private).SetValue(launcher, runtime);
            type.GetField("_motionCards", Private).SetValue(launcher, runtime.MotionCards);
            type.GetField("_session", Private).SetValue(launcher, session);
            type.GetField("_taskOperations", Private).SetValue(launcher, operations);
            type.GetField("_publishedPreparationVersion", Private).SetValue(launcher, runtime.PreparationConfigurationVersion);
            type.GetField("_monitor", Private).SetValue(launcher, new TaskMonitorView(session));
            host.SetTaskMonitorPage((UserControl)launcher);
            host.SetMachineRuntime(runtime); host.SetMotionCardConnectionStatus(true);
        }

        private static async Task UntilAsync(Func<bool> done)
        {
            DateTime deadline = DateTime.UtcNow.AddSeconds(4);
            while (!done()) { if (DateTime.UtcNow > deadline) throw new TimeoutException("等待复位检查收尾超时。"); await Task.Delay(5); }
        }

        private static void Require(bool condition, string reason) { if (!condition) throw new InvalidOperationException(reason); }
        private sealed class IdleSafety : IMachineSafetyStatus
        { public Task<bool> ReadEmergencyStopActiveAsync(CancellationToken token) => Task.FromResult(false); }
        private sealed class NoIo : ILogicalIo
        {
            public Task<bool> ReadInputAsync(string name, CancellationToken token) => throw new InvalidOperationException("测试不允许读输入。");
            public Task<bool> ReadOutputAsync(string name, CancellationToken token) => throw new InvalidOperationException("测试不允许读输出。");
            public Task WriteOutputAsync(string name, bool value, CancellationToken token) => throw new InvalidOperationException("测试不允许写输出。");
        }
        private sealed class PauseOwner : IAutomaticProductionPause, ITaskResourceRecoveryState
        {
            internal TaskResourceRecoveryState Resources;
            internal bool ThrowPauseRead;
            internal Exception StopError;
            private bool _paused;
            public bool IsAutomaticPauseConfirmed => ThrowPauseRead ? throw new InvalidOperationException("暂停反馈读取失败") : _paused;
            public Task PauseAutomaticProductionAsync()
            {
                if (StopError != null) return Task.FromException(StopError);
                _paused = true; return Task.CompletedTask;
            }
            public TaskResourceRecoveryState GetResourceRecoveryState() => Resources;
        }
    }
}
