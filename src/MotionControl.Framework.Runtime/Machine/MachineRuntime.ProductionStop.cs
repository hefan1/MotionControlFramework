using System;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.Framework.Runtime.Machine
{
    /// <summary>区分暂停和结束本次自动生产；保留旧工步及现场资源供核查。</summary>
    public sealed partial class MachineRuntime
    {
        /// <summary>最近一次停止反馈读取；超时后仍须等原始调用退出，不能抢先复位。</summary>
        private Task _stopFeedbackInFlight = Task.CompletedTask;

        /// <summary>停止请求之后，旧工步是否仍需操作员明确核查。</summary>
        public bool ProductionStopReviewRequired
        {
            get { lock (_statusLock) return _productionStopReviewRequired; }
        }

        /// <summary>冻结启动资格，受控暂停当前入口并复核轴和资源；不释放输出或清空工步。</summary>
        public async Task StopAutomaticProductionAsync(CancellationToken cancellationToken)
        {
            Guid? session = ConnectionSessionId;
            CancellationTokenSource preparation;
            lock (_preparationSync) preparation = _preparationCancellation;
            if (IsPreparing)
            {
                if (session.HasValue) EnsureConnectionSessionCurrent(session, "请求准备停止");
                await StopPreparationAsync(cancellationToken, preparation).ConfigureAwait(false);
                return;
            }

            TaskCompletionSource<bool> operation;
            bool startsStop;
            IAutomaticProductionPause taskPause;
            bool needsPause;
            await _commandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (IsShutdownInProgress) throw new InvalidOperationException("设备正在退出收尾，不能另行结束生产。");
                lock (_controlOwnerLock) taskPause = _taskEngineOwner as IAutomaticProductionPause;
                operation = BeginProductionStopTransition(session, out startsStop, out needsPause);
            }
            finally { _commandLock.Release(); }

            if (operation == null) return;
            if (startsStop)
            {
                try
                {
                    if (needsPause)
                    {
                        if (taskPause != null) await PauseTaskProductionAsync(session, taskPause, cancellationToken).ConfigureAwait(false);
                        else await PauseStationProductionAsync(session, cancellationToken, allowAlreadyPaused: true).ConfigureAwait(false);
                    }
                    await ConfirmProductionStoppedAsync(session, operation, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception error)
                {
                    PublishStopOrResetFailure(session, error, operation);
                }
            }
            else if (cancellationToken.CanBeCanceled)
            {
                // 取消重复请求的等待不取消原停止动作。
                var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (cancellationToken.Register(() => cancelled.TrySetResult(true)))
                    if (await Task.WhenAny(operation.Task, cancelled.Task).ConfigureAwait(false) != operation.Task)
                        cancellationToken.ThrowIfCancellationRequested();
            }
            await operation.Task.ConfigureAwait(false);
        }

        /// <summary>只有流程已暂停、资源可确认且所有映射轴均反馈停稳后才显示已停止。</summary>
        private async Task ConfirmProductionStoppedAsync(Guid? session, TaskCompletionSource<bool> operation, CancellationToken cancellationToken)
        {
            await _commandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                EnsureConnectionSessionCurrent(session, "确认停止");
                EnsureProductionStopCanBeConfirmed();
                EnsureNoManualOperationsInProgress("确认生产停止");
                if (_flowScheduler.IsRunning || !_flowScheduler.IsSettlementConfirmed)
                    throw new InvalidOperationException("工位动作仍在收尾，不能确认停止。");
                if (ControlOwner == MachineControlOwner.TaskEngine)
                {
                    IAutomaticProductionPause taskPause;
                    lock (_controlOwnerLock) taskPause = _taskEngineOwner as IAutomaticProductionPause;
                    if (taskPause == null || !taskPause.IsAutomaticPauseConfirmed)
                        throw new InvalidOperationException("任务执行器未确认暂停及动作收尾，不能确认生产停止。");
                    TaskResourceRecoveryState resources = GetTaskResourceRecoveryState();
                    if (resources == TaskResourceRecoveryState.Blocked || resources == TaskResourceRecoveryState.Unknown)
                        throw new InvalidOperationException("任务资源待确认或无法读取，不能确认生产停止。");
                }
                foreach (IAxis axis in _motionCards.Axes)
                {
                    EnsureConnectionSessionCurrent(session, "读取停稳反馈");
                    AxisStatus status = await ReadStopFeedbackAsync(axis, cancellationToken).ConfigureAwait(false);
                    if (!AxisStopFeedback.IsConfirmedStopped(status))
                        throw new InvalidOperationException("逻辑轴 '" + axis.Name + "' 仍在运动或停止状态未知。");
                }
                CompleteProductionStopTransition(session, operation);
            }
            finally { _commandLock.Release(); }
        }

        /// <summary>限时读取停稳反馈；超时保留原始读取任务，不能据此认定设备安全。</summary>
        private async Task<AxisStatus> ReadStopFeedbackAsync(IAxis axis, CancellationToken cancellationToken)
        {
            Task<AxisStatus> reading = axis.ReadStatusAsync(cancellationToken);
            if (reading == null) throw new InvalidOperationException("轴 '" + axis.Name + "' 未返回状态读取任务。");
            Volatile.Write(ref _stopFeedbackInFlight, reading);
            Task timeout = Task.Delay(_pauseTimeout, cancellationToken);
            if (await Task.WhenAny(reading, timeout).ConfigureAwait(false) != reading)
            {
                _ = reading.ContinueWith(task => { var ignored = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                cancellationToken.ThrowIfCancellationRequested();
                throw new TimeoutException("读取逻辑轴 '" + axis.Name + "' 的停止反馈超时，原始读取仍在进行。");
            }
            return await reading.ConfigureAwait(false);
        }

        /// <summary>停止反馈读取超时后，原始驱动调用未返回时不得复位、断卡或更换配置。</summary>
        private void EnsureStopFeedbackReadSettled()
        {
            if (!Volatile.Read(ref _stopFeedbackInFlight).IsCompleted)
                throw new InvalidOperationException("停止时的轴状态读取仍在进行，不能确认设备状态。");
        }
    }
}
