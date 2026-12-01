using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Host.Wpf.Tasks;

namespace MotionControl.Host.Wpf
{
    public partial class App
    {
        /// <summary>监控尚未确认结束的原 Runtime 及其历史；不能用新连接成功覆盖这些对象。</summary>
        private readonly List<PendingRuntimeCleanup> _pendingRuntimeCleanups = new List<PendingRuntimeCleanup>();

        private sealed class PendingRuntimeCleanup
        {
            internal readonly MachineRuntime Runtime;
            internal readonly AlarmHistoryJournal History;
            // 只保存 Runtime 返回的原始任务，退出不能等待依赖 UI 续体的包装任务。
            internal Task MonitorStopTask;

            internal PendingRuntimeCleanup(MachineRuntime runtime, AlarmHistoryJournal history)
            { Runtime = runtime; History = history; }
        }

        private bool HasPendingRuntimeCleanup => _pendingRuntimeCleanups != null && _pendingRuntimeCleanups.Count != 0;

        /// <summary>断连与初始化失败共用：先保存原对象并撤销操作资格，再等待原现场按钮监控。</summary>
        private async Task CleanupRuntimeConnectionAsync(MachineRuntime runtime, AlarmHistoryJournal history, TaskMonitorLauncher tasks)
        {
            PendingRuntimeCleanup cleanup = RememberPendingRuntimeCleanup(runtime, history, tasks);
            await FinishPendingRuntimeCleanupAsync(cleanup);
        }

        private PendingRuntimeCleanup RememberPendingRuntimeCleanup(MachineRuntime runtime, AlarmHistoryJournal history, TaskMonitorLauncher tasks)
        {
            if (runtime == null) throw new ArgumentNullException(nameof(runtime));
            PendingRuntimeCleanup cleanup = _pendingRuntimeCleanups.FirstOrDefault(item => ReferenceEquals(item.Runtime, runtime));
            if (cleanup == null)
            {
                cleanup = new PendingRuntimeCleanup(runtime, history);
                _pendingRuntimeCleanups.Add(cleanup);
            }
            runtime.StatusChanged -= MachineRuntime_RecoveryStatusChanged;
            runtime.InvalidateConnectionSessionOnLoss();
            runtime.SetTaskStartHandler(null);
            tasks?.RevokeMachineContext(runtime);
            return cleanup;
        }

        private Task GetPendingMonitorStopTask(PendingRuntimeCleanup cleanup)
        {
            if (cleanup.MonitorStopTask == null || cleanup.MonitorStopTask.IsFaulted || cleanup.MonitorStopTask.IsCanceled)
                cleanup.MonitorStopTask = cleanup.Runtime.StopControlInputMonitoringAsync();
            return cleanup.MonitorStopTask;
        }

        private async Task FinishPendingRuntimeCleanupAsync(PendingRuntimeCleanup cleanup)
        {
            await GetPendingMonitorStopTask(cleanup);
            if (_pendingRuntimeCleanups.Remove(cleanup)) CloseOwnedAlarmHistory(cleanup.History);
        }

        /// <summary>新连接发布或正常关窗前重试全部原对象；任一未结束都不能确认新的上下文。</summary>
        private async Task FinishPendingRuntimeCleanupsAsync()
        {
            if (!HasPendingRuntimeCleanup) return;
            var errors = new List<Exception>();
            foreach (PendingRuntimeCleanup cleanup in _pendingRuntimeCleanups.ToArray())
            {
                try { await FinishPendingRuntimeCleanupAsync(cleanup); }
                catch (Exception error) { errors.Add(error); }
            }
            if (errors.Count != 0) throw new AggregateException("原设备现场按钮监控尚未确认收尾。", errors);
        }

        /// <summary>退出只等原始监控停止任务，不能在 UI 线程同步等待包装收尾的 UI 续体。</summary>
        private void FinishPendingRuntimeCleanupsAtExit()
        {
            if (!HasPendingRuntimeCleanup) return;
            foreach (PendingRuntimeCleanup cleanup in _pendingRuntimeCleanups.ToArray())
            {
                try
                {
                    GetPendingMonitorStopTask(cleanup).GetAwaiter().GetResult();
                    if (_pendingRuntimeCleanups.Remove(cleanup)) CloseOwnedAlarmHistory(cleanup.History);
                }
                catch (Exception error) { RecordRuntimeCleanupFailure(error); }
            }
        }

        private bool IsPendingRuntimeCleanup(MachineRuntime runtime)
            => runtime != null && HasPendingRuntimeCleanup && _pendingRuntimeCleanups.Any(item => ReferenceEquals(item.Runtime, runtime));

        private bool IsPendingRuntimeHistory(AlarmHistoryJournal history)
            => history != null && HasPendingRuntimeCleanup && _pendingRuntimeCleanups.Any(item => ReferenceEquals(item.History, history));

        /// <summary>旧任务先完成关闭，再结束其 Runtime 监控与历史；失败时保留原对象和明确的未就绪状态。</summary>
        private async Task<bool> RetireCurrentRuntimeConnectionAsync()
        {
            MachineRuntime runtime = _machineRuntime;
            AlarmHistoryJournal history = _alarmHistoryJournal;
            var tasks = _taskMonitorLauncher;
            ClearSynchronizedRuntimeConnection();
            if (runtime != null)
            {
                if (runtime.State != MachineRunState.Disconnected)
                {
                    RetainUnconfirmedAlarms(runtime);
                    _alarmContinuity?.MarkUnconfirmed("控制器未经过已确认的断开交接。 ");
                }
                runtime.InvalidateConnectionSessionOnLoss();
            }
            tasks?.MarkControllerConnectionLost();
            try
            {
                if (tasks != null) await tasks.SetMachineContextAsync(null, null, null, null);
            }
            catch (Exception error)
            {
                // 任务仍可能报告报警或持有资源；原监控及历史此时仍属于原上下文，下一次同步再重试。
                RecordRuntimeCleanupFailure(error);
                return false;
            }
            bool completed = false;
            try
            {
                if (runtime != null) await CleanupRuntimeConnectionAsync(runtime, history, tasks);
                else CloseOwnedAlarmHistory(history);
                completed = true;
            }
            catch (Exception error) { RecordRuntimeCleanupFailure(error); }
            ClearRuntimeConnectionPages(runtime);
            return completed;
        }

        /// <summary>只撤下仍属于指定 Runtime 的绑定，不能清除后来连接的页面。</summary>
        private void ClearRuntimeConnectionPages(MachineRuntime runtime)
        {
            if (_machineRuntime != null && !ReferenceEquals(runtime, _machineRuntime)) return;
            DrainMachineStateLog(runtime);
            _machineRuntime = null;
            Volatile.Write(ref _currentAlarmService, null);
            _machineSafetyStatus = null;
            _manualMotionDebugPage = null;
            _mainWindow.SetMachineRuntime(null);
            _deviceVariablePage.SetMachineRuntime(null);
            _mainWindow.SetManualMotionDebugPage(null);
            RefreshAxisMonitorPage(null);
            RefreshIoMonitorPage();
        }

        private void RecordRuntimeCleanupFailure(Exception error)
        {
            Trace.TraceError("连接上下文或现场按钮监控收尾失败：" + error);
            string reason = "原设备上下文收尾未确认：" + error.Message;
            _alarmHandoffSettled = false;
            _alarmContinuity?.MarkUnconfirmed(reason);
            _machineRuntime?.MarkAlarmContinuityUnconfirmed(reason);
            _mainWindow?.SetMotionCardConnectionStatus(false, reason, _cardConnection is VirtualAxisMappingCardConnection);
        }
    }
}
