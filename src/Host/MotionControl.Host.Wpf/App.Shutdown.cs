using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.Host.Wpf
{
    /// <summary>Host 关窗与退出事件：负责界面确认、工程门和结果提示，设备步骤交给退出协调对象。</summary>
    public partial class App
    {
        /// <summary>应用退出时由退出路径统一等待并报告历史收尾结果。</summary>
        private bool _exitingApplication;

        /// <summary>关闭窗口时正在等待控制卡安全断开，避免重复提交关窗请求。</summary>
        private bool _shutdownDisconnectInProgress;

        /// <summary>关闭前持有工程门，防止配置回滚与断卡或退出重叠。</summary>
        private IDisposable _shutdownProjectLease;

        /// <summary>异步收尾重入关闭事件时不重复询问同一批草稿。</summary>
        private bool _taskEditsCloseConfirmed;

        /// <summary>退出时保留了旧任务资源记录，后续不能用断卡后的空上下文覆盖旧快照。</summary>
        private bool _shutdownRetainedBlockedEvidence;

        /// <summary>关闭前自动等待任务和工位受控停止、保存现场记录并安全断卡。</summary>
        private async void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            if (_equipmentProjectConnectionBusy)
            {
                e.Cancel = true;
                CancelEquipmentProjectOpen();
                MessageBox.Show("控制器连接或断开尚未完成，请等待结果后再关闭软件。", "暂不能关闭软件", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (_shutdownDisconnectInProgress)
            {
                e.Cancel = true;
                return;
            }
            if (HasPendingRuntimeCleanup)
            {
                e.Cancel = true;
                _shutdownDisconnectInProgress = true;
                var window = _mainWindow;
                var runtime = _machineRuntime;
                var connection = _cardConnection;
                var card = connection?.ConnectedMotionCard;
                var logicalIo = connection?.ConnectedLogicalIo;
                bool connected = connection != null && connection.IsConnected;
                var tasks = _taskMonitorLauncher;
                var recovery = _machineRecoveryCoordinator;
                var continuity = _alarmContinuity;
                bool preserveRecoveryFiles = _equipmentProjectRestartRequired;
                try
                {
                    await FinishPendingRuntimeCleanupsAsync();
                    // 原监控可能已经同步结束，仍须先退出本次 Closing，避免 WPF 拒绝重入 Close。
                    await Task.Yield();
                    if (_exitingApplication || !ReferenceEquals(window, _mainWindow) || !ReferenceEquals(runtime, _machineRuntime)
                        || !ReferenceEquals(connection, _cardConnection) || !ReferenceEquals(tasks, _taskMonitorLauncher)
                        || !ReferenceEquals(recovery, _machineRecoveryCoordinator) || !ReferenceEquals(continuity, _alarmContinuity)
                        || preserveRecoveryFiles != _equipmentProjectRestartRequired
                        || connected != (connection != null && connection.IsConnected)
                        || !ReferenceEquals(card, connection?.ConnectedMotionCard) || !ReferenceEquals(logicalIo, connection?.ConnectedLogicalIo))
                        throw new InvalidOperationException("原监控收尾期间设备上下文已变化，请核对当前设备后重试关闭。");
                }
                catch (Exception error)
                {
                    RecordRuntimeCleanupFailure(error);
                    _taskEditsCloseConfirmed = false;
                    CancelEquipmentProjectOpen();
                    ReleaseShutdownProjectGate();
                    MessageBox.Show("原设备监控收尾或当前连接来源未确认，软件暂不关闭。\n" + error.Message,
                        "暂不能关闭软件", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                finally { _shutdownDisconnectInProgress = false; }
                window?.Close();
                return;
            }
            MachineRunState? runtimeState = _machineRuntime == null
                ? (MachineRunState?)null
                : _machineRuntime.State;
            // 现场 DI 与整机命令可能并发。复用轴映射页的安全断卡顺序，并等待
            // Host 完成连接状态同步后再保存；断卡期间不禁用停止按钮。
            if ((_cardConnection != null && (_cardConnection.IsConnected || _cardConnection.ConnectedMotionCard != null || HasPendingMotionCardCleanup()))
                || (runtimeState.HasValue && runtimeState != MachineRunState.Disconnected)
                || (_taskMonitorLauncher != null && (_taskMonitorLauncher.HasUnsettledTaskSession || _taskMonitorLauncher.IsCommandInProgress)))
            {
                e.Cancel = true;
                if (_machineRuntime == null)
                {
                    CancelEquipmentProjectOpen();
                    MessageBox.Show("设备运行时尚未就绪，无法确认安全断卡。请在轴映射页检查连接状态后重试。",
                        "暂不能关闭软件", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                if (!_taskEditsCloseConfirmed)
                {
                    if (_taskConfigurationPage != null && !_taskConfigurationPage.ConfirmClose()) { CancelEquipmentProjectOpen(); return; }
                    if (_alarmCatalogPage != null && !_alarmCatalogPage.ConfirmClose()) { CancelEquipmentProjectOpen(); return; }
                    if (!ConfirmAuxiliaryConfigurationClose()) { CancelEquipmentProjectOpen(); return; }
                    _taskEditsCloseConfirmed = true;
                }

                _shutdownDisconnectInProgress = true;
                var runtime = _machineRuntime;
                var connection = _cardConnection;
                var tasks = _taskMonitorLauncher;
                var recovery = _machineRecoveryCoordinator;
                bool preserveRecoveryFiles = _equipmentProjectRestartRequired;
                // 只核对 App 组合对象归属；设备停止、输出核查和保存由具体退出对象负责。
                void CheckShutdownContext()
                {
                    if (!ReferenceEquals(runtime, _machineRuntime) || !ReferenceEquals(connection, _cardConnection)
                        || !ReferenceEquals(tasks, _taskMonitorLauncher) || !ReferenceEquals(recovery, _machineRecoveryCoordinator)
                        || preserveRecoveryFiles != _equipmentProjectRestartRequired)
                        throw new InvalidOperationException("退出期间设备上下文已变化，不能用旧退出结果操作当前设备。");
                }
                HostShutdownOperation shutdown = null;
                try
                {
                    shutdown = new HostShutdownOperation(runtime, connection, tasks, recovery,
                        preserveRecoveryFiles, CheckShutdownContext);
                    await shutdown.StopAsync();
                    await AcquireShutdownProjectGateAsync();
                    await shutdown.VerifyAndSaveAsync();
                    await DisconnectMachineBeforeCardAsync(CancellationToken.None);
                    CheckShutdownContext();
                    if (connection != null) await connection.DisconnectAsync(CancellationToken.None);
                    await SynchronizeCardConnectionAsync();
                }
                catch (Exception error)
                {
                    // 仅同步本次连接仍为当前连接时的断卡结果，旧退出不得替新连接清理状态。
                    if (ReferenceEquals(connection, _cardConnection) && connection != null && !connection.IsConnected)
                    {
                        try { await SynchronizeCardConnectionAsync(); }
                        catch (Exception syncError) { Trace.TraceError("关窗断卡后同步失败：" + syncError); }
                    }
                    _taskEditsCloseConfirmed = false;
                    CancelEquipmentProjectOpen();
                    ReleaseShutdownProjectGate();
                    bool released = false;
                    Exception reportedError = error;
                    try
                    {
                        if (shutdown != null) released = await shutdown.TryCancelAsync();
                    }
                    catch (Exception cancelError)
                    {
                        reportedError = new AggregateException("退出失败，且原设备退出保护未能确认撤回。", error, cancelError);
                        Trace.TraceError(reportedError.ToString());
                    }
                    string lockNote = shutdown != null && shutdown.HasBegun && !released
                        ? "\n退出保护仍在生效，仅允许停止及现场核查；处理原因后重试关闭。" : string.Empty;
                    MessageBox.Show("设备停止、会话收尾或控制卡断开尚未确认，软件暂不关闭。请检查现场并根据以下原因处理后重试。\n" + reportedError.Message + lockNote,
                        "暂不能关闭软件", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
                finally
                {
                    // 即使后续保存或断卡失败，已交接的资源证据也必须保留。
                    if (shutdown != null && shutdown.RetainsBlockedEvidence) _shutdownRetainedBlockedEvidence = true;
                    _shutdownDisconnectInProgress = false;
                }

                // 等待期间操作员可能编辑配置；重新检查未保存内容。
                _taskEditsCloseConfirmed = false;
                _mainWindow.Close();
                return;
            }

            // 离线关闭也要等待配置页面的失败回滚续体完成。
            if (_shutdownProjectLease == null)
            {
                Task waitForProject = AcquireShutdownProjectGateAsync();
                if (!waitForProject.IsCompleted)
                {
                    e.Cancel = true;
                    _shutdownDisconnectInProgress = true;
                    try { await waitForProject; }
                    catch (Exception error)
                    {
                        CancelEquipmentProjectOpen();
                        MessageBox.Show("工程配置仍在保存或恢复，软件暂不关闭。\n" + error.Message,
                            "暂不能关闭软件", MessageBoxButton.OK, MessageBoxImage.Warning);
                        return;
                    }
                    finally { _shutdownDisconnectInProgress = false; }
                    _mainWindow.Close();
                    return;
                }
                try { await waitForProject; }
                catch (Exception error)
                {
                    e.Cancel = true;
                    CancelEquipmentProjectOpen();
                    MessageBox.Show("工程配置仍在保存或恢复，软件暂不关闭。\n" + error.Message,
                        "暂不能关闭软件", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            if (!_taskEditsCloseConfirmed)
            {
                if (_taskConfigurationPage != null && !_taskConfigurationPage.ConfirmClose()) { CancelEquipmentProjectOpen(); ReleaseShutdownProjectGate(); e.Cancel = true; return; }
                if (_alarmCatalogPage != null && !_alarmCatalogPage.ConfirmClose()) { CancelEquipmentProjectOpen(); ReleaseShutdownProjectGate(); e.Cancel = true; return; }
                if (!ConfirmAuxiliaryConfigurationClose()) { CancelEquipmentProjectOpen(); ReleaseShutdownProjectGate(); e.Cancel = true; return; }
                _taskEditsCloseConfirmed = true;
            }
            try
            {
                bool savePausedFlow = runtimeState == MachineRunState.Paused;
                if (!_shutdownRetainedBlockedEvidence && !_equipmentProjectRestartRequired)
                    _machineRecoveryCoordinator.SaveForShutdown(_machineRuntime, savePausedFlow);
            }
            catch (Exception error)
            {
                e.Cancel = true;
                _taskEditsCloseConfirmed = false;
                CancelEquipmentProjectOpen();
                ReleaseShutdownProjectGate();
                MessageBox.Show(
                    "设备恢复状态保存失败，软件暂不关闭。请处理存储问题后重试。\n" + error.Message,
                    "恢复状态保存失败",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }
            ReleaseShutdownProjectGate();
            _equipmentProjectOpenApproved = _pendingEquipmentProjectRoot != null;
        }

        /// <summary>等待工程与配置回滚完成；超时不关闭或断卡。</summary>
        private async Task AcquireShutdownProjectGateAsync()
        {
            if (_shutdownProjectLease != null) return;
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                try { _shutdownProjectLease = await HostProjectOperationGate.EnterImportAsync(timeout.Token); }
                catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                { throw new TimeoutException("等待工程配置收尾超时，请稍后重试。"); }
            }
        }

        /// <summary>关闭受阻或成功时归还工程门。</summary>
        private void ReleaseShutdownProjectGate()
        {
            IDisposable lease = _shutdownProjectLease;
            _shutdownProjectLease = null;
            if (lease != null) lease.Dispose();
        }

        /// <summary>应用退出时断开已连接的控制卡，并报告句柄释放失败。</summary>
        protected override void OnExit(ExitEventArgs e)
        {
            // 在任何可泵送 UI 的退出步骤之前撤销装配资格，迟到连接不能重新发布运行时或页面。
            _exitingApplication = true;
            try { DisposeCommunicationRuntime(); }
            catch (Exception error) { Trace.TraceError("关闭通讯运行时失败：" + error); }
            if (_softwareConnectionTimer != null)
            {
                _softwareConnectionTimer.Stop();
                _softwareConnectionTimer.Tick -= SoftwareConnectionTimer_Tick;
            }
            // 正常关闭在主窗口关闭事件已要求任务收尾。系统强制退出时不能在 UI
            // 线程同步等待异步会话关闭；保留运行标记，让下次启动要求核对现场。
            if (_taskMonitorLauncher != null && _taskMonitorLauncher.HasUnsettledTaskSession)
                Trace.TraceWarning("应用退出时任务会话尚未关闭，保留现有恢复记录以供下次核查。");

            MachineRuntime exitingRuntime = _machineRuntime;
            var exitingHistory = _alarmHistoryJournal;
            bool wasPending = IsPendingRuntimeCleanup(exitingRuntime);
            FinishPendingRuntimeCleanupsAtExit();
            if (exitingRuntime != null && !wasPending)
            {
                try
                {
                    // 只登记原对象，再等待原始停止任务；不能创建依赖 UI 续体的异步包装任务。
                    RememberPendingRuntimeCleanup(exitingRuntime, exitingHistory, _taskMonitorLauncher);
                }
                catch (Exception monitorError)
                {
                    RecordRuntimeCleanupFailure(monitorError);
                }
                FinishPendingRuntimeCleanupsAtExit();
            }

            if (_cardConnection != null && (_cardConnection.IsConnected || HasPendingMotionCardCleanup()))
            {
                try
                {
                    _cardConnection.DisconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
                }
                catch (Exception error)
                {
                    MessageBox.Show(
                        "关闭应用时断开运动控制卡失败：" + error.Message,
                        "运动控制卡连接",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }
            }

            DrainMachineStateLog(_machineRuntime);
            CloseAlarmHistory();
            FinishAlarmHistoryAtExit();
            // 只有设备项目明确约束所有报警来源，且正常断卡已确认收尾时才能结束本会话。
            // 系统强退、异常断连、旧报警未复位或设备项目未声明时保留原记录。
            bool alarmHandoffComplete = _alarmHandoffSettled && !_shutdownRetainedBlockedEvidence
                && (_taskMonitorLauncher == null || (!_taskMonitorLauncher.HasUnsettledTaskSession && !_taskMonitorLauncher.IsCommandInProgress))
                && (_cardConnection == null || (!_cardConnection.IsConnected && _cardConnection.ConnectedMotionCard == null && !HasPendingMotionCardCleanup()));
            bool defaultProjectNeverConnected = (_usingDefaultSoftwareProject || _taskOnlyProject) && !_savedControllerConnectionAttempted
                && (_taskMonitorLauncher == null || (!_taskMonitorLauncher.HasUnsettledTaskSession && !_taskMonitorLauncher.IsCommandInProgress))
                && _machineRuntime == null && (_cardConnection == null
                    || (!_cardConnection.IsConnected && _cardConnection.ConnectedMotionCard == null && !HasPendingMotionCardCleanup()));
            _alarmContinuity?.CloseIfSettled(!HasPendingRuntimeCleanup && (alarmHandoffComplete || defaultProjectNeverConnected));
            ReleaseSingleInstanceMutex();

            base.OnExit(e);
            OpenEquipmentProjectAfterExit();
        }
    }
}
