using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Host.Wpf.Operation
{
    /// <summary>两种执行入口共用的设备准备页面；只提交整机命令，不编排轴和 IO 动作。</summary>
    public partial class EquipmentPreparationView : UserControl
    {
        /// <summary>当前正式设备上下文；断线后清空。</summary>
        private MachineRuntime _runtime;
        /// <summary>最近一次准备范围读取是否失败；不得将读取错误当成可装载的空范围。</summary>
        private bool _preparationScopeReadFailed;
        /// <summary>本页新增提示使用当前界面语言。</summary>
        private bool _english;
        /// <summary>Host 已读取的自动启动拦截原因，不代替回零前置条件。</summary>
        private string _startBlockReason;
        /// <summary>Host 是否仍在异步检查自动启动条件。</summary>
        private bool _startReadinessChecking;
        /// <summary>Host 已完成本连接的启动检查；没有阻断理由不能单独证明检查已完成。</summary>
        private bool _startReadinessKnown;
        /// <summary>按当前入口读取任务配置；不启动生产。</summary>
        private readonly Func<Task> _ensureConfiguration;
        /// <summary>只核对已发布任务会话，不装载任务或建立控制权。</summary>
        private readonly Func<MachineRuntime, Guid?, bool> _hasPublishedTaskSession;
        private readonly Func<string, string, string, Task<bool>> _confirmPreparation;
        private MachineRuntime _previewRuntime;
        private Guid? _previewSession;
        private MachineControlOwner _previewOwner;
        private long _previewVersion = -1;
        private string _previewStationId;
        private IReadOnlyList<string> _previewActions;
        /// <summary>进入已有监控或生产页面的导航回调。</summary>
        private readonly Action<string> _navigate;
        /// <summary>稳定的工位行，刷新时保持操作员选择。</summary>
        private readonly ObservableCollection<PreparationRow> _rows = new ObservableCollection<PreparationRow>();
        /// <summary>筛选清单时保留操作员查看的准备项；实际命令仍按当前配置复核。</summary>
        private PreparationRow _selectedPreparationRow;
        /// <summary>只缓存当前连接、准备配置及所选项的动作定义，不缓存设备反馈。</summary>
        private MachineRuntime _actionsRuntime;
        private Guid? _actionsSession;
        private MachineControlOwner _actionsOwner;
        private long _actionsVersion = -1;
        private string _actionsStationId;
        private IReadOnlyList<string> _actions;
        private IReadOnlyList<PreparationActionDisplayRow> _actionRows;
        /// <summary>仅筛选当前已显示的记录，准备命令和依赖范围仍以 Runtime 的完整配置为准。</summary>
        private readonly ICollectionView _visibleRows;
        /// <summary>已应用的查找文字；不参与准备条件或工位身份判断。</summary>
        private string _preparationSearch = string.Empty;
        /// <summary>当前行所属的连接、入口及准备配置；变化时必须重新选择。</summary>
        private MachineRuntime _rowRuntime;
        private Guid? _rowSession;
        private MachineControlOwner _rowOwner;
        private long _rowVersion = -1;
        private long _rowObservationVersion = -1;
        private bool _rowScopeTrusted;
        /// <summary>清理失效选择会触发选择事件，避免刷新重入。</summary>
        private bool _refreshing;
        /// <summary>只读采集准备进度的界面定时器。</summary>
        private readonly DispatcherTimer _timer;
        /// <summary>当前页面是否正在装载或发起准备，阻止重复点击。</summary>
        private bool _commandInProgress;
        /// <summary>本页停止请求尚未从 Runtime 得到完成或失败结果。</summary>
        private bool _stopPreparationPending;
        /// <summary>换设备后旧停止请求不能更新新设备的页面状态。</summary>
        private int _stopPreparationGeneration;
        /// <summary>保留当前来源的页面命令错误；换设备、连接或准备定义后撤下。</summary>
        private string _error;
        /// <summary>完整异常供维护人员展开查看，不占据操作员的主要状态区域。</summary>
        private string _diagnostic;
        /// <summary>错误归属独立于准备行是否可信，普通反馈刷新不会撤下当前错误。</summary>
        private MachineRuntime _errorRuntime;
        private Guid? _errorSession;
        private MachineControlOwner _errorOwner;
        private long _errorPreparationVersion = -1;
        /// <summary>实际设备配置目录，恢复被拦截时仅供维护人员定位原始证据。</summary>
        private string _recoveryEvidenceDirectory;
        /// <summary>准备未完成或反馈未确认时的摘要标记配色。</summary>
        private static readonly (string Symbol, Brush Accent, Brush Fill, Brush Text) WarningAppearance =
            ("!", new SolidColorBrush(Color.FromRgb(213, 162, 60)),
                new SolidColorBrush(Color.FromRgb(255, 240, 199)), new SolidColorBrush(Color.FromRgb(150, 104, 35)));
        /// <summary>已通过现有准备验收时的摘要标记配色。</summary>
        private static readonly (string Symbol, Brush Accent, Brush Fill, Brush Text) CompleteAppearance =
            ("✓", new SolidColorBrush(Color.FromRgb(56, 152, 115)),
                new SolidColorBrush(Color.FromRgb(229, 243, 235)), new SolidColorBrush(Color.FromRgb(53, 130, 94)));
        /// <summary>准备或清料正在进行时的摘要标记配色。</summary>
        private static readonly (string Symbol, Brush Accent, Brush Fill, Brush Text) ProgressAppearance =
            ("i", new SolidColorBrush(Color.FromRgb(106, 142, 175)),
                new SolidColorBrush(Color.FromRgb(230, 240, 251)), new SolidColorBrush(Color.FromRgb(40, 103, 166)));
        /// <summary>实际读取异常、准备失败或清料结果待确认时的标记配色。</summary>
        private static readonly (string Symbol, Brush Accent, Brush Fill, Brush Text) FailureAppearance =
            ("!", new SolidColorBrush(Color.FromRgb(213, 91, 91)),
                new SolidColorBrush(Color.FromRgb(251, 232, 230)), new SolidColorBrush(Color.FromRgb(170, 62, 62)));

        /// <summary>创建页面，命令与导航由 Host 显式接入。</summary>
        public EquipmentPreparationView(Func<Task> ensureConfiguration, Action<string> navigate)
            : this(ensureConfiguration, navigate, null) { }

        /// <summary>由 Host 提供只读的任务会话身份，区分当前任务定义与设备原准备配置。</summary>
        public EquipmentPreparationView(Func<Task> ensureConfiguration, Action<string> navigate,
            Func<MachineRuntime, Guid?, bool> hasPublishedTaskSession)
            : this(ensureConfiguration, navigate, hasPublishedTaskSession, null) { }

        /// <summary>确认由 Host 提供非模态入口，停止仍保持可操作。</summary>
        public EquipmentPreparationView(Func<Task> ensureConfiguration, Action<string> navigate,
            Func<MachineRuntime, Guid?, bool> hasPublishedTaskSession, Func<string, string, string, Task<bool>> confirmPreparation)
        {
            InitializeComponent();
            _ensureConfiguration = ensureConfiguration;
            _hasPublishedTaskSession = hasPublishedTaskSession;
            _confirmPreparation = confirmPreparation;
            _navigate = navigate;
            _visibleRows = CollectionViewSource.GetDefaultView(_rows);
            _visibleRows.Filter = MatchesPreparationSearch;
            StationsGrid.ItemsSource = _visibleRows;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _timer.Tick += RefreshTimer_Tick;
            Loaded += View_Loaded;
            Unloaded += View_Unloaded;
            Refresh();
        }

        /// <summary>换连接时清除旧准备显示；不会从磁盘恢复已回零标志。</summary>
        public void SetRuntime(MachineRuntime runtime)
        {
            _previewRuntime = null;
            _previewActions = null;
            InitializationPreviewPanel.Visibility = Visibility.Collapsed;
            _runtime = runtime;
            ClearanceProfileBox.ItemsSource = null;
            _clearanceProfilesRuntime = null;
            _displayedClearanceProfiles = null;
            _startBlockReason = null;
            _startReadinessChecking = false;
            _startReadinessKnown = false;
            ClearPageCommandError();
            _stopPreparationGeneration++;
            _stopPreparationPending = false;
            _rows.Clear();
            _selectedPreparationRow = null;
            Refresh();
            // 只读展示不能为进入页面装载或切换任务会话。
        }

        /// <summary>接收本次设备的真实配置路径，仅用于只读诊断，不修改恢复记录。</summary>
        public void SetRecoveryEvidenceDirectory(string directory)
        {
            _recoveryEvidenceDirectory = directory;
            Refresh();
        }

        /// <summary>切换本页文字资源；设备名称及实际诊断仍来自设备定义。</summary>
        public void SetLanguage(string language)
        {
            _english = language == "en-US";
            OperationUi.SetLanguage(this, language);
            Refresh();
        }

        /// <summary>复用顶部与总览的启动检查结果，不额外读取设备。</summary>
        public void SetAutomaticStartReadiness(string blockReason, bool checking, bool known)
        {
            _startBlockReason = blockReason;
            _startReadinessChecking = checking;
            _startReadinessKnown = known;
            Refresh();
        }

        /// <summary>页面进入可见区域后只显示已有快照，不装载或切换任务会话。</summary>
        private void View_Loaded(object sender, RoutedEventArgs e) { _timer.Start(); Refresh(); }
        /// <summary>隐藏页面时停止界面轮询；设备准备仍由 Runtime 管理。</summary>
        private void View_Unloaded(object sender, RoutedEventArgs e) { _timer.Stop(); }
        /// <summary>刷新当前工位状态；不读取另一份映射或推测设备就绪。</summary>
        private void RefreshTimer_Tick(object sender, EventArgs e) { Refresh(); }

        /// <summary>宽屏显示清单、步骤和详情；窄屏按相同顺序纵向排列。</summary>
        private void PreparationWorkspace_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool narrow = e.NewSize.Width < 1050;
            if ((Grid.GetColumn(PreparationDetailsCard) == 0) == narrow) return;
            PreparationListColumn.Width = new GridLength(narrow ? 1 : 0.85, GridUnitType.Star);
            PreparationGapColumn.Width = new GridLength(narrow ? 0 : 12);
            PreparationStepsColumn.Width = narrow ? new GridLength(0) : new GridLength(1.05, GridUnitType.Star);
            PreparationSecondGapColumn.Width = new GridLength(narrow ? 0 : 12);
            PreparationDetailColumn.Width = narrow ? new GridLength(0) : new GridLength(1.05, GridUnitType.Star);
            PreparationGapRow.Height = new GridLength(narrow ? 12 : 0);
            PreparationStepsRow.Height = narrow ? GridLength.Auto : new GridLength(0);
            PreparationSecondGapRow.Height = new GridLength(narrow ? 12 : 0);
            PreparationDetailRow.Height = narrow ? GridLength.Auto : new GridLength(0);
            Grid.SetColumn(PreparationStepsCard, narrow ? 0 : 2);
            Grid.SetRow(PreparationStepsCard, narrow ? 2 : 0);
            Grid.SetColumn(PreparationDetailsCard, narrow ? 0 : 4);
            Grid.SetRow(PreparationDetailsCard, narrow ? 4 : 0);
        }

        /// <summary>将 Runtime 快照转换为简单的工位、状态和动作显示。</summary>
        private void Refresh()
        {
            if (_previewRuntime != null && (!ReferenceEquals(_previewRuntime, _runtime)
                || !_previewRuntime.IsConnectionSessionCurrent(_previewSession) || _previewRuntime.ControlOwner != _previewOwner
                || _previewRuntime.PreparationConfigurationVersion != _previewVersion))
            { _previewRuntime = null; _previewActions = null; InitializationPreviewPanel.Visibility = Visibility.Collapsed; }
            if (_refreshing) return;
            _refreshing = true;
            try { RefreshCore(); }
            finally { _refreshing = false; }
        }

        /// <summary>只展示同一连接和已确认入口中的准备快照。</summary>
        private void RefreshCore()
        {
            if (SummaryText == null) return;
            // 准备流程可包含让位、输入核对和回零；按钮名称不把设备配置限定为轴回零。
            PrepareAllButton.Content = PageText("准备全部", "Prepare all");
            InitializationPreviewTitle.Text = PageText("本次初始化的准备动作", "Configured initialization actions");
            PrepareSelectedButton.Content = PageText("准备所选", "Prepare selected");
            ReturnToPreparationButton.Content = PageText("返回设备准备", "Back to preparation");
            RefreshStartConditionsButton.Content = PageText("重新读取条件", "Refresh conditions");
            RefreshStartConditionsButton.ToolTip = PageText("仅观察已有内存，不读取设备。", "Observe existing memory only; no device reads.");
            StartConditionsTitle.Text = PageText("启动条件摘要 / 只读", "Start conditions / read only");
            ConditionNameColumn.Header = PageText("条件", "Condition");
            ConditionObservationColumn.Header = PageText("观察结果", "Observation");
            ConditionSampleTimeColumn.Header = PageText("设备采样时间", "Device sample time");
            ConditionSourceColumn.Header = PageText("来源", "Source");
            RefreshStartConditionsSnapshot();
            StationColumn.Header = T("准备项目");
            StateColumn.Header = T("准备结果");
            ActionColumn.Header = T("当前动作");
            var observedRuntime = _runtime;
            var session = observedRuntime?.ConnectionSessionId;
            bool connected = observedRuntime != null && observedRuntime.IsConnectionSessionCurrent(session);
            var owner = connected ? observedRuntime.ControlOwner : MachineControlOwner.None;
            long stationListVersion = connected ? observedRuntime.PreparationConfigurationVersion : -1;
            long observationVersion = connected ? observedRuntime.SafetyObservationVersion : -1;
            IReadOnlyList<StationPreparationSnapshot> snapshots = null;
            Exception scopeError = null;
            bool task = owner == MachineControlOwner.TaskEngine;
            if (connected)
            {
                try
                {
                    bool published = !task || _hasPublishedTaskSession?.Invoke(observedRuntime, session) == true;
                    if (published) snapshots = observedRuntime.PreparationStations;
                    if ((task && _hasPublishedTaskSession?.Invoke(observedRuntime, session) != true)
                        || !ReferenceEquals(observedRuntime, _runtime) || !observedRuntime.IsConnectionSessionCurrent(session)
                        || observedRuntime.ControlOwner != owner || observationVersion < 0
                        || observedRuntime.SafetyObservationVersion != observationVersion
                        || observedRuntime.PreparationConfigurationVersion != stationListVersion)
                        snapshots = null;
                }
                catch (Exception error) { scopeError = error; snapshots = null; }
                if (!ReferenceEquals(observedRuntime, _runtime) || !observedRuntime.IsConnectionSessionCurrent(session))
                    connected = false;
            }
            bool scopeTrusted = connected && snapshots != null;
            _preparationScopeReadFailed = scopeError != null;
            // 采样代次变化只使提交时的安全核对重新取值，不改变工位清单的身份。
            // 否则准备期间每次反馈更新都会清空操作员正在看的工位详情。
            bool scopeChanged = !_rowScopeTrusted || !scopeTrusted || !ReferenceEquals(_rowRuntime, observedRuntime)
                || _rowSession != session || _rowOwner != owner || _rowVersion != stationListVersion;
            _rowRuntime = observedRuntime;
            _rowSession = session;
            _rowOwner = owner;
            _rowVersion = stationListVersion;
            _rowObservationVersion = observationVersion;
            _rowScopeTrusted = scopeTrusted;
            if (scopeChanged)
            {
                _selectedPreparationRow = null;
                StationsGrid.SelectedItem = null;
                _rows.Clear();
            }
            bool searchFieldsChanged = false;
            if (snapshots != null)
            {
                foreach (var old in _rows.Where(row => !snapshots.Any(item => item.StationId == row.Id)).ToList()) _rows.Remove(old);
                foreach (var snapshot in snapshots)
                {
                    var row = _rows.FirstOrDefault(item => item.Id == snapshot.StationId);
                    if (row == null)
                    {
                        row = new PreparationRow(snapshot.StationId);
                        row.Update(snapshot, T(StateText(snapshot.State)));
                        _rows.Add(row);
                    }
                    else searchFieldsChanged |= row.Update(snapshot, T(StateText(snapshot.State)));
                }
            }
            else _rows.Clear();
            if (_selectedPreparationRow != null && !_rows.Contains(_selectedPreparationRow))
                _selectedPreparationRow = null;
            UpdatePreparationSearch(searchFieldsChanged);
            if (scopeTrusted && StationsGrid.SelectedItem == null && _selectedPreparationRow != null
                && _visibleRows.Contains(_selectedPreparationRow))
                StationsGrid.SelectedItem = _selectedPreparationRow;
            if (scopeTrusted && _selectedPreparationRow == null)
                StationsGrid.SelectedItem = _rows.FirstOrDefault(row => row.State == StationPreparationState.Failed
                    && _visibleRows.Contains(row)) ?? _rows.FirstOrDefault(row => _visibleRows.Contains(row));
            bool preparing = _runtime != null && _runtime.IsPreparing;
            bool clearing = _runtime != null && _runtime.IsClearing;
            UpdateClearancePanel(connected, observedRuntime);
            var activeScope = scopeTrusted && preparing && !clearing
                ? observedRuntime.ReadActivePreparationScope(session) : Array.Empty<StationPreparationSnapshot>();
            UpdateActivePreparation(activeScope, observedRuntime, session);
            bool recoveryBlocked = _runtime != null && !string.IsNullOrWhiteSpace(_runtime.RecoveryBlockReason);
            bool clearanceUnconfirmed = clearing && _runtime.State == MachineRunState.Alarmed;
            bool preparationUnconfirmed = preparing && _runtime.State == MachineRunState.Alarmed;
            bool alarmed = connected && _runtime.State == MachineRunState.Alarmed;
            string alarmReason = alarmed ? SimplifyError(_runtime.StateReason) : string.Empty;
            var failed = snapshots?.FirstOrDefault(item => item.State == StationPreparationState.Failed);
            var stopped = snapshots?.FirstOrDefault(item => item.State == StationPreparationState.Stopped);
            int completed = snapshots == null ? 0 : snapshots.Count(item => item.IsPrepared);
            bool complete = scopeTrusted && _rows.Count > 0 && completed == _rows.Count;
            SummaryText.Text = !connected ? T("设备未连接")
                : clearanceUnconfirmed ? T("清料状态待确认")
                : clearing ? T("清料中或等待停止确认")
                : _stopPreparationPending ? PageText("等待准备停止确认", "Waiting for preparation stop confirmation")
                : preparationUnconfirmed ? PageText("准备状态未确认 · 待核查", "Preparation state unconfirmed · review required")
                : preparing ? T("正在准备设备")
                : recoveryBlocked ? T("设备恢复信息未确认")
                : alarmed ? PageText("设备报警 · 启动受阻", "Machine alarm · start blocked")
                : !scopeTrusted ? T("准备范围待确认")
                : failed != null ? T("准备失败")
                : stopped != null ? PageText("准备已停止 · 待核查", "Preparation stopped · review required")
                : _rows.Count == 0 ? T("当前未配置工位回零")
                : complete && _runtime.State == MachineRunState.Stopped
                    ? PageText("准备记录已完成 · 设备停止待核查", "Preparation complete · machine stop requires review")
                : complete && _runtime.State == MachineRunState.Running
                    ? PageText("生产运行中", "Production running")
                : complete && _runtime.State == MachineRunState.Paused
                    ? PageText("已暂停 · 准备结果保留", "Paused · preparation retained")
                : complete && !string.IsNullOrWhiteSpace(_startBlockReason)
                    ? PageText("准备记录已完成 · 启动仍受阻", "Preparation complete · start blocked")
                : complete && _startReadinessChecking
                    ? PageText("准备记录已完成 · 正在核对启动条件", "Preparation complete · checking start conditions")
                : complete && _startReadinessKnown
                    ? PageText("准备已完成 · 启动条件通过", "Preparation complete · start checks passed")
                : complete ? PageText("准备记录已完成 · 启动条件待核对", "Preparation complete · start checks pending")
                : T("准备未完成");
            GuidanceText.Text = clearanceUnconfirmed
                ? T("清料未确认安全结束，请停止并联系维护人员核查现场和资源。")
                : clearing ? T("清料结束后仍需核查现场；需要中断时按停止清料。")
                : _stopPreparationPending ? PageText("停止请求已提交，等待准备任务退出及轴停稳反馈。",
                    "Stop requested. Waiting for preparation to exit and axes to confirm stopped.")
                : preparationUnconfirmed ? PageText("准备或停止反馈未确认；核查当前动作、轴状态和报警，确认前不要再次准备。",
                    "Preparation or stop feedback is unconfirmed. Review actions, axes and alarms before preparing again.")
                : preparing ? PageText("按设备定义的顺序执行；需要中断时按“停止准备”。",
                    "Follow the configured preparation order. Use Stop preparation to interrupt.")
                : recoveryBlocked ? T("请联系维护人员核对现场及恢复记录，确认前不能回零或启动。")
                : alarmed ? (string.IsNullOrWhiteSpace(alarmReason) ? string.Empty : alarmReason + " · ")
                    + PageText("查看当前报警并核对轴、机构和输出；排除原因后按设备要求恢复。",
                        "Review current alarms, axes, mechanisms and outputs; recover as the equipment requires after removing the cause.")
                : !connected ? T("连接后核对准备记录与当前动作")
                : scopeError != null ? T("展开诊断核对准备范围")
                : !scopeTrusted && task ? PageText("请在本页读取当前设备流程。", "Read the current equipment flow here.")
                : !scopeTrusted ? T("重新核对当前准备配置")
                : failed != null ? PageText("先核查失败项目和当前报警，确认反馈后按设备要求复位并重新准备。",
                    "Review the failed item and current alarms. Verify feedback, reset as required, then prepare again.")
                : stopped != null || _runtime.State == MachineRunState.Stopped
                    ? PageText("核查当前机构、轴和输出的实际状态，按设备要求复位后重新准备。",
                        "Review mechanism, axis and output feedback. Reset as required before preparing again.")
                : complete && _runtime.State == MachineRunState.Running
                    ? PageText("当前设备正在运行；准备结果仍以本次连接的工位反馈为准。", "The machine is running; preparation results use this connection's station feedback.")
                : complete && _runtime.State == MachineRunState.Paused
                    ? PageText("暂停后请核对当前工步，继续运行由顶部入口重新检查条件。", "Review the current step; the top panel rechecks conditions before continuing.")
                : complete && !string.IsNullOrWhiteSpace(_startBlockReason) ? _startBlockReason
                : complete && _startReadinessChecking
                    ? PageText("正在检查启动条件，完成后再由操作员启动。", "Start conditions are being checked; start explicitly when complete.")
                : complete && _startReadinessKnown
                    ? PageText("使用顶部“启动”，提交时仍会重新核对当前条件。", "Use Start on the top panel; current conditions are rechecked on submission.")
                : complete ? PageText("启动条件尚未确认；查看启动条件并等待当前检查。", "Start conditions are not confirmed; review them and wait for the current check.")
                : _runtime?.IsTaskEngineControlClaimed == true
                    ? T("回零前请确认相关轴已使能、工位与物料状态安全。如需使能，请先暂停并确认轴停稳，在生产流程停止并关闭任务，再到轴手动操作。")
                    : T("回零前请确认相关轴已使能、工位与物料状态安全；回零完成后再核对其他启动条件。");
            if (_errorRuntime != null && !IsCommandContextCurrent(
                _errorRuntime, _errorSession, _errorOwner, _errorPreparationVersion))
                ClearPageCommandError();
            string failureReason = failed == null ? null : string.Join(" · ",
                new[] { failed.StationName, failed.Action, failed.Detail }.Where(value => !string.IsNullOrWhiteSpace(value)));
            string errorText = recoveryBlocked ? _runtime.RecoveryBlockReason
                : failed != null ? failureReason + (string.IsNullOrWhiteSpace(_error)
                    || failureReason.IndexOf(_error, StringComparison.OrdinalIgnoreCase) >= 0 ? string.Empty : "\n" + _error)
                : _error ?? alarmReason;
            ErrorText.Text = errorText.Length > 240 ? errorText.Substring(0, 240) + "…" : errorText;
            ErrorText.ToolTip = errorText;
            ErrorText.Visibility = string.IsNullOrWhiteSpace(ErrorText.Text) ? Visibility.Collapsed : Visibility.Visible;
            var appearance = clearanceUnconfirmed || preparationUnconfirmed || alarmed || scopeError != null
                || (failed != null && !preparing) ? FailureAppearance
                : preparing || clearing || _stopPreparationPending ? ProgressAppearance
                : complete && stopped == null && _runtime.State == MachineRunState.Ready
                    && !recoveryBlocked && _startReadinessKnown && !_startReadinessChecking
                    && string.IsNullOrWhiteSpace(_startBlockReason) ? CompleteAppearance : WarningAppearance;
            PreparationAccent.Background = appearance.Accent;
            PreparationMark.Background = appearance.Fill;
            PreparationMarkText.Foreground = appearance.Text;
            PreparationMarkText.Text = appearance.Symbol;
            bool viewStationOperation = connected && task && !scopeTrusted && scopeError == null && !recoveryBlocked && !preparing;
            PreparationWorkflowButton.Visibility = viewStationOperation ? Visibility.Visible : Visibility.Collapsed;
            PreparationWorkflowButton.Content = PageText("读取设备流程", "Read equipment flow");
            PreparationWorkflowButton.IsEnabled = !_commandInProgress;
            StartConditionsButton.Visibility = viewStationOperation ? Visibility.Collapsed : Visibility.Visible;
            PreparationAlarmsButton.Visibility = connected && (failed != null || _runtime.State == MachineRunState.Alarmed)
                ? Visibility.Visible : Visibility.Collapsed;
            string recoveryDiagnostic = recoveryBlocked ? BuildRecoveryDiagnostic() : null;
            DiagnosticText.Text = recoveryDiagnostic ?? _diagnostic ?? string.Empty;
            if (scopeError != null)
                DiagnosticText.Text += (DiagnosticText.Text.Length == 0 ? string.Empty : "\n\n") + scopeError;
            DiagnosticExpander.Visibility = string.IsNullOrWhiteSpace(DiagnosticText.Text) ? Visibility.Collapsed : Visibility.Visible;
            ReadOnlyChecksText.Text = BuildReadOnlyChecks(connected);
            // 状态不允许时仍可点击，真正提交前在 PrepareAsync 复核并说明原因。
            PrepareAllButton.IsEnabled = true;
            PrepareSelectedButton.IsEnabled = true;
            StopPreparationButton.IsEnabled = !_stopPreparationPending;
            StopPreparationButton.Visibility = preparing && !clearing ? Visibility.Visible : Visibility.Collapsed;
            StopPreparationButton.Content = clearing ? T("停止清料") : PageText("停止准备", "Stop preparation");
            var selected = CurrentPreparationSelection();
            UpdatePreparationPanels(connected, scopeTrusted, completed, selected);
            UpdatePreparationActions(observedRuntime, session, owner, stationListVersion, observationVersion, scopeTrusted, selected);
            UpdatePreparationDefinition(observedRuntime, session, owner, stationListVersion, scopeTrusted, selected);
            var previewRuntime = _runtime;
            string previewText = !scopeTrusted && connected
                ? task ? PageText("所选回零范围待确认。当前配置的任务准备会话尚未确认。",
                    "Selected homing scope is unknown. No task preparation session is confirmed for the current configuration.")
                    : PageText("所选回零范围待确认，请重新核对当前准备配置。",
                        "Selected homing scope is unknown. Review the current preparation configuration.")
                : BuildDependencyPreview(selected, session, stationListVersion);
            if (ReferenceEquals(previewRuntime, _runtime) && ReferenceEquals(selected, CurrentPreparationSelection()))
            {
                DependencyPreviewText.Text = previewText;
                PreparationScopePanel.Visibility = selected != null && !string.IsNullOrWhiteSpace(previewText)
                    ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        /// <summary>仅显示已确认准备项的动作定义；没有逐步反馈时不推断完成或执行位置。</summary>
        private void UpdatePreparationActions(MachineRuntime runtime, Guid? session, MachineControlOwner owner,
            long version, long observationVersion, bool scopeTrusted, PreparationRow selected)
        {
            PreparationStepsHeading.Text = owner == MachineControlOwner.TaskEngine
                ? PageText("任务步骤", "Task steps") : PageText("准备动作", "Preparation actions");
            PreparationStepNumberHeader.Text = PageText("序号", "No.");
            PreparationStepActionHeader.Text = PageText("配置动作", "Configured action");
            if (!scopeTrusted || selected == null)
            {
                _actionsRuntime = null; _actionsStationId = null; _actions = null; _actionRows = null;
                PreparationActionsList.ItemsSource = null;
                ResetPreparationStepSelection();
                PreparationStepsHint.Text = scopeTrusted
                    ? PageText("选择准备项目查看步骤。", "Select a preparation item.")
                    : PageText("准备反馈未确认。", "Preparation feedback is unconfirmed.");
                return;
            }

            if (!ReferenceEquals(_actionsRuntime, runtime) || _actionsSession != session || _actionsOwner != owner
                || _actionsVersion != version || !string.Equals(_actionsStationId, selected.Id, StringComparison.Ordinal))
            {
                _actionsRuntime = null; _actionsStationId = null; _actions = null; _actionRows = null;
                PreparationActionsList.ItemsSource = null;
                try
                {
                    var actions = runtime.ReadPreparationItemActions(selected.Id, out long actionsVersion);
                    if (!ReferenceEquals(runtime, _runtime) || !runtime.IsConnectionSessionCurrent(session)
                        || runtime.ControlOwner != owner || actionsVersion != version
                        || runtime.PreparationConfigurationVersion != version
                        || observationVersion < 0 || runtime.SafetyObservationVersion != observationVersion
                        || !ReferenceEquals(selected, CurrentPreparationSelection()))
                        throw new InvalidOperationException(PageText("准备配置已变化，请重新选择。", "Preparation configuration changed; select again."));
                    _actionsRuntime = runtime; _actionsSession = session; _actionsOwner = owner;
                    _actionsVersion = version; _actionsStationId = selected.Id; _actions = actions;
                    _actionRows = actions?.Select((action, index) => new PreparationActionDisplayRow(index + 1, action)).ToArray();
                }
                catch (Exception error)
                {
                    ResetPreparationStepSelection();
                    PreparationStepsHint.Text = PageText("准备步骤读取失败：", "Unable to read preparation steps: ") + error.GetBaseException().Message;
                    return;
                }
            }
            UpdatePreparationStepFeedback(runtime, session, owner, version, selected);
        }

        /// <summary>按工位名称、标识和当前动作筛选显示行，不改变准备配置或已接受的执行范围。</summary>
        private bool MatchesPreparationSearch(object item)
        {
            if (!(item is PreparationRow row)) return false;
            if (_preparationSearch.Length == 0) return true;
            return row.Name?.IndexOf(_preparationSearch, StringComparison.OrdinalIgnoreCase) >= 0
                || row.Id?.IndexOf(_preparationSearch, StringComparison.OrdinalIgnoreCase) >= 0
                || row.Action?.IndexOf(_preparationSearch, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        /// <summary>仅在关键词或被检索内容变化时重算可见列表，保留仍在列表中的有效选择。</summary>
        private void UpdatePreparationSearch(bool searchFieldsChanged)
        {
            string search = PreparationSearchBox.Text.Trim();
            bool searchChanged = !string.Equals(search, _preparationSearch, StringComparison.OrdinalIgnoreCase);
            _preparationSearch = search;
            if (!searchChanged && (!searchFieldsChanged || search.Length == 0)) return;
            object selected = CurrentPreparationSelection();
            _visibleRows.Refresh();
            if (selected != null && _visibleRows.Contains(selected))
                StationsGrid.SelectedItem = selected;
        }

        /// <summary>清单、进度文字与详情均只展示本次已确认的准备记录和当前选择。</summary>
        private void UpdatePreparationPanels(bool connected, bool scopeTrusted, int completed, PreparationRow selected)
        {
            int visibleCount = StationsGrid.Items.Count;
            PreparationMatchText.Text = scopeTrusted ? string.Format(T("{0} / {1} 项"), visibleCount, _rows.Count) : string.Empty;
            PreparationProgressText.Text = !scopeTrusted ? T("准备反馈未确认")
                : _rows.Count == 0 ? string.Empty : string.Format(T("准备记录 {0} / {1}"), completed, _rows.Count);
            PreparationListEmptyText.Text = !connected ? T("准备反馈未确认")
                : !scopeTrusted ? T("准备范围待确认")
                : _rows.Count == 0 ? T("未配置准备项目") : T("没有匹配的准备项目");
            PreparationListEmptyText.Visibility = visibleCount == 0 ? Visibility.Visible : Visibility.Collapsed;
            StationsGrid.Visibility = visibleCount == 0 ? Visibility.Collapsed : Visibility.Visible;

            PreparationDetailHeadingText.Text = selected?.Name ?? T("准备详情标题");
            PreparationSelectionOutsideFilterText.Visibility = selected != null && !_visibleRows.Contains(selected)
                ? Visibility.Visible : Visibility.Collapsed;
            PreparationSelectionOutsideFilterText.Text = PageText("当前选择在筛选结果之外。",
                "The current selection is outside the filtered results.");
            PreparationDetailEmptyText.Visibility = selected == null ? Visibility.Visible : Visibility.Collapsed;
            PreparationDetailsFields.Visibility = selected == null ? Visibility.Collapsed : Visibility.Visible;
            if (selected == null) return;
            PreparationDetailBadge.Background = selected.StateBackground;
            PreparationDetailStateText.Foreground = selected.StateBrush;
            PreparationDetailStateText.Text = selected.StateText;
            PreparationDetailActionText.Text = selected.Action;
            DetailText.Text = SimplifyError(selected.Detail);
            DetailText.Visibility = string.IsNullOrWhiteSpace(DetailText.Text) ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>显示运行时已接受的范围及当前项。上方进度不会随下方选择的预览改变。</summary>
        private void UpdateActivePreparation(IReadOnlyList<StationPreparationSnapshot> scope, MachineRuntime runtime, Guid? session)
        {
            ActivePreparationText.Visibility = Visibility.Collapsed;
            if (scope.Count == 0 || !ReferenceEquals(runtime, _runtime) || !runtime.IsConnectionSessionCurrent(session)) return;
            var active = scope.FirstOrDefault(item => item.State == StationPreparationState.Preparing);
            string progress = string.Format(PageText("本次准备已完成 {0} / {1} 项", "This preparation: {0} / {1} complete"),
                scope.Count(item => item.IsPrepared), scope.Count);
            ActivePreparationText.Text = active == null ? progress : progress + " · " + active.StationName + " · " + active.Action;
            ActivePreparationText.ToolTip = string.Join(" → ", scope.Select(item => item.StationName));
            ActivePreparationText.Visibility = Visibility.Visible;
        }

        /// <summary>沿 Runtime 的实际准备顺序显示范围，连接或控制入口变化时丢弃失效读数。</summary>
        private string BuildDependencyPreview(PreparationRow selected, Guid? session, long stationListVersion)
        {
            var runtime = _runtime;
            string unknown = PageText("所选回零范围待确认。", "Selected homing scope is unknown.");
            try
            {
                if (runtime == null || !runtime.IsConnectionSessionCurrent(session)) return unknown;
                var owner = runtime.ControlOwner;
                long version = runtime.SafetyObservationVersion;
                bool task = owner == MotionControl.Framework.Contracts.Flow.MachineControlOwner.TaskEngine;
                if (task && _hasPublishedTaskSession?.Invoke(runtime, session) != true)
                    return unknown + PageText(" 当前连接尚无已发布的任务准备会话。", " No task preparation session is published for this connection.");
                if (selected == null) return string.Empty;
                var rows = runtime.ReadPreparationSelection(selected.Id, out long selectionVersion);
                if (rows.Count == 0 || selectionVersion != stationListVersion) return unknown;
                string heading = task
                    ? PageText("任务会话准备顺序（提交时复检）", "Task session preparation order (rechecked on submission)")
                    : PageText("设备准备顺序（提交时复检）", "Equipment preparation order (rechecked on submission)");
                string description = heading + "\n" + string.Join("\n", rows.Select((row, index) =>
                    (index + 1) + ". " + row.StationName + " [" + row.StationId + "] · "
                    + (row.IsPrepared ? PageText("已准备，仅复核", "Prepared; recheck only")
                        : PageText("需执行准备，先核查前置条件", "Preparation required after prerequisite checks"))));
                // 查询发布会话会进入 Host；文字生成并完成外部回调后再复核准备配置。
                if ((task && _hasPublishedTaskSession?.Invoke(runtime, session) != true)
                    || !ReferenceEquals(runtime, _runtime) || !runtime.IsConnectionSessionCurrent(session)
                    || version < 0 || runtime.SafetyObservationVersion != version || runtime.ControlOwner != owner
                    || runtime.PreparationConfigurationVersion != selectionVersion)
                    return unknown;
                return description;
            }
            catch (Exception error) { return unknown + " " + error.GetBaseException().Message; }
        }

        /// <summary>汇总已有只读快照；未知条件留待设备执行入口复检，不读取硬件或调用启动校验。</summary>
        private string BuildReadOnlyChecks(bool connected)
        {
            if (!connected) return PageText("未知：设备未连接，请连接后核对工位、轴及 IO 状态。", "Unknown: device disconnected. Connect before checking stations, axes and IO.");
            string result = T(OperationUi.StateKey(_runtime.State));
            if (!string.IsNullOrWhiteSpace(_runtime.RecoveryBlockReason)) result += "\n" + _runtime.RecoveryBlockReason;
            if (_startReadinessChecking)
                result += "\n" + PageText("启动条件正在检查。", "Start conditions are being checked.");
            else if (!string.IsNullOrWhiteSpace(_startBlockReason))
                result += "\n" + PageText("当前启动阻断：", "Current start blocker: ") + _startBlockReason;
            if (_runtime.IsTaskEngineControlClaimed) result += "\n" + PageText("任务流程持有控制权，请到生产流程核对当前会话。", "Task control is active. Check the current session on the production page.");
            var pending = _rows.Where(row => row.StateText != T("已准备")).Select(row => row.Name).ToArray();
            if (_rows.Count == 0)
            {
                result += "\n" + PageText("尚无准备工位快照：会话或准备配置未就绪，请查看生产流程。",
                    "No preparation snapshot: the session or preparation configuration is unavailable. Check the production page.");
            }
            else if (pending.Length == 0)
            {
                result += "\n" + PageText("已显示工位均已准备；其他启动条件仍需核查。",
                    "Displayed stations are prepared; other start conditions still require checking.");
            }
            else
            {
                result += "\n" + PageText("待准备工位：", "Stations awaiting preparation: ") + string.Join("、", pending);
            }
            result += "\n" + PageText("未知 / 后续检查：请到轴状态、轴手动、IO 监控核对轴使能、IO 互锁及现场物料与机构状态。依赖前序动作的条件需在相应步骤再检查。",
                "Unknown / later checks: review axis status, manual axes and IO monitoring for enable feedback, interlocks, materials and mechanisms. Conditions depending on earlier actions must be checked at the relevant step.");
            result += "\n" + PageText("本栏不是全部缺项清单；准备或启动时仍需通过设备条件检查。",
                "This is not a complete list of gaps. Device conditions must still pass when preparing or starting.");
            return result;
        }

        /// <summary>按当前页面语言显示本页专用提示。</summary>
        private string PageText(string chinese, string english) { return _english ? english : chinese; }

        /// <summary>在准备内容区查看只读摘要的接入状态，不读取设备或改变启动门禁。</summary>
        private void StartConditions_Click(object sender, RoutedEventArgs e)
        {
            ShowStartConditions();
        }

        /// <summary>由总览或准备页打开同一个只读启动条件面板。</summary>
        internal void ShowStartConditions()
        {
            PreparationContent.Visibility = Visibility.Collapsed;
            StartConditionsContent.Visibility = Visibility.Visible;
            RefreshStartConditionsSnapshot();
        }

        /// <summary>返回原准备页面，不提交回零或切换设备会话。</summary>
        private void ReturnToPreparation_Click(object sender, RoutedEventArgs e)
        {
            StartConditionsContent.Visibility = Visibility.Collapsed;
            PreparationContent.Visibility = Visibility.Visible;
        }

        /// <summary>展示实际证据路径和处理边界，不推断现场状态、不提供解除门禁操作。</summary>
        private string BuildRecoveryDiagnostic()
        {
            string result = T("恢复诊断.现场核查");
            if (_runtime != null && !string.IsNullOrWhiteSpace(_runtime.RecoveryBlockReason))
                result += "\n\n" + _runtime.RecoveryBlockReason;
            if (!string.IsNullOrWhiteSpace(_recoveryEvidenceDirectory))
            {
                string runtimeDirectory = System.IO.Path.Combine(_recoveryEvidenceDirectory, "Runtime");
                result += "\n" + T("恢复诊断.记录位置") + "\n"
                    + System.IO.Path.Combine(runtimeDirectory, "RecoverySnapshot.json") + "\n"
                    + System.IO.Path.Combine(runtimeDirectory, "AutomaticRun.pending") + "\n"
                    + System.IO.Path.Combine(runtimeDirectory, "ControlledClearance.pending") + "\n"
                    + System.IO.Path.Combine(runtimeDirectory, "ControlledClearance.actions-observed") + "\n"
                    + System.IO.Path.Combine(runtimeDirectory, "ControlledClearanceInspections") + "\n"
                    + System.IO.Path.Combine(runtimeDirectory, "ResourceGuards") + "\n"
                    + T("恢复诊断.资源记录说明");
            }
            if (!string.IsNullOrWhiteSpace(_diagnostic)) result += "\n\n" + _diagnostic;
            return result;
        }

        /// <summary>把通用准备状态映射为现场用语。</summary>
        private static string StateText(StationPreparationState state)
        {
            switch (state)
            {
                case StationPreparationState.Waiting: return "等待前置工位";
                case StationPreparationState.Preparing: return "准备中";
                case StationPreparationState.Ready: return "已准备";
                case StationPreparationState.Stopped: return "准备已停止";
                case StationPreparationState.Failed: return "准备失败";
                default: return "未准备";
            }
        }

        /// <summary>仅更新选中工位说明。</summary>
        private void StationSelection_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (StationsGrid.SelectedItem is PreparationRow row) _selectedPreparationRow = row;
            Refresh();
        }

        private PreparationRow CurrentPreparationSelection()
        {
            var selected = StationsGrid.SelectedItem as PreparationRow ?? _selectedPreparationRow;
            return selected != null && _rows.Contains(selected) ? selected : null;
        }

        /// <summary>按当前连接及准备版本只读定位关联项；保留筛选，范围外的选择沿用明确提示。</summary>
        public bool FocusPreparationById(string stationId)
        {
            Refresh();
            var runtime = _runtime;
            if (!_rowScopeTrusted || runtime == null || string.IsNullOrWhiteSpace(stationId)
                || !ReferenceEquals(runtime, _rowRuntime) || !runtime.IsConnectionSessionCurrent(_rowSession)
                || runtime.ControlOwner != _rowOwner || runtime.PreparationConfigurationVersion != _rowVersion)
                return false;
            var row = _rows.SingleOrDefault(item => string.Equals(item.Id, stationId, StringComparison.OrdinalIgnoreCase));
            if (row == null) return false;
            _selectedPreparationRow = row;
            StationsGrid.SelectedItem = _visibleRows.Contains(row) ? row : null;
            Refresh();
            if (ReferenceEquals(row, CurrentPreparationSelection()) && _rowScopeTrusted
                && ReferenceEquals(runtime, _rowRuntime) && runtime.IsConnectionSessionCurrent(_rowSession)
                && runtime.ControlOwner == _rowOwner && runtime.PreparationConfigurationVersion == _rowVersion)
            {
                if (StationsGrid.SelectedItem != null) StationsGrid.ScrollIntoView(row);
                return true;
            }
            return false;
        }
        /// <summary>筛选当前准备清单，不装载任务或提交准备。</summary>
        private void PreparationSearch_Changed(object sender, TextChangedEventArgs e)
        { if (_visibleRows != null) Refresh(); }
        /// <summary>重新取得当前连接的准备记录，不读取硬件或提交准备。</summary>
        private void RefreshPreparation_Click(object sender, RoutedEventArgs e) { Refresh(); }
        /// <summary>在本页读取已应用的任务设备流程；不发送回零或生产动作。</summary>
        private async void ReadPreparationFlow_Click(object sender, RoutedEventArgs e)
        {
            var runtime = _runtime;
            if (runtime == null || _commandInProgress) return;
            Guid? session = runtime.ConnectionSessionId;
            var owner = runtime.ControlOwner;
            long preparationVersion = runtime.PreparationConfigurationVersion;
            _commandInProgress = true;
            ClearPageCommandError();
            Refresh();
            try
            {
                if (!runtime.IsConnectionSessionCurrent(session) || runtime.ControlOwner != MachineControlOwner.TaskEngine)
                    throw new InvalidOperationException(PageText("当前任务连接已变化，请重新核对。", "The task connection changed. Review it again."));
                if (_ensureConfiguration == null)
                    throw new InvalidOperationException(PageText("设备流程读取入口未接入。", "The equipment flow loading entry is unavailable."));
                await _ensureConfiguration();
                if (!ReferenceEquals(runtime, _runtime) || !runtime.IsConnectionSessionCurrent(session)
                    || runtime.ControlOwner != MachineControlOwner.TaskEngine
                    || _hasPublishedTaskSession?.Invoke(runtime, session) != true)
                    throw new InvalidOperationException(PageText("设备流程尚未在当前连接发布，请到运行工作台查看具体原因。",
                        "The equipment flow was not published for this connection. Review the operation workbench for details."));
                preparationVersion = runtime.PreparationConfigurationVersion;
            }
            catch (Exception error) { SetCommandError(error, runtime, session, owner, preparationVersion, false); }
            finally { _commandInProgress = false; Refresh(); }
        }
        /// <summary>失败时只打开当前报警，处理与复位仍在各自受控入口。</summary>
        private void PreparationAlarms_Click(object sender, RoutedEventArgs e) { _navigate?.Invoke("当前报警"); }
        /// <summary>读取当前设备的准备动作供顶栏查看，不发出准备命令。</summary>
        public async Task PreviewInitializationAsync()
        {
            var runtime = _runtime;
            if (runtime == null || _commandInProgress) { SetError(new InvalidOperationException("设备未连接或准备命令正在处理。")); Refresh(); return; }
            Guid? session = runtime.ConnectionSessionId;
            var owner = runtime.ControlOwner;
            long preparationVersion = runtime.PreparationConfigurationVersion;
            try
            {
                long identity = runtime.CaptureOperatorPermission(IdentityPermission.Run);
                if (!runtime.IsConnectionSessionCurrent(session)) throw new InvalidOperationException("设备连接未确认。");
                if (_ensureConfiguration != null) await _ensureConfiguration();
                runtime.EnsureOperatorPermission(identity, IdentityPermission.Run);
                if (!ReferenceEquals(runtime, _runtime) || !runtime.IsConnectionSessionCurrent(session) || runtime.ControlOwner != owner
                    || (owner == MachineControlOwner.TaskEngine && _hasPublishedTaskSession?.Invoke(runtime, session) != true))
                    throw new InvalidOperationException("设备或任务会话已变化，请重新查看。");
                preparationVersion = runtime.PreparationConfigurationVersion;
                long observation = runtime.SafetyObservationVersion;
                var actions = runtime.ReadPreparationActions(null, out long version);
                if (!runtime.IsConnectionSessionCurrent(session) || runtime.ControlOwner != owner || observation < 0
                    || runtime.SafetyObservationVersion != observation || runtime.PreparationConfigurationVersion != version)
                    throw new InvalidOperationException("设备反馈或准备配置已变化，请重新查看。");
                ShowPreparationActionPreview(runtime, session, owner, null, version, actions, false);
                ClearPageCommandError();
            }
            catch (Exception error)
            {
                _previewRuntime = null;
                _previewActions = null;
                InitializationPreviewPanel.Visibility = Visibility.Collapsed;
                SetCommandError(error, runtime, session, owner, preparationVersion, false);
            }
            Refresh();
        }
        /// <summary>按框架依赖关系准备所有已配置工位。</summary>
        private async void PrepareAll_Click(object sender, RoutedEventArgs e) { await PrepareAsync(null); }
        /// <summary>准备选中工位及其前置工位。</summary>
        private async void PrepareSelected_Click(object sender, RoutedEventArgs e)
        {
            var row = CurrentPreparationSelection();
            if (row != null) await PrepareAsync(row.Id);
            else { SetError(new InvalidOperationException(PageText("请先选择准备工位。", "Select a station first."))); Refresh(); }
        }

        /// <summary>提交独立准备命令，成功后停留本页，不自动进入生产。</summary>
        private async Task PrepareAsync(string stationId)
        {
            if (_runtime == null || _commandInProgress)
            {
                SetError(new InvalidOperationException(_runtime == null
                    ? PageText("设备未连接，不能准备。", "The device is not connected.")
                    : PageText("准备命令正在处理，请等待完成。", "A preparation command is already in progress.")));
                Refresh();
                return;
            }
            var commandRuntime = _runtime;
            var commandSession = commandRuntime.ConnectionSessionId;
            var commandOwner = commandRuntime.ControlOwner;
            long selectedVersion = _rowVersion;
            long selectedObservationVersion = _rowObservationVersion;
            bool displayedScopeBound = _rowScopeTrusted && ReferenceEquals(commandRuntime, _rowRuntime)
                && commandSession == _rowSession && commandOwner == _rowOwner;
            bool selectedScopeValid = stationId == null ? displayedScopeBound || (!_rowScopeTrusted && commandOwner == MachineControlOwner.TaskEngine)
                : displayedScopeBound && CurrentPreparationSelection()?.Id == stationId;
            long errorPreparationVersion = displayedScopeBound ? selectedVersion : commandRuntime.PreparationConfigurationVersion;
            _commandInProgress = true;
            ClearPageCommandError();
            DiagnosticExpander.IsExpanded = false;
            Refresh();
            try
            {
                long identityVersion = commandRuntime.CaptureOperatorPermission(IdentityPermission.Run, "preparation");
                long stopGeneration = commandRuntime.CaptureProductionStartGeneration();
                if (!commandRuntime.IsConnectionSessionCurrent(commandSession))
                    throw new InvalidOperationException(PageText("控制器连接会话未确认，请重新连接后提交回零。", "Controller session unconfirmed. Reconnect before requesting homing."));
                if (commandRuntime.IsPreparing || !string.IsNullOrWhiteSpace(commandRuntime.RecoveryBlockReason))
                    throw new InvalidOperationException(PageText("设备正在准备或恢复信息未确认，请先核对设备状态。", "Preparation is active or recovery status is unconfirmed."));
                if (commandRuntime.State != MachineRunState.Ready && commandRuntime.State != MachineRunState.ResetRequired && commandRuntime.State != MachineRunState.Paused)
                    throw new InvalidOperationException(PageText("当前设备状态不允许准备。", "The current device state does not allow preparation."));
                if (_preparationScopeReadFailed || (stationId != null && !_rowScopeTrusted)
                    || (stationId == null && _rows.Count == 0 && commandOwner != MachineControlOwner.TaskEngine))
                    throw new InvalidOperationException(PageText("准备范围未确认或没有配置准备工位，请先核对。", "The preparation scope is unconfirmed or empty."));
                if (!selectedScopeValid)
                    throw new InvalidOperationException(PageText("所选准备范围已变化，请重新选择工位。", "The selected preparation scope changed. Select the station again."));
                if (!commandRuntime.IsConnectionSessionCurrent(commandSession))
                    throw new InvalidOperationException(PageText("控制器连接会话未确认，请重新连接后提交回零。",
                        "Controller session unconfirmed. Reconnect before requesting homing."));
                if (_ensureConfiguration != null) await _ensureConfiguration();
                if (!ReferenceEquals(commandRuntime, _runtime))
                    throw new InvalidOperationException(PageText("设备连接已变化，请重新核对后提交回零。",
                        "The device connection changed. Review the current device before requesting homing again."));
                // 已展示范围的全部/所选命令都绑定点击时的代次；只有尚未读取任务的全部回零允许装载后取代次。
                long preparationVersion = displayedScopeBound ? selectedVersion : commandRuntime.PreparationConfigurationVersion;
                long safetyVersion = displayedScopeBound ? selectedObservationVersion : commandRuntime.SafetyObservationVersion;
                if (!commandRuntime.IsConnectionSessionCurrent(commandSession) || commandRuntime.ControlOwner != commandOwner
                    || (commandOwner == MachineControlOwner.TaskEngine && _hasPublishedTaskSession?.Invoke(commandRuntime, commandSession) != true)
                    || commandRuntime.PreparationConfigurationVersion != preparationVersion || safetyVersion < 0
                    || commandRuntime.SafetyObservationVersion != safetyVersion)
                    throw new InvalidOperationException(PageText("设备准备范围或会话已变化，请重新核对后提交回零。",
                        "The preparation scope or session changed. Review it before requesting homing."));
                // 首次按需装载已接受此版本，后续动作预检、确认及执行错误都属于该准备范围。
                errorPreparationVersion = preparationVersion;
                var actions = commandRuntime.ReadPreparationActions(stationId, out long previewVersion);
                if (previewVersion != preparationVersion)
                    throw new InvalidOperationException("准备配置已变化，请重新查看动作。");
                bool currentActionsShown = ReferenceEquals(_previewRuntime, commandRuntime)
                    && _previewSession == commandSession && _previewOwner == commandOwner
                    && _previewVersion == previewVersion
                    && string.Equals(_previewStationId, stationId, StringComparison.OrdinalIgnoreCase)
                    && _previewActions?.SequenceEqual(actions) == true;
                if (!currentActionsShown)
                {
                    ShowPreparationActionPreview(commandRuntime, commandSession, commandOwner, stationId,
                        previewVersion, actions, true);
                    return;
                }
                if (_confirmPreparation == null)
                    throw new InvalidOperationException("初始化确认入口不可用，未执行准备。");
                await commandRuntime.CheckPreparationBeforeConfirmationAsync(stationId, commandSession, preparationVersion,
                    commandOwner, safetyVersion, identityVersion, CancellationToken.None);
                commandRuntime.ExecuteProductionStartIfCurrent(stopGeneration, () => { });
                bool confirmed = await _confirmPreparation(PageText("确认初始化", "Confirm initialization"),
                    FormatPreparationConfirmation(actions)
                    + PageText("\n确认后执行准备；条件分支按现场条件选择，变量目标在执行时取值。", "\nConfirmation starts preparation; branches and variable targets use current values at execution."),
                    PageText("确认初始化", "Confirm initialization"));
                if (!confirmed) return;
                commandRuntime.ExecuteProductionStartIfCurrent(stopGeneration, () => { });
                commandRuntime.EnsureOperatorPermission(identityVersion, IdentityPermission.Run, "preparation");
                if (!ReferenceEquals(commandRuntime, _runtime) || !commandRuntime.IsConnectionSessionCurrent(commandSession)
                    || commandRuntime.ControlOwner != commandOwner || commandRuntime.PreparationConfigurationVersion != preparationVersion
                    || commandRuntime.SafetyObservationVersion != safetyVersion
                    || (commandOwner == MachineControlOwner.TaskEngine && _hasPublishedTaskSession?.Invoke(commandRuntime, commandSession) != true))
                    throw new InvalidOperationException("设备、准备范围或反馈已变化，请重新查看并确认。");
                var confirmedActions = commandRuntime.ReadPreparationActions(stationId, out long confirmedVersion);
                if (confirmedVersion != preparationVersion || !actions.SequenceEqual(confirmedActions))
                    throw new InvalidOperationException("准备动作已变化，请重新查看并确认。");
                await commandRuntime.PrepareAsync(stationId, commandSession, preparationVersion, commandOwner,
                    safetyVersion, identityVersion, stopGeneration, CancellationToken.None);
            }
            catch (OperationCanceledException error)
            { SetCommandError(error, commandRuntime, commandSession, commandOwner, errorPreparationVersion, true); }
            catch (Exception error)
            { SetCommandError(error, commandRuntime, commandSession, commandOwner, errorPreparationVersion, false); }
            finally { _commandInProgress = false; Refresh(); }
        }

        /// <summary>命令确认前将完整范围放在页内，操作员可先核对，再次点击进入简短确认。</summary>
        private void ShowPreparationActionPreview(MachineRuntime runtime, Guid? session, MachineControlOwner owner,
            string stationId, long version, IReadOnlyList<string> actions, bool requireSecondClick)
        {
            _previewRuntime = runtime;
            _previewSession = session;
            _previewOwner = owner;
            _previewVersion = version;
            _previewStationId = stationId;
            _previewActions = actions.ToArray();
            InitializationPreviewText.Text = (requireSecondClick
                ? PageText("请核对以下完整动作，核对后再次点击原准备按钮。\n\n",
                    "Review every action below, then click the same preparation button again.\n\n")
                : string.Empty) + FormatPreparationActions(actions);
            InitializationPreviewPanel.Visibility = Visibility.Visible;
            InitializationPreviewPanel.BringIntoView();
        }

        /// <summary>Runtime 每条记录对应一个准备工位，分号分隔该工位的准备动作。</summary>
        private string FormatPreparationActions(IReadOnlyList<string> actions)
        {
            var lines = new List<string>
            {
                PageText($"共 {actions.Count} 个准备工位。", $"{actions.Count} preparation stations.")
            };
            for (int stationIndex = 0; stationIndex < actions.Count; stationIndex++)
            {
                string description = actions[stationIndex];
                int separator = description.IndexOf('：');
                if (separator < 0)
                {
                    lines.Add($"{stationIndex + 1}. {description}");
                    continue;
                }

                lines.Add($"{stationIndex + 1}. {description.Substring(0, separator)}");
                string[] steps = description.Substring(separator + 1).Split(new[] { '；' }, StringSplitOptions.None);
                for (int stepIndex = 0; stepIndex < steps.Length; stepIndex++)
                    lines.Add($"    {stepIndex + 1}) {steps[stepIndex]}");
                lines.Add(string.Empty);
            }
            return string.Join("\n", lines);
        }

        /// <summary>确认框只列出工位和动作数；完整动作始终保留在页内预览区。</summary>
        private string FormatPreparationConfirmation(IReadOnlyList<string> actions)
        {
            var stations = new List<string>();
            int actionCount = 0;
            for (int index = 0; index < actions.Count; index++)
            {
                string description = actions[index];
                int separator = description.IndexOf('：');
                string stationName = separator < 0 ? description : description.Substring(0, separator);
                int count = separator < 0 ? 1 : description.Substring(separator + 1).Split('；').Length;
                actionCount += count;
                stations.Add(PageText($"{index + 1}. {stationName}（{count} 项）",
                    $"{index + 1}. {stationName} ({count} actions)"));
            }
            return PageText($"本次初始化涉及 {actions.Count} 个工位、{actionCount} 项配置动作。\n",
                    $"This initialization covers {actions.Count} stations and {actionCount} configured actions.\n")
                + string.Join("\n", stations)
                + PageText("\n\n完整动作已在设备准备页展示；如未核对，请取消并返回查看。",
                    "\n\nThe full action list is shown on the preparation page. Cancel and review it before confirming if needed.");
        }

        /// <summary>请求统一受控停止，等待 Runtime 确认动作退出。</summary>
        private async void StopPreparation_Click(object sender, RoutedEventArgs e)
        {
            if (_runtime == null) { SetError(new InvalidOperationException(PageText("设备未连接，无法确认准备停止。", "The device is not connected; preparation stop is unconfirmed."))); Refresh(); return; }
            if (_stopPreparationPending) return;
            var stopRuntime = _runtime;
            var stopSession = stopRuntime.ConnectionSessionId;
            var stopOwner = stopRuntime.ControlOwner;
            long stopPreparationVersion = stopRuntime.PreparationConfigurationVersion;
            int generation = ++_stopPreparationGeneration;
            _stopPreparationPending = true;
            Refresh();
            try { await stopRuntime.StopPreparationAsync(CancellationToken.None); }
            catch (Exception error)
            {
                if (ReferenceEquals(stopRuntime, _runtime) && generation == _stopPreparationGeneration)
                    SetCommandError(error, stopRuntime, stopSession, stopOwner, stopPreparationVersion,
                        error is OperationCanceledException);
            }
            finally
            {
                if (ReferenceEquals(stopRuntime, _runtime) && generation == _stopPreparationGeneration)
                { _stopPreparationPending = false; Refresh(); }
            }
        }
        /// <summary>保留原始异常；摘要去除执行器编号但保留具体现场条件及读数。</summary>
        private void SetError(Exception error)
        {
            _error = SimplifyError(error.Message);
            _diagnostic = error.ToString();
            _errorRuntime = _runtime;
            _errorSession = _runtime?.ConnectionSessionId;
            _errorOwner = _runtime?.ControlOwner ?? MachineControlOwner.None;
            _errorPreparationVersion = _runtime?.PreparationConfigurationVersion ?? -1;
        }

        /// <summary>只清本页缓存，不改变 Runtime 报警、恢复原因和资源隔离证据。</summary>
        private void ClearPageCommandError()
        {
            _error = null;
            _diagnostic = null;
            _errorRuntime = null;
            _errorSession = null;
            _errorOwner = MachineControlOwner.None;
            _errorPreparationVersion = -1;
        }

        private bool IsCommandContextCurrent(MachineRuntime runtime, Guid? session,
            MachineControlOwner owner, long preparationVersion)
        {
            return runtime != null && ReferenceEquals(runtime, _runtime)
                && runtime.ConnectionSessionId == session && runtime.ControlOwner == owner
                && runtime.PreparationConfigurationVersion == preparationVersion;
        }

        /// <summary>迟到异常记录原来源；页面只发布仍属于当前来源的错误，不能覆盖新来源的有效错误。</summary>
        private void SetCommandError(Exception error, MachineRuntime runtime, Guid? session,
            MachineControlOwner owner, long preparationVersion, bool canceled)
        {
            string diagnostic = "设备准备页面命令结束：Runtime=" + runtime.GetHashCode()
                + "，连接=" + (session.HasValue ? session.Value.ToString() : "未提供")
                + "，控制入口=" + owner + "，准备版本=" + preparationVersion + "。\n" + error;
            if (canceled) Trace.TraceInformation(diagnostic);
            else Trace.TraceWarning(diagnostic);
            if (IsCommandContextCurrent(runtime, session, owner, preparationVersion))
            {
                _error = canceled ? T("回零已停止，请检查当前机构状态后重新回零。") : SimplifyError(error.Message);
                _diagnostic = error.ToString();
                _errorRuntime = runtime;
                _errorSession = session;
                _errorOwner = owner;
                _errorPreparationVersion = preparationVersion;
                return;
            }
            if (_errorRuntime != null && IsCommandContextCurrent(
                _errorRuntime, _errorSession, _errorOwner, _errorPreparationVersion)) return;
            ClearPageCommandError();
            if (_runtime == null) return;
            _error = PageText("设备准备范围或会话已变化，请重新核对当前范围。",
                "The preparation scope or session changed. Review the current scope.");
            _errorRuntime = _runtime;
            _errorSession = _runtime.ConnectionSessionId;
            _errorOwner = _runtime.ControlOwner;
            _errorPreparationVersion = _runtime.PreparationConfigurationVersion;
        }

        /// <summary>去掉任务引擎的路径包装，不能从文案推断或替换实际设备条件。</summary>
        private static string SimplifyError(string message)
        {
            if (string.IsNullOrWhiteSpace(message)) return string.Empty;
            // 执行器当前使用全角冒号，兼容半角及字段间空格变化；只匹配完整的三段内部路径。
            string result = Regex.Replace(message, @"任务\s+[^/\r\n]+?\s*/\s*节点\s+[^/\r\n]+?\s*/\s*调用\s+[^:：\r\n]+[:：]\s*", string.Empty);
            result = Regex.Replace(result, @"准备任务失败：[^。\r\n]+。(?=\S)", string.Empty);
            const string prefix = "工位准备未完成：";
            if (result.StartsWith(prefix, StringComparison.Ordinal)) result = result.Substring(prefix.Length);
            return string.IsNullOrWhiteSpace(result) ? message : result.Trim();
        }
        /// <summary>查看当前入口对应的统一工位运行页，不发送启动指令。</summary>
        private void Production_Click(object sender, RoutedEventArgs e) { _navigate?.Invoke("工位运行"); }
        /// <summary>查看现有 IO 监控页面，不修改输入或输出。</summary>
        private void IoMonitor_Click(object sender, RoutedEventArgs e) { _navigate?.Invoke("IO监控"); }
        /// <summary>查看现有轴状态页面，不执行手动动作。</summary>
        private void AxisMonitor_Click(object sender, RoutedEventArgs e) { _navigate?.Invoke("轴监控"); }
        /// <summary>打开现有轴手动页面；不自动切换伺服或关闭任务会话。</summary>
        private void AxisManual_Click(object sender, RoutedEventArgs e) { _navigate?.Invoke("轴手动"); }
        /// <summary>读取操作页本地化文本。</summary>
        private string T(string value) { return OperationUi.T(this, value); }
    }

    /// <summary>只读的准备动作编号；不代表运行中的步骤序号或完成反馈。</summary>
    internal sealed class PreparationActionDisplayRow
    {
        public int Number { get; }
        public string Description { get; }
        public string Key { get; }
        public string StateText { get; }
        public string Detail { get; }
        public DateTime? UpdatedAtUtc { get; }
        public Thickness Indent { get; }
        public Visibility StateVisibility { get; }
        public Brush StateBrush { get; }
        public Brush StateBackground { get; }
        public bool IsActive { get; }

        internal PreparationActionDisplayRow(int number, string description)
        {
            Number = number;
            Description = description;
            Key = "configured-" + number;
            Indent = new Thickness(0);
            StateVisibility = Visibility.Collapsed;
        }

        internal PreparationActionDisplayRow(int number, string key, string description, string stateText,
            string detail, DateTime updatedAtUtc, int depth, Brush stateBrush, Brush stateBackground, bool active)
        {
            Number = number;
            Key = key;
            Description = description;
            StateText = stateText;
            Detail = detail;
            UpdatedAtUtc = updatedAtUtc;
            Indent = new Thickness(Math.Min(depth, 4) * 12, 0, 0, 0);
            StateVisibility = Visibility.Visible;
            StateBrush = stateBrush;
            StateBackground = stateBackground;
            IsActive = active;
        }
    }

    /// <summary>用于保持工位选择和按行更新的只读展示数据。</summary>
    internal sealed class PreparationRow : INotifyPropertyChanged
    {
        /// <summary>稳定工位标识。</summary>
        public string Id { get; }
        /// <summary>设备提供的工位名称。</summary>
        public string Name { get; private set; }
        /// <summary>现场可读状态。</summary>
        public string StateText { get; private set; }
        /// <summary>用于按真实状态优先选中失败项目，不依据翻译后的文字判断。</summary>
        internal StationPreparationState State { get; private set; }
        /// <summary>当前准备动作。</summary>
        public string Action { get; private set; }
        /// <summary>具体阻塞或错误说明。</summary>
        public string Detail { get; private set; }
        /// <summary>辅助状态文字的颜色。</summary>
        public Brush StateBrush { get; private set; }
        /// <summary>与状态文字配对的浅色状态标签背景。</summary>
        public Brush StateBackground { get; private set; }
        /// <summary>未准备和待执行工位使用的中性标签。</summary>
        private static readonly (Brush Background, Brush Foreground) PendingBadge =
            (new SolidColorBrush(Color.FromRgb(237, 241, 245)), new SolidColorBrush(Color.FromRgb(98, 116, 137)));
        /// <summary>正在执行准备的工位使用的蓝色标签。</summary>
        private static readonly (Brush Background, Brush Foreground) PreparingBadge =
            (new SolidColorBrush(Color.FromRgb(230, 240, 251)), new SolidColorBrush(Color.FromRgb(40, 103, 166)));
        /// <summary>实际通过准备验收的工位使用的绿色标签。</summary>
        private static readonly (Brush Background, Brush Foreground) ReadyBadge =
            (new SolidColorBrush(Color.FromRgb(228, 244, 233)), new SolidColorBrush(Color.FromRgb(39, 116, 79)));
        /// <summary>实际停在准备中的工位使用的琥珀色标签。</summary>
        private static readonly (Brush Background, Brush Foreground) StoppedBadge =
            (new SolidColorBrush(Color.FromRgb(255, 240, 199)), new SolidColorBrush(Color.FromRgb(150, 104, 35)));
        /// <summary>准备失败工位使用的红色标签。</summary>
        private static readonly (Brush Background, Brush Foreground) FailedBadge =
            (new SolidColorBrush(Color.FromRgb(251, 232, 230)), new SolidColorBrush(Color.FromRgb(170, 62, 62)));
        /// <summary>通知 WPF 更新当前行。</summary>
        public event PropertyChangedEventHandler PropertyChanged;
        /// <summary>创建一条固定工位行。</summary>
        internal PreparationRow(string id) { Id = id; }
        /// <summary>复制不可变快照并通知绑定，返回可检索字段是否变化。</summary>
        internal bool Update(StationPreparationSnapshot snapshot, string stateText)
        {
            string action = string.IsNullOrWhiteSpace(snapshot.Action) ? null : snapshot.Action;
            bool searchFieldsChanged = Name != snapshot.StationName || Action != action;
            Name = snapshot.StationName;
            State = snapshot.State;
            StateText = stateText;
            Action = action;
            Detail = snapshot.Detail;
            var badge = snapshot.State == StationPreparationState.Failed ? FailedBadge
                : snapshot.IsPrepared ? ReadyBadge
                : snapshot.State == StationPreparationState.Preparing ? PreparingBadge
                : snapshot.State == StationPreparationState.Stopped ? StoppedBadge : PendingBadge;
            StateBrush = badge.Foreground;
            StateBackground = badge.Background;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
            return searchFieldsChanged;
        }
    }
}
