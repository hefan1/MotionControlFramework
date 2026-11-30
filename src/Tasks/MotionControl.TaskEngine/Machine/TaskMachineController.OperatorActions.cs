using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Resources;

namespace MotionControl.TaskEngine.Machine
{
    /// <summary>在已装载的整机会话内执行一次工位操作任务；按钮配置不创建第二套设备控制权。</summary>
    public sealed partial class TaskMachineController
    {
        private TaskRun _operatorActionRun;
        private TaskCompletionSource<TaskRunSnapshot> _operatorActionSettled;
        private TaskRunSnapshot _lastOperatorActionRun;
        private string _operatorActionStationId;
        private string _operatorActionId;
        private bool _operatorActionReviewRequired;

        /// <summary>上次操作停止、失败或状态未知时，禁止下一次操作和自动启动，直到结束会话并核查现场。</summary>
        public bool OperatorActionReviewRequired
        {
            get { lock (_sync) return _operatorActionReviewRequired; }
        }

        /// <summary>返回本会话冻结的按钮和最近一次真实执行结果；尚未执行时 Run 为空。</summary>
        public TaskOperatorActionSnapshot GetOperatorActionSnapshot()
        {
            lock (_sync)
                return new TaskOperatorActionSnapshot(_operatorActionStationId, _operatorActionId,
                    _operatorActionRun?.GetSnapshot() ?? _lastOperatorActionRun,
                    _operatorActionReviewRequired);
        }

        /// <summary>只读复制本次会话冻结的按钮配置；不读取磁盘草稿，不暴露可编辑清单。</summary>
        public IReadOnlyList<TaskOperatorStation> GetOperatorActionStations()
        {
            lock (_sync)
                return _configuration.Stations.Select(station => new TaskOperatorStation(station.StationId,
                    station.Name, station.Enabled, station.OperatorActions.Select(action =>
                        new TaskOperatorActionDefinition(action.ActionId, action.Name, action.TaskId)).ToList()))
                    .ToList().AsReadOnly();
        }

        /// <summary>校验并执行一个已绑定的单次任务。publishGuard 必须在最终连接、权限及停止代次门禁中调用 publish。</summary>
        public async Task<TaskRunSnapshot> ExecuteOperatorActionAsync(string stationId, string actionId,
            Action<Action> publishGuard, Action<TaskRunSnapshot> report, CancellationToken cancellationToken)
        {
            if (publishGuard == null) throw new ArgumentNullException(nameof(publishGuard));
            TaskRun run;
            TaskCompletionSource<TaskRunSnapshot> settled;
            Exception startError = null;
            lock (_sync)
            {
                RequireOpen();
                if (_state != TaskMachineState.Ready || _workersStarted || _preparationActive)
                    throw new InvalidOperationException("整机未就绪、自动生产已开始或设备准备中，不能执行工位操作。");
                if (_operatorActionRun != null || _operatorActionSettled != null && !_operatorActionSettled.Task.IsCompleted)
                    throw new InvalidOperationException("已有工位操作正在执行或停止收尾。");
                if (_operatorActionReviewRequired || HasUnsettledPauseWork())
                    throw new InvalidOperationException("上次工位操作或任务资源仍待核查，请先结束会话并核对现场。");
                StationTaskConfiguration station = _configuration.Stations.SingleOrDefault(item =>
                    string.Equals(item.StationId, stationId, StringComparison.OrdinalIgnoreCase));
                if (station == null || !station.Enabled)
                    throw new InvalidOperationException("工位不存在或已停用：" + stationId);
                StationOperatorActionConfiguration action = station.OperatorActions.SingleOrDefault(item =>
                    string.Equals(item.ActionId, actionId, StringComparison.OrdinalIgnoreCase));
                if (action == null || !_library.TryGetValue(action.TaskId, out TaskDefinition definition))
                    throw new InvalidOperationException("工位操作按钮或绑定任务不存在：" + stationId + " / " + actionId);
                cancellationToken.ThrowIfCancellationRequested();
                ValidateOperatorActionAxes(definition.TaskId);
                var gate = AlarmService as MotionControl.Framework.Contracts.Alarms.IMachineAlarmStartGate;
                if (gate == null) throw new InvalidOperationException("报警服务不支持原子检查工位操作许可。");
                // 创建时执行器已冻结；在外部 Runtime 门禁发布前，它只能等待，不能向设备下发动作。
                run = new TaskExecutionEngine(_actions).StartPreparation(definition, _device,
                    _library.Values.Where(item => !string.Equals(item.TaskId, definition.TaskId, StringComparison.OrdinalIgnoreCase)),
                    this, _lifetime.Token);
                settled = NewOperatorActionSignal();
                _operatorActionRun = run;
                _operatorActionSettled = settled;
                _operatorActionStationId = station.StationId;
                _operatorActionId = action.ActionId;
                bool published = false;
                try
                {
                    gate.ExecuteWhenNoStopAlarm(() => publishGuard(() =>
                    {
                        if (published) throw new InvalidOperationException("工位操作启动许可不能重复发布。");
                        cancellationToken.ThrowIfCancellationRequested();
                        if (_state != TaskMachineState.Ready || _operatorActionReviewRequired || _lifetime.IsCancellationRequested)
                            throw new InvalidOperationException("工位操作启动时设备状态已变化。");
                        published = true;
                        _state = TaskMachineState.Running;
                        if (!run.Resume()) throw new InvalidOperationException("工位操作未能取得任务运行许可。");
                    }));
                    if (!published) throw new InvalidOperationException("外部运行门禁没有发布工位操作许可。");
                }
                catch (Exception error)
                {
                    startError = error;
                    run.Cancel();
                    _operatorActionReviewRequired |= published;
                    if (published) _state = TaskMachineState.Pausing;
                    // 即使门禁抛错，也必须让已登记的运行进入统一收尾，再释放本次按钮占用。
                }
            }

            if (startError != null)
            {
                // 在锁外等待执行器注销，避免关闭与任务登记竞态。
                await FinishUnpublishedOperatorActionAsync(run, settled).ConfigureAwait(false);
                throw new InvalidOperationException("工位操作启动或授权收尾失败。", startError);
            }

            try
            {
                using (cancellationToken.Register(() => RequestOperatorActionStop()))
                {
                    while (!run.Completion.IsCompleted)
                    {
                        ReportOperatorAction(report, run.GetSnapshot());
                        await Task.WhenAny(run.Completion, Task.Delay(100)).ConfigureAwait(false);
                    }
                    TaskRunSnapshot result = await run.Completion.ConfigureAwait(false);
                    await _device.Resources.SettleJournalWritesAsync().ConfigureAwait(false);
                    bool blocked = _device.ReadResources().Any(item => item.State == TaskResourceState.Blocked);
                    lock (_sync)
                    {
                        if (result.State != TaskRunState.Completed || blocked || _state != TaskMachineState.Running)
                        {
                            _operatorActionReviewRequired = true;
                            if (_state != TaskMachineState.Faulted && _state != TaskMachineState.Stopped && _state != TaskMachineState.Closed)
                                _state = result.State == TaskRunState.Failed || blocked ? TaskMachineState.Faulted : TaskMachineState.Paused;
                        }
                        else _state = TaskMachineState.Ready;
                        _lastOperatorActionRun = result;
                        _operatorActionRun = null;
                        settled.TrySetResult(result);
                    }
                    ReportOperatorAction(report, result);
                    return result;
                }
            }
            catch (Exception error)
            {
                run.Cancel();
                TaskRunSnapshot result = await run.Completion.ConfigureAwait(false);
                lock (_sync)
                {
                    _operatorActionReviewRequired = true;
                    if (_state != TaskMachineState.Stopped && _state != TaskMachineState.Closed) _state = TaskMachineState.Faulted;
                    AddFault(new TaskMachineFault(stationId, "工位操作收尾未确认：" + error.Message, result.Error));
                    _lastOperatorActionRun = result;
                    _operatorActionRun = null;
                    settled.TrySetException(error);
                }
                throw;
            }
        }

        private static TaskCompletionSource<TaskRunSnapshot> NewOperatorActionSignal()
        {
            return new TaskCompletionSource<TaskRunSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>关闭要等待操作实际退出；运行错误由操作快照与故障记录保留，不妨碍后续安全交接。</summary>
        private async Task ObserveOperatorSettlementForAbortAsync()
        {
            Task<TaskRunSnapshot> settled = _operatorActionSettled?.Task;
            if (settled == null) return;
            try { await settled.ConfigureAwait(false); }
            catch (Exception error) { System.Diagnostics.Trace.TraceError("工位操作收尾错误已保留，继续检查整机会话退出：" + error); }
        }

        private async Task FinishUnpublishedOperatorActionAsync(TaskRun run,
            TaskCompletionSource<TaskRunSnapshot> settled)
        {
            TaskRunSnapshot result = await run.Completion.ConfigureAwait(false);
            lock (_sync)
            {
                _lastOperatorActionRun = result;
                _operatorActionRun = null;
                if (_operatorActionReviewRequired && _state != TaskMachineState.Stopped && _state != TaskMachineState.Closed)
                    _state = TaskMachineState.Faulted;
                settled.TrySetResult(result);
            }
        }

        /// <summary>停止请求同步冻结任务；不等待报警清除或轴使能，实际停稳由执行器收尾确认。</summary>
        public void RequestOperatorActionStop()
        {
            lock (_sync)
            {
                if (_operatorActionRun == null) return;
                _operatorActionReviewRequired = true;
                if (_state == TaskMachineState.Running) _state = TaskMachineState.Pausing;
                _operatorActionRun.Pause();
                _operatorActionRun.Cancel();
            }
        }

        /// <summary>停止并等待本次工位操作所有节点退出；失败或未知状态保留待核查。</summary>
        public async Task<TaskRunSnapshot> StopOperatorActionAsync()
        {
            TaskRun run;
            Task<TaskRunSnapshot> settled;
            lock (_sync)
            {
                run = _operatorActionRun;
                settled = _operatorActionSettled?.Task;
            }
            if (run == null) return GetOperatorActionSnapshot().Run;
            RequestOperatorActionStop();
            try
            {
                await run.PauseAndWaitAsync().ConfigureAwait(false);
                return await settled.ConfigureAwait(false);
            }
            catch
            {
                lock (_sync)
                {
                    _operatorActionReviewRequired = true;
                    _pauseSettlementUnconfirmed = true;
                    if (_state != TaskMachineState.Stopped && _state != TaskMachineState.Closed) _state = TaskMachineState.Faulted;
                }
                throw;
            }
        }

        private static void ReportOperatorAction(Action<TaskRunSnapshot> report, TaskRunSnapshot snapshot)
        {
            try { report?.Invoke(snapshot); }
            catch (Exception error) { System.Diagnostics.Trace.TraceError("工位操作页面进度回调失败：" + error); }
        }

        private void ValidateOperatorActionAxes(string taskId)
        {
            var positions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var homes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CollectTaskAxes(taskId, positions, homes, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
            foreach (string axisName in positions.Concat(homes).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                TaskAxisState axis = _device.ReadAxis(axisName);
                if (axis == null || !axis.Enabled || axis.IsBusy || !string.IsNullOrWhiteSpace(axis.Alarm)
                    || double.IsNaN(axis.Position) || double.IsInfinity(axis.Position)
                    || positions.Contains(axisName) && !homes.Contains(axisName) && !axis.Homed)
                    throw new InvalidOperationException("工位操作轴状态不满足要求：" + axisName
                        + "。须已使能、停稳、无报警；定位轴还须回零且反馈有效。");
            }
        }
    }

    /// <summary>操作页只读快照；取消、故障或未知收尾由 ReviewRequired 明确区分。</summary>
    public sealed class TaskOperatorActionSnapshot
    {
        public string StationId { get; }
        public string ActionId { get; }
        public TaskRunSnapshot Run { get; }
        public bool ReviewRequired { get; }

        internal TaskOperatorActionSnapshot(string stationId, string actionId, TaskRunSnapshot run, bool reviewRequired)
        {
            StationId = stationId; ActionId = actionId; Run = run; ReviewRequired = reviewRequired;
        }
    }

    /// <summary>操作员页使用的冻结工位和按钮列表。</summary>
    public sealed class TaskOperatorStation
    {
        public string StationId { get; }
        public string Name { get; }
        public bool Enabled { get; }
        public IReadOnlyList<TaskOperatorActionDefinition> Actions { get; }

        internal TaskOperatorStation(string stationId, string name, bool enabled,
            List<TaskOperatorActionDefinition> actions)
        {
            StationId = stationId; Name = name; Enabled = enabled; Actions = actions.AsReadOnly();
        }
    }

    /// <summary>一枚按钮和其任务引用的只读快照。</summary>
    public sealed class TaskOperatorActionDefinition
    {
        public string ActionId { get; }
        public string Name { get; }
        public string TaskId { get; }

        internal TaskOperatorActionDefinition(string actionId, string name, string taskId)
        {
            ActionId = actionId; Name = name; TaskId = taskId;
        }
    }
}
