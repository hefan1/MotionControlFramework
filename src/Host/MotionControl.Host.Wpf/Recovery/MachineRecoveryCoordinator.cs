using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Variables;

namespace MotionControl.Host.Wpf.Recovery
{
    /// <summary>协调单机变量恢复、任务会话运行标记和关闭前保存。</summary>
    public sealed class MachineRecoveryCoordinator
    {
        /// <summary>负责设备恢复 JSON 文件读写和配置校验。</summary>
        private readonly MachineRecoveryStore _recoveryStore;

        /// <summary>与设备变量监控页面和工艺流程共用的运行变量表。</summary>
        private readonly DeviceVariableStore _variableStore;

        /// <summary>当前设备编号，用于创建本机恢复文档。</summary>
        private readonly string _machineId;

        /// <summary>当前进程加载或最近保存的设备恢复文档。</summary>
        private MachineRecoveryDocument _document;

        /// <summary>仅标记由当前进程创建；重启后遗留标记不能自动清除。</summary>
        private bool _ownsRunMarker;
        /// <summary>只有开始证据由当前会话成功写入时，才允许记录清料动作阶段。</summary>
        private bool _ownsClearanceMarker;
        /// <summary>仅本会话创建的清料可记录现场核查，重启后不能借用旧凭证。</summary>
        private bool _ownsClearanceInspection;
        /// <summary>清料证据所属的实际 Runtime；连接变化后不能借旧核查放行。</summary>
        private MachineRuntime _clearanceRunRuntime;
        /// <summary>正常暂停时仍占用资源；仅本会话允许携带原标记继续。</summary>
        private bool _pausedWithHeldResources;
        /// <summary>任务运行标记在完整收尾屏障建立前不能因会话释放而被清除。</summary>
        private bool _taskRunNeedsSettlement;
        /// <summary>首次建立当前任务运行标记时的会话身份；跨会话不得借用标记。</summary>
        private object _taskRunSession;
        /// <summary>标记所属运行时实例；设备重新连接后不能复用旧会话状态。</summary>
        private MachineRuntime _taskRunRuntime;
        /// <summary>当前运行标记是否由本进程的设备准备创建，而非生产任务。</summary>
        private bool _markerFromPreparation;
        /// <summary>准备标记所属的 Runtime，重连或新进程不得沿用。</summary>
        private MachineRuntime _preparationRunRuntime;
        /// <summary>取得当前任务会话身份，供同会话续跑核对。</summary>
        private Func<object> _currentTaskSession;
        /// <summary>确认指定会话的暂停或故障收尾是否已结算。</summary>
        private Func<object, bool> _isTaskSessionSettled;
        /// <summary>串行化运行标记及检查点的创建、保存和移除。</summary>
        private readonly object _runRecordSync = new object();

        /// <summary>恢复数据不可信时的运行拦截原因；空值表示文件不存在或恢复完整。</summary>
        public string RecoveryBlockReason { get; private set; }

        /// <summary>创建绑定到单机配置和运行变量表的恢复协调器。</summary>
        public MachineRecoveryCoordinator(
            MachineRecoveryStore recoveryStore,
            DeviceVariableStore variableStore,
            string machineId)
        {
            _recoveryStore = recoveryStore
                ?? throw new ArgumentNullException(nameof(recoveryStore));
            _variableStore = variableStore
                ?? throw new ArgumentNullException(nameof(variableStore));
            if (string.IsNullOrWhiteSpace(machineId))
            {
                throw new ArgumentException("设备编号不能为空。", nameof(machineId));
            }

            _machineId = machineId;
        }

        /// <summary>安装只读的任务会话身份及收尾查询；查询失败时禁止续跑。</summary>
        public void SetTaskSessionSettlementQueries(Func<object> currentSession, Func<object, bool> isSettled)
        {
            if (currentSession == null) throw new ArgumentNullException(nameof(currentSession));
            if (isSettled == null) throw new ArgumentNullException(nameof(isSettled));
            lock (_runRecordSync)
            {
                _currentTaskSession = currentSession;
                _isTaskSessionSettled = isSettled;
            }
        }

        /// <summary>仅允许标记所属的同一任务会话在完成收尾后继续；不删除运行标记。</summary>
        private bool CanResumeCurrentTaskSession(MachineRuntime runtime)
        {
            if (!_taskRunNeedsSettlement || _taskRunSession == null || runtime == null
                || !ReferenceEquals(_taskRunRuntime, runtime)
                || !runtime.IsTaskEngineControlClaimed || runtime.State != MachineRunState.Ready
                || _currentTaskSession == null || _isTaskSessionSettled == null)
                return false;
            try
            {
                object current = _currentTaskSession();
                return ReferenceEquals(current, _taskRunSession) && _isTaskSessionSettled(current);
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceError("核查任务会话收尾失败，继续保留运行保护：" + error);
                return false;
            }
        }

        /// <summary>只允许本运行时已确认收尾的准备标记在本进程复用。</summary>
        private bool CanReusePreparationMarker(MachineRuntime runtime)
        {
            return _markerFromPreparation && runtime != null
                && ReferenceEquals(_preparationRunRuntime, runtime)
                && runtime.IsPreparationRecordReusable;
        }

        /// <summary>绑定当前任务会话，避免旧会话复用运行标记。</summary>
        private void BindProductionSession(MachineRuntime runtime)
        {
            _taskRunNeedsSettlement = runtime != null && runtime.IsTaskEngineControlClaimed;
            _taskRunSession = _taskRunNeedsSettlement ? _currentTaskSession?.Invoke() : null;
            _taskRunRuntime = _taskRunNeedsSettlement ? runtime : null;
        }

        /// <summary>加载运行值；旧版快照或不可信证据由存储层保留并阻断。</summary>
        public void Load(out string warningMessage)
        {
            RecoveryBlockReason = null;
            try
            {
                if (_recoveryStore.HasUnfinishedAutomaticRun())
                    RecoveryBlockReason = "上次设备运行或准备留下待核查记录。即使上次已受控停机并关闭任务，当前轴、夹具和在制品状态仍须重新确认；若上次异常退出，还须核对轴是否停稳。请按设备规程核查现场、清料或初始化；禁止直接清除运行标记。";
            }
            catch (Exception error)
            {
                RecoveryBlockReason = "无法核查上次运行标记，请联系维护人员检查存储：" + error.Message;
            }
            try
            {
                string resourceWarning = _recoveryStore.InspectTaskResources();
                if (!string.IsNullOrWhiteSpace(resourceWarning))
                    RecoveryBlockReason = string.IsNullOrWhiteSpace(RecoveryBlockReason) ? resourceWarning : RecoveryBlockReason + Environment.NewLine + resourceWarning;
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceError("核查任务资源记录失败，设备状态未知：" + error);
                string resourceWarning = "任务资源记录损坏或无法读取，设备状态未知。请联系维护人员检查现场和存储。";
                RecoveryBlockReason = string.IsNullOrWhiteSpace(RecoveryBlockReason) ? resourceWarning : RecoveryBlockReason + Environment.NewLine + resourceWarning;
            }
            try
            {
                if (_recoveryStore.HasClearanceEvidence())
                {
                    const string clearanceWarning = "存在清料记录；请核查现场、资源及恢复证据。";
                    RecoveryBlockReason = string.IsNullOrWhiteSpace(RecoveryBlockReason) ? clearanceWarning : RecoveryBlockReason + Environment.NewLine + clearanceWarning;
                }
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceError("核查清料证据失败，设备状态未知：" + error);
                const string clearanceWarning = "无法核查清料记录，禁止续跑；请联系维护人员检查存储。";
                RecoveryBlockReason = string.IsNullOrWhiteSpace(RecoveryBlockReason) ? clearanceWarning : RecoveryBlockReason + Environment.NewLine + clearanceWarning;
            }
            _document = _recoveryStore.Load(out warningMessage);
            if (_document == null)
            {
                if (!string.IsNullOrWhiteSpace(warningMessage) && RecoveryBlockReason == null) RecoveryBlockReason = warningMessage;
                if (RecoveryBlockReason != null) warningMessage = RecoveryBlockReason;
                return;
            }

            // 签名不匹配既可能是配置变化，也可能是旧版把运行记录纳入签名。
            // 无法证明兼容时保留原件并阻断，不能在退出时用新签名覆盖证据。
            if (_document.ConfigurationSignatureMismatch && RecoveryBlockReason == null)
                RecoveryBlockReason = warningMessage;

            var validCheckpoints = _document.DeviceVariables
                .Where(checkpoint => checkpoint != null)
                .ToList();
            if (validCheckpoints.Count != _document.DeviceVariables.Count)
            {
                _document.CanResume = false;
                _document.ResumeBlockedReason = "恢复文件包含空的设备变量记录，需核查现场。";
                warningMessage = _document.ResumeBlockedReason;
                if (RecoveryBlockReason == null) RecoveryBlockReason = warningMessage;
            }

            var savedVariables = validCheckpoints
                .Select(checkpoint => new DeviceVariableSnapshot(
                    checkpoint.Name,
                    checkpoint.DataType,
                    checkpoint.CurrentValue,
                    checkpoint.HasValue,
                    checkpoint.LastUpdated,
                    string.Empty,
                    false,
                    checkpoint.DisplayName,
                    checkpoint.EngineeringUnit,
                    checkpoint.Dimension,
                    checkpoint.MinimumValue,
                    checkpoint.MaximumValue,
                    checkpoint.DecimalPlaces,
                    checkpoint.SourceId,
                    checkpoint.SourceDescription))
                .ToList();
            IReadOnlyList<string> variableWarnings = _variableStore.RestoreCurrentValues(savedVariables);
            var missingNames = _variableStore.GetSnapshot()
                .Where(item => !savedVariables.Any(saved => string.Equals(saved.Name, item.Name, StringComparison.OrdinalIgnoreCase)))
                .Select(item => item.Name).ToList();
            var recoveryWarnings = variableWarnings.ToList();
            if (missingNames.Count > 0)
                recoveryWarnings.Add("恢复文件缺少当前设备变量：" + string.Join("、", missingNames) + "。");
            if (recoveryWarnings.Count > 0)
            {
                _document.CanResume = false;
                _document.ResumeBlockedReason =
                    "部分设备变量未能按当前定义恢复；需核查配置、现场和恢复记录。";
                warningMessage = _document.ResumeBlockedReason
                    + Environment.NewLine + string.Join(Environment.NewLine, recoveryWarnings);
                if (RecoveryBlockReason == null) RecoveryBlockReason = warningMessage;
            }
            if (RecoveryBlockReason != null)
            {
                _document.CanResume = false;
                // 变量恢复的具体错误也要保留，方便维护人员定位；阻断原因不因细节而丢失。
                warningMessage = string.IsNullOrWhiteSpace(warningMessage)
                    || string.Equals(warningMessage, RecoveryBlockReason, StringComparison.Ordinal)
                    ? RecoveryBlockReason
                    : warningMessage + Environment.NewLine + RecoveryBlockReason;
            }
        }

        /// <summary>受控暂停后保存可核查变量；不创建跨进程任务续跑点。</summary>
        public void SavePausedCheckpoint(MachineRuntime runtime)
        {
            lock (_runRecordSync)
            {
                if (runtime == null || runtime.State != MachineRunState.Paused || runtime.IsPreparing)
                    throw new InvalidOperationException("只有设备已受控暂停且准备已退出，才能保存暂停记录。");
                // 任务侧停止回调与故障分类尚无完整屏障，即使当前资源为空也不能
                // 证明所有在途动作已安全结束。保留原记录及跨进程运行证据。
                if (_markerFromPreparation || _taskRunNeedsSettlement || runtime.IsTaskEngineControlClaimed)
                {
                    _pausedWithHeldResources = false;
                    return;
                }
                // 尚有持有或隔离资源时保留运行前标记和旧记录，重启后不能把现场当成空区域。
                TaskResourceRecoveryState resourceState = runtime.GetTaskResourceRecoveryState();
                if (resourceState != TaskResourceRecoveryState.Clear)
                {
                    _pausedWithHeldResources = _ownsRunMarker && resourceState == TaskResourceRecoveryState.Held;
                    return;
                }
                _pausedWithHeldResources = false;
                var document = CreateDocumentWithCurrentVariables();
                SaveDocument(document);
                // 快照可供维护核对，但暂停不证明现场输出和在制品安全，仍保留独立运行标记。
            }
        }

        /// <summary>在自动流程进入运行状态前同步写入独立标记，不覆盖既有恢复记录。</summary>
        public void InvalidateBeforeAutomaticRun() { InvalidateBeforeAutomaticRun(null); }

        /// <summary>保留正常暂停的资源标记；隔离或未知时拒绝继续运行。</summary>
        public string GetAutomaticStartBlockReason(MachineRuntime runtime)
        {
            lock (_runRecordSync)
            {
                if (!string.IsNullOrWhiteSpace(RecoveryBlockReason)) return RecoveryBlockReason;
                TaskResourceRecoveryState resources = runtime == null ? TaskResourceRecoveryState.Clear : runtime.GetTaskResourceRecoveryState();
                if (resources == TaskResourceRecoveryState.Blocked || resources == TaskResourceRecoveryState.Unknown)
                    return "任务资源尚待确认或状态未知，不能启动；请联系维护人员核对现场。";
                if (_ownsRunMarker && !(_pausedWithHeldResources && runtime != null)
                    && !CanResumeCurrentTaskSession(runtime)
                    && !(CanReusePreparationMarker(runtime) && runtime.State == MachineRunState.Ready && runtime.IsPrepared))
                    return "上次运行尚未确认安全收尾，不能再次启动。请停止当前任务或设备，并联系维护人员核查设备、在制品和恢复记录。";
                if (!_ownsRunMarker && resources == TaskResourceRecoveryState.Held)
                    return "任务仍持有资源但运行标记不属于当前会话，不能启动。";
                return null;
            }
        }

        /// <summary>持久化运行前复用相同的保护原因，界面提示不替代此处的最终检查。</summary>
        public void InvalidateBeforeAutomaticRun(MachineRuntime runtime)
        {
            lock (_runRecordSync)
            {
                string reason = GetAutomaticStartBlockReason(runtime);
                if (reason != null) throw new InvalidOperationException(reason);
                if (_ownsRunMarker)
                {
                    if (CanResumeCurrentTaskSession(runtime)) return;
                    if (CanReusePreparationMarker(runtime) && runtime.State == MachineRunState.Ready && runtime.IsPrepared)
                    {
                        // 准备标记成为生产标记；任务执行必须重新绑定当前任务会话。
                        _markerFromPreparation = false;
                        _preparationRunRuntime = null;
                        BindProductionSession(runtime);
                        return;
                    }
                    if (_pausedWithHeldResources && runtime != null)
                    {
                        _pausedWithHeldResources = false;
                        return;
                    }
                    throw new InvalidOperationException("上次运行尚未确认安全收尾，不能再次启动。请停止当前任务或设备，并联系维护人员核查设备、在制品和恢复记录。");
                }
                _recoveryStore.MarkAutomaticRun();
                _ownsRunMarker = true;
                _markerFromPreparation = false;
                BindProductionSession(runtime);
            }
        }

        /// <summary>准备动作开始前使用同一持久标记，意外退出后保留旧恢复证据。</summary>
        public void MarkBeforePreparation() { MarkBeforePreparation(null); }

        /// <summary>清料开始前独立落盘并失效内存中的旧断点；不覆盖旧生产及恢复证据。</summary>
        public void MarkBeforeClearance() { MarkBeforeClearance(null); }

        public void MarkBeforeClearance(MachineRuntime runtime)
        {
            lock (_runRecordSync)
            {
                if (_ownsClearanceMarker) throw new InvalidOperationException("当前清料证据尚未结算。");
                if (!string.IsNullOrWhiteSpace(RecoveryBlockReason))
                    throw new InvalidOperationException("恢复记录尚不可信，不能取得清料证据：" + RecoveryBlockReason);
                try { _recoveryStore.MarkClearanceStarted(); }
                catch
                {
                    RecoveryBlockReason = "无法确认清料记录已安全保存；禁止启动生产，请检查现场和存储。";
                    if (_document != null) _document.CanResume = false;
                    throw;
                }
                _ownsClearanceMarker = true;
                _ownsClearanceInspection = true;
                _clearanceRunRuntime = runtime;
                RecoveryBlockReason = "清料已开始；完成后仍须核查现场与资源。";
                if (_document != null)
                {
                    _document.CanResume = false;
                    _document.ResumeBlockedReason = RecoveryBlockReason;
                }
            }
        }

        /// <summary>追加动作及反馈阶段记录；最终停止和现场恢复仍未确认，不能解除保护。</summary>
        public void SaveClearanceActionsObserved()
        {
            lock (_runRecordSync)
            {
                if (!_ownsClearanceMarker) throw new InvalidOperationException("当前会话没有已保存的清料开始记录。");
                _recoveryStore.MarkClearanceActionsObserved();
                _ownsClearanceMarker = false;
                RecoveryBlockReason = "清料动作已到达反馈检查阶段，最终收尾及现场仍待核查。";
            }
        }

        /// <summary>记录本会话完成的现场核查；旧资源、生产标记和恢复快照仍须分别处理。</summary>
        public void RecordClearanceInspection(string confirmation)
        {
            lock (_runRecordSync)
            {
                if (!_ownsClearanceInspection) throw new InvalidOperationException("当前会话没有可核查的清料证据。");
                _recoveryStore.MarkClearanceInspected(confirmation);
                _ownsClearanceMarker = false;
                RecoveryBlockReason = "清料现场核查已记录；原资源与恢复记录仍需分别处理。";
            }
        }

        /// <summary>仅本次成功清料、原任务资源与会话均已退出后归档证据并解除恢复门禁。</summary>
        public void SettleCompletedClearance(MachineRuntime runtime)
        {
            if (runtime == null) throw new ArgumentNullException(nameof(runtime));
            lock (_runRecordSync)
            {
                if (!ReferenceEquals(_clearanceRunRuntime, runtime) || !_ownsClearanceInspection
                    || _ownsClearanceMarker || !runtime.IsControlledClearanceCompletionReviewRequired)
                    throw new InvalidOperationException("清料证据不属于当前已完成的设备会话，不能结算。");
                if (runtime.IsTaskEngineControlClaimed || runtime.GetTaskResourceRecoveryState() != TaskResourceRecoveryState.Clear)
                    throw new InvalidOperationException("旧任务资源或会话仍待确认，不能结算清料。");
                string resourceWarning = _recoveryStore.InspectTaskResources();
                if (!string.IsNullOrWhiteSpace(resourceWarning))
                    throw new InvalidOperationException("旧任务资源记录仍待确认，不能结算清料：" + resourceWarning);
                _recoveryStore.ArchiveConfirmedClearance(_ownsRunMarker);
                _ownsClearanceInspection = false;
                _ownsClearanceMarker = false;
                _clearanceRunRuntime = null;
                _ownsRunMarker = false;
                _markerFromPreparation = false;
                _preparationRunRuntime = null;
                _pausedWithHeldResources = false;
                _taskRunNeedsSettlement = false;
                _taskRunSession = null;
                _taskRunRuntime = null;
                RecoveryBlockReason = null;
            }
        }

        /// <summary>工位准备要求任务资源完全释放，不能借回零跨过待确认区域。</summary>
        public void MarkBeforePreparation(MachineRuntime runtime)
        {
            lock (_runRecordSync)
            {
                if (!string.IsNullOrWhiteSpace(RecoveryBlockReason)) throw new InvalidOperationException(RecoveryBlockReason);
                if (runtime != null && runtime.GetTaskResourceRecoveryState() != TaskResourceRecoveryState.Clear)
                    throw new InvalidOperationException("任务资源仍被占用、待确认或状态未知，不能执行工位准备。");
                if (_ownsRunMarker)
                {
                    if (CanReusePreparationMarker(runtime)) return;
                    throw new InvalidOperationException("已有未确认的生产或准备记录，不能执行工位准备。");
                }
                _recoveryStore.MarkAutomaticRun();
                _ownsRunMarker = true;
                _markerFromPreparation = true;
                _preparationRunRuntime = runtime;
            }
        }

        /// <summary>准备收尾后保存变量并撤销旧断点；运行标记保留至进程结束。</summary>
        public void SaveAfterSafePreparation()
        {
            lock (_runRecordSync)
            {
                if (!_ownsRunMarker || !_markerFromPreparation || !string.IsNullOrWhiteSpace(RecoveryBlockReason))
                    throw new InvalidOperationException("准备记录尚未建立或恢复信息不可信，不能保存准备结果。");
                var document = CreateDocumentWithCurrentVariables();
                document.CanResume = false;
                document.ResumeBlockedReason = "设备准备已改变现场状态；请按任务工艺核对后重新启动。";
                SaveDocument(document);
            }
        }

        /// <summary>软件关闭前保存最新变量值；任务会话不能借快照跨进程续跑。</summary>
        public void SaveForShutdown(MachineRuntime runtime, bool machineIsPaused)
        {
            lock (_runRecordSync)
            {
                if (machineIsPaused && (runtime == null || runtime.State != MachineRunState.Paused || runtime.IsPreparing))
                    throw new InvalidOperationException("设备尚未确认暂停，不能保存暂停记录。");
                if (_markerFromPreparation || _taskRunNeedsSettlement || (runtime != null && runtime.IsTaskEngineControlClaimed)) return;
                if (runtime != null && runtime.GetTaskResourceRecoveryState() != TaskResourceRecoveryState.Clear) return;
                // 未完成安全暂停时保留独立标记和原记录，不能把当前不确定状态写成可恢复。
                if (_ownsRunMarker && !machineIsPaused) return;
                var document = CreateDocumentWithCurrentVariables();
                SaveDocument(document);
                // 保存停机快照不能代替现场状态核对，保留运行标记供下次启动检查。
            }
        }

        /// <summary>独立保存退出前的真实 DO 观察；待核查资源不会因此变为可恢复。</summary>
        public void RecordShutdownOutputs(string controllerId, Guid connectionSessionId, DateTime sampledAtUtc,
            IEnumerable<DigitalIoHardwareDefinition> mappedOutputs, IReadOnlyDictionary<string, bool> verifiedOutputs)
        {
            lock (_runRecordSync)
                _recoveryStore.AppendShutdownOutputObservation(controllerId, connectionSessionId,
                    sampledAtUtc, mappedOutputs, verifiedOutputs);
        }

        /// <summary>保存当前变量值及当时的单位/量纲/来源，重启后不能把旧值贴上新的物理含义。</summary>
        private MachineRecoveryDocument CreateDocumentWithCurrentVariables()
        {
            var document = new MachineRecoveryDocument
            {
                MachineId = _machineId,
                DeviceVariables = _variableStore.GetSnapshot()
                    .Select(snapshot => new DeviceVariableCheckpoint
                    {
                        Name = snapshot.Name,
                        DisplayName = snapshot.DisplayName,
                        DataType = snapshot.DataType,
                        CurrentValue = snapshot.CurrentValue,
                        HasValue = snapshot.HasValue,
                        LastUpdated = snapshot.LastUpdated,
                        EngineeringUnit = snapshot.EngineeringUnit,
                        Dimension = snapshot.Dimension,
                        MinimumValue = snapshot.MinimumValue,
                        MaximumValue = snapshot.MaximumValue,
                        DecimalPlaces = snapshot.DecimalPlaces,
                        SourceId = snapshot.SourceId,
                        SourceDescription = snapshot.SourceDescription
                    })
                    .ToList()
            };
            return document;
        }

        /// <summary>先成功写入恢复文件，再替换当前进程中的恢复文档。</summary>
        private void SaveDocument(MachineRecoveryDocument document)
        {
            // 不用缺损恢复结果覆盖原证据；修复必须由现场人员明确处理。
            if (!string.IsNullOrWhiteSpace(RecoveryBlockReason)) return;
            _recoveryStore.Save(document);
            _document = document;
        }
    }
}
