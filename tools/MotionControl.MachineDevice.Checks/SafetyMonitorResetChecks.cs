using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Safety;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.MachineDevice.Checks
{
    internal static partial class Program
    {
        /// <summary>普通工艺报警后的复位必须等待旧急停监控，不能以状态已经Alarmed冒充监控已结束。</summary>
        private static void RunSafetyMonitorResetChecks(ref int failures)
        {
            Run("普通报警复位等待旧急停监控再允许显式启动", () => SafetyMonitorResetAsync(false).GetAwaiter().GetResult(), ref failures);
            Run("旧急停监控取消失败保留Alarmed和原任务", () => SafetyMonitorResetAsync(true).GetAwaiter().GetResult(), ref failures);
        }

        private static async Task SafetyMonitorResetAsync(bool cancellationFails)
        {
            var axis = new FakeAxis("X");
            var card = new FakeMotionCard("CardA", axis);
            var safety = new HeldSafetyRead { CancellationFails = cancellationFails };
            var alarms = new MachineAlarmService();
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }), alarms, safety,
                safetyPollInterval: TimeSpan.FromMilliseconds(1));
            safety.IsRunning = () => runtime.State == MachineRunState.Running;
            var owner = new IdleMonitorOwner();
            Task reset = null;
            Task oldMonitor = null;
            Exception failure = null;
            await runtime.ConnectAsync(CancellationToken.None);
            await runtime.AcquireTaskEngineControlAsync(owner, CancellationToken.None);
            try
            {
                await runtime.ResetAsync(CancellationToken.None);
                safety.Armed = true;
                await runtime.BeginTaskEngineRunAsync(CancellationToken.None);
                await WaitForMonitorCheckAsync(safety.ReadEntered.Task, "旧急停监控没有进入受控读取。");
                oldMonitor = ReadMonitorTask(runtime);
                var alarm = new MachineAlarmDefinition("PROCESS_TEST", "工艺反馈超时", MachineAlarmKind.StopMachine);
                alarms.ReportCondition(alarm, "Process", true, "普通工艺反馈超时");
                await WaitForMonitorConditionAsync(() => runtime.State == MachineRunState.Alarmed, "普通工艺报警未发布Alarmed。");
                alarms.ReportCondition(alarm, "Process", false, "工艺反馈已恢复");

                reset = runtime.ResetAsync(CancellationToken.None);
                await WaitForMonitorConditionAsync(() => reset.IsCompleted || safety.CancellationObserved.Task.IsCompleted,
                    "复位既未收尾旧监控，也没有返回。");
                if (cancellationFails)
                {
                    try { await reset; }
                    catch (Exception error) { failure = error; }
                    Ensure(failure != null && runtime.State == MachineRunState.Alarmed && !oldMonitor.IsCompleted,
                        "旧监控取消失败时复位仍成功发布Ready，或丢失原监控任务。");
                    Ensure(failure.ToString().Contains("测试旧监控取消回调失败"), "复位收尾覆盖了旧监控取消失败的原始原因。");
                    Ensure(ReferenceEquals(ReadMonitorTask(runtime), oldMonitor), "失败收尾替换了原监控证据。");
                    Console.WriteLine("[通过] 急停监控取消失败保持Alarmed和原监控任务。");
                }
                else
                {
                    Ensure(!reset.IsCompleted && runtime.State != MachineRunState.Ready && !oldMonitor.IsCompleted,
                        "旧急停监控还在读取时复位已返回或发布Ready，新启动会撞上旧监控。");
                    safety.Armed = false;
                    safety.Release.TrySetResult(true);
                    await WaitForMonitorCheckAsync(reset, "旧监控放行后复位未完成。");
                    Ensure(oldMonitor.IsCompleted && runtime.State == MachineRunState.Ready,
                        "复位完成没有确认旧监控结束。");
                    await runtime.BeginTaskEngineRunAsync(CancellationToken.None);
                    Ensure(runtime.State == MachineRunState.Running && !ReferenceEquals(ReadMonitorTask(runtime), oldMonitor),
                        "复位后无法建立新的唯一急停监控。");
                    Console.WriteLine("[通过] 复位等待旧监控结束，再显式启动新的唯一监控。");
                }
                Ensure(axis.MoveCalls == 0, "监控生命周期回归下发了轴动作。");
            }
            finally
            {
                safety.Armed = false;
                safety.Release.TrySetResult(true);
                if (reset != null)
                {
                    try { await WaitForMonitorCheckAsync(reset, "复位检查收尾超时。"); }
                    catch (Exception error) { if (!cancellationFails) throw; Console.WriteLine("[保留预期取消失败] " + error.Message); }
                }
                if (oldMonitor != null) await WaitForMonitorCheckAsync(oldMonitor, "已放行的旧监控没有结束。");
                await runtime.FinishTaskEngineRunAsync(false, null);
                runtime.ReleaseTaskEngineControl(owner);
                await runtime.DisconnectAsync(CancellationToken.None);
            }
        }

        private static Task ReadMonitorTask(MachineRuntime runtime)
            => (Task)typeof(MachineRuntime).GetField("_safetyMonitorTask", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(runtime);

        private static async Task WaitForMonitorCheckAsync(Task operation, string reason)
        {
            if (await Task.WhenAny(operation, Task.Delay(5000)) != operation) throw new TimeoutException(reason);
            await operation;
        }

        private static async Task WaitForMonitorConditionAsync(Func<bool> condition, string reason)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!condition())
            {
                if (DateTime.UtcNow >= deadline) throw new TimeoutException(reason);
                await Task.Delay(5);
            }
        }

        /// <summary>只挂起运行期的一次旧读取；复位直接采样保持正常，模拟SDK稍后才结束的旧读。</summary>
        private sealed class HeldSafetyRead : IConfigurableMachineSafetyStatus
        {
            internal readonly TaskCompletionSource<bool> ReadEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> CancellationObserved = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal readonly TaskCompletionSource<bool> Release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            internal Func<bool> IsRunning;
            internal bool Armed;
            internal bool CancellationFails;
            public bool IsConfigured => true;
            public async Task<bool> ReadEmergencyStopActiveAsync(CancellationToken cancellationToken)
            {
                if (!Armed || IsRunning?.Invoke() != true) return false;
                using (cancellationToken.Register(() =>
                {
                    CancellationObserved.TrySetResult(true);
                    if (CancellationFails) throw new InvalidOperationException("测试旧监控取消回调失败。");
                }))
                {
                    ReadEntered.TrySetResult(true);
                    await Release.Task.ConfigureAwait(false);
                }
                return false;
            }
        }

        private sealed class IdleMonitorOwner : IAutomaticProductionPause, ITaskResourceRecoveryState
        {
            public bool IsAutomaticPauseConfirmed => true;
            public Task PauseAutomaticProductionAsync() => Task.CompletedTask;
            public TaskResourceRecoveryState GetResourceRecoveryState() => TaskResourceRecoveryState.Clear;
        }
    }
}
