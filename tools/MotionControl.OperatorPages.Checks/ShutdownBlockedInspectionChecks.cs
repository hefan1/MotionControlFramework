using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.Host.Wpf;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Resources;
using MotionControl.TaskEngine.Wpf.Simulation;

namespace MotionControl.OperatorPages.Checks
{
    internal static partial class BoundTaskLoadChecks
    {
        /// <summary>真实 Blocked 资源：普通关闭拒绝、原会话只读核查、退出保留交接各走正式 Host 入口。</summary>
        internal static async Task RunBlockedInspectionAndShutdownRetryAsync()
        {
            const string id = "ShutdownBlockedInspection";
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            string root = Path.Combine(Path.GetTempPath(), "ShutdownBlocked-" + Guid.NewGuid().ToString("N"));
            var store = new MachineConfigurationStore(root);
            var window = new MainWindow();
            var card = new ShutdownProofCard();
            var cards = new MotionCardGroup(new IMotionCard[] { card });
            var runtime = new MachineRuntime(cards, new MachineAlarmService(), new SafeCheckSafety(), controlInputIo: new NoIo());
            runtime.OperatorIdentity = TestIdentity.Engineer();
            Type type = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Tasks.TaskMonitorLauncher", true);
            object page = Activator.CreateInstance(type, flags, null,
                new object[] { store, id, window, new DeviceActionRegistry(), (Action)(() => { }), null }, null);
            Task Invoke(string name, params object[] args) => (Task)type.GetMethod(name, flags).Invoke(page, args);
            object Field(string name) => type.GetField(name, flags).GetValue(page);
            TaskMonitorSession Session() => (TaskMonitorSession)Field("_session");
            bool Inspect(TaskMonitorSession session, Guid? connection) => (bool)type.GetMethod("HasCurrentResourceInspectionSession", flags)
                .Invoke(page, new object[] { session, runtime, connection });
            bool Published(Guid? connection) => (bool)type.GetMethod("HasPublishedPreparationSession", flags)
                .Invoke(page, new object[] { runtime, connection });
            Exception failure = null, cleanupFailure = null;
            try
            {
                WritePublicationResourceMachine(store, id, "待确认夹具区域");
                await runtime.ConnectAsync(CancellationToken.None);
                await Invoke("SetMachineContextAsync", runtime, cards, new NoIo(),
                    new DeviceVariableStore(new DeviceVariableDefinition[0]), new IStationPreparation[0]);
                window.SetTaskMonitorPage((UserControl)page);
                window.SetMachineRuntime(runtime);
                window.SetMotionCardConnectionStatus(true);
                await Invoke("LoadTaskSessionAsync");
                var session = Session();
                Guid? connection = runtime.ConnectionSessionId;
                Require(Published(connection), "任务装载后未建立准备配置来源。 ");
                await Invoke("ResetFromHostAsync", true, null);
                await Invoke("RunFromHostAsync", true, null);
                await WaitForPublicationResourceBodyAsync(session);

                await Reject(Invoke("StopTaskSessionCoreAsync", false), "资源状态待确认");
                var blocked = session.TaskDevice.ReadResources().Single(item => item.State == TaskResourceState.Blocked);
                Require(Session() == session && runtime.IsTaskEngineControlClaimed
                    && !Published(connection) && Field("_closingTaskSession") is bool closing && closing
                    && Field("_failedCloseSettledForReview") is bool settled && settled,
                    "普通关闭失败后未保留资源、控制权和准备提交保护。 ");
                Require(Inspect(session, connection)
                    && !(bool)type.GetProperty("CanStartFromHost", flags).GetValue(page)
                    && !(bool)type.GetProperty("NeedsResetFromHost", flags).GetValue(page),
                    "关闭失败后原会话不能核查，或重新放开了自动动作。 ");
                type.GetMethod("UpdateCommandAvailability", flags).Invoke(page, null);
                var button = (Button)Field("_recoverResourcesButton");
                Require(button.IsEnabled, "资源核查入口在同一已停止会话中不可用。 ");
                Type sampleType = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.Tasks.ResourceRecoverySample", true);
                object sample = sampleType.GetMethod("Capture", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { session.TaskDevice, blocked.RequestId, false });
                Require(sample != null && session.TaskDevice.ReadResources().Single().State == TaskResourceState.Blocked,
                    "只读采样没有完成，或错误解除待确认资源。 ");

                runtime.ConfigurePreparations(new[] { new CheckPreparation("new-version") });
                Require(!Inspect(session, connection) && !Published(connection),
                    "准备版本变化后仍接受旧会话的现场核查或准备提交。 ");
                await runtime.BeginShutdownAsync(CancellationToken.None);
                await Invoke("StopTaskSessionForShutdownAsync");
                Require(Session() == null && (bool)Field("_sessionClosePreservesBlocked")
                    && session.Machine.GetSnapshot().State == TaskMachineState.Closed
                    && session.TaskDevice.ReadResources().Single().State == TaskResourceState.Blocked
                    && runtime.IsShutdownSealed && runtime.IsTaskEngineControlClaimed,
                    "Host 退出未升级为保留资源交接，或提前归还控制权。 ");
                string guards = Path.Combine(store.GetMachineDirectory(id), "Runtime", "ResourceGuards");
                Require(Directory.Exists(guards) && Directory.GetFiles(guards, "*.guard", SearchOption.AllDirectories).Length != 0,
                    "Host 退出后丢失待确认资源的持久记录。 ");
                await runtime.DisconnectAsync(CancellationToken.None);
                Require(!card.IsConnected && !Inspect(session, connection), "断开连接后旧资源核查入口仍有效。 ");
            }
            catch (Exception error) { failure = error; }
            finally
            {
                try
                {
                    var session = Session();
                    if (session != null)
                    {
                        await session.Machine.AbortAsync();
                        foreach (var resource in session.TaskDevice.ReadResources().Where(item => item.State == TaskResourceState.Blocked).ToArray())
                            Require(session.TaskDevice.TryRecoverResources(resource.RequestId,
                                "内存检查收尾：无轴和输出，已核对命名区域。", out string reason), reason);
                        await Invoke("CloseTaskSessionAsync", false);
                    }
                    window.SetMachineRuntime(null);
                    if (runtime.State != MachineRunState.Disconnected) await runtime.DisconnectAsync(CancellationToken.None);
                    window.Close();
                    if (Directory.Exists(root)) Directory.Delete(root, true);
                }
                catch (Exception error) { cleanupFailure = error; }
            }
            if (failure != null || cleanupFailure != null)
                throw new AggregateException("Blocked 退出/核查回归失败；现场目录：" + root,
                    new[] { failure, cleanupFailure }.Where(error => error != null));
            Console.WriteLine("[通过] Blocked 普通关闭拒绝、同会话只读核查、准备禁用及 Host 退出保留交接");
        }

        private sealed class ShutdownProofCard : IMotionCard, IOutputStatePreservingDisconnect
        {
            public string ControllerId => "Memory";
            public bool IsConnected { get; private set; }
            public bool PreservesDigitalOutputsOnDisconnect => true;
            public IReadOnlyCollection<IAxis> Axes => new IAxis[0];
            public Task ConnectAsync(CancellationToken token) { IsConnected = true; return Task.CompletedTask; }
            public Task DisconnectAsync(CancellationToken token) { IsConnected = false; return Task.CompletedTask; }
        }
    }
}
