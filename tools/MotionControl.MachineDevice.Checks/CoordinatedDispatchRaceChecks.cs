using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.MachineDevice;

namespace MotionControl.MachineDevice.Checks
{
    internal static partial class Program
    {
        /// <summary>急停输入已触发但尚未被后台监测器采样时，插补仍必须拒绝下发。</summary>
        private static async Task CoordinatedRejectsLiveEmergencyAsync()
        {
            var card = new DelayedCoordinatedCard { EarlySuccess = true, WrongPosition = true };
            var cards = new MotionCardGroup(new IMotionCard[] { card });
            var io = new FakeLogicalIo();
            var safety = new FakeSafetyStatus();
            var runtime = new MachineRuntime(cards, new IStationFlow[0], new MachineAlarmService(), safety, controlInputIo: io);
            var catalog = new TaskResourceCatalog(new[] {
                new TaskAxisInfo("X", "CardA", "mm", -100, 100, 0.01), new TaskAxisInfo("Y", "CardA", "mm", -100, 100, 0.01) },
                new string[0], new string[0], new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
            await runtime.ConnectAsync(CancellationToken.None);
            var device = new MachineTaskDevice(catalog, cards, io, new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value);
            device.ClaimMachine(new object());
            safety.Active = true;
            var execute = typeof(MachineTaskDevice).GetMethod("ExecuteCoordinatedAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Task move = (Task)execute.Invoke(device, new object[] { new[] { new CoordinatedAxisTarget("X", 10), new CoordinatedAxisTarget("Y", 5) }, Profile(), CancellationToken.None });
            bool rejected = false;
            try { await move; } catch (Exception) { rejected = true; }
            Ensure(rejected && !card.DispatchEntered.IsSet, "急停输入有效时发出了插补命令。");
        }

        /// <summary>状态采样中途出现停机报警时，最终命令门应拒绝插补。</summary>
        private static async Task CoordinatedRejectsAlarmAfterAxisSamplingAsync()
        {
            var card = new DelayedCoordinatedCard { EarlySuccess = true, WrongPosition = true };
            var axis = (FakeAxis)System.Linq.Enumerable.First(card.Axes);
            axis.StatusGate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cards = new MotionCardGroup(new IMotionCard[] { card });
            var io = new FakeLogicalIo();
            var runtime = new MachineRuntime(cards, new IStationFlow[0], new MachineAlarmService(), new FakeSafetyStatus(), controlInputIo: io);
            var catalog = new TaskResourceCatalog(new[] {
                new TaskAxisInfo("X", "CardA", "mm", -100, 100, 0.01), new TaskAxisInfo("Y", "CardA", "mm", -100, 100, 0.01) },
                new string[0], new string[0], new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
            await runtime.ConnectAsync(CancellationToken.None);
            var device = new MachineTaskDevice(catalog, cards, io, new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value);
            device.ClaimMachine(new object());
            var execute = typeof(MachineTaskDevice).GetMethod("ExecuteCoordinatedAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Task move = (Task)execute.Invoke(device, new object[] { new[] { new CoordinatedAxisTarget("X", 10), new CoordinatedAxisTarget("Y", 5) }, Profile(), CancellationToken.None });
            Ensure(axis.StatusEntered.Wait(TimeSpan.FromSeconds(3)), "未进入轴状态采样。");
            var alarm = new MachineAlarmDefinition("SAMPLING_ALARM", "测试停机", MachineAlarmKind.StopMachine);
            runtime.AlarmService.ReportCondition(alarm, "测试", true, "采样期间出现报警");
            axis.StatusGate.TrySetResult(true);
            bool rejected = false;
            try { await move; } catch (Exception) { rejected = true; }
            Ensure(rejected && !card.DispatchEntered.IsSet, "采样后出现的停机报警未阻止插补派发。");
        }

        /// <summary>整机停机报警已锁存时，插补命令门不得下发运动。</summary>
        private static async Task CoordinatedRejectsStopAlarmAsync()
        {
            var card = new DelayedCoordinatedCard { EarlySuccess = true, WrongPosition = true };
            var cards = new MotionCardGroup(new IMotionCard[] { card });
            var io = new FakeLogicalIo();
            var runtime = new MachineRuntime(cards, new IStationFlow[0], new MachineAlarmService(), new FakeSafetyStatus(), controlInputIo: io);
            var catalog = new TaskResourceCatalog(new[] {
                new TaskAxisInfo("X", "CardA", "mm", -100, 100, 0.01),
                new TaskAxisInfo("Y", "CardA", "mm", -100, 100, 0.01) },
                new string[0], new string[0], new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
            await runtime.ConnectAsync(CancellationToken.None);
            var device = new MachineTaskDevice(catalog, cards, io, new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value);
            device.ClaimMachine(new object());
            var alarm = new MachineAlarmDefinition("GROUP_ALARM", "测试停机", MachineAlarmKind.StopMachine);
            runtime.AlarmService.ReportCondition(alarm, "测试", true, "条件有效");
            var execute = typeof(MachineTaskDevice).GetMethod("ExecuteCoordinatedAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Task move = (Task)execute.Invoke(device, new object[] { new[] { new CoordinatedAxisTarget("X", 10), new CoordinatedAxisTarget("Y", 5) }, Profile(), CancellationToken.None });
            bool rejected = false;
            try { await move; } catch (Exception) { rejected = true; }
            Ensure(rejected && !card.DispatchEntered.IsSet, "整机停机报警锁存时发出了插补命令。");
        }

        /// <summary>即使绕过任务定义校验，轴单位或控制器归属不一致也不能向控制器发送插补。</summary>
        private static async Task CoordinatedRejectsWrongAxisCatalogAsync()
        {
            foreach (bool wrongUnit in new[] { true, false })
            {
                var card = new DelayedCoordinatedCard { EarlySuccess = true, WrongPosition = true };
                var cards = new MotionCardGroup(new IMotionCard[] { card });
                var io = new FakeLogicalIo();
                var runtime = new MachineRuntime(cards, new IStationFlow[0], new MachineAlarmService(), new FakeSafetyStatus(), controlInputIo: io);
                var catalog = new TaskResourceCatalog(new[] {
                    new TaskAxisInfo("X", "CardA", "mm", -100, 100, 0.01),
                    new TaskAxisInfo("Y", wrongUnit ? "CardA" : "OtherCard", wrongUnit ? "°" : "mm", -100, 100, 0.01) },
                    new string[0], new string[0], new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
                await runtime.ConnectAsync(CancellationToken.None);
                var device = new MachineTaskDevice(catalog, cards, io, new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value);
                device.ClaimMachine(new object());
                var execute = typeof(MachineTaskDevice).GetMethod("ExecuteCoordinatedAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Task move = (Task)execute.Invoke(device, new object[] { new[] { new CoordinatedAxisTarget("X", 10), new CoordinatedAxisTarget("Y", 5) }, Profile(), CancellationToken.None });
                bool rejected = false;
                try { await move; } catch (Exception) { rejected = true; }
                Ensure(rejected && !card.DispatchEntered.IsSet, wrongUnit ? "非直线毫米轴发出了插补。" : "轴的配置归属与实际卡不一致时发出了插补。");
            }
        }

        /// <summary>延迟派发尚未结算时，关闭不得交还设备控制权或把轴组当作已停稳。</summary>
        private static Task CoordinatedDispatchShutdownRaceAsync() => CoordinatedDispatchShutdownRaceCoreAsync();

        /// <summary>回归目标：驱动迟到启动时，停止流程必须自动结束整组动作。</summary>
        private static Task CoordinatedLateDispatchRequiresAutomaticStopAsync() => CoordinatedDispatchShutdownRaceCoreAsync();

        /// <summary>硬限位有效或无法读取时，不允许发出插补指令。</summary>
        private static async Task CoordinatedRejectsActiveOrUnknownLimitAsync()
        {
            foreach (bool? active in new bool?[] { true, null })
            {
                var card = new DelayedCoordinatedCard { EarlySuccess = true, WrongPosition = true };
                ((FakeAxis)System.Linq.Enumerable.First(card.Axes)).PositiveLimit = active;
                var cards = new MotionCardGroup(new IMotionCard[] { card });
                var io = new FakeLogicalIo();
                var runtime = new MachineRuntime(cards, new IStationFlow[0], new MachineAlarmService(), new FakeSafetyStatus(), controlInputIo: io);
                var catalog = new TaskResourceCatalog(new[] { new TaskAxisInfo("X", "CardA", "mm", -100, 100, 0.01), new TaskAxisInfo("Y", "CardA", "mm", -100, 100, 0.01) },
                    new string[0], new string[0], new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
                await runtime.ConnectAsync(CancellationToken.None);
                var device = new MachineTaskDevice(catalog, cards, io, new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value);
                device.ClaimMachine(new object());
                var execute = typeof(MachineTaskDevice).GetMethod("ExecuteCoordinatedAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Task move = (Task)execute.Invoke(device, new object[] { new[] { new CoordinatedAxisTarget("X", 10), new CoordinatedAxisTarget("Y", 5) }, Profile(), CancellationToken.None });
                bool rejected = false;
                try { await move; } catch (Exception) { rejected = true; }
                Ensure(rejected && !card.DispatchEntered.IsSet, "轴限位有效或未知时发出了插补命令。");
            }
        }

        /// <summary>插补缺少到位容差时拒绝发令；有容差时不得将错误终点视为成功。</summary>
        private static async Task CoordinatedRequiresToleranceAndTargetFeedbackAsync()
        {
            foreach (bool withTolerance in new[] { false, true })
            {
                var card = new DelayedCoordinatedCard { EarlySuccess = true, WrongPosition = true };
                var cards = new MotionCardGroup(new IMotionCard[] { card });
                var io = new FakeLogicalIo();
                var runtime = new MachineRuntime(cards, new IStationFlow[0], new MachineAlarmService(), new FakeSafetyStatus(), controlInputIo: io);
                var catalog = new TaskResourceCatalog(new[] { new TaskAxisInfo("X", "CardA", "mm", -100, 100, withTolerance ? (double?)0.01 : null), new TaskAxisInfo("Y", "CardA", "mm", -100, 100, withTolerance ? (double?)0.01 : null) },
                    new string[0], new string[0], new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
                await runtime.ConnectAsync(CancellationToken.None);
                var device = new MachineTaskDevice(catalog, cards, io, new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value);
                device.ClaimMachine(new object());
                var execute = typeof(MachineTaskDevice).GetMethod("ExecuteCoordinatedAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Task move = (Task)execute.Invoke(device, new object[] { new[] { new CoordinatedAxisTarget("X", 10), new CoordinatedAxisTarget("Y", 5) }, Profile(), CancellationToken.None });
                bool rejected = false;
                try { await move; } catch (Exception) { rejected = true; }
                Ensure(rejected, withTolerance ? "轴未到目标却报告插补成功。" : "缺少到位容差时不应启动插补。");
                if (!withTolerance) Ensure(!card.DispatchEntered.IsSet, "缺少到位容差时已发送运动。");
            }
        }

        /// <summary>适配器误报完成且轴仍在运动时，正式桥不可释放轴资源或报告成功。</summary>
        private static async Task CoordinatedEarlySuccessRequiresFeedbackAsync()
        {
            var card = new DelayedCoordinatedCard { EarlySuccess = true };
            var cards = new MotionCardGroup(new IMotionCard[] { card });
            var io = new FakeLogicalIo();
            var runtime = new MachineRuntime(cards, new IStationFlow[0], new MachineAlarmService(), new FakeSafetyStatus(), controlInputIo: io);
            var catalog = new TaskResourceCatalog(new[] { new TaskAxisInfo("X", "CardA", "mm", -100, 100, 0.01), new TaskAxisInfo("Y", "CardA", "mm", -100, 100, 0.01) },
                new string[0], new string[0], new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
            await runtime.ConnectAsync(CancellationToken.None);
            var device = new MachineTaskDevice(catalog, cards, io, new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value);
            var owner = new object();
            device.ClaimMachine(owner);
            var execute = typeof(MachineTaskDevice).GetMethod("ExecuteCoordinatedAsync", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Task task = (Task)execute.Invoke(device, new object[] { new[] { new CoordinatedAxisTarget("X", 10), new CoordinatedAxisTarget("Y", 5) }, Profile(), CancellationToken.None });
            bool rejected = false;
            try { await task; } catch (Exception) { rejected = true; }
            Ensure(rejected, "轴仍在运动时不应接受适配器的完成反馈。");
            ExpectMessage(() => device.ReleaseMachine(owner), "轴动作");
        }

        /// <summary>同时检查保守占用和迟发之后的自动停止。</summary>
        private static async Task CoordinatedDispatchShutdownRaceCoreAsync()
        {
            var card = new DelayedCoordinatedCard();
            var cards = new MotionCardGroup(new IMotionCard[] { card });
            var io = new FakeLogicalIo();
            var variables = new DeviceVariableStore(new DeviceVariableDefinition[0]);
            var runtime = new MachineRuntime(cards, new IStationFlow[0], new MachineAlarmService(), new FakeSafetyStatus(), controlInputIo: io);
            var catalog = new TaskResourceCatalog(new[] {
                new TaskAxisInfo("X", "CardA", "mm", -100, 100, 0.01),
                new TaskAxisInfo("Y", "CardA", "mm", -100, 100, 0.01) },
                new string[0], new string[0], new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
            await runtime.ConnectAsync(CancellationToken.None);
            var device = new MachineTaskDevice(catalog, cards, io, variables, runtime, runtime.ConnectionSessionId.Value);
            object owner = new object();
            device.ClaimMachine(owner);
            // 正式入口尚未放行，直接验证受保护的草稿路径；通过本测试也不等于允许启用正式能力。
            var execute = typeof(MachineTaskDevice).GetMethod("ExecuteCoordinatedAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Ensure(execute != null, "没有找到待核验的插补派发路径。");
            using (var cancel = new CancellationTokenSource())
            {
                Task move = (Task)execute.Invoke(device, new object[] { new[] {
                    new CoordinatedAxisTarget("X", 10), new CoordinatedAxisTarget("Y", 5) }, Profile(), cancel.Token });
                try
                {
                    Ensure(card.DispatchEntered.Wait(TimeSpan.FromSeconds(3)), "未进入模拟的迟到派发窗口。");
                    await runtime.BeginShutdownAsync(CancellationToken.None);
                    cancel.Cancel();
                    Ensure(SpinWait.SpinUntil(() => Volatile.Read(ref card.StopCalls) > 0, TimeSpan.FromSeconds(3)), "关闭后没有尝试组停止。");
                    Ensure(!move.IsCompleted, "原始驱动派发仍未返回，却提前宣布插补收尾。");
                    ExpectMessage(() => device.ReleaseMachine(owner), "轴动作");
                }
                finally { card.AllowDispatch.TrySetResult(true); }
                Ensure(card.StopCalls > 0, "没有在原始派发返回前尝试停止。");
                Ensure(card.LateDispatch.Wait(TimeSpan.FromSeconds(3)), "测试替身未模拟迟到运动。");
                Task settled = await Task.WhenAny(move, Task.Delay(TimeSpan.FromSeconds(2)));
                if (settled != move)
                {
                    card.ForceStop();
                    try { await move; } catch (OperationCanceledException) { }
                    throw new InvalidOperationException("原始派发迟到启动后没有自动再次停止，运动可能持续。");
                }
                try { await move; }
                catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                Ensure(card.StopCalls >= 2, "原始派发迟到启动后没有再次调用组停止。");
                Ensure(!card.Moving, "派发迟到后没有再次停止整组，不能确认安全交接。");
            }
        }

        /// <summary>组停止调用失败时，必须保留轴组占用并拒绝释放任务控制权。</summary>
        private static async Task CoordinatedStopFailureRetainsResourcesAsync()
        {
            var card = new DelayedCoordinatedCard { FailStop = true };
            var cards = new MotionCardGroup(new IMotionCard[] { card });
            var io = new FakeLogicalIo();
            var runtime = new MachineRuntime(cards, new IStationFlow[0], new MachineAlarmService(), new FakeSafetyStatus(), controlInputIo: io);
            var catalog = new TaskResourceCatalog(new[] {
                new TaskAxisInfo("X", "CardA", "mm", -100, 100, 0.01),
                new TaskAxisInfo("Y", "CardA", "mm", -100, 100, 0.01) },
                new string[0], new string[0], new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
            await runtime.ConnectAsync(CancellationToken.None);
            var device = new MachineTaskDevice(catalog, cards, io,
                new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value);
            object owner = new object();
            device.ClaimMachine(owner);
            var execute = typeof(MachineTaskDevice).GetMethod("ExecuteCoordinatedAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Ensure(execute != null, "没有找到待核验的插补派发路径。");
            using (var cancel = new CancellationTokenSource())
            {
                Task move = (Task)execute.Invoke(device, new object[] { new[] {
                    new CoordinatedAxisTarget("X", 10), new CoordinatedAxisTarget("Y", 5) }, Profile(), cancel.Token });
                try
                {
                    Ensure(card.DispatchEntered.Wait(TimeSpan.FromSeconds(3)), "未进入模拟的迟到派发窗口。");
                    cancel.Cancel();
                    Ensure(SpinWait.SpinUntil(() => Volatile.Read(ref card.StopCalls) > 0, TimeSpan.FromSeconds(3)), "未尝试第一次组停止。");
                    Ensure(!move.IsCompleted, "派发仍在途时不应确认动作结算。");
                    ExpectMessage(() => device.ReleaseMachine(owner), "轴动作");
                    card.AllowDispatch.TrySetResult(true);
                    Ensure(await Task.WhenAny(move, Task.Delay(TimeSpan.FromSeconds(5))) == move, "未上报组停止失败。");
                    try { await move; throw new InvalidOperationException("组停止失败却返回成功。"); }
                    catch (Exception error) { Ensure(error.Message.Contains("停止未确认"), error.Message); }
                    ExpectMessage(() => device.ReleaseMachine(owner), "轴动作");
                }
                finally
                {
                    card.AllowDispatch.TrySetResult(true);
                    if (SpinWait.SpinUntil(() => card.Moving, TimeSpan.FromSeconds(3))) card.ForceStop();
                }
            }
        }

        /// <summary>停止返回成功但速度反馈仍非零时，必须拒绝归还任务控制权。</summary>
        private static async Task CoordinatedUnconfirmedFeedbackRetainsResourcesAsync()
        {
            var card = new DelayedCoordinatedCard { StopLeavesNonzeroFeedback = true };
            var cards = new MotionCardGroup(new IMotionCard[] { card });
            var io = new FakeLogicalIo();
            var runtime = new MachineRuntime(cards, new IStationFlow[0], new MachineAlarmService(), new FakeSafetyStatus(), controlInputIo: io);
            var catalog = new TaskResourceCatalog(new[] {
                new TaskAxisInfo("X", "CardA", "mm", -100, 100, 0.01),
                new TaskAxisInfo("Y", "CardA", "mm", -100, 100, 0.01) },
                new string[0], new string[0], new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
            await runtime.ConnectAsync(CancellationToken.None);
            var device = new MachineTaskDevice(catalog, cards, io,
                new DeviceVariableStore(new DeviceVariableDefinition[0]), runtime, runtime.ConnectionSessionId.Value);
            object owner = new object();
            device.ClaimMachine(owner);
            var execute = typeof(MachineTaskDevice).GetMethod("ExecuteCoordinatedAsync",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Ensure(execute != null, "没有找到待核验的插补派发路径。");
            using (var cancel = new CancellationTokenSource())
            {
                Task move = (Task)execute.Invoke(device, new object[] { new[] {
                    new CoordinatedAxisTarget("X", 10), new CoordinatedAxisTarget("Y", 5) }, Profile(), cancel.Token });
                try
                {
                    Ensure(card.DispatchEntered.Wait(TimeSpan.FromSeconds(3)), "未进入延迟派发窗口。");
                    cancel.Cancel();
                    Ensure(SpinWait.SpinUntil(() => Volatile.Read(ref card.StopCalls) > 0, TimeSpan.FromSeconds(3)), "未尝试第一次组停止。");
                    card.AllowDispatch.TrySetResult(true);
                    Ensure(await Task.WhenAny(move, Task.Delay(TimeSpan.FromSeconds(5))) == move, "未完成停稳反馈核对。");
                    try { await move; throw new InvalidOperationException("速度仍非零却返回成功。"); }
                    catch (Exception error) { Ensure(error.Message.Contains("停止未确认"), error.Message); }
                    ExpectMessage(() => device.ReleaseMachine(owner), "轴动作");
                }
                finally { card.AllowDispatch.TrySetResult(true); card.ForceStop(); }
            }
        }

        /// <summary>模拟控制器已进入驱动后卡住：取消不能撤销在途下发，测试用门显式释放。</summary>
        private sealed class DelayedCoordinatedCard : IMotionCard, ICoordinatedMotionCard
        {
            /// <summary>动作已进入驱动方法。</summary>
            internal readonly ManualResetEventSlim DispatchEntered = new ManualResetEventSlim();
            /// <summary>测试驱动在等待后迟到启动。</summary>
            internal readonly ManualResetEventSlim LateDispatch = new ManualResetEventSlim();
            /// <summary>测试决定何时允许原始派发返回。</summary>
            internal readonly TaskCompletionSource<bool> AllowDispatch = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            /// <summary>等待组停止。</summary>
            private readonly TaskCompletionSource<bool> _dispatched = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            /// <summary>动作停止后的完成状态。</summary>
            private readonly TaskCompletionSource<bool> _completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            /// <summary>记录模拟轴组是否运动。</summary>
            internal volatile bool Moving;
            /// <summary>模拟组停止调用失败。</summary>
            internal bool FailStop;
            /// <summary>模拟停止调用成功但轴反馈速度仍非零。</summary>
            internal bool StopLeavesNonzeroFeedback;
            /// <summary>模拟适配器在轴仍运动时误报完成。</summary>
            internal bool EarlySuccess;
            /// <summary>模拟停止但位置没有到目标。</summary>
            internal bool WrongPosition;
            /// <summary>记录停止尝试次数。</summary>
            internal int StopCalls;
            /// <summary>控制器编号。</summary>
            public string ControllerId => "CardA";
            /// <summary>测试控制器始终连接。</summary>
            public bool IsConnected => true;
            /// <summary>两根逻辑轴。</summary>
            public IReadOnlyCollection<IAxis> Axes { get; } = new IAxis[] { new FakeAxis("X"), new FakeAxis("Y") };
            /// <summary>无需真实连接。</summary>
            public Task ConnectAsync(CancellationToken token) => Task.CompletedTask;
            /// <summary>无需真实断开。</summary>
            public Task DisconnectAsync(CancellationToken token) => Task.CompletedTask;
            /// <summary>模拟进入驱动后晚于取消才启动的动作，直到收到再次停止才返回。</summary>
            public ICoordinatedMotionOperation BeginLinearAbsolute(string commandId, IReadOnlyList<CoordinatedAxisTarget> targets, AxisMotionProfile profile)
            {
                DispatchEntered.Set();
                if (EarlySuccess)
                {
                    if (!WrongPosition) ((FakeAxis)System.Linq.Enumerable.First(Axes)).ReportedVelocity = 0.2;
                    _dispatched.TrySetResult(true);
                    _completion.TrySetResult(true);
                    return new DelayedCoordinatedOperation(this);
                }
                _ = DispatchAsync();
                return new DelayedCoordinatedOperation(this);
            }
            /// <summary>保留派发过程与运动过程的独立结算状态。</summary>
            private async Task DispatchAsync()
            {
                await AllowDispatch.Task.ConfigureAwait(false);
                Moving = true;
                LateDispatch.Set();
                _dispatched.TrySetResult(true);
            }
            /// <summary>独立提供发令结算、动作完成与组停止。</summary>
            private sealed class DelayedCoordinatedOperation : ICoordinatedMotionOperation
            {
                /// <summary>当前测试卡。</summary>
                private readonly DelayedCoordinatedCard _card;
                /// <summary>构建动作凭证。</summary>
                internal DelayedCoordinatedOperation(DelayedCoordinatedCard card) { _card = card; }
                /// <summary>原始运动命令派发结算。</summary>
                public Task DispatchCompletion => _card._dispatched.Task;
                /// <summary>动作停止或完成状态。</summary>
                public Task Completion => _card._completion.Task;
                /// <summary>模拟可先于派发到达但无法阻止迟到运动的停止命令。</summary>
                public Task StopAsync(CancellationToken token)
                {
                    Interlocked.Increment(ref _card.StopCalls);
                    if (_card.FailStop) throw new InvalidOperationException("测试组停止失败。");
                    if (_card.Moving) _card.ForceStop();
                    return Task.CompletedTask;
                }
            }
            /// <summary>测试通过独立路径停止迟到的模拟运动。</summary>
            internal void ForceStop()
            {
                Moving = false;
                if (StopLeavesNonzeroFeedback) ((FakeAxis)System.Linq.Enumerable.First(Axes)).ReportedVelocity = 0.2;
                _completion.TrySetCanceled();
            }
        }
    }
}
