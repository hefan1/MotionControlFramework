using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.FlowScheduling;

namespace MotionControl.Framework.Runtime.Machine
{
    /// <summary>集中维护整机状态转换和有序只读通知。</summary>
    public sealed partial class MachineRuntime
    {
        /// <summary>持状态锁维护的通知队列；不在状态锁内调用订阅者。</summary>
        private readonly Queue<MachineStateTransition> _stateTransitions = new Queue<MachineStateTransition>();
        /// <summary>最近一次提交的状态变化。</summary>
        private MachineStateTransition _latestStateTransition;
        /// <summary>当前有序派发任务，完成后队列为空。</summary>
        private Task _stateTransitionDispatch = Task.CompletedTask;
        /// <summary>按提交顺序在后台通知，供诊断和日志消费。</summary>
        public event EventHandler<MachineStateTransition> StateTransitioned;
        /// <summary>最近一次状态变化；新建且尚未改变状态时为空。</summary>
        public MachineStateTransition LatestStateTransition { get { lock (_statusLock) return _latestStateTransition; } }

        /// <summary>返回与当前状态一致的原因；同一报警状态下更新的异常优先显示。</summary>
        public string StateReason
        {
            get
            {
                lock (_statusLock)
                    return _lastError != null && !ReferenceEquals(_lastError, _latestStateTransition?.Error)
                        ? _lastError.Message : _latestStateTransition?.Reason;
            }
        }

        /// <summary>读取当前连接 C# 工位的调度阶段；连接失效时不显示旧阶段。</summary>
        public StationFlowExecutionStatus ReadStationExecutionStatus(IStationFlow flow)
        {
            if (flow == null) throw new ArgumentNullException(nameof(flow));
            lock (_readSessionLock)
                return _connectionSessionId.HasValue ? _flowScheduler.ReadStationExecutionStatus(flow) : null;
        }

        /// <summary>等待已登记的诊断通知；不参与运动准入。</summary>
        public Task WaitForStateTransitionNotificationsAsync()
        {
            lock (_statusLock) return _stateTransitionDispatch;
        }

        /// <summary>准备和清料共用整机阶段，分别在原入口检查资源和工艺条件。</summary>
        private void EnsurePreparationOrClearanceState(string message)
        {
            EnsureOneOfStates(new[] { MachineRunState.Ready, MachineRunState.ResetRequired, MachineRunState.Paused }, message);
        }

        /// <summary>只在持状态锁并完成命令门禁后提交；同一状态可更新异常但不产生重复变化。</summary>
        private void ApplyStateTransition(MachineRunState next, string reason, Exception error = null)
        {
            MachineRunState previous = _state;
            if (previous != next && !IsStateTransitionAllowed(previous, next))
                throw new InvalidOperationException("整机状态不允许从 " + previous + " 进入 " + next + "。原因：" + reason, error);
            _state = next;
            _lastError = error;
            if (previous == next) return;
            var change = new MachineStateTransition((_latestStateTransition?.Sequence ?? 0) + 1,
                previous, next, error == null ? reason : reason + "：" + error.Message, error);
            _latestStateTransition = change;
            if (StateTransitioned == null) return;
            _stateTransitions.Enqueue(change);
            if (_stateTransitionDispatch.IsCompleted)
                _stateTransitionDispatch = Task.Run((Action)DispatchStateTransitions);
        }

        /// <summary>整机允许的来源和去向；设备反馈、控制权及报警仍由命令入口核对。</summary>
        private static bool IsStateTransitionAllowed(MachineRunState previous, MachineRunState next)
        {
            switch (next)
            {
                case MachineRunState.Disconnected:
                case MachineRunState.Alarmed:
                    return true;
                case MachineRunState.ResetRequired:
                    return previous == MachineRunState.Disconnected || previous == MachineRunState.Preparing
                        || previous == MachineRunState.Alarmed;
                case MachineRunState.Ready:
                    return previous == MachineRunState.ResetRequired || previous == MachineRunState.Paused
                        || previous == MachineRunState.Stopped || previous == MachineRunState.Alarmed
                        || previous == MachineRunState.Preparing || previous == MachineRunState.Running;
                case MachineRunState.Preparing:
                    return previous == MachineRunState.Ready || previous == MachineRunState.ResetRequired || previous == MachineRunState.Paused;
                case MachineRunState.Running:
                    return previous == MachineRunState.Ready;
                case MachineRunState.Pausing:
                    return previous == MachineRunState.Running;
                case MachineRunState.Paused:
                    return previous == MachineRunState.Pausing || previous == MachineRunState.Running;
                case MachineRunState.Stopped:
                    return previous == MachineRunState.Paused;
                default:
                    return false;
            }
        }

        /// <summary>串行通知每条已提交变化，隔离诊断订阅者故障。</summary>
        private void DispatchStateTransitions()
        {
            while (true)
            {
                MachineStateTransition change;
                lock (_statusLock)
                {
                    if (_stateTransitions.Count == 0)
                    {
                        _stateTransitionDispatch = Task.CompletedTask;
                        return;
                    }
                    change = _stateTransitions.Dequeue();
                }
                var handlers = StateTransitioned;
                if (handlers == null) continue;
                foreach (EventHandler<MachineStateTransition> handler in handlers.GetInvocationList())
                {
                    try { handler(this, change); }
                    catch (Exception error) { Trace.TraceError("整机状态变化通知失败：" + error); }
                }
            }
        }
    }
}
