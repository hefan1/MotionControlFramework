using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.Framework.Wpf.Monitoring;
using MotionControl.Host.Wpf;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>离线验证 Host 重复连接通知不替换已发布运行时，过期排队通知不影响新会话。</summary>
    internal static class HostConnectionSynchronizationChecks
    {
        /// <summary>运行真实同步入口的复用与排队分支，不显示窗口或执行设备 IO。</summary>
        internal static void Run()
        {
            CheckDisconnectedAxisMonitor();
            var window = new MainWindow();
            var connection = new ProbeConnection();
            var alarms = new MachineAlarmService();
            var runtime = CreateRuntime(connection.Card, alarms);
            var app = (App)FormatterServices.GetUninitializedObject(typeof(App));
            var gate = new SemaphoreSlim(1, 1);
            SynchronizationContext previous = SynchronizationContext.Current;
            try
            {
                Set(app, "_mainWindow", window);
                Set(app, "_cardConnection", connection);
                Set(app, "_machineRuntime", runtime);
                Set(app, "_currentAlarmService", alarms);
                Set(app, "_connectionSynchronizationGate", gate);
                Invoke(app, "RememberSynchronizedRuntimeConnection", connection, connection.Card, connection.Io, runtime);
                Guid? session = runtime.ConnectionSessionId;
                ((Task)Invoke(app, "SynchronizeCardConnectionAsync")).GetAwaiter().GetResult();
                if (!ReferenceEquals(Get(app, "_machineRuntime"), runtime) || !ReferenceEquals(Get(app, "_currentAlarmService"), alarms)
                    || runtime.ConnectionSessionId != session)
                    throw new InvalidOperationException("同一卡连接通知替换了运行时、报警服务或运行会话。");

                var oldIo = connection.Io;
                connection.Io = new ProbeIo();
                if (Matches(app, connection)) throw new InvalidOperationException("逻辑 IO 上下文变化后仍复用了旧运行时。");
                connection.Io = oldIo;
                runtime.DisconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
                runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
                if (Matches(app, connection)) throw new InvalidOperationException("同一卡对象的新连接会话被误当成原会话。");
                Invoke(app, "RememberSynchronizedRuntimeConnection", connection, connection.Card, connection.Io, runtime);

                // 排队断连通知后恢复新会话；无 UI 同步上下文，续体只能执行身份核对并退出。
                SynchronizationContext.SetSynchronizationContext(null);
                gate.Wait();
                connection.Card.Connected = false;
                Task stale = (Task)Invoke(app, "SynchronizeCardConnectionAsync");
                connection.Card.Connected = true;
                gate.Release();
                if (!stale.Wait(TimeSpan.FromSeconds(3))) throw new InvalidOperationException("过期连接同步通知未能结束。");
                stale.GetAwaiter().GetResult();
                if (!ReferenceEquals(Get(app, "_machineRuntime"), runtime) || runtime.ConnectionSessionId == null)
                    throw new InvalidOperationException("排队的旧断连通知清除了当前运行时。");
                Invoke(app, "ClearSynchronizedRuntimeConnection");
                if (Matches(app, connection)) throw new InvalidOperationException("断连清理后仍保留可复用的运行时身份。");
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
                runtime.DisconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
                gate.Dispose();
                window.Close();
            }
        }

        /// <summary>通过 Host 正式组合入口验证未连接时的非 null 空映射不能冒充已读空配置。</summary>
        private static void CheckDisconnectedAxisMonitor()
        {
            var window = new MainWindow();
            var app = (App)FormatterServices.GetUninitializedObject(typeof(App));
            var store = new MachineConfigurationStore(Path.Combine(Path.GetTempPath(), "AxisHost-" + Guid.NewGuid().ToString("N")));
            var connection = new VirtualAxisMappingCardConnection(store, "Unconnected", 19001);
            try
            {
                Set(app, "_mainWindow", window);
                Set(app, "_cardConnection", connection);
                if (connection.IsConnected || connection.AxisHardwareDefinitions == null || connection.AxisHardwareDefinitions.Count != 0)
                    throw new InvalidOperationException("断连测试必须使用真实连接器的非 null 空轴列表。");
                Invoke(app, "RefreshAxisMonitorPage", (object)null);
                var page = (AxisMonitorView)Get(app, "_axisMonitorPage");
                string expected = (string)page.FindResource("轴监控映射未提供");
                if (((TextBlock)page.FindName("AxisListEmptyText")).Text != expected
                    || ((TextBlock)page.FindName("MonitorStatusText")).Text != expected
                    || !Equals(((Button)page.FindName("AlarmFilterButton")).Content, page.FindResource("轴监控报警未确认")))
                    throw new InvalidOperationException("Host 未连接时把连接器初始空列表当成已读空映射。");
            }
            finally { window.Close(); }
        }

        /// <summary>连接无轴内存卡，取得真实 Runtime 会话编号；不访问任何现场硬件。</summary>
        private static MachineRuntime CreateRuntime(ProbeCard card, MachineAlarmService alarms)
        {
            var runtime = new MachineRuntime(new MotionCardGroup(new IMotionCard[] { card }), new IStationFlow[0], alarms, new GuardSafety());
            runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            return runtime;
        }
        /// <summary>复用真实 Host 的连接上下文判断。</summary>
        private static bool Matches(App app, ProbeConnection connection)
        { return (bool)Invoke(app, "HasSynchronizedRuntimeConnection", connection, connection.Card, connection.Io); }
        /// <summary>只调用待检验的 Host 内部入口，不引入测试专用生产开关。</summary>
        private static object Invoke(App app, string name, params object[] args)
        { return typeof(App).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(app, args); }
        /// <summary>为无启动副作用的 Host 检查对象注入明确上下文。</summary>
        private static void Set(App app, string name, object value)
        { typeof(App).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(app, value); }
        /// <summary>读取 Host 发布的真实对象身份。</summary>
        private static object Get(App app, string name)
        { return typeof(App).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(app); }

        /// <summary>仅提供生命周期的无轴内存卡，允许 Runtime 建立和结束真实会话。</summary>
        private sealed class ProbeCard : IMotionCard
        {
            /// <summary>由测试控制的连接反馈。</summary>
            internal bool Connected;
            /// <summary>隔离卡标识。</summary>
            public string ControllerId => "SynchronizationCheck";
            /// <summary>返回当前内存连接反馈。</summary>
            public bool IsConnected => Connected;
            /// <summary>不提供运动轴。</summary>
            public IReadOnlyCollection<IAxis> Axes => new IAxis[0];
            /// <summary>只更新内存状态。</summary>
            public Task ConnectAsync(CancellationToken token) { Connected = true; return Task.CompletedTask; }
            /// <summary>只结束内存连接。</summary>
            public Task DisconnectAsync(CancellationToken token) { Connected = false; return Task.CompletedTask; }
        }
        /// <summary>同步通知不得调用的逻辑 IO，任何读写都令检查失败。</summary>
        private sealed class ProbeIo : ILogicalIo
        {
            /// <summary>拒绝同步通知采集输入。</summary>
            public Task<bool> ReadInputAsync(string name, CancellationToken token) => throw new InvalidOperationException("同步通知不得读 DI。");
            /// <summary>拒绝同步通知采集输出。</summary>
            public Task<bool> ReadOutputAsync(string name, CancellationToken token) => throw new InvalidOperationException("同步通知不得读 DO。");
            /// <summary>拒绝同步通知写输出。</summary>
            public Task WriteOutputAsync(string name, bool value, CancellationToken token) => throw new InvalidOperationException("同步通知不得写 DO。");
        }
        /// <summary>提供可切换反馈的 Host 连接；全部工程或控制卡命令拒绝执行。</summary>
        private sealed class ProbeConnection : IMotionCardHostConnection
        {
            /// <summary>原内存卡对象。</summary>
            internal readonly ProbeCard Card = new ProbeCard();
            /// <summary>可替换逻辑 IO 身份。</summary>
            internal ILogicalIo Io = new ProbeIo();
            /// <summary>当前卡连接反馈。</summary>
            public bool IsConnected => Card.IsConnected;
            /// <summary>当前卡对象。</summary>
            public IMotionCard ConnectedMotionCard => IsConnected ? Card : null;
            /// <summary>当前逻辑 IO 对象。</summary>
            public ILogicalIo ConnectedLogicalIo => IsConnected ? Io : null;
            /// <summary>没有硬件轴映射。</summary>
            public IReadOnlyList<AxisHardwareDefinition> AxisHardwareDefinitions => new AxisHardwareDefinition[0];
            /// <summary>没有输入映射。</summary>
            public IReadOnlyList<DigitalIoHardwareDefinition> DigitalInputs => new DigitalIoHardwareDefinition[0];
            /// <summary>没有输出映射。</summary>
            public IReadOnlyList<DigitalIoHardwareDefinition> DigitalOutputs => new DigitalIoHardwareDefinition[0];
            /// <summary>没有可选卡型。</summary>
            public IReadOnlyList<MotionCardSelectionOption> SupportedMotionCards => new MotionCardSelectionOption[0];
            /// <summary>内存检查类型。</summary>
            public string ActualControllerType => "Probe";
            /// <summary>检查协议版本。</summary>
            public string ActualControllerVersion => "1";
            /// <summary>禁止 Host 重新连接。</summary>
            public Task ConnectAsync(MotionCardSettingsDocument settings, CancellationToken token) => throw new InvalidOperationException("禁止连接。");
            /// <summary>禁止 Host 主动断开。</summary>
            public Task DisconnectAsync(CancellationToken token) => throw new InvalidOperationException("禁止断开。");
            /// <summary>禁止 Host 重连。</summary>
            public Task ReconnectAsync(MotionCardSettingsDocument settings, CancellationToken token) => throw new InvalidOperationException("禁止重连。");
            /// <summary>禁止 Host 读取物理参数。</summary>
            public Task<AxisMappingCardParameters> ReadAxisParametersAsync(int number, CancellationToken token) => throw new InvalidOperationException("禁止读卡。");
            /// <summary>没有回零模式。</summary>
            public IReadOnlyList<AxisHomeModeOption> GetSupportedHomeModes(MotionCardSelectionOption option, int number) => new AxisHomeModeOption[0];
        }
    }
}
