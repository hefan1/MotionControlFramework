using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.Framework.Wpf.Variables;
using MotionControl.Host.Wpf;
using MotionControl.Host.Wpf.Recovery;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>真实任务入口与 App 的连接撤销、监控失败收尾检查；仅使用无轴内存连接。</summary>
    internal static class ConnectionContextGuardChecks
    {
        internal static Task RunAsync() => BoundTaskLoadChecks.RunConnectionContextGuardChecksAsync();

    }

    internal static partial class BoundTaskLoadChecks
    {
        private const BindingFlags GuardFlags = BindingFlags.Instance | BindingFlags.NonPublic;

        /// <summary>逐项报告真实行为，前一项失败也继续取得其余收尾边界的结果。</summary>
        internal static async Task RunConnectionContextGuardChecksAsync()
        {
            var errors = new List<Exception>();
            await RunGuardCaseAsync("等待中的任务上下文不能撤回后来失联", CheckGuardSetterRevocationAsync, errors);
            await RunGuardCaseAsync("断连监控取消失败后保留历史并等待原监控", () => CheckGuardMonitorCleanupAsync(false), errors);
            await RunGuardCaseAsync("初始化失败共用清理入口撤销任务并保留监控", () => CheckGuardMonitorCleanupAsync(true), errors);
            await RunGuardCaseAsync("关窗等待原监控收尾后再关闭", () => CheckGuardPendingClosingAsync(false), errors);
            await RunGuardCaseAsync("监控同步收尾不重入原关闭事件", () => CheckGuardPendingClosingAsync(true), errors);
            if (errors.Count != 0) throw new AggregateException("连接上下文撤销与监控收尾检查失败。", errors);
        }


        private static async Task RunGuardCaseAsync(string name, Func<Task> check, List<Exception> errors)
        {
            try { await check(); Console.WriteLine("[通过] " + name); }
            catch (Exception error)
            {
                Console.Error.WriteLine("[失败] " + name + "：" + error);
                errors.Add(new InvalidOperationException(name, error));
            }
        }

        /// <summary>捕获的 setter 在等待原装载退出时被失联撤销，不能把 B 再设为有效上下文。</summary>
        private static async Task CheckGuardSetterRevocationAsync()
        {
            var fixture = new GuardConnectionFixture();
            var errors = new List<Exception>();
            LoadCard originalCard = null;
            Task loading = null;
            Task setting = null;
            try
            {
                originalCard = fixture.InstallCard();
                await fixture.SynchronizeAsync();
                MachineRuntime original = fixture.CurrentRuntime;
                Require(original != null, "检查前未建立原 Runtime，不能判断上下文撤销。");
                originalCard.BlockWorkerRead = true;
                loading = fixture.InvokeLauncherAsync("LoadTaskSessionAsync");
                await WaitGuardTaskAsync(originalCard.WorkerEntered.Task, "原任务装载没有进入受控读取。");

                var replacementCards = new MotionCardGroup(new[] { new LoadCard() });
                var replacement = new MachineRuntime(replacementCards, new MachineAlarmService(), new SafeCheckSafety());
                fixture.TrackRuntime(replacement);
                await replacement.ConnectAsync(CancellationToken.None);
                setting = fixture.InvokeLauncherAsync("SetMachineContextAsync", replacement, replacementCards,
                    new NoIo(), fixture.Variables, null);
                Require(!setting.IsCompleted, "setter 未等待原装载，不能建立后来失联的检查时序。");
                GuardInvoke(fixture.Launcher, "MarkControllerConnectionLost");
                originalCard.Resume.Set();

                Exception loadError = await ObserveGuardTaskAsync(loading);
                Exception settingError = await ObserveGuardTaskAsync(setting);
                Require(loadError is InvalidOperationException, "旧任务装载没有按上下文失效结束：" + loadError);
                Require(settingError is InvalidOperationException
                    && (bool)GuardGet(fixture.Launcher, "_controllerConnectionLost")
                    && !ReferenceEquals(GuardGet(fixture.Launcher, "_runtime"), replacement)
                    && GuardGet(fixture.Launcher, "_session") == null
                    && !original.IsTaskEngineControlClaimed && !replacement.IsTaskEngineControlClaimed,
                    "CONTEXT_SETTER_REVOKED: 等待后的 setter 覆盖了后来失联标记、发布了 B 或遗留了控制权。");
            }
            catch (Exception error) { errors.Add(error); }
            finally
            {
                originalCard?.Resume.Set();
                await ObserveGuardTaskAsync(loading);
                await ObserveGuardTaskAsync(setting);
                await fixture.CleanupAsync(errors);
            }
            if (errors.Count != 0) throw new AggregateException("任务上下文撤销检查或收尾失败。", errors);
        }

        /// <summary>取消回调失败不能被当成监控已结束；下一次同步须等待原对象，原历史此时仍接收报警。</summary>
        private static async Task CheckGuardMonitorCleanupAsync(bool cleanupDirectly)
        {
            var fixture = new GuardConnectionFixture();
            var errors = new List<Exception>();
            var monitorFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancellationEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationTokenSource cancellation = null;
            CancellationTokenRegistration registration = default(CancellationTokenRegistration);
            MachineRuntime original = null;
            AlarmHistoryJournal history = null;
            Task retrying = null;
            bool retainedHistory = false;
            bool revokedContext = false;
            bool retryWaited = false;

            void InstallFailedMonitor(MachineRuntime runtime)
            {
                original = runtime;
                fixture.TrackRuntime(runtime);
                var recorded = GuardGet(runtime.AlarmService, "HistoryRecorded") as Delegate;
                history = recorded?.GetInvocationList().Select(item => item.Target).OfType<AlarmHistoryJournal>().SingleOrDefault();
                Require(history != null, "原 Runtime 未绑定真实报警历史，不能检查历史保留。");
                fixture.TrackHistory(history);
                // 先确认真实监控已经退出，再注入唯一的受控监控，不能泄漏被替换的后台任务。
                runtime.StopControlInputMonitoringAsync().GetAwaiter().GetResult();
                cancellation = new CancellationTokenSource();
                registration = cancellation.Token.Register(() =>
                {
                    cancellationEntered.TrySetResult(true);
                    throw new IOException("注入原监控取消回调失败");
                });
                GuardSet(runtime, "_controlInputMonitorCancellation", cancellation);
                GuardSet(runtime, "_controlInputMonitorTask", monitorFinished.Task);
            }

            try
            {
                fixture.InstallCard();
                await fixture.SynchronizeAsync();
                Require(fixture.CurrentRuntime != null, "检查前没有已发布的 Runtime。");
                InstallFailedMonitor(fixture.CurrentRuntime);
                if (cleanupDirectly)
                {
                    // 此入口被初始化 catch 与正式断连实际调用，不替换生产异常或弹窗行为。
                    Task cleaning = (Task)GuardInvoke(fixture.Application, "CleanupRuntimeConnectionAsync", original, history, fixture.Launcher);
                    Exception cleanupError = await ObserveGuardTaskAsync(cleaning);
                    Require(cleanupError != null && cleanupError.ToString().Contains("注入原监控取消回调失败"),
                        "共用清理入口没有保留原始监控取消错误：" + cleanupError);
                }
                else
                {
                    fixture.Connection.Card = null;
                    fixture.Connection.Io = null;
                    await fixture.SynchronizeAsync();
                }

                Require(original != null && cancellationEntered.Task.IsCompleted && !monitorFinished.Task.IsCompleted,
                    "监控取消异常没有经过真实 App 收尾入口，不能把未成立的场景算作 RED。");
                retainedHistory = fixture.IsHistoryOpen(history);
                revokedContext = !original.ConnectionSessionId.HasValue
                    && (bool)GuardGet(fixture.Launcher, "_controllerConnectionLost");
                registration.Dispose();
                retrying = fixture.SynchronizeAsync();
                await Task.Yield();
                retryWaited = !retrying.IsCompleted && fixture.IsHistoryOpen(history)
                    && (fixture.CurrentRuntime == null || ReferenceEquals(fixture.CurrentRuntime, original));
                monitorFinished.TrySetResult(true);
                await WaitGuardTaskAsync(retrying, "放行原监控后同步没有完成。");
                Thread writer = (Thread)GuardGet(history, "_writer");
                bool historyClosed = await Task.Run(() => writer.Join(4000));
                Console.WriteLine("[连接收尾证据] 共用清理入口=" + cleanupDirectly + "，历史保留=" + retainedHistory
                    + "，资格撤销=" + revokedContext + "，重试等待=" + retryWaited + "，原历史结束=" + historyClosed);
                Require(retainedHistory && revokedContext && retryWaited && historyClosed,
                    "PENDING_RUNTIME_CLEANUP: 未确认监控停止便关闭原历史、丢失原 Runtime 收尾、保留任务资格或发布后继 Runtime。");
            }
            catch (Exception error) { errors.Add(error); }
            finally
            {
                registration.Dispose();
                monitorFinished.TrySetResult(true);
                Exception retryError = await ObserveGuardTaskAsync(retrying);
                if (retryError != null) errors.Add(retryError);
                await fixture.CleanupAsync(errors);
                cancellation?.Dispose();
            }
            if (errors.Count != 0) throw new AggregateException("监控失败保留与重试检查或收尾失败。", errors);
        }

        /// <summary>真实 Window.Close 进入 App；原监控先前失败时不能提前关闭，同步完成也须先退出原 Closing。</summary>
        private static async Task CheckGuardPendingClosingAsync(bool monitorAlreadyFinished)
        {
            var fixture = new GuardConnectionFixture();
            var errors = new List<Exception>();
            var monitorFinished = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var windowClosed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationTokenSource cancellation = null;
            CancellationTokenRegistration registration = default(CancellationTokenRegistration);
            var appClosing = (System.ComponentModel.CancelEventHandler)Delegate.CreateDelegate(
                typeof(System.ComponentModel.CancelEventHandler), fixture.Application,
                typeof(App).GetMethod("MainWindow_Closing", GuardFlags));
            int closeEvents = 0;
            System.ComponentModel.CancelEventHandler observeClosing = (sender, args) => closeEvents++;
            EventHandler observeClosed = (sender, args) => windowClosed.TrySetResult(true);
            try
            {
                fixture.InstallCard();
                await fixture.SynchronizeAsync();
                MachineRuntime original = fixture.CurrentRuntime;
                Require(original != null, "关窗检查前未创建原 Runtime。");
                await original.StopControlInputMonitoringAsync();
                cancellation = new CancellationTokenSource();
                registration = cancellation.Token.Register(() => { throw new IOException("注入关窗前监控取消失败"); });
                GuardSet(original, "_controlInputMonitorCancellation", cancellation);
                GuardSet(original, "_controlInputMonitorTask", monitorFinished.Task);
                fixture.Connection.Card = null;
                fixture.Connection.Io = null;
                await fixture.SynchronizeAsync();
                Require(fixture.CurrentRuntime == null, "关窗检查的失败 Runtime 尚未撤下，不能进入离线收尾分支。");
                registration.Dispose();
                if (monitorAlreadyFinished) monitorFinished.TrySetResult(true);
                fixture.Window.Closing += appClosing;
                fixture.Window.Closing += observeClosing;
                fixture.Window.Closed += observeClosed;
                fixture.Window.Close();
                Require(!windowClosed.Task.IsCompleted && closeEvents == 1,
                    "PENDING_RUNTIME_CLOSE: 旧监控未收尾或原 Closing 尚未返回便关闭窗口。");
                monitorFinished.TrySetResult(true);
                await WaitGuardTaskAsync(windowClosed.Task, "原监控完成后真实窗口没有关闭。");
                Require(closeEvents == 2 && !(bool)GuardGet(fixture.Application, "_shutdownDisconnectInProgress"),
                    "PENDING_RUNTIME_CLOSE: 监控收尾后未经过正常关窗检查，或仍保留在途关闭标记。");
            }
            catch (Exception error) { errors.Add(error); }
            finally
            {
                registration.Dispose();
                monitorFinished.TrySetResult(true);
                fixture.Window.Closing -= appClosing;
                fixture.Window.Closing -= observeClosing;
                fixture.Window.Closed -= observeClosed;
                await fixture.CleanupAsync(errors);
                cancellation?.Dispose();
            }
            if (errors.Count != 0) throw new AggregateException("原监控收尾关窗检查失败。", errors);
        }

        private static async Task WaitGuardTaskAsync(Task task, string reason)
        {
            if (await Task.WhenAny(task, Task.Delay(5000)) != task) throw new TimeoutException(reason);
            await task;
        }

        private static async Task<Exception> ObserveGuardTaskAsync(Task task)
        {
            if (task == null) return null;
            try { await WaitGuardTaskAsync(task, "内部连接检查任务未完成。"); return null; }
            catch (Exception error) { return error; }
        }

        private static object GuardInvoke(object target, string name, params object[] args)
        {
            try { return target.GetType().GetMethod(name, GuardFlags).Invoke(target, args); }
            catch (TargetInvocationException error) when (error.InnerException != null)
            { ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
        }

        private static object GuardGet(object target, string name) => target.GetType().GetField(name, GuardFlags).GetValue(target);
        private static void GuardSet(object target, string name, object value) => target.GetType().GetField(name, GuardFlags).SetValue(target, value);

        /// <summary>只装配同步方法需要的正式服务；不运行 App 启动、不访问用户工程或控制器。</summary>
        private sealed class GuardConnectionFixture
        {
            internal readonly App Application = (App)FormatterServices.GetUninitializedObject(typeof(App));
            internal readonly GuardCardConnection Connection = new GuardCardConnection();
            internal readonly MainWindow Window = new MainWindow(true);
            internal readonly DeviceVariableStore Variables = new DeviceVariableStore(new MotionControl.Framework.Contracts.Variables.DeviceVariableDefinition[0]);
            internal readonly object Launcher;
            private readonly string _root = Path.Combine(Path.GetTempPath(), "ConnectionGuard-" + Guid.NewGuid().ToString("N"));
            private readonly List<MachineRuntime> _runtimes = new List<MachineRuntime>();
            private readonly List<AlarmHistoryJournal> _histories = new List<AlarmHistoryJournal>();

            internal GuardConnectionFixture()
            {
                var store = new MachineConfigurationStore(_root);
                WriteMachine(store, "Machine01");
                // 当前检查进程已有普通 WPF Application；无启动 App 对象须显式补齐其集合字段初始值。
                foreach (FieldInfo field in typeof(App).GetFields(GuardFlags))
                    if (field.GetValue(Application) == null && field.FieldType.IsGenericType
                        && (field.FieldType.GetGenericTypeDefinition() == typeof(List<>)
                            || field.FieldType.GetGenericTypeDefinition() == typeof(HashSet<>)))
                        field.SetValue(Application, Activator.CreateInstance(field.FieldType));
                GuardSet(Application, "_connectionSynchronizationGate", new SemaphoreSlim(1, 1));
                GuardSet(Application, "_mainWindow", Window);
                GuardSet(Application, "_configurationStore", store);
                GuardSet(Application, "_cardConnection", Connection);
                GuardSet(Application, "_axisMappingPage", new AxisMappingConfigurationView(store, "Machine01", Connection));
                GuardSet(Application, "_deviceVariableStore", Variables);
                GuardSet(Application, "_deviceVariablePage", new DeviceVariableView(Variables, store, "Machine01"));
                GuardSet(Application, "_alarmCatalogStore", new MachineAlarmCatalogStore(store));
                GuardSet(Application, "_alarmContinuity", new AlarmContinuityStore(store, "Machine01"));
                GuardSet(Application, "_machineRecoveryCoordinator", new MachineRecoveryCoordinator(
                    new MachineRecoveryStore(store, "Machine01"), Variables, "Machine01"));
                Type launcherType = typeof(App).Assembly.GetType("MotionControl.Host.Wpf.Tasks.TaskMonitorLauncher", true);
                Launcher = Activator.CreateInstance(launcherType, GuardFlags, null,
                    new object[] { store, "Machine01", Window, new MotionControl.TaskEngine.Device.Actions.DeviceActionRegistry(), (Action)(() => { }), null }, null);
                GuardSet(Application, "_taskMonitorLauncher", Launcher);
            }

            internal MachineRuntime CurrentRuntime => (MachineRuntime)GuardGet(Application, "_machineRuntime");

            internal LoadCard InstallCard()
            {
                var card = new LoadCard { Online = true };
                Connection.Card = card;
                Connection.Io = new NoIo();
                return card;
            }

            internal Task InvokeLauncherAsync(string name, params object[] args) => (Task)GuardInvoke(Launcher, name, args);

            internal async Task SynchronizeAsync()
            {
                try { await (Task)GuardInvoke(Application, "SynchronizeCardConnectionAsync"); }
                finally
                {
                    TrackRuntime(CurrentRuntime);
                    TrackHistory((AlarmHistoryJournal)GuardGet(Application, "_alarmHistoryJournal"));
                }
            }

            internal void TrackRuntime(MachineRuntime runtime)
            { if (runtime != null && !_runtimes.Contains(runtime)) _runtimes.Add(runtime); }
            internal void TrackHistory(AlarmHistoryJournal history)
            { if (history != null && !_histories.Contains(history)) _histories.Add(history); }

            internal bool IsHistoryOpen(AlarmHistoryJournal history)
            {
                return history != null && !(bool)GuardGet(history, "_closing")
                    && !((HashSet<AlarmHistoryJournal>)GuardGet(Application, "_closingAlarmHistories")).Contains(history);
            }

            internal async Task CleanupAsync(List<Exception> errors)
            {
                TrackRuntime(CurrentRuntime);
                try { await InvokeLauncherAsync("CloseTaskSessionAsync", false); }
                catch (Exception error) { errors.Add(error); }
                foreach (MachineRuntime runtime in _runtimes)
                {
                    try { await runtime.StopControlInputMonitoringAsync(); await runtime.DisconnectAsync(CancellationToken.None); }
                    catch (Exception error) { errors.Add(error); }
                }
                Connection.Card = null;
                Connection.Io = null;
                try { await SynchronizeAsync(); }
                catch (Exception error) { errors.Add(error); }
                foreach (AlarmHistoryJournal history in _histories)
                {
                    try
                    {
                        AlarmHistoryCloseResult result = await Task.Run(() => history.Close(TimeSpan.FromSeconds(4)));
                        Require(result.IsComplete, "内部连接检查的报警历史仍未结束：" + result.Error);
                    }
                    catch (Exception error) { errors.Add(error); }
                }
                Window.Close();
                if (errors.Count == 0)
                {
                    try { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
                    catch (Exception error) { errors.Add(error); }
                }
                else Console.Error.WriteLine("[连接检查证据] " + _root);
            }
        }

        /// <summary>无轴连接只暴露身份，不允许检查意外发起连接或执行任何 IO。</summary>
        private sealed class GuardCardConnection : IMotionCardHostConnection
        {
            internal IMotionCard Card;
            internal ILogicalIo Io;
            public bool IsConnected => Card != null && Card.IsConnected;
            public IMotionCard ConnectedMotionCard => Card;
            public ILogicalIo ConnectedLogicalIo => Io;
            public IReadOnlyList<AxisHardwareDefinition> AxisHardwareDefinitions => new AxisHardwareDefinition[0];
            public IReadOnlyList<DigitalIoHardwareDefinition> DigitalInputs => new DigitalIoHardwareDefinition[0];
            public IReadOnlyList<DigitalIoHardwareDefinition> DigitalOutputs => new DigitalIoHardwareDefinition[0];
            public IReadOnlyList<MotionCardSelectionOption> SupportedMotionCards => new MotionCardSelectionOption[0];
            public string ActualControllerType => "连接收尾检查";
            public string ActualControllerVersion => string.Empty;
            public Task ConnectAsync(MotionCardSettingsDocument settings, CancellationToken token) => throw new NotSupportedException("检查禁止页面连接。");
            public Task DisconnectAsync(CancellationToken token) => throw new NotSupportedException("检查禁止页面断开。");
            public Task ReconnectAsync(MotionCardSettingsDocument settings, CancellationToken token) => throw new NotSupportedException("检查禁止页面重连。");
            public Task<AxisMappingCardParameters> ReadAxisParametersAsync(int axis, CancellationToken token) => throw new NotSupportedException("检查没有轴参数。");
            public IReadOnlyList<AxisHomeModeOption> GetSupportedHomeModes(MotionCardSelectionOption card, int axis) => new AxisHomeModeOption[0];
        }

    }
}
