using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Preparation;

namespace MotionControl.Framework.Runtime.Machine
{
    /// <summary>独立的工位准备操作。这里只负责顺序、状态和命令互斥，具体工艺由准备项提供。</summary>
    public sealed partial class MachineRuntime
    {
        /// <summary>准备动作开始前记录不确定现场；由 Host 配置。</summary>
        private Action _beforePreparation;
        /// <summary>准备成功或受控停稳后保存现场记录；回调不得移除运行标记，由 Host 配置。</summary>
        private Action _afterSafePreparation;
        /// <summary>本次准备已创建记录且尚未完成安全收尾。</summary>
        private bool _preparationRecordPending;
        /// <summary>本进程准备已安全收尾并保存记录，可沿用仍保留的运行标记；停机报警或重新准备时失效。</summary>
        private bool _preparationRecordReusable;

        /// <summary>仅供当前设备会话判断是否可沿用准备标记；不代表跨进程现场安全。</summary>
        public bool IsPreparationRecordReusable { get { lock (_preparationSync) return _preparationRecordReusable; } }

        /// <summary>控制器连接周期变化时撤销本会话准备标记资格，不能跨重连沿用。</summary>
        private void InvalidatePreparationRecordReuse()
        {
            lock (_preparationSync) _preparationRecordReusable = false;
        }

        /// <summary>连接前接入准备动作的持久标记；结束回调只保存记录并保留标记，两个回调必须成对提供。</summary>
        public void SetPreparationRecordCallbacks(Action before, Action afterSafe)
        {
            if (State != MachineRunState.Disconnected) throw new InvalidOperationException("只能在连接前配置准备记录。");
            if ((before == null) != (afterSafe == null)) throw new ArgumentException("准备记录回调必须成对提供。");
            _beforePreparation = before;
            _afterSafePreparation = afterSafe;
        }

        /// <summary>调用方持有整机命令锁时保存结束记录，标记继续保留；失败保留待核对状态。</summary>
        private void CompletePreparationRecord()
        {
            if (!_preparationRecordPending) return;
            _afterSafePreparation();
            _preparationRecordPending = false;
        }
        /// <summary>保护准备项、只读快照和后台操作引用。</summary>
        private readonly object _preparationSync = new object();
        /// <summary>已经按依赖排序的准备项，不包含任何设备专用名称。</summary>
        private IStationPreparation[] _preparations = new IStationPreparation[0];
        /// <summary>最近一次获准准备的有序范围，显示时还须核对操作与连接。</summary>
        private string[] _activePreparationIds = Array.Empty<string>();
        /// <summary>各工位最近一次准备结果。</summary>
        private readonly Dictionary<string, StationPreparationSnapshot> _preparationStates =
            new Dictionary<string, StationPreparationSnapshot>(StringComparer.OrdinalIgnoreCase);
        /// <summary>实际步骤反馈所属连接周期；重连后不能把上次任务运行显示为本次准备。</summary>
        private readonly Dictionary<string, Guid?> _preparationStepSessions =
            new Dictionary<string, Guid?>(StringComparer.OrdinalIgnoreCase);
        private long _preparationStepEvidenceGeneration;
        /// <summary>当前准备操作是否仍在执行或停止收尾。</summary>
        private bool _preparing;
        /// <summary>取消当前准备步骤；必须等后台任务和轴停止后才能归还命令权。</summary>
        private CancellationTokenSource _preparationCancellation;
        /// <summary>外部令牌仅转发停止请求，不在调用方线程执行设备步骤的取消回调。</summary>
        private CancellationTokenRegistration _preparationCallerCancellation;
        /// <summary>保存异步取消回调的执行，结束前不能释放准备命令权或释放令牌源。</summary>
        private Task _preparationCancellationTask = Task.CompletedTask;
        /// <summary>在取消回调排队前锁存停止意图，阻止后续工步或完成资格。</summary>
        private volatile bool _preparationStopRequested;
        /// <summary>当前准备操作及其受控停止收尾。</summary>
        private Task _preparationTask = Task.CompletedTask;
        /// <summary>当前准备操作启动时的控制器连接周期，停止收尾不能换用后续连接。</summary>
        private Guid? _preparationConnectionSession;
        /// <summary>最近一次停轴收尾；超时后仍保留引用，禁止与尚未结束的停轴命令交错。</summary>
        private Task _preparationStopTask = Task.CompletedTask;
        /// <summary>停稳尚未确认时保持准备占用，只允许重新执行停止确认。</summary>
        private bool _preparationStopUnconfirmed;
        /// <summary>尚在收尾的停止请求；期间不得把设备占用交给新的生产或手动命令。</summary>
        private int _preparationStopRequests;
        /// <summary>准备后是否已进入生产；正常生产暂停续跑不要求机构返回初始位置。</summary>
        private bool _preparationProductionStarted;
        /// <summary>框架准备执行失败的锁存报警，工位及具体原因由运行结果提供。</summary>
        private static readonly MachineAlarmDefinition PreparationFailedAlarm = new MachineAlarmDefinition(
            "PREPARATION_FAILED", "工位准备未完成", MachineAlarmKind.StopMachine,
            "查看设备准备页的工位和失败步骤。", "处理原因后报警复位，再重试工位回零。");

        /// <summary>准备步骤变化通知；可能在后台线程触发，界面应切回自身调度线程。</summary>
        public event EventHandler PreparationChanged;

        /// <summary>返回各工位不可变准备快照，顺序与依赖排序一致。</summary>
        public IReadOnlyList<StationPreparationSnapshot> PreparationStations
        {
            get { lock (_preparationSync) return _preparations.Select(p => _preparationStates[p.StationId]).ToArray(); }
        }

        /// <summary>读取本连接已获准的准备范围及当前进度，清料和已结束操作没有活动准备范围。</summary>
        public IReadOnlyList<StationPreparationSnapshot> ReadActivePreparationScope(Guid? expectedSession)
        {
            if (!IsConnectionSessionCurrent(expectedSession)) return Array.Empty<StationPreparationSnapshot>();
            StationPreparationSnapshot[] scope;
            lock (_preparationSync)
            {
                if (!_preparing || _clearing || _preparationConnectionSession != expectedSession)
                    return Array.Empty<StationPreparationSnapshot>();
                scope = _activePreparationIds.Select(id => _preparationStates[id]).ToArray();
            }
            return IsConnectionSessionCurrent(expectedSession) ? scope : Array.Empty<StationPreparationSnapshot>();
        }

        /// <summary>当前已安装准备配置的代次，独立于连接和控制权。</summary>
        public long PreparationConfigurationVersion { get { lock (_preparationSync) return _preparationConfigurationVersion; } }

        /// <summary>读取本次准备的动作说明及配置代次，不执行准备或设备读写。</summary>
        public IReadOnlyList<string> ReadPreparationActions(string stationId, out long configurationVersion)
        {
            lock (_preparationSync)
            {
                configurationVersion = _preparationConfigurationVersion;
                var selected = SelectPreparations(stationId);
                if (selected.Length == 0) throw new InvalidOperationException("当前设备未配置准备项目。");
                var descriptions = new List<string>();
                foreach (var item in selected)
                {
                    var preview = item as IPreparationActionPreview;
                    var actions = preview?.PreparationActions;
                    if (actions == null || actions.Count == 0 || actions.Any(string.IsNullOrWhiteSpace))
                        throw new InvalidOperationException(item.StationName + " 未提供可核对的准备动作，请由设备工程配置。");
                    descriptions.Add(item.StationName + "：" + string.Join("；", actions));
                }
                return descriptions.AsReadOnly();
            }
        }

        /// <summary>只读取选中准备项自身的动作定义，不把前置工位的动作混入步骤列表。</summary>
        public IReadOnlyList<string> ReadPreparationItemActions(string stationId, out long configurationVersion)
        {
            lock (_preparationSync)
            {
                configurationVersion = _preparationConfigurationVersion;
                var item = _preparations.FirstOrDefault(value => string.Equals(value.StationId, stationId, StringComparison.OrdinalIgnoreCase));
                var actions = (item as IPreparationActionPreview)?.PreparationActions;
                if (actions == null || actions.Count == 0) return null;
                if (actions.Any(string.IsNullOrWhiteSpace))
                    throw new InvalidOperationException(item.StationName + " 的准备动作定义不完整。");
                return actions.ToArray();
            }
        }

        /// <summary>读取选中准备项的只读工程摘要；没有提供时返回 null，不推断验收条件。</summary>
        public PreparationDefinitionSummary ReadPreparationItemDefinition(string stationId, out long configurationVersion)
        {
            lock (_preparationSync)
            {
                configurationVersion = _preparationConfigurationVersion;
                var item = _preparations.FirstOrDefault(value => string.Equals(value.StationId, stationId,
                    StringComparison.OrdinalIgnoreCase));
                return (item as IPreparationDefinitionPreview)?.DefinitionSummary;
            }
        }

        /// <summary>只读获取当前连接及安装版本的实际准备步骤；没有提供步骤能力时明确返回 NotProvided。</summary>
        public PreparationStepReport ReadPreparationStepReport(string stationId, Guid? expectedSession,
            long expectedConfigurationVersion)
        {
            if (!IsConnectionSessionCurrent(expectedSession))
                return PreparationStepReport.Status(PreparationStepAvailability.Unavailable);
            IStationPreparation selected;
            IPreparationStepFeedback feedback;
            long evidenceGeneration;
            lock (_preparationSync)
            {
                if (_preparationConfigurationVersion != expectedConfigurationVersion)
                    return PreparationStepReport.Status(PreparationStepAvailability.Unavailable);
                selected = _preparations.FirstOrDefault(value => string.Equals(value.StationId, stationId,
                    StringComparison.OrdinalIgnoreCase));
                if (selected == null) return PreparationStepReport.Status(PreparationStepAvailability.Unavailable);
                feedback = selected as IPreparationStepFeedback;
                if (feedback != null && (!_preparationStepSessions.TryGetValue(selected.StationId, out Guid? reportSession)
                    || reportSession != expectedSession))
                    return PreparationStepReport.Status(PreparationStepAvailability.NotStarted);
                evidenceGeneration = _preparationStepEvidenceGeneration;
            }
            PreparationStepReport report = feedback?.ReadPreparationStepReport()
                ?? PreparationStepReport.Status(feedback == null
                    ? PreparationStepAvailability.NotProvided : PreparationStepAvailability.Unavailable);
            if (!IsConnectionSessionCurrent(expectedSession))
                return PreparationStepReport.Status(PreparationStepAvailability.Unavailable);
            lock (_preparationSync)
            {
                if (_preparationConfigurationVersion != expectedConfigurationVersion ||
                    _preparationStepEvidenceGeneration != evidenceGeneration ||
                    !_preparations.Any(value => string.Equals(value.StationId, stationId,
                        StringComparison.OrdinalIgnoreCase) && ReferenceEquals(value, selected)))
                    return PreparationStepReport.Status(PreparationStepAvailability.Unavailable);
            }
            return IsConnectionSessionCurrent(expectedSession) ? report
                : PreparationStepReport.Status(PreparationStepAvailability.Unavailable);
        }

        /// <summary>确认前只读检查现场；提交时仍由准备命令锁内再次执行完整准入。</summary>
        public async Task CheckPreparationBeforeConfirmationAsync(string stationId, Guid? session,
            long preparationVersion, MachineControlOwner owner, long observationVersion, long identityVersion, CancellationToken token)
        {
            EnsureOperatorPermission(identityVersion, Identity.IdentityPermission.Run);
            if (!IsConnectionSessionCurrent(session) || ControlOwner != owner || PreparationConfigurationVersion != preparationVersion
                || observationVersion < 0 || SafetyObservationVersion != observationVersion)
                throw new InvalidOperationException("设备准备范围或反馈已变化，请重新查看。");
            string modeIssue = GetPanelPreparationModeIssue();
            if (!string.IsNullOrWhiteSpace(modeIssue)) throw new InvalidOperationException(modeIssue);
            EnsureNoPreparationInProgress("检查设备准备");
            EnsureRecoveryTrusted();
            lock (_preparationSync)
                if (_preparationProductionStarted) throw new InvalidOperationException("当前生产会话已运行，请先结束并核查。");
            EnsurePreparationOrClearanceState("当前设备状态不允许准备。");
            if (State == MachineRunState.Running || State == MachineRunState.Pausing)
                throw new InvalidOperationException("生产仍在运行或等待停止，不能准备设备。");
            EnsureNoManualOperationsInProgress("准备设备");
            if (!IsEmergencyStopMonitoringConfigured()) throw new InvalidOperationException("急停反馈未配置，不能准备设备。");
            if (await _safetyStatus.ReadEmergencyStopActiveAsync(token).ConfigureAwait(false))
                throw new InvalidOperationException("急停输入仍有效，不能准备设备。");
            _alarmService.EnsureStopAlarmConditionsRecovered();
            if (_alarmService.HasLatchedStopAlarm) throw new InvalidOperationException("停机报警尚未复位，不能准备设备。");
            await EnsurePreparationAxesStoppedAsync(token, true).ConfigureAwait(false);
            IStationPreparation[] selected;
            lock (_preparationSync) selected = SelectPreparations(stationId);
            if (selected.Length == 0) throw new InvalidOperationException("当前入口未配置对应的工位准备流程。");
            foreach (var item in selected.Where(item => item.Dependencies.Count == 0))
                await item.ValidateStartAsync(token).ConfigureAwait(false);
            EnsureOperatorPermission(identityVersion, Identity.IdentityPermission.Run);
            modeIssue = GetPanelPreparationModeIssue();
            if (!string.IsNullOrWhiteSpace(modeIssue)) throw new InvalidOperationException(modeIssue);
            if (!IsConnectionSessionCurrent(session) || ControlOwner != owner || PreparationConfigurationVersion != preparationVersion
                || SafetyObservationVersion != observationVersion)
                throw new InvalidOperationException("设备准备范围或反馈已变化，请重新查看。");
        }

        /// <summary>在同一把准备锁中取得传递前置项与所属配置代次；顺序与准备提交一致。</summary>
        public IReadOnlyList<StationPreparationSnapshot> ReadPreparationSelection(string stationId, out long configurationVersion)
        {
            lock (_preparationSync)
            {
                configurationVersion = _preparationConfigurationVersion;
                if (string.IsNullOrWhiteSpace(stationId)) return Array.Empty<StationPreparationSnapshot>();
                var selected = SelectPreparations(stationId);
                var included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var rows = new List<StationPreparationSnapshot>(selected.Length);
                foreach (IStationPreparation item in selected)
                {
                    if (item.Dependencies == null || item.Dependencies.Any(id => !included.Contains(id))
                        || !_preparationStates.TryGetValue(item.StationId, out var state))
                        throw new InvalidOperationException("工位准备依赖或状态不完整：" + item.StationId);
                    included.Add(item.StationId);
                    rows.Add(state);
                }
                return rows.AsReadOnly();
            }
        }

        /// <summary>正在准备或尚未停止收尾时为真。</summary>
        public bool IsPreparing { get { lock (_preparationSync) return _preparing; } }

        /// <summary>当前配置的全部准备项均已完成；没有准备项的旧设备保持原有行为。</summary>
        public bool IsPrepared
        {
            get { lock (_preparationSync) return !_preparing && _preparationStates.Values.All(s => s.IsPrepared); }
        }

        /// <summary>标识最近一次正式安装的准备定义，供 Host 有条件撤回失败的装载。</summary>
        private long _preparationConfigurationVersion;

        /// <summary>空闲时安装当前执行入口的准备项；更换后全部资格失效，不执行任何设备动作。</summary>
        public void ConfigurePreparations(IEnumerable<IStationPreparation> preparations)
        {
            TryConfigurePreparations(preparations, null, out _);
        }

        /// <summary>可要求当前定义仍属于指定安装版本。安装版本在通知前写回，即使订阅者抛错也能定位已提交的定义。</summary>
        public bool TryConfigurePreparations(IEnumerable<IStationPreparation> preparations, long? expectedVersion, out long installedVersion)
        {
            installedVersion = 0;
            IStationPreparation[] ordered = SortPreparations(preparations ?? Enumerable.Empty<IStationPreparation>());
            if (!_commandLock.Wait(0)) throw new InvalidOperationException("设备命令正在执行，不能更新准备配置。");
            try
            {
                if (IsShutdownInProgress) throw new InvalidOperationException("设备正在安全退出，不能更新准备配置。");
                EnsureNoPreparationInProgress("更新准备配置");
                if (State == MachineRunState.Running || State == MachineRunState.Pausing)
                    throw new InvalidOperationException("生产仍在运行，不能更新准备配置。");
                EnsureNoManualOperationsInProgress("更新准备配置");
                lock (_preparationSync)
                {
                    if (expectedVersion.HasValue && _preparationConfigurationVersion != expectedVersion.Value) return false;
                    _preparations = ordered;
                    _preparationStates.Clear();
                    _preparationStepSessions.Clear();
                    ++_preparationStepEvidenceGeneration;
                    foreach (IStationPreparation item in ordered)
                        _preparationStates.Add(item.StationId, new StationPreparationSnapshot(item.StationId,
                            item.StationName, StationPreparationState.NotPrepared, "尚未准备", "请执行工位回零。"));
                    _preparationProductionStarted = false;
                    installedVersion = ++_preparationConfigurationVersion;
                }
            }
            finally { _commandLock.Release(); }
            RaisePreparationChanged();
            return true;
        }

        /// <summary>独占执行全部或指定工位准备；成功后仅进入就绪，不启动生产。</summary>
        public Task PrepareAsync(string stationId, CancellationToken cancellationToken)
        {
            return PrepareAsync(stationId, ConnectionSessionId, cancellationToken);
        }

        /// <summary>准备只接受提交时的连接周期；排队或装载配置期间重连须重新发起。</summary>
        public Task PrepareAsync(string stationId, Guid? expectedSession, CancellationToken cancellationToken)
        {
            return PrepareCoreAsync(stationId, expectedSession, null, null, null, null, null, cancellationToken);
        }

        /// <summary>操作员提交的范围须与已确认的准备定义、入口及安全观察代次一致。</summary>
        public Task PrepareAsync(string stationId, Guid? expectedSession, long expectedPreparationVersion,
            MachineControlOwner expectedOwner, long expectedObservationVersion, CancellationToken cancellationToken)
        {
            return PrepareCoreAsync(stationId, expectedSession, expectedPreparationVersion, expectedOwner,
                expectedObservationVersion, null, null, cancellationToken);
        }

        /// <summary>人工请求的准备范围和身份均绑定点击时会话，并在执行前复核。</summary>
        public Task PrepareAsync(string stationId, Guid? expectedSession, long expectedPreparationVersion,
            MachineControlOwner expectedOwner, long expectedObservationVersion, long identityVersion, CancellationToken cancellationToken)
        {
            return PrepareCoreAsync(stationId, expectedSession, expectedPreparationVersion, expectedOwner,
                expectedObservationVersion, identityVersion, null, cancellationToken);
        }

        /// <summary>确认期间收到停止时，不得重新取得启动代次并继续准备。</summary>
        public Task PrepareAsync(string stationId, Guid? expectedSession, long expectedPreparationVersion,
            MachineControlOwner expectedOwner, long expectedObservationVersion, long identityVersion, long stopGeneration, CancellationToken cancellationToken)
        {
            return PrepareCoreAsync(stationId, expectedSession, expectedPreparationVersion, expectedOwner,
                expectedObservationVersion, identityVersion, stopGeneration, cancellationToken);
        }

        /// <summary>在命令锁内复核提交上下文，再执行原有完整准备门禁。</summary>
        private async Task PrepareCoreAsync(string stationId, Guid? expectedSession, long? expectedPreparationVersion,
            MachineControlOwner? expectedOwner, long? expectedObservationVersion, long? identityVersion, long? expectedStopGeneration, CancellationToken cancellationToken)
        {
            long stopGeneration = expectedStopGeneration ?? CaptureProductionStartGeneration();
            ExecuteProductionStartIfCurrent(stopGeneration, () => { });
            Task operation;
            await _commandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if ((expectedPreparationVersion.HasValue && PreparationConfigurationVersion != expectedPreparationVersion.Value)
                    || (expectedOwner.HasValue && ControlOwner != expectedOwner.Value)
                    || (expectedObservationVersion.HasValue && (expectedObservationVersion.Value < 0
                        || SafetyObservationVersion != expectedObservationVersion.Value)))
                    throw new InvalidOperationException("设备准备范围或会话已变化，请重新核对后提交回零。");
                EnsureNoPreparationInProgress("启动另一项准备");
                EnsureStopFeedbackReadSettled();
                EnsureRecoveryTrusted();
                lock (_preparationSync)
                    if (_preparationProductionStarted)
                        throw new InvalidOperationException("当前生产会话已运行，不能重新回零；请保留当前工步继续生产，或结束会话并核对在制品后重新准备。");
                EnsurePreparationOrClearanceState(
                    "设备当前不能执行工位回零；有报警时请先处理并复位。");
                if (State == MachineRunState.Running || State == MachineRunState.Pausing)
                    throw new InvalidOperationException("生产仍在运行或等待停止，不能准备设备。");
                EnsureNoManualOperationsInProgress("准备设备");
                if (!IsConnectionSessionCurrent(expectedSession))
                    throw new InvalidOperationException("控制器连接会话未确认或已变化，不能准备设备。");
                string modeIssue = GetPanelPreparationModeIssue();
                if (!string.IsNullOrWhiteSpace(modeIssue)) throw new InvalidOperationException(modeIssue);
                if (!IsEmergencyStopMonitoringConfigured()) throw new InvalidOperationException("设备准备必须配置有效的急停输入。");
                if (await UpdateEmergencyStopAlarmAsync(cancellationToken).ConfigureAwait(false))
                    throw new InvalidOperationException("急停输入仍有效，不能准备设备。");
                _alarmService.EnsureStopAlarmConditionsRecovered();
                if (_alarmService.HasLatchedStopAlarm) throw new InvalidOperationException("停机报警尚未复位，不能准备设备。");
                await EnsurePreparationAxesStoppedAsync(cancellationToken, true).ConfigureAwait(false);
                IStationPreparation[] selected;
                lock (_preparationSync)
                {
                    selected = SelectPreparations(stationId);
                    if (selected.Length == 0) throw new InvalidOperationException("当前入口未配置对应的工位准备流程。");
                }
                // 只读前置检查不改变设备；条件不满足时不建立尚未发生动作的运行标记。
                // 仅预检没有前序依赖的工位；后续工位的前提可能需要前序动作才能建立。
                foreach (IStationPreparation item in selected.Where(item => item.Dependencies.Count == 0))
                    await item.ValidateStartAsync(cancellationToken).ConfigureAwait(false);
                var preparationGate = _alarmService as IMachineAlarmStartGate;
                if (preparationGate == null)
                    throw new InvalidOperationException("报警服务不支持原子检查设备准备许可。");
                // 预检可能等待外部条件；写标记前再次拒绝已发生的取消、状态变化和停机报警。
                // 标记回调涉及磁盘和恢复锁，不能放入报警原子门禁；写入后仍保留原有最终门禁。
                cancellationToken.ThrowIfCancellationRequested();
                if (identityVersion.HasValue) EnsureOperatorPermission(identityVersion.Value, Identity.IdentityPermission.Run);
                EnsureConnectionSessionCurrent(expectedSession, "写入设备准备标记");
                lock (_statusLock)
                {
                    if (_state != MachineRunState.Ready && _state != MachineRunState.ResetRequired && _state != MachineRunState.Paused)
                        throw new InvalidOperationException("设备状态已改变，不能执行工位准备。当前状态：" + _state + "。");
                    preparationGate.ExecuteWhenNoStopAlarm(() => { });
                }
                // 持久标记必须在设备步骤、使能或轴运动之前创建；写失败不进入准备状态。
                if (_beforePreparation != null) { _beforePreparation(); _preparationRecordPending = true; }
                lock (_preparationSync) _preparationRecordReusable = false;
                EnsureConnectionSessionCurrent(expectedSession, "执行设备准备");
                lock (_statusLock)
                {
                    if (_state != MachineRunState.Ready && _state != MachineRunState.ResetRequired && _state != MachineRunState.Paused)
                        throw new InvalidOperationException("设备状态已改变，不能执行工位准备。当前状态：" + _state + "。");
                    // 顺序与既有状态检查一致：先持状态锁，再持报警门禁；门禁内只发布内存状态。
                    preparationGate.ExecuteWhenNoStopAlarm(() =>
                    {
                        Action publish = () => ExecuteProductionStartIfCurrent(stopGeneration, () =>
                        {
                            lock (_preparationSync)
                            {
                                _preparing = true;
                                _activePreparationIds = selected.Select(item => item.StationId).ToArray();
                                _preparationConnectionSession = expectedSession;
                                _preparationStopUnconfirmed = false;
                                _preparationProductionStarted = false;
                                _preparationCancellation = new CancellationTokenSource();
                                _preparationCancellationTask = Task.CompletedTask;
                                _preparationStopRequested = false;
                                foreach (IStationPreparation item in selected)
                                    if (!_preparationStates[item.StationId].IsPrepared)
                                        _preparationStates[item.StationId] = new StationPreparationSnapshot(item.StationId,
                                            item.StationName, StationPreparationState.Waiting, "等待准备", "等待前序工位和条件检查。");
                            }
                            ApplyStateTransition(MachineRunState.Preparing, "开始设备准备");
                        });
                        if (identityVersion.HasValue) ExecuteOperatorIfCurrent(identityVersion.Value, Identity.IdentityPermission.Run, publish);
                        else publish();
                    });
                }
                RaiseStatusChanged();
                CancellationTokenSource currentPreparation;
                lock (_preparationSync) currentPreparation = _preparationCancellation;
                try { StartEmergencyStopMonitor(); }
                catch
                {
                    Task pendingCancellation;
                    lock (_preparationSync) { _preparing = false; pendingCancellation = _preparationCancellationTask; _preparationCancellation = null; }
                    _preparationCallerCancellation.Dispose();
                    _ = pendingCancellation.ContinueWith(_ => currentPreparation.Dispose(), TaskScheduler.Default);
                    SetStatus(MachineRunState.Alarmed, "启动设备准备失败", new InvalidOperationException("设备准备安全监控未能启动。"));
                    throw;
                }
                lock (_preparationSync)
                {
                    CancellationTokenSource runCancellation = _preparationCancellation;
                    operation = _preparationTask = Task.Run(() => RunPreparationAsync(selected, runCancellation, expectedSession));
                }
                _preparationCallerCancellation = cancellationToken.Register(() =>
                {
                    if (RequestPreparationStop(currentPreparation) != null)
                        _ = StopPreparationAfterAlarmAsync(currentPreparation);
                });
            }
            finally { _commandLock.Release(); }
            RaisePreparationChanged();
            await operation.ConfigureAwait(false);
        }

        /// <summary>停止准备并等待步骤退出及所有轴停稳；超时仍保持占用，禁止继续动作。</summary>
        public async Task StopPreparationAsync(CancellationToken cancellationToken)
        {
            // 先登记停止：准备尚在预检、尚未发布 IsPreparing 时也必须撤销旧许可。
            lock (_productionStartStopGate) { _productionStopGeneration++; _productionStopsPending++; }
            try { await StopPreparationAsync(cancellationToken, null).ConfigureAwait(false); }
            finally { lock (_productionStartStopGate) _productionStopsPending--; }
        }

        /// <summary>报警触发的停止只作用于原准备令牌，不能跨到随后开始的新准备。</summary>
        private async Task StopPreparationAsync(CancellationToken cancellationToken, CancellationTokenSource expectedPreparation)
        {
            if (IsClearing)
            {
                await StopControlledClearanceAsync(expectedPreparation).ConfigureAwait(false);
                return;
            }
            Task operation;
            Task cancellationTask;
            bool recoveringStop;
            Guid? preparationSession;
            await _commandLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                lock (_preparationSync)
                {
                    if (!_preparing) return;
                    if (expectedPreparation != null && !ReferenceEquals(expectedPreparation, _preparationCancellation)) return;
                    operation = _preparationTask;
                    preparationSession = _preparationConnectionSession;
                    recoveringStop = _preparationStopUnconfirmed && operation.IsCompleted;
                    _preparationStopRequests++;
                }
            }
            finally { _commandLock.Release(); }
            try
            {
                RequestPreparationStop(expectedPreparation);
                lock (_preparationSync) cancellationTask = _preparationCancellationTask;
                await StopPreparationAxesAsync().ConfigureAwait(false);
                Task settlement = Task.WhenAll(operation.ContinueWith(_ => { }, TaskScheduler.Default), cancellationTask);
                Task completed = await Task.WhenAny(settlement, Task.Delay(_pauseTimeout, cancellationToken)).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                if (!ReferenceEquals(completed, settlement))
                    throw new TimeoutException("设备准备停止超时；准备任务或取消回调仍占用设备，请检查当前步骤与轴状态。");
                await cancellationTask.ConfigureAwait(false);
                try { await operation.ConfigureAwait(false); }
                catch (OperationCanceledException) { /* 操作员停止已由准备快照记录，轴停稳确认在上方完成。 */ }
                catch (Exception) when (recoveringStop) { /* 原准备失败仍保留为报警，此处仅重新确认停止结果。 */ }
                EnsureConnectionSessionCurrent(preparationSession, "确认准备停止");
                if (recoveringStop) lock (_preparationSync) _preparationStopUnconfirmed = false;
            }
            catch (Exception error)
            {
                lock (_preparationSync) { _preparationStopUnconfirmed = true; _preparing = true; }
                SetStatus(MachineRunState.Alarmed, "设备准备停止未确认", error);
                throw error;
            }
            finally
            {
                Exception finishError = null;
                CancellationTokenSource completedCancellation = null;
                CancellationTokenRegistration completedRegistration = default(CancellationTokenRegistration);
                await _commandLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    bool lastStop;
                    lock (_preparationSync)
                    {
                        _preparationStopRequests--;
                        lastStop = _preparationStopRequests == 0 && !_preparationStopUnconfirmed && operation.IsCompleted;
                    }
                    if (lastStop && !operation.IsFaulted && !_alarmService.HasLatchedStopAlarm && State != MachineRunState.Alarmed)
                    {
                        try
                        {
                            EnsureConnectionSessionCurrent(preparationSession, "保存准备停止记录");
                            CompletePreparationRecord();
                        }
                        catch (Exception error)
                        {
                            finishError = error;
                            lock (_preparationSync) _preparationStopUnconfirmed = true;
                            lastStop = false;
                        }
                    }
                    lock (_preparationSync) if (lastStop)
                    {
                        _preparing = false;
                        completedCancellation = _preparationCancellation;
                        _preparationCancellation = null;
                        completedRegistration = _preparationCallerCancellation;
                        _preparationCallerCancellation = default(CancellationTokenRegistration);
                        _preparationStopRequested = false;
                    }
                    if (finishError != null) SetStatus(MachineRunState.Alarmed, "设备准备收尾未确认", finishError);
                    else if (lastStop) TryConfirmPreparationRecordReuse(preparationSession);
                }
                finally { _commandLock.Release(); }
                if (completedCancellation != null) { completedRegistration.Dispose(); completedCancellation.Dispose(); }
                RaisePreparationChanged();
                RaiseStatusChanged();
                if (finishError != null) throw new InvalidOperationException("准备停止状态或安全结束记录未确认，请联系维护人员。", finishError);
            }
        }

        /// <summary>报警事件中异步受控停止准备，并将停止异常留在整机诊断中。</summary>
        private async Task StopPreparationAfterAlarmAsync(CancellationTokenSource preparation)
        {
            try { await StopPreparationAsync(CancellationToken.None, preparation).ConfigureAwait(false); }
            catch (Exception error) { SetStatus(MachineRunState.Alarmed, "报警后的准备停止未确认", error); }
        }

        /// <summary>首次登记取消时返回对应准备令牌；重复报警不另起停止任务，显式停止仍可重新核查停稳。</summary>
        private CancellationTokenSource RequestPreparationStop(CancellationTokenSource expected = null)
        {
            lock (_preparationSync)
            {
                CancellationTokenSource current = _preparationCancellation;
                // 受控清料有独立的停止意图与取消任务，不能与普通准备重复调用取消。
                if (!_clearing && current != null && (expected == null || ReferenceEquals(expected, current)) && !_preparationStopRequested)
                {
                    _preparationStopRequested = true;
                    _preparationCancellationTask = Task.Run(() => current.Cancel());
                    return current;
                }
                return null;
            }
        }

        /// <summary>准备步骤之间检查停止意图，避免异步取消尚未开始时继续执行新工步。</summary>
        private void ThrowIfPreparationStopRequested(CancellationToken token)
        {
            lock (_preparationSync) if (_preparationStopRequested) throw new OperationCanceledException(token);
            token.ThrowIfCancellationRequested();
        }

        /// <summary>按依赖顺序逐工位核对前序姿态及自身前提后执行；任何失败或取消都不得给出完成资格。</summary>
        private async Task RunPreparationAsync(IStationPreparation[] selected, CancellationTokenSource cancellation, Guid? session)
        {
            CancellationToken token = cancellation.Token;
            IStationPreparation active = null;
            Exception failure = null;
            bool stopped = false;
            bool stopUnconfirmed = false;
            CancellationTokenRegistration completedRegistration = default(CancellationTokenRegistration);
            try
            {
                foreach (IStationPreparation item in selected)
                {
                    active = item;
                    ThrowIfPreparationStopRequested(token);
                    EnsureConnectionSessionCurrent(session, "准备工位");
                    bool alreadyReady;
                    lock (_preparationSync) alreadyReady = _preparationStates[item.StationId].IsPrepared;
                    if (alreadyReady)
                    {
                        await item.ValidateReadyAsync(token).ConfigureAwait(false);
                        continue;
                    }
                    foreach (string dependency in item.Dependencies)
                    {
                        IStationPreparation required = _preparations.Single(p => string.Equals(p.StationId, dependency, StringComparison.OrdinalIgnoreCase));
                        bool dependencyReady;
                        lock (_preparationSync) dependencyReady = _preparationStates[required.StationId].IsPrepared;
                        if (!dependencyReady) throw new InvalidOperationException("请先完成“" + required.StationName + "”回零，再准备“" + item.StationName + "”。");
                        try { await required.ValidateReadyAsync(token).ConfigureAwait(false); }
                        catch
                        {
                            InvalidatePreparationAndDependents(required.StationId, "前序工位当前姿态不满足准备条件。");
                            throw;
                        }
                    }
                    // 前序工位完成且姿态复核通过后，才检查本工位的动作前提。
                    await item.ValidateStartAsync(token).ConfigureAwait(false);
                    ThrowIfPreparationStopRequested(token);
                    SetPreparationSnapshot(item, StationPreparationState.Preparing, "正在准备", string.Empty);
                    bool acceptingProgress = true;
                    var progress = new PreparationProgressSink(value =>
                    {
                        lock (_preparationSync)
                        {
                            if (value == null || token.IsCancellationRequested || !acceptingProgress) return;
                            _preparationStates[item.StationId] = new StationPreparationSnapshot(item.StationId,
                                item.StationName, StationPreparationState.Preparing, value.Action, value.Detail);
                        }
                        RaisePreparationChanged();
                    });
                    EnsureConnectionSessionCurrent(session, "启动工位准备动作");
                    try
                    {
                        // 设备适配器在返回任务前清除旧步骤；发布连接归属后才允许界面读取新记录。
                        lock (_preparationSync)
                        {
                            _preparationStepSessions.Remove(item.StationId);
                            ++_preparationStepEvidenceGeneration;
                        }
                        Task execution = item.ExecuteAsync(progress, token);
                        lock (_preparationSync) _preparationStepSessions[item.StationId] = session;
                        await execution.ConfigureAwait(false);
                    }
                    finally { lock (_preparationSync) acceptingProgress = false; }
                    ThrowIfPreparationStopRequested(token);
                    await item.ValidateReadyAsync(token).ConfigureAwait(false);
                    await EnsurePreparationAxesStoppedAsync(token, true).ConfigureAwait(false);
                    ThrowIfPreparationStopRequested(token);
                    EnsureConnectionSessionCurrent(session, "确认工位准备完成");
                    SetPreparationSnapshot(item, StationPreparationState.Ready, "准备完成", "等待启动生产。");
                }
                ThrowIfPreparationStopRequested(token);
                EnsureConnectionSessionCurrent(session, "确认设备准备完成");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested || _preparationStopRequested) { stopped = true; }
            catch (Exception error) { failure = error; }
            finally
            {
                if (stopped || failure != null)
                {
                    try { await StopPreparationAxesAsync().ConfigureAwait(false); }
                    catch (Exception stopError)
                    {
                        stopUnconfirmed = true;
                        failure = failure == null ? stopError : new AggregateException(failure, stopError);
                    }
                    if (active != null)
                    {
                        InvalidatePreparationAndDependents(active.StationId, "准备未完成。");
                        SetPreparationSnapshot(active, failure == null ? StationPreparationState.Stopped : StationPreparationState.Failed,
                            failure == null ? "回零已停止" : "准备失败", failure == null ? "检查现场后重新执行工位回零。" : failure.Message);
                    }
                    foreach (IStationPreparation item in selected)
                    {
                        bool waiting;
                        lock (_preparationSync) waiting = _preparationStates[item.StationId].State == StationPreparationState.Waiting;
                        if (waiting) SetPreparationSnapshot(item, StationPreparationState.NotPrepared, "尚未准备", "前序准备未完成。");
                    }
                }
                try { await StopEmergencyStopMonitorAsync().ConfigureAwait(false); }
                catch (Exception monitorError)
                {
                    failure = failure == null ? monitorError : new AggregateException(failure, monitorError);
                    if (active != null)
                    {
                        InvalidatePreparationAndDependents(active.StationId, "准备监控结束异常，请检查原因。");
                        SetPreparationSnapshot(active, StationPreparationState.Failed, "准备失败", monitorError.Message);
                    }
                }
                await _commandLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    bool stoppedAtCompletion = false;
                    lock (_preparationSync)
                    {
                        // 与停止请求在同一把锁中提交最终结果，避免最后一步刚完成就取消时误标成功。
                        if ((token.IsCancellationRequested || _preparationStopRequested) && !stopped && failure == null)
                        {
                            stopped = true;
                            stoppedAtCompletion = true;
                        }
                        _preparationStopUnconfirmed |= stopUnconfirmed;
                        if (!_preparationStopRequested)
                        {
                            _preparationCancellation = null;
                            completedRegistration = _preparationCallerCancellation;
                            _preparationCallerCancellation = default(CancellationTokenRegistration);
                        }
                    }
                    if (stoppedAtCompletion && active != null)
                    {
                        InvalidatePreparationAndDependents(active.StationId, "准备完成确认前收到停止请求。");
                        SetPreparationSnapshot(active, StationPreparationState.Stopped, "回零已停止", "检查现场后重新执行工位回零。");
                    }
                    bool canCompleteRecord;
                    lock (_preparationSync) canCompleteRecord = failure == null && !_preparationStopUnconfirmed && _preparationStopRequests == 0 && !_preparationStopRequested;
                    if (canCompleteRecord && !_alarmService.HasLatchedStopAlarm && State != MachineRunState.Alarmed)
                    {
                        try
                        {
                            EnsureConnectionSessionCurrent(session, "完成准备记录");
                            CompletePreparationRecord();
                        }
                        catch (Exception recordError)
                        {
                            failure = new InvalidOperationException("准备安全结束记录保存失败，请联系维护人员。", recordError);
                            if (active != null)
                            {
                                InvalidatePreparationAndDependents(active.StationId, "准备记录未能保存。");
                                SetPreparationSnapshot(active, StationPreparationState.Failed, "准备失败", failure.Message);
                            }
                        }
                    }
                    lock (_preparationSync) _preparing = _preparationStopUnconfirmed || _preparationStopRequests != 0 || _preparationStopRequested;
                    Exception previousFailure = failure;
                    if (failure == null)
                    {
                        try { EnsureConnectionSessionCurrent(session, "确认设备准备状态"); }
                        catch (Exception connectionError) { failure = connectionError; }
                    }
                    failure = SetPreparationCompletionStatus(stopped, failure);
                    if (previousFailure == null && failure != null && active != null)
                    {
                        InvalidatePreparationAndDependents(active.StationId, "准备完成确认期间出现报警。\n请检查现场后重新准备。");
                        SetPreparationSnapshot(active, StationPreparationState.Failed, "准备失败", failure.Message);
                    }
                    if (failure == null) TryConfirmPreparationRecordReuse(session);
                }
                finally
                {
                    _commandLock.Release();
                    bool disposeCancellation;
                    lock (_preparationSync) disposeCancellation = !ReferenceEquals(_preparationCancellation, cancellation);
                    if (disposeCancellation) { completedRegistration.Dispose(); cancellation.Dispose(); }
                }
                if (failure != null)
                {
                    string source = active == null ? "设备准备" : active.StationName;
                    _alarmService.ReportCondition(PreparationFailedAlarm, source, true, failure.Message);
                    // 这是一次执行失败记录，不伪造传感器条件；重试仍会重新检查真实前提。
                    _alarmService.ReportCondition(PreparationFailedAlarm, source, false, "检查设备准备页，处理原因后复位并重试。");
                }
                RaisePreparationChanged();
            }
            if (failure != null) throw new InvalidOperationException("工位准备未完成：" + failure.Message, failure);
            if (stopped) throw new OperationCanceledException(token);
        }

        /// <summary>记录保存且准备完全退出后，经报警门禁确认本进程可沿用仍保留的标记。</summary>
        private void TryConfirmPreparationRecordReuse(Guid? session)
        {
            if (!IsConnectionSessionCurrent(session)) { InvalidatePreparationRecordReuse(); return; }
            lock (_readSessionLock)
            {
                if (_connectionSessionId != session) return;
                lock (_statusLock)
                {
                    if (_state == MachineRunState.Alarmed || _preparationRecordPending || _beforePreparation == null) return;
                    var gate = _alarmService as IMachineAlarmStartGate;
                    if (gate == null) return;
                    try
                    {
                        gate.ExecuteWhenNoStopAlarm(() =>
                        {
                            lock (_preparationSync)
                                _preparationRecordReusable = !_preparing && !_preparationStopUnconfirmed && _preparationStopRequests == 0;
                        });
                    }
                    catch (InvalidOperationException) { lock (_preparationSync) _preparationRecordReusable = false; }
                }
            }
        }

        /// <summary>准备结束时与报警锁存原子协调，不能用就绪状态覆盖并发停机报警。</summary>
        private Exception SetPreparationCompletionStatus(bool stopped, Exception failure)
        {
            lock (_statusLock)
            {
                if (failure != null || _state == MachineRunState.Alarmed)
                {
                    ApplyStateTransition(MachineRunState.Alarmed, "设备准备失败", failure ?? _lastError);
                    if (failure == null && !stopped)
                        failure = _lastError ?? new InvalidOperationException("准备结束期间出现停机报警。");
                }
                else
                {
                    try
                    {
                        var gate = _alarmService as IMachineAlarmStartGate;
                        if (gate == null) throw new InvalidOperationException("报警服务不支持原子检查准备结束状态。");
                        // 延续状态锁到报警锁的既有顺序；门禁中只提交内存状态。
                        gate.ExecuteWhenNoStopAlarm(() =>
                        {
                            ApplyStateTransition(stopped ? MachineRunState.ResetRequired : MachineRunState.Ready,
                                stopped ? "设备准备已停止，等待复位" : "设备准备完成，等待启动");
                        });
                    }
                    catch (Exception error)
                    {
                        failure = new InvalidOperationException("准备结束时存在未确认的停机报警。", error);
                        ApplyStateTransition(MachineRunState.Alarmed, "设备准备收尾失败", failure);
                    }
                }
            }
            RaiseStatusChanged();
            return failure;
        }

        /// <summary>生产启动前检查全部资格；首次启动还实时核对姿态，正常暂停续跑不要求回到初始位置。</summary>
        private async Task EnsurePreparationsReadyForStartAsync(CancellationToken token)
        {
            IStationPreparation[] preparations;
            bool productionStarted;
            lock (_preparationSync)
            {
                string missing = string.Join("、", _preparationStates.Values.Where(s => !s.IsPrepared).Select(s => s.StationName));
                if (_preparing || missing.Length != 0)
                    throw new InvalidOperationException("设备尚未准备完成，请先在设备准备页完成工位回零：" + missing);
                preparations = _preparations;
                productionStarted = _preparationProductionStarted;
            }
            if (productionStarted) return;
            foreach (IStationPreparation item in preparations)
            {
                try { await item.ValidateReadyAsync(token).ConfigureAwait(false); }
                catch
                {
                    InvalidatePreparationAndDependents(item.StationId, "启动前现场检查未通过，请重新核对准备条件。");
                    throw;
                }
            }
        }

        /// <summary>给只读页面提供准备资格提示；实时验收只在持有整机命令锁的启动中执行。</summary>
        private string GetPreparationStartBlockReason()
        {
            lock (_preparationSync)
            {
                if (_preparing) return "设备准备仍在执行，请等待完成。";
                string missing = string.Join("、", _preparationStates.Values.Where(s => !s.IsPrepared).Select(s => s.StationName));
                return missing.Length == 0 ? null : "请先在设备准备页完成工位回零：" + missing;
            }
        }

        /// <summary>生产实际取得运行资格后记录会话阶段，避免暂停恢复要求回到开机位置。</summary>
        private void MarkPreparationProductionStarted()
        { lock (_preparationSync) _preparationProductionStarted = true; }

        /// <summary>
        /// 本连接会话是否已经发生过生产启动。
        /// 用于 Host 判断是否处于“可续跑（继续）”语义：暂停/复位后再次启动会保留工步，不要求回到开机位置。
        /// </summary>
        public bool HasProductionStarted
        {
            get { lock (_preparationSync) return _preparationProductionStarted; }
        }

        /// <summary>手动动作或新连接使准备资格失效；不得清空设备载具、产品或生产工步。</summary>
        private void InvalidatePreparations(string reason)
        {
            InvalidatePreparationSnapshots(reason);
            RaisePreparationChanged();
        }

        /// <summary>仅撤销准备资格。断开控制卡时先更新内存，等驱动尝试结束再通知界面。</summary>
        private void InvalidatePreparationSnapshots(string reason)
        {
            lock (_preparationSync)
            {
                foreach (IStationPreparation item in _preparations)
                    _preparationStates[item.StationId] = new StationPreparationSnapshot(item.StationId,
                        item.StationName, StationPreparationState.NotPrepared, "需要重新准备", reason);
                // 保留生产历史，避免手动改变机构后重新回零却续跑旧生产工步。
            }
        }

        /// <summary>指定工位失效时一并撤销依赖它的工位资格，不让旧完成状态跨越变化的前提。</summary>
        private void InvalidatePreparationAndDependents(string stationId, string reason)
        {
            var invalid = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { stationId };
            lock (_preparationSync)
            {
                foreach (IStationPreparation item in _preparations)
                {
                    if (!invalid.Contains(item.StationId) && !item.Dependencies.Any(invalid.Contains)) continue;
                    invalid.Add(item.StationId);
                    _preparationStates[item.StationId] = new StationPreparationSnapshot(item.StationId,
                        item.StationName, StationPreparationState.NotPrepared, "需要重新准备", reason);
                }
            }
            RaisePreparationChanged();
        }

        /// <summary>更新单个工位不可变状态，再通知显示层。</summary>
        private void SetPreparationSnapshot(IStationPreparation item, StationPreparationState state, string action, string detail)
        {
            lock (_preparationSync)
                _preparationStates[item.StationId] = new StationPreparationSnapshot(item.StationId, item.StationName, state, action, detail);
            RaisePreparationChanged();
        }

        /// <summary>阻止准备期间切换入口、复位、断卡或插入手动动作。</summary>
        private void EnsureNoPreparationInProgress(string operation)
        { if (IsPreparing) throw new InvalidOperationException("设备准备仍在执行或停止中，不能" + operation + "。"); }

        /// <summary>准备开始或完成时确认所有轴停稳；状态读取失败不按停止处理。</summary>
        private async Task EnsurePreparationAxesStoppedAsync(CancellationToken token, bool checkAlarm)
        {
            foreach (IAxis axis in _motionCards.Axes)
            {
                AxisStatus status = await axis.ReadStatusAsync(token).ConfigureAwait(false);
                if (!AxisStopFeedback.IsConfirmedStopped(status)) throw new InvalidOperationException("逻辑轴“" + axis.Name + "”仍在运动或速度状态未知，设备准备不能继续。");
                if (checkAlarm && status.AlarmActive)
                    throw new InvalidOperationException("逻辑轴“" + axis.Name + "”存在报警：" + status.AlarmMessage);
            }
        }

        /// <summary>取消或故障时逐轴请求受控停止，并再次读取停稳结果；停止失败保留明确错误。</summary>
        private async Task StopPreparationAxesAsync()
        {
            Task stopTask;
            lock (_preparationSync)
            {
                if (_preparationStopTask.IsCompleted)
                    _preparationStopTask = Task.Run(() => StopPreparationAxesCoreAsync());
                stopTask = _preparationStopTask;
            }
            if (!ReferenceEquals(await Task.WhenAny(stopTask, Task.Delay(_pauseTimeout)).ConfigureAwait(false), stopTask))
                throw new TimeoutException("设备准备停轴命令尚未结束，请继续保持停止并检查控制器。");
            await stopTask.ConfigureAwait(false);
        }

        /// <summary>向每根轴发起停止并汇总结果，单轴失败不阻止其余轴收到停止请求。</summary>
        private async Task StopPreparationAxesCoreAsync()
        {
            var errors = new List<Exception>();
            Exception[] results = await Task.WhenAll(_motionCards.Axes.Select(StopPreparationAxisAsync)).ConfigureAwait(false);
            errors.AddRange(results.Where(error => error != null));
            try { await EnsurePreparationAxesStoppedAsync(CancellationToken.None, false).ConfigureAwait(false); }
            catch (Exception error) { errors.Add(error); }
            if (errors.Count != 0) throw new AggregateException("设备准备未能确认所有轴停稳。", errors);
        }

        /// <summary>停止一根轴并返回可定位错误，便于其他轴继续完成停止。</summary>
        private static async Task<Exception> StopPreparationAxisAsync(IAxis axis)
        {
            try { await axis.StopAsync(AxisStopMode.Controlled, CancellationToken.None).ConfigureAwait(false); return null; }
            catch (Exception error) { return new InvalidOperationException("准备停止时逻辑轴“" + axis.Name + "”停止失败。", error); }
        }

        /// <summary>检查工位标识与依赖并排序，拒绝缺失、重复和循环依赖。</summary>
        private static IStationPreparation[] SortPreparations(IEnumerable<IStationPreparation> preparations)
        {
            var source = preparations.ToArray();
            var byId = new Dictionary<string, IStationPreparation>(StringComparer.OrdinalIgnoreCase);
            foreach (IStationPreparation item in source)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.StationId) || string.IsNullOrWhiteSpace(item.StationName)
                    || item.Dependencies == null) throw new ArgumentException("工位准备标识、名称或依赖配置无效。");
                if (byId.ContainsKey(item.StationId)) throw new ArgumentException("工位准备标识重复：" + item.StationId);
                byId.Add(item.StationId, item);
            }
            var ordered = new List<IStationPreparation>();
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (IStationPreparation item in source) VisitPreparation(item, byId, visited, visiting, ordered);
            return ordered.ToArray();
        }

        /// <summary>选中工位时同时加入其传递依赖，再沿已校验的拓扑顺序执行。</summary>
        private IStationPreparation[] SelectPreparations(string stationId)
        {
            if (string.IsNullOrWhiteSpace(stationId)) return _preparations;
            if (!_preparations.Any(item => string.Equals(item.StationId, stationId, StringComparison.OrdinalIgnoreCase)))
                return new IStationPreparation[0];
            var selected = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { stationId };
            for (int index = _preparations.Length - 1; index >= 0; index--)
            {
                IStationPreparation item = _preparations[index];
                if (selected.Contains(item.StationId))
                    foreach (string dependency in item.Dependencies) selected.Add(dependency);
            }
            return _preparations.Where(item => selected.Contains(item.StationId)).ToArray();
        }

        /// <summary>按依赖递归加入工位，同时检查循环和不存在的前序工位。</summary>
        private static void VisitPreparation(IStationPreparation item, IDictionary<string, IStationPreparation> byId,
            ISet<string> visited, ISet<string> visiting, IList<IStationPreparation> ordered)
        {
            if (visited.Contains(item.StationId)) return;
            if (!visiting.Add(item.StationId)) throw new ArgumentException("工位准备存在循环依赖：" + item.StationName);
            foreach (string id in item.Dependencies)
            {
                IStationPreparation required;
                if (string.IsNullOrWhiteSpace(id) || !byId.TryGetValue(id, out required))
                    throw new ArgumentException("工位“" + item.StationName + "”依赖的准备项不存在：" + id);
                VisitPreparation(required, byId, visited, visiting, ordered);
            }
            visiting.Remove(item.StationId); visited.Add(item.StationId); ordered.Add(item);
        }

        /// <summary>通知外部准备快照变化；调用方不持有准备状态锁。</summary>
        private void RaisePreparationChanged()
        { var handler = PreparationChanged; if (handler != null) handler(this, EventArgs.Empty); }

        /// <summary>同步接收后台步骤进度，避免异步投递的旧进度覆盖完成状态。</summary>
        private sealed class PreparationProgressSink : IProgress<StationPreparationProgress>
        {
            /// <summary>将进度提交给当前 Runtime 的回调。</summary>
            private readonly Action<StationPreparationProgress> _report;
            /// <summary>创建仅服务当前准备操作的进度接收器。</summary>
            internal PreparationProgressSink(Action<StationPreparationProgress> report) { _report = report; }
            /// <summary>立即提交当前步骤说明。</summary>
            public void Report(StationPreparationProgress value) { _report(value); }
        }
    }
}
