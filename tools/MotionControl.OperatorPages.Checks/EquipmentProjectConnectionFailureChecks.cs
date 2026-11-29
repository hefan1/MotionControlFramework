using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.Host.Wpf;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>离线验证运行时初始化失败后的重复连接和保守断开，不创建窗口或连接真实控制器。</summary>
    internal static class EquipmentProjectConnectionFailureChecks
    {
        /// <summary>覆盖误报连接成功、确认停稳、输出保持、读取失败及异步上下文变更。</summary>
        internal static void Run()
        {
            var app = (App)FormatterServices.GetUninitializedObject(typeof(App));
            var connection = new ProbeConnection();
            SetField(app, "_cardConnection", connection);
            var window = (MainWindow)FormatterServices.GetUninitializedObject(typeof(MainWindow));
            // 测试人工连接时先建立隔离工程师身份，继续检查连接已存在但 Runtime 初始化失败的真实分支。
            SetField(window, "<IdentityService>k__BackingField", TestIdentity.Engineer());
            SetField(app, "_mainWindow", window);
            SetField(app, "_configurationStore", new MachineConfigurationStore(Path.Combine(Path.GetTempPath(), "ConnectionFailureCheck-" + Guid.NewGuid().ToString("N"))));
            ExpectFailure(() => ((Task)typeof(App).GetMethod("ConnectEquipmentProjectControllerAsync", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(app, null)).GetAwaiter().GetResult(), "运行时");
            Assert(connection.Card.IsConnected && connection.Card.DisconnectCalls == 0, "重复连接检查改变了原连接。");

            Disconnect(connection, () => { });
            Assert(!connection.IsConnected && connection.Card.DisconnectCalls == 1 && connection.Card.Axis.Stops == 1 && connection.Card.Axis.Reads == 1,
                "未初始化会话没有先停止、核对反馈再断开。");
            connection = new ProbeConnection(); connection.Card.Axis.Velocity = double.NaN;
            ExpectFailure(() => Disconnect(connection, () => { }), "停稳");
            Assert(connection.IsConnected && connection.Card.DisconnectCalls == 0, "未知速度时错误断开。");
            connection = new ProbeConnection(); connection.Card.Axis.Velocity = 1;
            ExpectFailure(() => Disconnect(connection, () => { }), "停稳");
            Assert(connection.IsConnected, "仍在运动时错误断开。");
            connection = new ProbeConnection(); connection.Card.Axis.StopFails = true;
            ExpectFailure(() => Disconnect(connection, () => { }), "停止失败");
            Assert(connection.IsConnected && connection.Card.DisconnectCalls == 0, "停止失败后仍断开。");
            connection = new ProbeConnection(); connection.Card.Axis.ReadFails = true;
            ExpectFailure(() => Disconnect(connection, () => { }), "反馈读取失败");
            Assert(connection.IsConnected, "反馈读取失败后仍断开。");
            connection = new ProbeConnection(); connection.Card.PreservesDigitalOutputsOnDisconnect = false;
            ExpectFailure(() => Disconnect(connection, () => { }), "输出");
            Assert(connection.IsConnected && connection.Card.DisconnectCalls == 0, "输出保持未知时错误断开。");
            connection = new ProbeConnection(); int contextChecks = 0;
            ExpectFailure(() => Disconnect(connection, () => { if (++contextChecks > 1) throw new InvalidOperationException("原连接上下文已变化"); }), "上下文");
            Assert(connection.IsConnected && connection.Card.DisconnectCalls == 0, "上下文变化后仍断开原卡。");
        }

        /// <summary>调用正式断开帮助方法，探针只提供可控设备反馈。</summary>
        private static void Disconnect(ProbeConnection connection, Action checkContext)
        {
            ((Task)typeof(App).GetMethod("DisconnectUninitializedControllerAsync", BindingFlags.Static | BindingFlags.NonPublic)
                .Invoke(null, new object[] { connection, checkContext })).GetAwaiter().GetResult();
        }
        /// <summary>为未初始化 App 注入离线依赖，不启动 WPF 生命周期。</summary>
        private static void SetField(object target, string name, object value)
        { target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value); }
        /// <summary>检查具体拒绝原因，避免任意异常假冒安全拒绝。</summary>
        private static void ExpectFailure(Action action, string message)
        {
            try { action(); }
            catch (InvalidOperationException error) when (error.Message.Contains(message)) { return; }
            throw new InvalidOperationException("没有按预期拒绝：" + message);
        }
        /// <summary>条件不满足时输出可定位错误。</summary>
        private static void Assert(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }

        /// <summary>只接受停止和状态读取的离线测试轴。</summary>
        private sealed class ProbeAxis : IAxis
        {
            /// <summary>实际停止请求数量。</summary>
            internal int Stops;
            /// <summary>实际反馈读取数量。</summary>
            internal int Reads;
            /// <summary>允许注入未知或运动速度。</summary>
            internal double Velocity;
            /// <summary>注入停止失败。</summary>
            internal bool StopFails;
            /// <summary>注入反馈读取失败。</summary>
            internal bool ReadFails;
            /// <summary>用于错误定位的轴名称。</summary>
            public string Name => "待清理轴";
            /// <summary>返回本次注入的运动反馈。</summary>
            public Task<AxisStatus> ReadStatusAsync(CancellationToken token)
            {
                Reads++;
                if (ReadFails) throw new InvalidOperationException("反馈读取失败");
                return Task.FromResult(new AxisStatus(0, Velocity, false, false, false, false, false, false, false, false, null, false));
            }
            /// <summary>只记录停止请求，不把请求完成冒充速度反馈已停止。</summary>
            public Task StopAsync(AxisStopMode mode, CancellationToken token)
            { Stops++; if (StopFails) throw new InvalidOperationException("停止失败"); return Task.CompletedTask; }
            /// <summary>离线清理禁止使能。</summary>
            public Task EnableServoAsync(CancellationToken token) => throw new InvalidOperationException("禁止使能");
            /// <summary>离线清理不修改使能。</summary>
            public Task DisableServoAsync(CancellationToken token) => throw new InvalidOperationException("禁止断使能");
            /// <summary>离线清理禁止回零。</summary>
            public Task HomeAsync(CancellationToken token) => throw new InvalidOperationException("禁止回零");
            /// <summary>离线清理禁止绝对运动。</summary>
            public Task MoveAbsoluteAsync(double position, AxisMotionProfile profile, CancellationToken token) => throw new InvalidOperationException("禁止运动");
            /// <summary>离线清理禁止相对运动。</summary>
            public Task MoveRelativeAsync(double distance, AxisMotionProfile profile, CancellationToken token) => throw new InvalidOperationException("禁止运动");
            /// <summary>离线清理禁止点动。</summary>
            public Task StartJogAsync(MotionDirection direction, AxisMotionProfile profile, CancellationToken token) => throw new InvalidOperationException("禁止运动");
            /// <summary>清理不清除报警证据。</summary>
            public Task ResetAlarmAsync(CancellationToken token) => throw new InvalidOperationException("禁止清警");
        }

        /// <summary>明确声明输出保持能力的离线卡；成功断开只改变连接状态。</summary>
        private sealed class ProbeCard : IMotionCard, IOutputStatePreservingDisconnect
        {
            /// <summary>本卡唯一已配置轴。</summary>
            internal readonly ProbeAxis Axis = new ProbeAxis();
            /// <summary>断开调用次数。</summary>
            internal int DisconnectCalls;
            /// <summary>用于核查上下文的卡标识。</summary>
            public string ControllerId => "CleanupProbe";
            /// <summary>开始时模拟已连接但 Runtime 未建好的卡。</summary>
            public bool IsConnected { get; private set; } = true;
            /// <summary>可注入输出保持能力未知的情况。</summary>
            public bool PreservesDigitalOutputsOnDisconnect { get; set; } = true;
            /// <summary>显式提供需要停止核对的轴集合。</summary>
            public IReadOnlyCollection<IAxis> Axes => new IAxis[] { Axis };
            /// <summary>检查禁止重连。</summary>
            public Task ConnectAsync(CancellationToken token) => throw new InvalidOperationException("禁止重连");
            /// <summary>记录实际断开，供检查证明错误条件下未执行。</summary>
            public Task DisconnectAsync(CancellationToken token) { DisconnectCalls++; IsConnected = false; return Task.CompletedTask; }
        }

        /// <summary>正式连接接口的离线实现，映射操作全部拒绝。</summary>
        private sealed class ProbeConnection : IMotionCardHostConnection
        {
            /// <summary>在所有检查中保留的原卡对象。</summary>
            internal readonly ProbeCard Card = new ProbeCard();
            /// <summary>卡连接状态。</summary>
            public bool IsConnected => Card.IsConnected;
            /// <summary>已断开时不暴露卡对象。</summary>
            public IMotionCard ConnectedMotionCard => IsConnected ? Card : null;
            /// <summary>此清理路径不得读写逻辑 IO。</summary>
            public ILogicalIo ConnectedLogicalIo => null;
            /// <summary>测试连接不提供工程映射。</summary>
            public IReadOnlyList<AxisHardwareDefinition> AxisHardwareDefinitions => new AxisHardwareDefinition[0];
            /// <summary>测试连接不提供输入。</summary>
            public IReadOnlyList<DigitalIoHardwareDefinition> DigitalInputs => new DigitalIoHardwareDefinition[0];
            /// <summary>输出保持由实际卡声明，测试不写输出。</summary>
            public IReadOnlyList<DigitalIoHardwareDefinition> DigitalOutputs => new DigitalIoHardwareDefinition[0];
            /// <summary>测试没有可选实物卡。</summary>
            public IReadOnlyList<MotionCardSelectionOption> SupportedMotionCards => new MotionCardSelectionOption[0];
            /// <summary>离线测试身份。</summary>
            public string ActualControllerType => "Probe";
            /// <summary>离线测试协议版本。</summary>
            public string ActualControllerVersion => "1";
            /// <summary>不允许重新建立测试连接。</summary>
            public Task ConnectAsync(MotionCardSettingsDocument settings, CancellationToken token) => throw new InvalidOperationException("禁止重连");
            /// <summary>把实际断开委托给原卡。</summary>
            public Task DisconnectAsync(CancellationToken token) => Card.DisconnectAsync(token);
            /// <summary>不允许通过重连改变上下文。</summary>
            public Task ReconnectAsync(MotionCardSettingsDocument settings, CancellationToken token) => throw new InvalidOperationException("禁止重连");
            /// <summary>禁止读取映射参数。</summary>
            public Task<AxisMappingCardParameters> ReadAxisParametersAsync(int number, CancellationToken token) => throw new InvalidOperationException("禁止读卡");
            /// <summary>测试不提供回零模式。</summary>
            public IReadOnlyList<AxisHomeModeOption> GetSupportedHomeModes(MotionCardSelectionOption option, int number) => new AxisHomeModeOption[0];
        }
    }
}
