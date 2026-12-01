using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Execution;

namespace MotionControl.TaskEngine.MachineDevice
{
    /// <summary>
    /// 协调一个已绑定任务会话的复位、启动、暂停和终止。
    /// 不显示界面、不读配置、不实现另一套状态机，也不直接调用任何厂商 API。
    /// </summary>
    public sealed class TaskMachineOperations
    {
        /// <summary>本会话唯一的整机运行时。</summary>
        private readonly MachineRuntime _runtime;
        /// <summary>负责工步及动作收尾的原任务控制器。</summary>
        private readonly TaskMachineController _machine;
        /// <summary>实际持有原连接控制权的任务设备。</summary>
        private readonly MachineTaskDevice _device;
        /// <summary>创建操作入口时冻结的连接身份，不随重连更新。</summary>
        private readonly Guid _connection;
        /// <summary>同一操作入口的命令互斥；页面的忙碌标志只用于显示。</summary>
        private readonly SemaphoreSlim _commandGate = new SemaphoreSlim(1, 1);
        /// <summary>同一任务故障代次只同步一次；复位和终止等待这项同步后再改变 Runtime 状态。</summary>
        private readonly object _faultSyncGate = new object();
        private long _faultSyncVersion;
        private Task _faultSyncTask = Task.CompletedTask;
        /// <summary>页面上下文撤销后永久置为 1；不能复活旧操作入口。</summary>
        private int _invalidated;

        /// <summary>只能由已经持权的实际任务设备创建，避免混搭不同会话。</summary>
        internal TaskMachineOperations(MachineRuntime runtime, MachineTaskDevice device,
            TaskMachineController machine, Guid connection)
        {
            _runtime = runtime;
            _device = device;
            _machine = machine;
            _connection = connection;
            _machine.ExecutionFaultSettled += Machine_ExecutionFaultSettled;
        }

        /// <summary>撤销后禁止复位和启动；此方法自身不发命令，也不表示设备已经停止。</summary>
        public void Invalidate()
        {
            Interlocked.Exchange(ref _invalidated, 1);
        }

        /// <summary>核对原页面许可、任务持权者及实际连接；UI 显示操作成功前也必须调用。</summary>
        public void EnsureCurrent()
        {
            if (Volatile.Read(ref _invalidated) != 0)
                throw new InvalidOperationException("任务操作上下文已撤销，请确认停稳后重新读取当前任务。");
            _device.RequireOperationOwner(_machine);
        }

        /// <summary>按原顺序校验任务条件、复位 Runtime、复位工步；每个异步阶段返回后复核原身份。</summary>
        public Task ResetAsync(bool confirmedStoppedProduction = false)
        { return ResetCoreAsync(confirmedStoppedProduction, null); }

        /// <summary>人工任务复位在各个设备复位下发前保留并复核点击时身份。</summary>
        public Task ResetAsync(bool confirmedStoppedProduction, long identityVersion)
        { return ResetCoreAsync(confirmedStoppedProduction, identityVersion); }

        /// <summary>执行原会话的复位序列，身份失效时保留已发生动作的故障证据。</summary>
        private async Task ResetCoreAsync(bool confirmedStoppedProduction, long? identityVersion)
        {
            EnterCommand();
            try
            {
                EnsureCurrent();
                await _machine.ValidateResetPrerequisitesAsync().ConfigureAwait(false);
                EnsureCurrent();
                await AwaitFaultStatusAsync().ConfigureAwait(false);
                EnsureCurrent();
                if (_runtime.State != MachineRunState.Ready)
                {
                    if (identityVersion.HasValue)
                        await _runtime.ResetAsync(CancellationToken.None, confirmedStoppedProduction, identityVersion.Value).ConfigureAwait(false);
                    else await _runtime.ResetAsync(CancellationToken.None, confirmedStoppedProduction).ConfigureAwait(false);
                }
                EnsureCurrent();
                if (identityVersion.HasValue) _runtime.EnsureOperatorPermission(identityVersion.Value, IdentityPermission.Run);
                await _machine.ResetAsync().ConfigureAwait(false);
                EnsureCurrent();
            }
            finally { _commandGate.Release(); }
        }

        /// <summary>先建立原连接的整机安全许可，再启动任务；后续失败须尝试暂停原任务并锁存故障。</summary>
        public Task StartAsync()
        {
            return StartCoreAsync(false, null);
        }

        /// <summary>人工启动须在最终任务许可发布前复核原身份。</summary>
        public Task StartAsync(long identityVersion) { return StartCoreAsync(false, identityVersion); }

        /// <summary>使用正式启动准入建立单步会话，各工位随后等待自己的执行许可。</summary>
        public Task StartStepDebugAsync()
        {
            return StartCoreAsync(true, null);
        }

        /// <summary>人工进入单步模式须复核原调试身份。</summary>
        public Task StartStepDebugAsync(long identityVersion) { return StartCoreAsync(true, identityVersion); }

        /// <summary>两种启动方式共用连接、准备、急停监控与失败收尾。</summary>
        private async Task StartCoreAsync(bool stepDebug, long? identityVersion)
        {
            long stopGeneration = _runtime.CaptureProductionStartGeneration();
            EnterCommand();
            try
            {
                EnsureCurrent();
                string modeIssue = stepDebug ? _runtime.GetPanelDebugModeIssue() : _runtime.GetPanelStartModeIssue(identityVersion.HasValue);
                if (modeIssue != null) throw new InvalidOperationException(modeIssue);
                var snapshot = _machine.GetSnapshot();
                if (snapshot.HasStarted && snapshot.IsStepDebug != stepDebug)
                    throw new InvalidOperationException("当前任务会话已固定执行模式。请在原模式继续，或停止、核查并重新读取任务。");
                if (stepDebug)
                {
                    await Task.Run(() => _machine.ValidateStepDebugStartPrerequisites()).ConfigureAwait(false);
                    EnsureCurrent();
                }
                await _runtime.BeginTaskEngineRunAsync(_connection, _device, stopGeneration, stepDebug, CancellationToken.None).ConfigureAwait(false);
                bool taskStartAttempted = false;
                try
                {
                    EnsureCurrent();
                    Action<Action> guard = publish =>
                    {
                        Action guardedPublish = () => _runtime.ExecuteProductionStartIfCurrent(stopGeneration, () =>
                        {
                            string issue = stepDebug ? _runtime.GetPanelDebugModeIssue() : _runtime.GetPanelStartModeIssue(identityVersion.HasValue);
                            if (issue != null) throw new InvalidOperationException(issue);
                            // 最终门禁已通过，回调可能部分启动，失败时必须尝试暂停。
                            taskStartAttempted = true;
                            publish();
                        });
                        if (identityVersion.HasValue) _runtime.ExecuteOperatorIfCurrent(identityVersion.Value,
                            stepDebug ? IdentityPermission.FlowDebug : IdentityPermission.Run, guardedPublish);
                        else guardedPublish();
                    };
                    if (stepDebug) _machine.StartStepDebug(guard);
                    else _machine.Start(guard);
                    _runtime.ConfirmTaskEngineProductionStarted();
                    EnsureCurrent();
                }
                catch (Exception startError)
                {
                    // 任务启动可能已部分发生，不能只把 Runtime 改成报警而留下工步继续执行。
                    var errors = new List<Exception> { startError };
                    try { if (taskStartAttempted) await _machine.PauseAsync().ConfigureAwait(false); }
                    catch (Exception stopError) { errors.Add(stopError); }
                    try { await _runtime.FinishTaskEngineRunAsync(_connection, _device, true, startError).ConfigureAwait(false); }
                    catch (Exception finishError) { errors.Add(finishError); }
                    if (errors.Count > 1)
                        throw new AggregateException("任务启动失败，且原会话停止或状态收尾未确认。", errors);
                    throw;
                }
            }
            finally { _commandGate.Release(); }
        }

        /// <summary>在原连接、手动模式和当前人员许可下独立执行一个工位按钮任务，不启动自动生产工位。</summary>
        public Task<TaskRunSnapshot> RunOperatorActionAsync(string stationId, string actionId,
            long identityVersion, Action<TaskRunSnapshot> report, CancellationToken cancellationToken)
        {
            EnsureCurrent();
            return _runtime.RunTaskOperatorActionAsync(_connection, _device,
                async (publishGuard, token) =>
                {
                    TaskRunSnapshot result = await _machine.ExecuteOperatorActionAsync(stationId, actionId,
                        publishGuard, report, token).ConfigureAwait(false);
                    if (result.State == TaskRunState.Cancelled)
                        throw new OperationCanceledException("工位操作已停止，须核查现场后再操作。");
                    if (result.State != TaskRunState.Completed || _machine.OperatorActionReviewRequired)
                        throw new InvalidOperationException("工位操作未完成或现场待核查：" + stationId + " / " + actionId
                            + "。" + result.Error?.Message, result.Error);
                    return result;
                },
                async () => { await _machine.StopOperatorActionAsync().ConfigureAwait(false); },
                identityVersion, cancellationToken);
        }

        /// <summary>停止请求走顶栏同一停轴路径；不能因人员许可或报警变化而跳过停止。</summary>
        public Task StopOperatorActionAsync()
        {
            return _runtime.StopPanelAsync(CancellationToken.None);
        }

        /// <summary>仅在原连接仍持权且整机运行许可有效时提交当前工位的单步许可。</summary>
        public Task ReleaseDebugStepAsync(string stationId, string stepId)
        {
            long stopGeneration = _runtime.CaptureProductionStartGeneration();
            return Task.Run(() => ReleaseDebugStep(stationId, stepId, null, stopGeneration));
        }

        /// <summary>单步等待工作线程后复核点击时身份。</summary>
        public Task ReleaseDebugStepAsync(string stationId, string stepId, long identityVersion)
        {
            long stopGeneration = _runtime.CaptureProductionStartGeneration();
            return Task.Run(() => ReleaseDebugStep(stationId, stepId, identityVersion, stopGeneration));
        }

        /// <summary>在后台提交，不占用界面线程等待控制器反馈。</summary>
        private void ReleaseDebugStep(string stationId, string stepId, long? identityVersion, long stopGeneration)
        {
            EnterCommand();
            try
            {
                EnsureCurrent();
                if (_runtime.IsShutdownInProgress || _runtime.State != MachineRunState.Running
                    || _runtime.IsPreparing || _runtime.ProductionStopReviewRequired
                    || !string.IsNullOrWhiteSpace(_runtime.RecoveryBlockReason))
                    throw new InvalidOperationException("整机运行许可已失效，不能执行单步；请查看当前整机状态。");
                _machine.ReleaseDebugStep(stationId, stepId, publish =>
                {
                    Action guardedPublish = () => _runtime.ExecuteProductionStartIfCurrent(stopGeneration, publish);
                    if (identityVersion.HasValue) _runtime.ExecuteOperatorIfCurrent(identityVersion.Value, IdentityPermission.FlowDebug, guardedPublish);
                    else guardedPublish();
                });
            }
            finally { _commandGate.Release(); }
        }

        /// <summary>即使上下文已失效也先尝试暂停原任务；只有原身份和停稳收尾均可信时才能报告成功。</summary>
        public async Task PauseAsync()
        {
            EnterCommand();
            try
            {
                try
                {
                    await _machine.PauseAsync().ConfigureAwait(false);
                    EnsureCurrent();
                    if (!_machine.IsAutomaticPauseConfirmed)
                        throw new InvalidOperationException("任务未确认暂停及全部动作收尾。");
                    await _runtime.FinishTaskEngineRunAsync(_connection, _device, false, null).ConfigureAwait(false);
                    EnsureCurrent();
                }
                catch (Exception pauseError)
                {
                    await RecordFailureAsync("任务暂停", pauseError).ConfigureAwait(false);
                    throw;
                }
            }
            finally { _commandGate.Release(); }
        }

        /// <summary>终止原工步并等待收尾，不替页面销毁会话或清除资源核查证据。</summary>
        public async Task AbortAsync()
        {
            EnterCommand();
            try
            {
                try
                {
                    await _machine.AbortAsync().ConfigureAwait(false);
                    await AwaitFaultStatusAsync().ConfigureAwait(false);
                    EnsureCurrent();
                    if (_runtime.State == MachineRunState.Running || _runtime.State == MachineRunState.Pausing)
                        await _runtime.FinishTaskEngineRunAsync(_connection, _device, false, null).ConfigureAwait(false);
                    EnsureCurrent();
                }
                catch (Exception abortError)
                {
                    await RecordFailureAsync("任务终止", abortError).ConfigureAwait(false);
                    throw;
                }
            }
            finally { _commandGate.Release(); }
        }

        /// <summary>并发操作立即明确拒绝，不把后到的启动排队到另一个设备状态之后。</summary>
        private void EnterCommand()
        {
            if (!_commandGate.Wait(0))
                throw new InvalidOperationException("任务命令正在执行，请等待原操作及收尾完成。");
        }

        /// <summary>只向原连接、原持权设备提交故障；提交也失败时保留两个真实异常。</summary>
        private async Task RecordFailureAsync(string operation, Exception originalError)
        {
            try { await _runtime.FinishTaskEngineRunAsync(_connection, _device, true, originalError).ConfigureAwait(false); }
            catch (Exception finishError)
            {
                throw new AggregateException(operation + "失败，原连接的故障状态也未能确认。", originalError, finishError);
            }
        }

        /// <summary>任务线程只登记故障同步，不等待 Runtime 命令锁，避免停止路径形成等待环。</summary>
        private void Machine_ExecutionFaultSettled(long version, Exception error)
        {
            TrackFaultStatus(version, error);
        }

        private Task TrackFaultStatus(long version, Exception error)
        {
            lock (_faultSyncGate)
            {
                if (version <= _faultSyncVersion) return _faultSyncTask;
                Task previous = _faultSyncTask;
                _faultSyncVersion = version;
                _faultSyncTask = Task.Run(async () =>
                {
                    try { await previous.ConfigureAwait(false); }
                    catch (Exception earlier) { System.Diagnostics.Trace.TraceError("先前任务故障状态同步失败：" + earlier); }
                    // 同一连接的停止也可能先完成；迟到通知不能把终止状态重新标成报警。
                    if (_machine.GetSnapshot().State != TaskMachineState.Faulted) return;
                    if (_runtime.State == MachineRunState.Alarmed) return;
                    await _runtime.FinishTaskEngineRunAsync(_connection, _device, true, error).ConfigureAwait(false);
                });
                _ = _faultSyncTask.ContinueWith(task =>
                    System.Diagnostics.Trace.TraceError("任务故障同步到 Runtime 失败：" + task.Exception),
                    CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
                return _faultSyncTask;
            }
        }

        /// <summary>复位前补领同代故障并等待，关闭事件发布与复位之间的调度窗口。</summary>
        private async Task AwaitFaultStatusAsync()
        {
            Task pending;
            if (_machine.TryGetSettledExecutionFault(out long version, out Exception error))
                pending = TrackFaultStatus(version, error);
            else lock (_faultSyncGate) pending = _faultSyncTask;
            try { await pending.ConfigureAwait(false); }
            catch (Exception syncError)
            {
                System.Diagnostics.Trace.TraceError("任务故障状态首次同步失败，正在按原会话重试：" + syncError);
            }
            if (_machine.GetSnapshot().State == TaskMachineState.Faulted && _runtime.State != MachineRunState.Alarmed)
                await _runtime.FinishTaskEngineRunAsync(_connection, _device, true,
                    new InvalidOperationException(_machine.GetSnapshot().Faults.Count == 0
                        ? "任务执行故障。" : _machine.GetSnapshot().Faults[_machine.GetSnapshot().Faults.Count - 1].Message))
                    .ConfigureAwait(false);
        }
    }

    /// <summary>由实际持权设备提供本会话唯一的任务操作入口，不增加通用工厂或反射装配。</summary>
    public sealed partial class MachineTaskDevice
    {
        /// <summary>同一绑定会话只创建一次；不同页面共用命令锁，失效后也不替换成新的对象。</summary>
        private TaskMachineOperations _operationEntry;

        /// <summary>取得本设备已绑定会话的唯一操作入口；不会连接、启动设备或复活已撤销入口。</summary>
        public TaskMachineOperations CreateOperations(TaskMachineController controller)
        {
            if (controller == null) throw new ArgumentNullException(nameof(controller));
            // Runtime 的身份检查在设备锁外执行，避免跨组件锁顺序反转。
            RequireOperationOwner(controller);
            lock (_sync)
            {
                // 身份核对后可能发生关闭；创建或返回入口前再次核对本地持权状态。
                if (_changingOwner || _closing || !ReferenceEquals(_machineOwner, controller))
                    throw new InvalidOperationException("任务控制器不再持有本设备的稳定控制权。");
                if (_operationEntry == null)
                    _operationEntry = new TaskMachineOperations(_runtime, this, controller, _expectedSession.Value);
                return _operationEntry;
            }
        }

        /// <summary>锁内只检查本地持权者；锁外复核 Runtime 绑定，避免跨组件锁顺序反转。</summary>
        internal void RequireOperationOwner(TaskMachineController controller)
        {
            if (!_expectedSession.HasValue)
                throw new InvalidOperationException("正式任务操作必须绑定具体控制器连接，不能使用未绑定设备。");
            lock (_sync)
            {
                if (_changingOwner || _closing || !ReferenceEquals(_machineOwner, controller))
                    throw new InvalidOperationException("任务控制器不再持有本设备的稳定控制权。");
            }
            _runtime.EnsureTaskDeviceBinding(_expectedSession, this);
        }
    }
}
