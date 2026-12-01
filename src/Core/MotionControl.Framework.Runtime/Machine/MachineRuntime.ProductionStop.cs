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
        /// <summary>短暂串行化停止登记与启动许可的发布，不等待设备或流程执行。</summary>
        private readonly object _productionStartStopGate = new object();
        /// <summary>停止登记代次；已经排队的旧启动不得在停止登记后发布。</summary>
        private long _productionStopGeneration;
        /// <summary>尚未结束的受控停止请求数。</summary>
        private int _productionStopsPending;
        /// <summary>手动轴停止或收尾未确认时保持闭锁，直到再次停止并读取到有效停稳反馈。</summary>
        private int _panelStopUnconfirmed;
        private int _panelStopsPending;
        private long _panelStopFailureVersion;

        /// <summary>顶栏停止先请求全部轴停止，再等待已受理手动动作退出并复核停稳。</summary>
        public async Task StopPanelAsync(CancellationToken cancellationToken)
        {
            long failureVersion;
            Func<Task> operatorActionStop;
            lock (_productionStartStopGate)
            {
                _productionStopGeneration++; _productionStopsPending++; _panelStopsPending++;
                operatorActionStop = _taskOperatorActionStop;
                failureVersion = _panelStopFailureVersion;
                Volatile.Write(ref _panelStopUnconfirmed, 1);
            }
            bool confirmed = false;
            Guid? session = ConnectionSessionId;
            try
            {
                Task operatorActionStopIntent = Task.CompletedTask;
                if (operatorActionStop != null)
                {
                    try { operatorActionStopIntent = operatorActionStop()
                        ?? Task.FromException(new InvalidOperationException("工位操作停止入口没有返回收尾任务。")); }
                    catch (Exception error) { operatorActionStopIntent = Task.FromException(error); }
                }
                EnsureConnectionSessionCurrent(session, "请求停止");
                var state = State;
                bool clearing = IsClearing;
                Task taskPauseIntent = Task.CompletedTask;
                if (!clearing && !IsPreparing &&
                    (state == MachineRunState.Running || state == MachineRunState.Pausing || state == MachineRunState.Paused))
                {
                    try
                    {
                        IAutomaticProductionPause taskPause;
                        lock (_controlOwnerLock) taskPause = _taskEngineOwner as IAutomaticProductionPause;
                        if (taskPause != null)
                            taskPauseIntent = taskPause.PauseAutomaticProductionAsync()
                                ?? Task.FromException(new InvalidOperationException("任务暂停入口没有返回收尾任务。"));
                    }
                    catch (Exception error) { taskPauseIntent = Task.FromException(error); }
                }
                // 任务运行许可先冻结，随即向全部轴发停止；暂停失败也不得跳过硬件停轴。
                Task axes = StopPreparationAxesAsync();
                Task production = clearing ? StopControlledClearanceAsync() :
                    state == MachineRunState.Running || state == MachineRunState.Pausing || state == MachineRunState.Paused || IsPreparing
                    ? StopAutomaticProductionAsync(CancellationToken.None) : Task.CompletedTask;
                await Task.WhenAll(axes, production, taskPauseIntent, operatorActionStopIntent).ConfigureAwait(false);
                var started = System.Diagnostics.Stopwatch.StartNew();
                while (Volatile.Read(ref _activeManualOperationCount) != 0)
                {
                    if (started.Elapsed >= _pauseTimeout) throw new TimeoutException("手动动作仍在收尾，停稳未确认；请再次停止并检查控制器。");
                    await Task.Delay(10).ConfigureAwait(false);
                }
                // 已登记的手动操作可能在首次停轴后才下发；全部退出后再次停轴确认。
                await StopPreparationAxesAsync().ConfigureAwait(false);
                using (var settlementTimeout = new CancellationTokenSource(_pauseTimeout))
                {
                    try { await _commandLock.WaitAsync(settlementTimeout.Token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { throw new TimeoutException("原设备命令仍在收尾，停稳未确认；请再次停止并检查控制器。"); }
                    try
                    {
                        EnsureConnectionSessionCurrent(session, "确认停止");
                        EnsureNoManualOperationsInProgress("确认停止");
                        confirmed = true;
                    }
                    finally { _commandLock.Release(); }
                }
            }
            finally
            {
                lock (_productionStartStopGate)
                {
                    _productionStopsPending--; _panelStopsPending--;
                    if (!confirmed) _panelStopFailureVersion++;
                    else if (_panelStopsPending == 0 && failureVersion == _panelStopFailureVersion)
                        Volatile.Write(ref _panelStopUnconfirmed, 0);
                }
            }
        }

        /// <summary>捕获当前启动代次；停止收尾期间不接受新的启动请求。</summary>
        public long CaptureProductionStartGeneration()
        {
            lock (_productionStartStopGate)
            {
                if (_productionStopsPending != 0) throw new InvalidOperationException("停止仍在收尾，确认停稳后再操作。");
                return _productionStopGeneration;
            }
        }

        /// <summary>与停止登记原子比较；回调只可发布短时内存许可，不能等待设备。</summary>
        public void ExecuteProductionStartIfCurrent(long generation, Action publish)
        {
            if (publish == null) throw new ArgumentNullException(nameof(publish));
            lock (_productionStartStopGate)
            {
                if (_productionStopsPending != 0 || generation != _productionStopGeneration)
                    throw new InvalidOperationException("启动等待期间收到停止请求，未发放启动许可。");
                publish();
            }
        }
        /// <summary>最近一次停止反馈读取；超时后仍须等原始调用退出，不能抢先复位。</summary>
        private Task _stopFeedbackInFlight = Task.CompletedTask;

        /// <summary>停止请求之后，旧工步是否仍需操作员明确核查。</summary>
        public bool ProductionStopReviewRequired
        {
            get { lock (_statusLock) return _productionStopReviewRequired; }
        }

        /// <summary>当前连接已停稳且原任务暂停、资源状态可确认。仅供普通复位免重复确认，命令仍须重新校验。</summary>
        public bool IsCurrentProductionStopConfirmed
        {
            get
            {
                Guid? session = ConnectionSessionId;
                if (!MatchesConfirmedProductionStop(session)) return false;
                IAutomaticProductionPause participant;
                lock (_controlOwnerLock) participant = _taskEngineOwner as IAutomaticProductionPause;
                if (participant == null) return false;
                try
                {
                    if (!participant.IsAutomaticPauseConfirmed) return false;
                }
                catch (Exception error)
                {
                    System.Diagnostics.Trace.TraceError("读取原任务暂停确认失败，保留停止核查：" + error);
                    return false;
                }
                var resources = GetTaskResourceRecoveryState();
                if (resources == TaskResourceRecoveryState.Blocked || resources == TaskResourceRecoveryState.Unknown) return false;
                lock (_controlOwnerLock)
                    if (!ReferenceEquals(_taskEngineOwner, participant)) return false;
                return IsConnectionSessionCurrent(session) && MatchesConfirmedProductionStop(session);
            }
        }

        /// <summary>只读取原停止请求的完成事实，不以旧连接记录或失败任务推断已停稳。</summary>
        private bool MatchesConfirmedProductionStop(Guid? session)
        {
            if (Volatile.Read(ref _panelStopUnconfirmed) != 0 || Volatile.Read(ref _productionStopsPending) != 0
                || !Volatile.Read(ref _stopFeedbackInFlight).IsCompleted) return false;
            lock (_readSessionLock)
            lock (_statusLock)
                return session.HasValue && _connectionSessionId == session && _productionStopSession == session
                    && _state == MachineRunState.Stopped && _productionStopReviewRequired
                    && _productionStop?.Task.Status == TaskStatus.RanToCompletion;
        }

        /// <summary>冻结启动资格，受控暂停当前入口并复核轴和资源；不释放输出或清空工步。</summary>
        public async Task StopAutomaticProductionAsync(CancellationToken cancellationToken)
        {
            lock (_productionStartStopGate) { _productionStopGeneration++; _productionStopsPending++; }
            try { await StopAutomaticProductionCoreAsync(cancellationToken).ConfigureAwait(false); }
            finally { lock (_productionStartStopGate) _productionStopsPending--; }
        }

        /// <summary>停止已登记后执行原有安全收尾；失败与未知反馈按原路径保留。</summary>
        private async Task StopAutomaticProductionCoreAsync(CancellationToken cancellationToken)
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
                        if (taskPause == null)
                            throw new InvalidOperationException("任务执行入口未提供受控暂停能力，不能确认生产停止。");
                        await PauseTaskProductionAsync(session, taskPause, cancellationToken).ConfigureAwait(false);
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
                IAutomaticProductionPause taskPause;
                lock (_controlOwnerLock) taskPause = _taskEngineOwner as IAutomaticProductionPause;
                if (ControlOwner != MachineControlOwner.TaskEngine || taskPause == null || !taskPause.IsAutomaticPauseConfirmed)
                    throw new InvalidOperationException("任务执行器未确认暂停及动作收尾，不能确认生产停止。");
                TaskResourceRecoveryState resources = GetTaskResourceRecoveryState();
                if (resources == TaskResourceRecoveryState.Blocked || resources == TaskResourceRecoveryState.Unknown)
                    throw new InvalidOperationException("任务资源待确认或无法读取，不能确认生产停止。");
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
            if (Volatile.Read(ref _panelStopUnconfirmed) != 0)
                throw new InvalidOperationException("停止反馈未确认，请再次停止并检查控制器。");
            if (!Volatile.Read(ref _stopFeedbackInFlight).IsCompleted)
                throw new InvalidOperationException("停止时的轴状态读取仍在进行，不能确认设备状态。");
        }
    }
}
