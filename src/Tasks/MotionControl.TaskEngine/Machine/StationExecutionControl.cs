using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Execution;

namespace MotionControl.TaskEngine.Machine
{
    /// <summary>具体工位的运行记录，只由设备控制器与受控执行器共享，不对外暴露可变对象。</summary>
    internal sealed class StationExecutionControl
    {
        /// <summary>所属设备会话。</summary>
        internal TaskMachineController Machine { get; }
        /// <summary>启动时冻结的工位定义。</summary>
        internal StationTaskConfiguration Configuration { get; }
        /// <summary>当前周期运行，整机锁内替换。</summary>
        internal TaskRun CurrentRun { get; set; }
        /// <summary>最近完成周期的快照。</summary>
        internal TaskRunSnapshot LastRun { get; set; }
        /// <summary>本会话成功完成的周期数。</summary>
        internal long CompletedCycles { get; set; }
        /// <summary>当前工位阶段。</summary>
        internal StationTaskState State { get; private set; }
        /// <summary>最近一次转换的来源阶段，未发生转换时为空。</summary>
        internal StationTaskState? PreviousState { get; private set; }
        /// <summary>最近一次实际转换的原因，同阶段采样不会覆盖。</summary>
        internal string TransitionReason { get; private set; }
        /// <summary>当前等待或阶段说明。</summary>
        internal string Detail { get; set; }
        /// <summary>交接等待的结构化证据；开始新周期时清空，避免显示上一周期信号。</summary>
        internal TaskStepDiagnostics Diagnostics { get; set; }
        /// <summary>故障步骤等待下一次复位后启动的许可，整机锁内替换。</summary>
        internal TaskCompletionSource<bool> RecoveryPermit { get; set; }
        /// <summary>调试时等待操作员放行的同级节点，整机锁内发布和消费。</summary>
        internal PendingTaskDebugStep PendingDebugStep { get; set; }
        /// <summary>已获单步许可且工步尚未完成的周期，暂停后用于重新核对其请求信号。</summary>
        internal TaskRun AuthorizedDebugRun { get; set; }
        /// <summary>执行器已异常结束，无法保证当前节点进度时禁止直接复位续跑。</summary>
        internal bool Unrecoverable { get; set; }
        /// <summary>当前正在执行或等待发布完成的请求绑定；故障恢复仍使用同一任务身份。</summary>
        internal StationAutomaticTaskConfiguration ActiveBinding { get; set; }
        /// <summary>已发布完成而请求方尚未复归的绑定，不能再次接收同一个高电平。</summary>
        internal HashSet<string> PendingCompletionBindingIds { get; } = new HashSet<string>(System.StringComparer.OrdinalIgnoreCase);
        /// <summary>每个绑定完成后的下次可执行时刻，使用单调计时器时基。</summary>
        internal Dictionary<string, long> NextEligibleTimestamp { get; } = new Dictionary<string, long>(System.StringComparer.OrdinalIgnoreCase);

        /// <summary>建立一个清楚的工位记录，没有额外线程或硬件对象。</summary>
        internal StationExecutionControl(TaskMachineController machine, StationTaskConfiguration configuration)
        {
            Machine = machine; Configuration = configuration;
            State = configuration.Enabled ? StationTaskState.WaitingInitialization : StationTaskState.Disabled;
            Detail = configuration.Enabled ? "等待设备启动和初始化。" : "未启用。";
        }

        /// <summary>在整机锁内一并提交阶段与原因，重复采样只更新当前详情。</summary>
        internal void TransitionTo(StationTaskState next, string reason)
        {
            if (State != next)
            {
                PreviousState = State;
                State = next;
                TransitionReason = reason;
            }
            Detail = reason;
        }

        /// <summary>当前动作完成收尾后报告故障，暂停整机并等待复位启动；保留当前调用栈。</summary>
        internal async Task RecoverAsync(TaskExecutionScope scope, TaskExecutionException error)
        {
            scope.Token.ThrowIfCancellationRequested();
            Task permit = await Machine.ReportNodeFaultAsync(this, error,
                scope.DeviceActionStoppedForPause ? null : scope.Node as DeviceActionNode).ConfigureAwait(false);
            await WaitSignalAsync(permit, scope.Token).ConfigureAwait(false);
            await scope.ResetTimeBudgetAsync().ConfigureAwait(false);
        }

        /// <summary>异步等待许可或取消，恢复后及时释放令牌注册，不遗留无限延时任务。</summary>
        internal static async Task WaitSignalAsync(Task signal, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelled.TrySetCanceled()))
            {
                await Task.WhenAny(signal, cancelled.Task).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                await signal.ConfigureAwait(false);
            }
        }
    }
}
