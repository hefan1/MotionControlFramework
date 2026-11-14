using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Adapter.MotionCard.Virtual;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Safety;

namespace MotionControl.VirtualAdapter.Checks
{
    /// <summary>通过正式 Runtime 和真实软件控制器检查停止、复位及连接隔离。</summary>
    internal static partial class Program
    {
        /// <summary>任务回调可控延迟；运动卡、急停输入、轴复位和停稳反馈均走 Virtual 适配器。</summary>
        private static async Task CheckRuntimeTransitionsAsync(int port)
        {
            var token = CancellationToken.None;
            var axisDefinition = new AxisHardwareDefinition
                { Name = "Transition_X", ControllerId = "TransitionCard", AxisNumber = 1, PositionTolerance = 0.01 };
            var input = new DigitalIoHardwareDefinition
                { Name = "TransitionEmergencyStop", ControllerId = "TransitionCard", Channel = 44, ActiveHigh = true };
            var card = new VirtualMotionCard("TransitionCard", new[] { axisDefinition }, new[] { input },
                new DigitalIoHardwareDefinition[0], port, Path.Combine(DiagnosticsRoot, "runtime-transitions"));
            var group = new MotionCardGroup(new IMotionCard[] { card });
            var axis = group.GetAxis("Transition_X");
            var alarms = new MachineAlarmService();
            var station = new DeferredResetStation();
            var runtime = new MachineRuntime(group, new IStationFlow[] { station }, alarms,
                new LogicalIoEmergencyStopStatus(card, input.Name));
            var transitions = new ConcurrentQueue<MachineStateTransition>();
            runtime.StateTransitioned += (_, change) => transitions.Enqueue(change);
            var alarm = new MachineAlarmDefinition("CHECK_STOP", "并发停机报警", MachineAlarmKind.StopMachine);
            DeferredPauseOwner owner = null;
            try
            {
                await runtime.ConnectAsync(token);
                await runtime.ResetAsync(token);
                RequireCommandState(runtime.LatestStateTransition is MachineStateTransition reset
                    && reset.From == MachineRunState.ResetRequired && reset.To == MachineRunState.Ready
                    && reset.Reason.Contains("复位"), "复位未提供旧状态、新状态和操作原因");
                Guid session = runtime.ConnectionSessionId.Value;
                owner = new DeferredPauseOwner();
                await runtime.AcquireTaskEngineControlAsync(owner, token);
                await runtime.BeginTaskEngineRunAsync(session, owner, token);
                Task first = runtime.StopAutomaticProductionAsync(token);
                RequireCommandState(!first.IsCompleted && owner.PauseCalls == 1, "首次停止未进入任务暂停回调");
                Task repeated = runtime.StopAutomaticProductionAsync(token);
                await RequireCommandRejectedAsync(() => runtime.ResetAsync(token, true), "停止收尾期间复位", "停止仍在收尾");
                owner.FinishPause();
                await Task.WhenAll(first, repeated);
                await runtime.StopAutomaticProductionAsync(token);
                RequireCommandState(owner.PauseCalls == 1 && runtime.State == MachineRunState.Stopped
                    && runtime.ProductionStopReviewRequired && (await axis.ReadStatusAsync(token)).HasStoppedMotionFeedback(),
                    "重复停止再次发起暂停、改写状态或缺少实际停稳反馈");
                RequireCommandState(runtime.LatestStateTransition.To == MachineRunState.Stopped
                    && runtime.LatestStateTransition.Reason.Contains("停稳"), "停止状态缺少停稳原因");
                await RequireCommandRejectedAsync(() => runtime.ResetAsync(token), "停止后普通复位", "明确确认");
                await runtime.ResetAsync(token, true);
                RequireCommandState(runtime.State == MachineRunState.Ready && !runtime.ProductionStopReviewRequired,
                    "确认现场后复位未解除停止门禁");
                runtime.ReleaseTaskEngineControl(owner);
                owner = null;
                Console.WriteLine("[通过] 并发及重复停止共享结果，核查门禁保留，显式复位后就绪");

                owner = new DeferredPauseOwner();
                await runtime.AcquireTaskEngineControlAsync(owner, token);
                await runtime.BeginTaskEngineRunAsync(session, owner, token);
                Task alarmedStop = runtime.StopAutomaticProductionAsync(token);
                RequireCommandState(!alarmedStop.IsCompleted && owner.PauseCalls == 1, "报警前停止未进入任务收尾");
                alarms.ReportCondition(alarm, "工位一", true, "停止收尾期间触发");
                owner.FinishPause();
                await RequireCommandRejectedAsync(() => alarmedStop, "报警期间确认停止", "不能确认停止");
                RequireCommandState(runtime.State == MachineRunState.Alarmed && runtime.ProductionStopReviewRequired
                    && alarms.HasLatchedStopAlarm && runtime.LastError.Message.Contains(alarm.Code),
                    "并发停止覆盖了报警来源或解除门禁");
                await RequireCommandRejectedAsync(() => runtime.ResetAsync(token, true), "报警仍有效时复位", "条件仍成立");
                alarms.ReportCondition(alarm, "工位一", false, null);
                // 新报警在本轮复位已完成轴复位后发生并恢复，仍须保留锁存。
                var newAlarm = new MachineAlarmDefinition("CHECK_RESET", "复位期间的新停机报警", MachineAlarmKind.StopMachine);
                TaskCompletionSource<bool> resetGate = station.HoldNextReset();
                Task interruptedReset = runtime.ResetAsync(token, true);
                await station.WaitForResetAsync();
                try
                {
                    alarms.ReportCondition(newAlarm, "工位一", true, "复位中触发");
                    alarms.ReportCondition(newAlarm, "工位一", false, null);
                }
                finally { resetGate.TrySetResult(true); }
                await RequireCommandRejectedAsync(() => interruptedReset, "复位期间短时新报警", "复位期间出现新的停机报警");
                RequireCommandState(runtime.State == MachineRunState.Alarmed && runtime.ProductionStopReviewRequired
                    && alarms.Alarms.Any(record => record.Definition.Code == newAlarm.Code)
                    && alarms.Alarms.Any(record => record.Definition.Code == alarm.Code),
                    "本轮复位清除了新报警或旧核查门禁");
                await runtime.ResetAsync(token, true);
                runtime.ReleaseTaskEngineControl(owner);
                owner = null;
                Console.WriteLine("[通过] 报警与停止并发，复位期间新报警保留锁存及复位门禁");

                await runtime.DisconnectAsync(token);
                await runtime.ConnectAsync(token);
                var releaseEmergencyReset = station.HoldNextReset();
                Task resetWithEmergency = runtime.ResetAsync(token);
                await station.WaitForResetAsync();
                try
                {
                    RequireCommandState(SendRaw(port, "{\"command\":\"setInput\",\"channel\":44,\"value\":true}").Contains("\"ok\":true"),
                        "控制器未接受模拟急停输入");
                }
                finally { releaseEmergencyReset.TrySetResult(true); }
                try
                {
                    await RequireCommandRejectedAsync(() => resetWithEmergency, "复位收尾期间急停", "条件仍成立");
                    RequireCommandState(runtime.State == MachineRunState.Alarmed && alarms.HasLatchedStopAlarm,
                        "真实逻辑 IO 急停没有阻止复位进入就绪");
                }
                finally
                {
                    RequireCommandState(SendRaw(port, "{\"command\":\"setInput\",\"channel\":44,\"value\":false}").Contains("\"ok\":true")
                        && !await card.ReadInputAsync(input.Name, token), "未恢复模拟急停输入");
                }
                await runtime.ResetAsync(token);
                session = runtime.ConnectionSessionId.Value;
                Console.WriteLine("[通过] 复位收尾重新读取急停 DI，急停有效拒绝就绪，恢复输入后可再次复位");

                owner = new DeferredPauseOwner();
                await runtime.AcquireTaskEngineControlAsync(owner, token);
                await runtime.BeginTaskEngineRunAsync(session, owner, token);
                Task oldStop = runtime.StopAutomaticProductionAsync(token);
                RequireCommandState(!oldStop.IsCompleted && owner.PauseCalls == 1, "旧停止未进入任务收尾");
                // 模拟同一任务另一条已完成的故障收尾路径，允许停稳设备退出原会话。
                await runtime.FinishTaskEngineRunAsync(session, owner, true, new InvalidOperationException("任务故障已收尾"));
                runtime.ReleaseTaskEngineControl(owner);
                var oldOwner = owner;
                owner = null;
                await runtime.DisconnectAsync(token);
                await runtime.ConnectAsync(token);
                Guid currentSession = runtime.ConnectionSessionId.Value;
                RequireCommandState(currentSession != session, "重连未生成新的连接标识");
                oldOwner.FinishPause();
                await RequireCommandRejectedAsync(() => oldStop, "重连后旧停止回调", "连接会话");
                RequireCommandState(runtime.State == MachineRunState.ResetRequired && runtime.LastError == null
                    && runtime.ConnectionSessionId == currentSession && runtime.ProductionStopReviewRequired,
                    "旧停止回调改写了新会话，或重连绕过了旧工步核查");
                await runtime.ResetAsync(token, true);
                RequireCommandState(runtime.State == MachineRunState.Ready && (await axis.ReadStatusAsync(token)).HasStoppedMotionFeedback(),
                    "重连后的复位未通过真实停稳反馈");
                Console.WriteLine("[通过] 断连重连后旧停止回调被拒绝，新连接保留原核查要求");

                await runtime.DisconnectAsync(token);
                await runtime.ConnectAsync(token);
                var releaseReset = station.HoldNextReset();
                Task resetOnLostConnection = runtime.ResetAsync(token);
                await station.WaitForResetAsync();
                try { runtime.InvalidateConnectionSessionOnLoss(); }
                finally { releaseReset.TrySetResult(true); }
                await RequireCommandRejectedAsync(() => resetOnLostConnection, "原连接失效后的复位回调", "连接会话");
                RequireCommandState(runtime.State == MachineRunState.ResetRequired && runtime.ConnectionSessionId == null,
                    "旧复位回调将失效连接标记为就绪");
                await runtime.DisconnectAsync(token);
                await runtime.ConnectAsync(token);
                await runtime.ResetAsync(token);
                Console.WriteLine("[通过] 复位回调失效后未发布就绪，新连接需重新复位");

                await runtime.StartAsync(token);
                for (int i = 0; i < 100 && runtime.ReadStationExecutionStatus(station)?.State != StationOperationState.Running; i++)
                    await Task.Delay(20);
                RequireCommandState(runtime.ReadStationExecutionStatus(station)?.State == StationOperationState.Running,
                    "未记录 C# 工位自身进入运行");
                await runtime.PauseAsync(token);
                RequireCommandState(runtime.ReadStationExecutionStatus(station)?.State == StationOperationState.Paused
                    && runtime.ReadStationExecutionStatus(station).PreviousState == StationOperationState.Running
                    && runtime.ReadStationExecutionStatus(station).Reason.Contains("保留工步"),
                    "未记录 C# 工位退出并保留工步");
                Console.WriteLine("[通过] C# 工位运行和暂停由实际调度结果确认");

                var last = runtime.LatestStateTransition;
                await runtime.WaitForStateTransitionNotificationsAsync();
                var history = transitions.ToArray();
                RequireCommandState(history.Length > 0 && history.Last().Sequence == last.Sequence
                    && history.Select((change, index) => change.Sequence == index + 1
                        && (index == 0 || change.From == history[index - 1].To)).All(matches => matches),
                    "状态通知遗漏、顺序错误或旧状态不一致");
                Console.WriteLine("[通过] 整机状态通知按序包含旧状态、新状态及原因");
            }
            finally
            {
                if (owner != null)
                {
                    owner.FinishPause();
                    if (runtime.State == MachineRunState.Running || runtime.State == MachineRunState.Pausing)
                        await runtime.FinishTaskEngineRunAsync(runtime.ConnectionSessionId.Value, owner, true,
                            new InvalidOperationException("检查退出"));
                    runtime.ReleaseTaskEngineControl(owner);
                }
                if (card.IsConnected)
                {
                    RequireCommandState((await axis.ReadStatusAsync(token)).HasStoppedMotionFeedback(), "检查退出前轴未确认停稳");
                    await runtime.DisconnectAsync(token);
                }
            }
        }

        /// <summary>只延迟工位复位回调，不参与运动命令或反馈。</summary>
        private sealed class DeferredResetStation : IStationFlow
        {
            /// <summary>用于标记工位复位回调已开始。</summary>
            private TaskCompletionSource<bool> _entered;

            /// <summary>只暂停下一次工位复位。</summary>
            private TaskCompletionSource<bool> _release;

            /// <summary>回归工位名称。</summary>
            public string StationName => "验证工位";

            /// <summary>本检查只调用工位复位。</summary>
            public string CurrentStepName => "等待";

            /// <summary>验证调度器运行与受控暂停，等待取消且不产生物理动作。</summary>
            public Task ExecuteCurrentStepAsync(CancellationToken cancellationToken) =>
                Task.Delay(Timeout.Infinite, cancellationToken);

            /// <summary>需要检查并发时，等待释放后再报告工位复位完成。</summary>
            public Task ResetAsync(CancellationToken cancellationToken)
            {
                var release = Interlocked.Exchange(ref _release, null);
                if (release == null) return Task.CompletedTask;
                _entered.TrySetResult(true);
                return release.Task;
            }

            /// <summary>安排下一次复位暂停，供报警按顺序进入。</summary>
            public TaskCompletionSource<bool> HoldNextReset()
            {
                _entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                _release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                return _release;
            }

            /// <summary>确认报警注入发生在工位复位调用之后。</summary>
            public async Task WaitForResetAsync()
            {
                if (await Task.WhenAny(_entered.Task, Task.Delay(TimeSpan.FromSeconds(5))) != _entered.Task)
                    throw new TimeoutException("工位复位回调未按期开始。");
            }
        }

        /// <summary>只控制任务暂停的返回时机；不替代运动卡、轴或报警服务。</summary>
        private sealed class DeferredPauseOwner : IAutomaticProductionPause, ITaskResourceRecoveryState
        {
            /// <summary>等待检查释放的任务暂停回调。</summary>
            private readonly TaskCompletionSource<bool> _pause = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

            /// <summary>任务入口收到的暂停请求数。</summary>
            public int PauseCalls { get; private set; }

            /// <summary>检查已明确完成该任务的暂停。</summary>
            public bool IsAutomaticPauseConfirmed => _pause.Task.Status == TaskStatus.RanToCompletion;

            /// <summary>记录调用并等待检查模拟任务退出。</summary>
            public Task PauseAutomaticProductionAsync()
            {
                PauseCalls++;
                return _pause.Task;
            }

            /// <summary>此任务只等待，不持有轴外的夹具或在制品资源。</summary>
            public TaskResourceRecoveryState GetResourceRecoveryState() => TaskResourceRecoveryState.Clear;

            /// <summary>允许暂停回调在指定时机返回。</summary>
            public void FinishPause() => _pause.TrySetResult(true);
        }
    }
}
