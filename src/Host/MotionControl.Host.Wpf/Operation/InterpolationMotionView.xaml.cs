using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Wpf.Monitoring;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.MachineDevice;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.TaskEngine.Editing;

namespace MotionControl.Host.Wpf.Operation
{
    /// <summary>收集路径草稿并调用正式逐段插补模块；几何预演与设备执行分别报告结果。</summary>
    public partial class InterpolationMotionView : UserControl
    {
        private readonly Func<MachineRuntime> _getRuntime;
        private readonly Func<TaskMonitorSession> _getSession;
        private readonly Func<string, string, string, bool> _openStep;
        private readonly Func<TaskResourceCatalog> _getCatalog;
        private readonly Action _openTaskConfig;
        private readonly Func<IReadOnlyList<DigitalIoHardwareDefinition>> _getOutputs;
        private List<OutputReference> _availableOutputs = new List<OutputReference>();
        private List<PreviewEvent> _trialEvents;
        private int _nextTrialEvent;
        private const string NoOutput = "不设置";
        private readonly DispatcherTimer _timer;
        private readonly DispatcherTimer _trialTimer;
        private readonly ObservableCollection<InterpolationAxisRow> _rows = new ObservableCollection<InterpolationAxisRow>();
        // 勾选列表保留本控制器全部轴；独立视图只把所选轴交给参数表，不复制轴草稿。
        private readonly ListCollectionView _selectedAxisView;
        private MachineRuntime _runtime;
        private Guid? _connection;
        private long _groupSafetyVersion = -1;
        private TaskMonitorSession _publishedSession;
        private bool _sampling;
        private string _groupReadError;
        private GeometryPlan _trial;
        private List<GeometryPlan> _trialPlans;
        private readonly ObservableCollection<PathSegment> _segments = new ObservableCollection<PathSegment>();
        private DateTime _trialStarted;
        private string _trialResult;
        private const string NoCommand = "当前设备未接入经验证的路径插补及组停止，请使用已验证的软件控制器或完成对应控制卡能力接入。";
        private bool _isCommandRunning;
        private readonly Func<CoordinatedPathTaskDraftStore> _getTaskDraftStore;
        private List<GeometryPlan> _lastExecutionPlans;
        private Point? _configuredTaskStart;
        private bool _loadingSegment;

        public InterpolationMotionView(Func<MachineRuntime> getRuntime, Func<TaskMonitorSession> getSession)
            : this(getRuntime, getSession, null) { }

        public InterpolationMotionView(Func<MachineRuntime> getRuntime, Func<TaskMonitorSession> getSession,
            Func<string, string, string, bool> openStep)
            : this(getRuntime, getSession, openStep, null) { }

        public InterpolationMotionView(Func<MachineRuntime> getRuntime, Func<TaskMonitorSession> getSession,
            Func<string, string, string, bool> openStep, Func<TaskResourceCatalog> getCatalog)
            : this(getRuntime, getSession, openStep, getCatalog, null) { }

        public InterpolationMotionView(Func<MachineRuntime> getRuntime, Func<TaskMonitorSession> getSession,
            Func<string, string, string, bool> openStep, Func<TaskResourceCatalog> getCatalog, Action openTaskConfig)
            : this(getRuntime, getSession, openStep, getCatalog, openTaskConfig, null) { }

        public InterpolationMotionView(Func<MachineRuntime> getRuntime, Func<TaskMonitorSession> getSession,
            Func<string, string, string, bool> openStep, Func<TaskResourceCatalog> getCatalog, Action openTaskConfig,
            Func<IReadOnlyList<DigitalIoHardwareDefinition>> getOutputs)
            : this(getRuntime, getSession, openStep, getCatalog, openTaskConfig, getOutputs, null) { }

        public InterpolationMotionView(Func<MachineRuntime> getRuntime, Func<TaskMonitorSession> getSession,
            Func<string, string, string, bool> openStep, Func<TaskResourceCatalog> getCatalog, Action openTaskConfig,
            Func<IReadOnlyList<DigitalIoHardwareDefinition>> getOutputs, Func<CoordinatedPathTaskDraftStore> getTaskDraftStore)
        {
            _getRuntime = getRuntime ?? throw new ArgumentNullException(nameof(getRuntime));
            _getSession = getSession;
            _openStep = openStep;
            _getCatalog = getCatalog;
            _openTaskConfig = openTaskConfig;
            _getOutputs = getOutputs;
            _getTaskDraftStore = getTaskDraftStore;
            InitializeComponent();
            _selectedAxisView = new ListCollectionView(_rows) { Filter = item => ((InterpolationAxisRow)item).Selected };
            AxisChoices.ItemsSource = _rows;
            AxesGrid.ItemsSource = _selectedAxisView;
            SegmentsGrid.ItemsSource = _segments;
            _segments.CollectionChanged += (sender, args) => { _lastExecutionPlans = null; UpdateSegmentEditorState(); UpdateTaskDraftButtons(); };
            UpdateSegmentEditorState();
            StartInterpolationButton.ToolTip = NoCommand;
            if (InterpolationCommandHint != null) InterpolationCommandHint.Text = "按段到位停稳后执行下一段，现场停止请使用顶栏“停止”。";
            DetailText.Text = string.Empty;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            _trialTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
            _trialTimer.Tick += TrialTimer_Tick;
            _timer.Tick += async (sender, args) => await RefreshFeedbackAsync();
            Loaded += async (sender, args) => { _timer.Start(); await RefreshFeedbackAsync(); };
            Unloaded += (sender, args) => { _timer.Stop(); StopTrial("预演已停止。"); };
        }

        private void UpdateCommandAvailability()
        {
            if (StartInterpolationButton == null) return;
            string reason = "轨迹正在执行；请使用顶栏“停止”受控停止整条路径。";
            bool ready = !_isCommandRunning && CanIssueCoordinatedMotion(out reason);
            StartInterpolationButton.IsEnabled = !_isCommandRunning && ready;
            StartInterpolationButton.ToolTip = ready ? null : reason ?? NoCommand;
            if (InterpolationCommandHint != null)
                InterpolationCommandHint.Text = _isCommandRunning ? reason : ready
                    ? "将执行" + (_segments.Count > 0 ? "已添加的 " + _segments.Count + " 段轨迹" : "当前单段输入") + "；每段到位停稳，无连续缓冲或段间平滑。空移沿同轴组直线按所填速度运行，保留输出。停止请使用顶栏“停止”。"
                    : "暂不能开始：" + (reason ?? NoCommand);
            if (GroupSelector != null) GroupSelector.IsEnabled = !_isCommandRunning;
            if (AxesGrid != null) AxesGrid.IsReadOnly = _isCommandRunning;
            if (AxisChoices != null) AxisChoices.IsEnabled = !_isCommandRunning && (GroupSelector.SelectedItem as InterpolationCard)?.StepId == null;
            if (KindSelector != null) KindSelector.IsEnabled = !_isCommandRunning;
            if (CoordinateModeSelector != null) CoordinateModeSelector.IsEnabled = !_isCommandRunning;
            if (AddSegmentButton != null) AddSegmentButton.IsEnabled = !_isCommandRunning;
            if (StartTrialButton != null) StartTrialButton.IsEnabled = !_isCommandRunning;
            if (DirectionSelector != null) DirectionSelector.IsEnabled = !_isCommandRunning;
            if (StartOutputSelector != null) StartOutputSelector.IsEnabled = !_isCommandRunning;
            if (EndOutputSelector != null) EndOutputSelector.IsEnabled = !_isCommandRunning;
            if (PathSpeed != null) PathSpeed.IsReadOnly = _isCommandRunning;
            if (PathAcceleration != null) PathAcceleration.IsReadOnly = _isCommandRunning;
            if (PathDeceleration != null) PathDeceleration.IsReadOnly = _isCommandRunning;
            UpdateSegmentEditorState();
            UpdateTaskDraftButtons();
        }

        private bool CanIssueCoordinatedMotion(out string reason)
        {
            reason = null;
            var currentRuntime = _getRuntime();
            if (currentRuntime == null || !currentRuntime.IsConnectionSessionCurrent(currentRuntime.ConnectionSessionId))
            { reason = "设备未连接，请先连接设备。"; return false; }
            if (_sampling) { reason = "正在读取轴反馈，请稍后。"; return false; }
            var group = GroupSelector.SelectedItem as InterpolationCard;
            if (group == null || group.Card == null || !group.Card.IsConnected)
            { reason = "请选择已连接的控制器轴组。"; return false; }
            if (!IsCurrentFeedbackContext()) { reason = "设备上下文未确认或已变化，请重新读取。"; return false; }
            var session = _publishedSession;
            if (session?.TaskDevice == null) { reason = "任务会话尚未发布，不能下发插补。请先在任务页装载并发布任务会话。"; return false; }
            var coordinated = session.TaskDevice as MachineTaskDevice;
            if (coordinated == null || !coordinated.SupportsCoordinatedMotion) { reason = NoCommand; return false; }
            if (_runtime == null || _runtime.ControlOwner != MachineControlOwner.TaskEngine || !_runtime.IsTaskEngineControlClaimed)
            { reason = "当前控制权不属于任务执行入口，不能下发插补。"; return false; }
            if (_runtime.State != MachineRunState.Ready)
            { reason = "请先核查并复位到就绪；当前：" + OperationUi.StateKey(_runtime.State) + "。"; return false; }
            reason = _runtime.GetPanelDebugModeIssue();
            if (reason != null) return false;
            if (_runtime.PreparationStartBlockReason != null) { reason = _runtime.PreparationStartBlockReason; return false; }
            if (_runtime.IsPreparing || _runtime.IsClearing || _runtime.IsShutdownInProgress || _runtime.ProductionStopReviewRequired
                || !string.IsNullOrWhiteSpace(_runtime.RecoveryBlockReason))
            { reason = "设备仍在准备、清料、停止核查或退出收尾，请先完成相应处理。"; return false; }
            if (_runtime.GetTaskResourceRecoveryState() != TaskResourceRecoveryState.Clear)
            { reason = "任务资源占用或状态未知，请先完成现场核查。"; return false; }
            var selected = _rows.Where(row => row.Selected).ToArray();
            if (selected.Length != 2) { reason = "平面轨迹需要选择两根轴。"; return false; }
            if (selected.Any(row => !row.Observed.HasValue || DateTime.UtcNow - row.SampleTime > TimeSpan.FromSeconds(3)))
            { reason = "轴反馈未确认或已过期，请先读取当前位置。"; return false; }
            if (selected.Any(row => !string.Equals(row.Unit, "mm", StringComparison.OrdinalIgnoreCase)))
            { reason = "所选轴的毫米单位未确认，不能下发插补。"; return false; }
            var requiredStart = _configuredTaskStart ?? _lastExecutionPlans?.FirstOrDefault()?.Start;
            if (requiredStart.HasValue)
            {
                double tolerance;
                try { tolerance = ReadStartTolerance(); } catch (Exception error) { reason = error.Message; return false; }
                if (Math.Abs(selected[0].Observed.Value - requiredStart.Value.X) > tolerance || Math.Abs(selected[1].Observed.Value - requiredStart.Value.Y) > tolerance)
                { reason = "当前位置不在所显示轨迹的起点允许误差内，请核对起点或编辑新的轨迹。"; return false; }
            }
            try { coordinated.ValidateCoordinatedPathRequest(CaptureExecutionRequest()); }
            catch (Exception error) { reason = error.GetBaseException().Message; return false; }
            return true;
        }

        /// <summary>读取同一连接周期的映射和实际位置，失败或过期均显示未知。</summary>
        public async Task RefreshFeedbackAsync()
        {
            if (_sampling)
            {
                if (!IsCurrentFeedbackContext())
                {
                    StopTrial("设备上下文已变化，预演已停止。");
                    foreach (var row in _rows) row.SetFeedback(null);
                    StatusText.Text = "设备上下文已变化";
                    TrialCanvas.Children.Clear(); TrialStatusText.Text = "设备上下文已变化，请重新读取。";
                    UpdateCommandAvailability();
                    return;
                }
                bool expired = false;
                bool selectedExpired = false;
                foreach (var row in _rows.Where(item => item.Observed.HasValue && DateTime.UtcNow - item.SampleTime > TimeSpan.FromSeconds(3)))
                { selectedExpired |= row.Selected; row.SetFeedback(null); expired = true; }
                if (expired) { if (selectedExpired) StopTrial("所选轴反馈已过期，预演已停止。"); StatusText.Text = "轴反馈读取超时"; if (_trial == null) DrawPreview(); }
                return;
            }
            _sampling = true;
            UpdateCommandAvailability();
            try
            {
                var runtime = _getRuntime();
                var connection = runtime?.ConnectionSessionId;
                long groupVersion = runtime?.SafetyObservationVersion ?? -1;
                var published = _getSession?.Invoke();
                if (!ReferenceEquals(runtime, _runtime) || connection != _connection || groupVersion != _groupSafetyVersion
                    || !ReferenceEquals(published, _publishedSession))
                {
                    _runtime = runtime; _connection = connection; _groupSafetyVersion = groupVersion; _publishedSession = published;
                    _groupReadError = null;
                    try { GroupSelector.ItemsSource = runtime == null ? Array.Empty<InterpolationCard>() : ReadGroups(runtime, published); }
                    catch (Exception groupError)
                    {
                        _groupReadError = "任务轴组读取失败：" + groupError.GetBaseException().Message;
                        GroupSelector.ItemsSource = runtime == null ? Array.Empty<InterpolationCard>() : runtime.MotionCards.Cards.Select(card => new InterpolationCard(card)).ToArray();
                    }
                    GroupSelector.SelectedIndex = -1;
                    _rows.Clear();
                }
                var group = GroupSelector.SelectedItem as InterpolationCard;
                if (runtime == null || !runtime.IsConnectionSessionCurrent(connection) || group == null || !group.Card.IsConnected)
                {
                    StopTrial("设备或轴组已变化，预演已停止。");
                    foreach (var row in _rows) row.SetFeedback(null);
                    StatusText.Text = runtime == null || !runtime.IsConnectionSessionCurrent(connection) ? "设备未连接" : "请选择控制器和参与轴";
                    DetailText.Text = runtime == null || !runtime.IsConnectionSessionCurrent(connection) ? "连接后可查看当前工程轴映射。" : string.Empty;
                    DrawPreview();
                    UpdateCommandAvailability();
                    return;
                }
                long version = runtime.SafetyObservationVersion;
                if (version < 0) { StopTrial("设备配置正在变化，预演已停止。"); foreach (var row in _rows) row.SetFeedback(null); StatusText.Text = "设备配置正在变化"; DrawPreview(); return; }
                var rows = _rows.ToArray();
                var results = new List<AxisStatus>();
                var sampledAt = new List<DateTime>();
                string error = null;
                foreach (var row in rows)
                {
                    DateTime began = DateTime.UtcNow;
                    try
                    {
                        var status = await Task.Run(() => row.Axis.ReadStatusAsync(CancellationToken.None));
                        DateTime finished = DateTime.UtcNow;
                        results.Add(finished - began <= TimeSpan.FromSeconds(3) ? status : null);
                        sampledAt.Add(finished);
                        if (finished - began > TimeSpan.FromSeconds(3)) error = row.Name + "：位置读取超时";
                    }
                    catch (Exception readError) { results.Add(null); sampledAt.Add(DateTime.UtcNow); error = row.Name + "：" + readError.GetBaseException().Message; }
                }
                if (!ReferenceEquals(_getRuntime(), runtime) || !ReferenceEquals(_getSession?.Invoke(), published) || !runtime.IsConnectionSessionCurrent(connection)
                    || runtime.SafetyObservationVersion != version || !ReferenceEquals(GroupSelector.SelectedItem, group))
                {
                    StopTrial("设备反馈已变化，预演已停止。");
                    foreach (var row in rows) row.SetFeedback(null);
                    StatusText.Text = "设备反馈未确认";
                    DrawPreview();
                    return;
                }
                var catalog = published?.TaskDevice?.Catalog ?? _getCatalog?.Invoke();
                bool unitChanged = false;
                for (int index = 0; index < rows.Length; index++)
                {
                    string unit = catalog?.Axes != null
                        && catalog.Axes.TryGetValue(rows[index].Name, out var axisInfo)
                        && string.Equals(axisInfo.ControllerId, group.Card.ControllerId, StringComparison.OrdinalIgnoreCase)
                        ? axisInfo.EngineeringUnit ?? "未确认" : "未确认";
                    if (!string.Equals(rows[index].Unit, unit, StringComparison.Ordinal)) unitChanged = true;
                    rows[index].Unit = unit;
                    bool fresh = DateTime.UtcNow - sampledAt[index] <= TimeSpan.FromSeconds(3);
                    rows[index].SetFeedback(fresh ? results[index] : null, sampledAt[index]);
                    if (!fresh) error = rows[index].Name + "：位置反馈已过期";
                }
                if (unitChanged) StopTrial("轴单位配置已变化，预演已停止。");
                if (rows.Any(row => row.Selected && !row.Observed.HasValue)) StopTrial("所选轴反馈未确认，预演已停止。");
                StatusText.Text = rows.Length == 0 ? "当前控制器未配置轴" : error == null && rows.All(row => row.Observed.HasValue) ? "轴反馈已读取" : "轴反馈未确认";
                string context = group.StepId == null ? _groupReadError : "仅引用任务工步轴组；预演使用本页输入，不修改任务。流程调试使用已读取的任务参数。";
                DetailText.Text = string.Join("。", new[] { context, error }.Where(value => !string.IsNullOrWhiteSpace(value)));
                if (_trial == null) DrawPreview();
                UpdateCommandAvailability();
            }
            catch (Exception error)
            {
                StopTrial("设备反馈读取失败，预演已停止。");
                foreach (var row in _rows) row.SetFeedback(null);
                StatusText.Text = "轴反馈未确认";
                DetailText.Text = "读取失败：" + error.GetBaseException().Message;
                TrialCanvas.Children.Clear(); TrialStatusText.Text = "轴反馈未确认，不能预览路径。";
                UpdateCommandAvailability();
            }
            finally
            {
                _sampling = false;
                // 采样中的禁用提示不能在读取结束后残留；命令入口仍会再次核对全部条件。
                UpdateCommandAvailability();
            }
        }

        private void GroupSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (AxesGrid == null) return;
            _trialResult = null;
            _lastExecutionPlans = null; _configuredTaskStart = null;
            StopTrial("轴组已变化，预演已停止。");
            foreach (var row in _rows) row.PropertyChanged -= AxisRow_Changed;
            _rows.Clear();
            if (GroupSelector.SelectedItem is InterpolationCard group)
            {
                if (group.StepId != null && KindSelector != null) KindSelector.SelectedIndex = 0;
                foreach (var axis in group.AxisNames == null ? group.Card.Axes : group.AxisNames.Select(name => group.Card.Axes.Single(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase))))
                {
                    var row = new InterpolationAxisRow(axis) { Selected = group.AxisNames != null };
                    row.PropertyChanged += AxisRow_Changed; _rows.Add(row);
                }
            }
            if (OpenStepButton != null) OpenStepButton.Visibility = (GroupSelector.SelectedItem as InterpolationCard)?.StepId != null
                ? Visibility.Visible : Visibility.Collapsed;
            if (SelectionColumn != null) SelectionColumn.IsReadOnly = (GroupSelector.SelectedItem as InterpolationCard)?.StepId != null;
            if (AxisChoices != null) AxisChoices.IsEnabled = (GroupSelector.SelectedItem as InterpolationCard)?.StepId == null;
            RefreshOutputChoices();
            ResetTaskDraftLink();
            DrawPreview();
            UpdateCommandAvailability();
        }

        private static InterpolationCard[] ReadGroups(MachineRuntime runtime, TaskMonitorSession session)
        {
            var result = new List<InterpolationCard>();
            if (session != null)
            {
                var library = session.Machine.ReadTaskLibrarySnapshot();
                var stationSnapshot = session.Machine.GetSnapshot();
                var catalog = session.TaskDevice.Catalog;
                result.AddRange(ReadTaskGroups(runtime, library,
                    stationSnapshot.Stations.Select(station => new KeyValuePair<string, string>(station.StationId, station.TaskId)))
                    .Where(group => group.AxisNames.All(name => catalog.Axes.TryGetValue(name, out var axis)
                        && string.Equals(axis.ControllerId, group.Card.ControllerId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(axis.EngineeringUnit, "mm", StringComparison.OrdinalIgnoreCase))));
            }
            result.AddRange(runtime.MotionCards.Cards.Select(card => new InterpolationCard(card)));
            return result.ToArray();
        }

        private static InterpolationCard[] ReadTaskGroups(MachineRuntime runtime, IReadOnlyDictionary<string, TaskDefinition> library,
            IEnumerable<KeyValuePair<string, string>> stations)
        {
            var result = new List<InterpolationCard>();
            foreach (var station in stations)
            {
                if (string.IsNullOrWhiteSpace(station.Value) || !library.ContainsKey(station.Value)) continue;
                var rows = TaskStepTree.Flatten(TaskStepTree.Build(station.Value, library)).ToArray();
                foreach (var row in rows.Where(item => item.Node is CoordinatedMoveNode || item.Node is CoordinatedPathNode))
                {
                    if (rows.Count(item => string.Equals(item.TaskId, row.TaskId, StringComparison.OrdinalIgnoreCase)
                        && string.Equals(item.Node.Id, row.Node.Id, StringComparison.OrdinalIgnoreCase)) != 1) continue;
                    var node = row.Node;
                    var names = node is CoordinatedPathNode path ? new[] { path.FirstAxis, path.SecondAxis }
                        : ((CoordinatedMoveNode)node).Targets.Select(target => target.AxisName).ToArray();
                    if (names.Length < 2 || names.Distinct(StringComparer.OrdinalIgnoreCase).Count() != names.Length) continue;
                    var cards = runtime.MotionCards.Cards.Where(card => names.All(name => card.Axes.Any(axis => string.Equals(axis.Name, name, StringComparison.OrdinalIgnoreCase)))).ToArray();
                    if (cards.Length != 1) continue;
                    var taskName = library.TryGetValue(row.TaskId, out var task) ? task.Name : row.TaskId;
                    result.Add(new InterpolationCard(cards[0], names, station.Key, row.TaskId, row.Node.Id,
                        station.Key + " · " + (taskName ?? row.TaskId) + " / " + (row.Node.Name ?? row.Node.Id)));
                }
            }
            return result.ToArray();
        }

        private void OpenStep_Click(object sender, RoutedEventArgs e)
        {
            var group = GroupSelector.SelectedItem as InterpolationCard;
            if (group?.StepId == null || _openStep == null || !ReferenceEquals(_publishedSession, _getSession?.Invoke())
                || !_openStep(group.StationId, group.TaskId, group.StepId))
                DetailText.Text = "原任务会话或工步已变化，请重新读取后定位。";
        }

        private void OpenTaskConfig_Click(object sender, RoutedEventArgs e)
        {
            if (_openTaskConfig == null) { DetailText.Text = "任务配置页面尚未接入。"; return; }
            _openTaskConfig();
        }

        private void InterpolationKind_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (CenterColumn == null || CircleDirection == null || CopyCenterButton == null) return;
            bool circle = KindSelector.SelectedIndex == 1;
            CenterColumn.Visibility = circle ? Visibility.Visible : Visibility.Collapsed;
            CircleDirection.Visibility = circle ? Visibility.Visible : Visibility.Collapsed;
            CopyCenterButton.Visibility = circle ? Visibility.Visible : Visibility.Collapsed;
            if (_loadingSegment) return;
            _trialResult = null;
            _lastExecutionPlans = null;
            StopTrial("运动类型已变化，预演已停止。");
            DrawPreview();
            UpdateCommandAvailability();
        }

        private void Direction_Changed(object sender, SelectionChangedEventArgs e)
        { if (_loadingSegment) return; _trialResult = null; _lastExecutionPlans = null; StopTrial("圆弧方向已变化，预演已停止。"); DrawPreview(); UpdateCommandAvailability(); }

        private void AxisRow_Changed(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(InterpolationAxisRow.Selected) && e.PropertyName != nameof(InterpolationAxisRow.Target)
                && e.PropertyName != nameof(InterpolationAxisRow.Center)) return;
            if (_loadingSegment) return;
            if (e.PropertyName == nameof(InterpolationAxisRow.Selected))
            {
                // 切换参与轴前提交参数表内的文本编辑；这里只改变草稿和可见行，不发运动命令。
                AxesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
                AxesGrid.CommitEdit(DataGridEditingUnit.Row, true);
                _selectedAxisView.Refresh();
            }
            _trialResult = null;
            _lastExecutionPlans = null;
            StopTrial("预演输入已变化，预演已停止。"); DrawPreview();
            UpdateCommandAvailability();
        }

        private async void StartInterpolation_Click(object sender, RoutedEventArgs e)
        {
            if (_isCommandRunning) return;
            AxesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            AxesGrid.CommitEdit(DataGridEditingUnit.Row, true);

            if (!CanIssueCoordinatedMotion(out string reason))
            {
                TrialStatusText.Text = reason;
                UpdateCommandAvailability();
                return;
            }

            var session = _publishedSession;
            var device = session.TaskDevice as MachineTaskDevice;
            var group = GroupSelector.SelectedItem as InterpolationCard;
            if (device == null || group == null)
            {
                TrialStatusText.Text = "任务会话或轴组未确认。";
                UpdateCommandAvailability();
                return;
            }

            _isCommandRunning = true;
            UpdateCommandAvailability();
            TrialStatusText.Text = "插补下发中…";
            try
            {
                _trialResult = null;
                var request = CaptureExecutionRequest();
                _lastExecutionPlans = CaptureDisplayedPlans();
                long identity = _runtime.CaptureOperatorPermission(IdentityPermission.Run);
                StopTrial("已开始设备轨迹执行，图形预演已停止。");
                OutputEventLog.Text = "实际执行记录：";
                var progress = new Progress<CoordinatedPathProgress>(item =>
                {
                    TrialStatusText.Text = "第 " + item.Segment + "/" + item.Total + " 段：" + item.Message;
                    OutputEventLog.Text += "\n第 " + item.Segment + " 段：" + item.Message;
                });
                await device.RunCoordinatedPathAsync(request, identity, CancellationToken.None, progress);
                _trialResult = request.Segments.Count + " 段轨迹执行完成；各段轴组到位、停稳及已配置输出回读均已确认。";
                TrialStatusText.Text = _trialResult;
                await RefreshFeedbackAsync();
            }
            catch (Exception error)
            {
                _trialResult = "轨迹未完成：" + error.GetBaseException().Message;
                TrialStatusText.Text = _trialResult;
                OutputEventLog.Text += "\n" + _trialResult;
            }
            finally
            {
                _isCommandRunning = false;
                UpdateCommandAvailability();
            }
        }

        private AxisMotionProfile ReadMotionProfile()
        {
            double ReadRequired(TextBox box, string name)
            {
                if (box == null || !double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                    || double.IsNaN(value) || double.IsInfinity(value) || value <= 0)
                    throw new InvalidOperationException("请填写有效的正数" + name + "，不会自动替换运动参数。");
                return value;
            }

            double speed = ReadRequired(PathSpeed, "路径速度");
            double acc = ReadRequired(PathAcceleration, "加速度");
            double dec = ReadRequired(PathDeceleration, "减速度");
            return new AxisMotionProfile(speed, acc, dec);
        }

        private CoordinatedPathRequest CaptureExecutionRequest()
        {
            var selected = _rows.Where(row => row.Selected).ToArray();
            if (selected.Length != 2) throw new InvalidOperationException("请选择两根轴。");
            if (_segments.Count == 0 && (StartOutputSelector.SelectedItem is string || EndOutputSelector.SelectedItem is string))
                throw new InvalidOperationException("请先添加轨迹段，输出事件才会生效。");
            var drafts = _segments.Count > 0 ? _segments.ToArray() : new[] { CaptureSegment() };
            if (drafts.Any(item => item == null)) throw new InvalidOperationException("路径草稿无效。");
            if (ReadPath(drafts, out string reason, true) == null) throw new InvalidOperationException(reason);
            double Number(string value) => double.Parse(value, NumberStyles.Float, CultureInfo.InvariantCulture);
            var segments = drafts.Select(item => new CoordinatedPathSegment((CoordinatedPathSegmentKind)item.Kind,
                Number(item.Targets[0]), Number(item.Targets[1]), item.Relative,
                item.Kind == 1 ? Number(item.Centers[0]) : 0, item.Kind == 1 ? Number(item.Centers[1]) : 0, item.Clockwise,
                item.StartOutput == null ? null : new CoordinatedPathOutput(item.StartOutput.Name, item.StartValue),
                item.EndOutput == null ? null : new CoordinatedPathOutput(item.EndOutput.Name, item.EndValue)));
            return new CoordinatedPathRequest((GroupSelector.SelectedItem as InterpolationCard)?.Card.ControllerId,
                selected[0].Name, selected[1].Name, segments, ReadMotionProfile(), _groupSafetyVersion,
                (_configuredTaskStart ?? _lastExecutionPlans?.FirstOrDefault()?.Start)?.X,
                (_configuredTaskStart ?? _lastExecutionPlans?.FirstOrDefault()?.Start)?.Y, ReadStartTolerance());
        }

        private GeometryPlan ReadGeometry(out string reason, PathSegment segment = null, Point? startOverride = null)
        {
            var selected = _rows.Where(row => row.Selected).ToArray();
            if (selected.Length != 2) { reason = "请选择两根轴预览路径。"; return null; }
            if (selected.Any(row => !string.Equals(row.Unit, "mm", StringComparison.OrdinalIgnoreCase)))
            { reason = "所选轴的毫米单位未确认，不能按同一比例预览。"; return null; }
            if (!IsCurrentFeedbackContext() || selected.Any(row => !row.Observed.HasValue
                || DateTime.UtcNow - row.SampleTime > TimeSpan.FromSeconds(3)))
            { reason = "请先读取有效的当前位置。"; return null; }
            if (segment != null && (!string.Equals(segment.Controller, (GroupSelector.SelectedItem as InterpolationCard)?.Card.ControllerId, StringComparison.OrdinalIgnoreCase)
                || !segment.Axes.SequenceEqual(selected.Select(row => row.Name), StringComparer.OrdinalIgnoreCase)))
            { reason = "路径轴组与当前所选轴不一致，请重新选择原轴组。"; return null; }
            bool relative = segment?.Relative ?? CoordinateModeSelector.SelectedIndex == 1;
            string targetX = segment?.Targets[0] ?? selected[0].Target, targetY = segment?.Targets[1] ?? selected[1].Target;
            if (!double.TryParse(targetX, NumberStyles.Float, CultureInfo.InvariantCulture, out double x)
                || !double.TryParse(targetY, NumberStyles.Float, CultureInfo.InvariantCulture, out double y)
                || double.IsNaN(x) || double.IsInfinity(x) || double.IsNaN(y) || double.IsInfinity(y))
            { reason = "请填写两个有效终点。"; return null; }
            var start = startOverride ?? new Point(selected[0].Observed.Value, selected[1].Observed.Value);
            var plan = new GeometryPlan { Start = start, End = relative ? new Point(start.X + x, start.Y + y) : new Point(x, y),
                Rapid = (segment?.Kind ?? KindSelector.SelectedIndex) == 2 };
            if (!Finite(plan.End.X - plan.Start.X) || !Finite(plan.End.Y - plan.Start.Y))
            { reason = "坐标范围过大，无法计算路径。"; return null; }
            if ((segment?.Kind ?? KindSelector.SelectedIndex) == 1)
            {
                if (!double.TryParse(segment?.Centers[0] ?? selected[0].Center, NumberStyles.Float, CultureInfo.InvariantCulture, out double cx)
                    || !double.TryParse(segment?.Centers[1] ?? selected[1].Center, NumberStyles.Float, CultureInfo.InvariantCulture, out double cy)
                    || double.IsNaN(cx) || double.IsInfinity(cx) || double.IsNaN(cy) || double.IsInfinity(cy))
                { reason = "请填写两个有效圆心坐标。"; return null; }
                if (relative) { cx += start.X; cy += start.Y; }
                plan.Center = new Point(cx, cy);
                double r0 = (plan.Start - plan.Center.Value).Length, r1 = (plan.End - plan.Center.Value).Length;
                if (!Finite(r0) || !Finite(r1) || r0 <= 1e-9 || Math.Abs(r0 - r1) > Math.Max(1e-6, r0 * 1e-6) || (plan.Start - plan.End).Length < 1e-9)
                { reason = "圆弧起点、终点和圆心不构成有效圆弧。"; return null; }
                plan.Radius = r0;
                plan.StartAngle = Math.Atan2(plan.Start.Y - cy, plan.Start.X - cx);
                double endAngle = Math.Atan2(plan.End.Y - cy, plan.End.X - cx);
                plan.Clockwise = segment?.Clockwise ?? DirectionSelector.SelectedIndex != 1;
                plan.Delta = ((plan.Clockwise ? plan.StartAngle - endAngle : endAngle - plan.StartAngle) + Math.PI * 2) % (Math.PI * 2);
            }
            var samples = Enumerable.Range(0, 65).Select(index => plan.At(index / 64.0)).ToArray();
            if (samples.Any(point => !Finite(point.X) || !Finite(point.Y))
                || !Finite(samples.Max(point => point.X) - samples.Min(point => point.X))
                || !Finite(samples.Max(point => point.Y) - samples.Min(point => point.Y)))
            { reason = "坐标范围过大，无法计算路径。"; return null; }
            reason = null; return plan;
        }

        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        private bool IsCurrentFeedbackContext()
        {
            return _runtime != null && ReferenceEquals(_getRuntime(), _runtime)
                && ReferenceEquals(_getSession?.Invoke(), _publishedSession)
                && _groupSafetyVersion >= 0 && _runtime.SafetyObservationVersion == _groupSafetyVersion
                && _runtime.IsConnectionSessionCurrent(_connection)
                && GroupSelector.SelectedItem is InterpolationCard group && group.Card.IsConnected;
        }

        private List<GeometryPlan> ReadPath(IEnumerable<PathSegment> segments, out string reason, bool validateOutputs = false)
        {
            var plans = new List<GeometryPlan>();
            List<OutputReference> outputs = null;
            var segmentList = segments.ToArray();
            if (validateOutputs && segmentList.Any(item => item.StartOutput != null || item.EndOutput != null))
            {
                try { outputs = ReadCurrentOutputs(); }
                catch (Exception error) { reason = "输出映射读取失败：" + error.GetBaseException().Message; return null; }
            }
            Point? start = _configuredTaskStart ?? _lastExecutionPlans?.FirstOrDefault()?.Start;
            foreach (var segment in segmentList)
            {
                if (validateOutputs && (segment.StartOutput != null || segment.EndOutput != null)
                    && (!ReferenceEquals(segment.OutputRuntime, _runtime) || segment.OutputConnection != _connection
                        || !ReferenceEquals(segment.OutputSession, _publishedSession) || segment.OutputVersion != _groupSafetyVersion
                        || !ReferenceEquals(segment.OutputCatalog, CurrentCatalog())
                        || !OutputStillValid(segment.StartOutput, outputs) || !OutputStillValid(segment.EndOutput, outputs)))
                { reason = "第 " + (plans.Count + 1) + " 段：输出映射或工程已变化，请重新选择输出。"; return null; }
                var plan = ReadGeometry(out reason, segment, start);
                if (plan == null) { reason = "第 " + (plans.Count + 1) + " 段：" + reason; return null; }
                plans.Add(plan); segment.Number = plans.Count.ToString(CultureInfo.InvariantCulture);
                segment.ResolvedEnd = plan.End.X.ToString("G6", CultureInfo.InvariantCulture) + ", " + plan.End.Y.ToString("G6", CultureInfo.InvariantCulture);
                start = plan.End;
            }
            reason = null; return plans;
        }

        private void DrawPreview()
        {
            if (TrialCanvas == null || TrialStatusText == null || KindSelector == null || CoordinateModeSelector == null) return;
            if (_isCommandRunning) return;
            if (_lastExecutionPlans != null)
            {
                DrawPlans(_lastExecutionPlans, null);
                TrialStatusText.Text = "上次执行路径 · " + (_trialResult ?? "执行记录");
                return;
            }
            List<GeometryPlan> plans;
            string reason;
            for (int i = 0; i < _segments.Count; i++) _segments[i].Number = (i + 1).ToString(CultureInfo.InvariantCulture);
            if (_segments.Count > 0) plans = ReadPath(_segments, out reason);
            else
            {
                var plan = ReadGeometry(out reason);
                plans = plan == null ? null : new List<GeometryPlan> { plan };
            }
            if (plans == null || plans.Count == 0)
            {
                foreach (var segment in _segments) segment.ResolvedEnd = "未确认";
                TrialCanvas.Children.Clear(); TrialStatusText.Text = reason; return;
            }
            DrawPlans(plans, null);
            TrialStatusText.Text = _trialResult ?? (_segments.Count > 0
                ? "显示已添加的 " + _segments.Count + " 段轨迹。" : "当前单段预览，仅画图。");
        }

        private void StartTrial_Click(object sender, RoutedEventArgs e)
        {
            AxesGrid.CommitEdit(DataGridEditingUnit.Cell, true); AxesGrid.CommitEdit(DataGridEditingUnit.Row, true);
            string reason = null;
            var plans = _segments.Count > 0 ? ReadPath(_segments, out reason, true) : null;
            if (_segments.Count == 0)
            {
                if (StartOutputSelector.SelectedItem is string || EndOutputSelector.SelectedItem is string)
                { TrialStatusText.Text = "请先添加轨迹段，输出事件才会生效。"; return; }
                var plan = ReadGeometry(out reason);
                plans = plan == null ? null : new List<GeometryPlan> { plan };
            }
            if (plans == null || plans.Count == 0) { TrialStatusText.Text = reason; return; }
            _trialResult = null; _trialPlans = plans; _trial = plans[0]; _trialStarted = DateTime.UtcNow;
            _trialEvents = BuildPreviewEvents(); _nextTrialEvent = 0; OutputEventLog.Text = "";
            RecordPreviewEvents(0); _trialTimer.Start();
            DrawPlans(plans, 0); TrialStatusText.Text = "预演中：只移动图形，不下发设备运动。";
        }

        private void TrialTimer_Tick(object sender, EventArgs e)
        {
            if (_trial == null || _trialPlans == null) return;
            double progress = Math.Min(1, Math.Max(0, (DateTime.UtcNow - _trialStarted).TotalSeconds / (2 * _trialPlans.Count)));
            RecordPreviewEvents(progress);
            DrawPlans(_trialPlans, progress);
            if (progress >= 1) { _trialTimer.Stop(); _trial = null; _trialPlans = null; _trialResult = "预演完成；未发送设备动作。"; TrialStatusText.Text = _trialResult; }
        }

        private void StopTrial_Click(object sender, RoutedEventArgs e) { StopTrial("预演已停止；未发送设备动作。"); }
        /// <summary>现场停止请求可同时清除本页动画；不替代设备的受控停止通道。</summary>
        public void StopPreview() { StopTrial("现场停止已请求；图形预演已停止。"); }
        private void StopTrial(string message)
        {
            if (_trial == null) return;
            _trialTimer?.Stop(); _trial = null; _trialPlans = null; _trialResult = message;
            if (TrialStatusText != null) TrialStatusText.Text = message;
        }

        private void DrawPlans(IReadOnlyList<GeometryPlan> plans, double? progress)
        {
            TrialCanvas.Children.Clear();
            var points = plans.SelectMany(plan => Enumerable.Range(0, 65).Select(index => plan.At(index / 64.0))).ToArray();
            double minX = points.Min(point => point.X), maxX = points.Max(point => point.X);
            double minY = points.Min(point => point.Y), maxY = points.Max(point => point.Y);
            double scale = Math.Min(200 / Math.Max(maxX - minX, 1), 120 / Math.Max(maxY - minY, 1));
            Point Screen(Point point) => new Point(20 + (point.X - minX) * scale, 140 - (point.Y - minY) * scale);
            foreach (var plan in plans)
            {
                var line = new Polyline { Stroke = Brushes.RoyalBlue, StrokeThickness = 2 };
                if (plan.Rapid) line.StrokeDashArray = new DoubleCollection { 4, 3 };
                foreach (var point in Enumerable.Range(0, 65).Select(index => plan.At(index / 64.0))) line.Points.Add(Screen(point));
                TrialCanvas.Children.Add(line);
            }
            void Dot(Point point, Brush color, double size)
            {
                var dot = new Ellipse { Width = size, Height = size, Fill = color };
                var location = Screen(point); Canvas.SetLeft(dot, location.X - size / 2); Canvas.SetTop(dot, location.Y - size / 2);
                TrialCanvas.Children.Add(dot);
            }
            Dot(plans[0].Start, Brushes.SeaGreen, 7); Dot(plans[plans.Count - 1].End, Brushes.DarkOrange, 7);
            for (int i = 0; i < Math.Min(plans.Count, _segments.Count); i++)
            {
                if (_segments[i].StartOutput != null) Dot(plans[i].Start, Brushes.DarkViolet, 5);
                if (_segments[i].EndOutput != null) Dot(plans[i].End, Brushes.MediumVioletRed, 5);
            }
            if (progress.HasValue)
            {
                double position = progress.Value * plans.Count;
                int index = Math.Min(plans.Count - 1, (int)position);
                Dot(plans[index].At(Math.Min(1, position - index)), Brushes.Crimson, 9);
            }
        }

        private sealed class GeometryPlan
        {
            internal Point Start, End;
            internal Point? Center;
            internal double Radius, StartAngle, Delta;
            internal bool Clockwise, Rapid;
            internal Point At(double progress)
            {
                if (!Center.HasValue) return new Point(Start.X + (End.X - Start.X) * progress, Start.Y + (End.Y - Start.Y) * progress);
                double angle = StartAngle + (Clockwise ? -1 : 1) * Delta * progress;
                return new Point(Center.Value.X + Radius * Math.Cos(angle), Center.Value.Y + Radius * Math.Sin(angle));
            }
        }

        private sealed class PathSegment : INotifyPropertyChanged
        {
            private string _number, _resolvedEnd;
            public event PropertyChangedEventHandler PropertyChanged;
            public string Number { get => _number; set { if (_number == value) return; _number = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Number))); } }
            public string ResolvedEnd { get => _resolvedEnd; set { if (_resolvedEnd == value) return; _resolvedEnd = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ResolvedEnd))); } }
            internal OutputReference StartOutput, EndOutput;
            internal bool StartValue, EndValue;
            internal MachineRuntime OutputRuntime;
            internal Guid? OutputConnection;
            internal TaskMonitorSession OutputSession;
            internal long OutputVersion;
            internal TaskResourceCatalog OutputCatalog;
            public string EventText => string.Join("；", new[] {
                StartOutput == null ? null : "起点 " + StartOutput.Name + " " + (StartValue ? "ON" : "OFF"),
                EndOutput == null ? null : "终点 " + EndOutput.Name + " " + (EndValue ? "ON" : "OFF") }.Where(value => value != null));
            internal string Controller;
            internal string[] Axes, Targets, Centers;
            internal int Kind;
            internal bool Relative, Clockwise;
            public string KindText => Kind == 1 ? "圆弧" : Kind == 2 ? "空移" : "直线";
            public string ModeText => Relative ? "相对位移" : "绝对坐标";
            public string TargetText => string.Join(", ", Targets);
            public string CenterText => Kind == 1 ? string.Join(", ", Centers) + (Clockwise ? " · 顺时针" : " · 逆时针") : "—";
        }

        private PathSegment CaptureSegment()
        {
            var selected = _rows.Where(row => row.Selected).ToArray();
            if (selected.Length != 2) { TrialStatusText.Text = "请选择两根轴编辑路径。"; return null; }
            return new PathSegment { Controller = (GroupSelector.SelectedItem as InterpolationCard)?.Card.ControllerId,
                Axes = selected.Select(row => row.Name).ToArray(), Targets = selected.Select(row => row.Target).ToArray(),
                Centers = selected.Select(row => row.Center).ToArray(), Kind = KindSelector.SelectedIndex,
                Relative = CoordinateModeSelector.SelectedIndex == 1, Clockwise = DirectionSelector.SelectedIndex != 1,
                StartOutput = SelectedOutput(StartOutputSelector), EndOutput = SelectedOutput(EndOutputSelector),
                StartValue = StartOutputStateSelector.SelectedIndex == 0, EndValue = EndOutputStateSelector.SelectedIndex == 0,
                OutputRuntime = _runtime, OutputConnection = _connection, OutputSession = _publishedSession,
                OutputVersion = _groupSafetyVersion, OutputCatalog = CurrentCatalog() };
        }

        private void AddSegment_Click(object sender, RoutedEventArgs e)
        {
            AxesGrid.CommitEdit(DataGridEditingUnit.Cell, true); AxesGrid.CommitEdit(DataGridEditingUnit.Row, true);
            PathSegment segment;
            try { segment = CaptureSegment(); }
            catch (Exception error) { TrialStatusText.Text = error.GetBaseException().Message; return; }
            if (segment == null) return;
            var candidate = _segments.Concat(new[] { segment }).ToArray();
            if (ReadPath(candidate, out string reason, true) == null) { TrialStatusText.Text = reason; return; }
            StopTrial("路径已变化，预演已停止。"); _segments.Add(segment); SegmentsGrid.SelectedIndex = -1;
            StartOutputSelector.SelectedIndex = 0; EndOutputSelector.SelectedIndex = 0; DrawPreview();
        }

        private void UpdateSegment_Click(object sender, RoutedEventArgs e)
        {
            int index = SegmentsGrid.SelectedIndex;
            if (index < 0) { TrialStatusText.Text = "请选择要修改的段。"; return; }
            AxesGrid.CommitEdit(DataGridEditingUnit.Cell, true); AxesGrid.CommitEdit(DataGridEditingUnit.Row, true);
            PathSegment segment;
            try { segment = CaptureSegment(); }
            catch (Exception error) { TrialStatusText.Text = error.GetBaseException().Message; return; }
            if (segment == null) return;
            var candidate = _segments.ToArray(); candidate[index] = segment;
            if (ReadPath(candidate.Take(index + 1), out string reason, true) == null) { TrialStatusText.Text = reason; return; }
            StopTrial("路径已变化，预演已停止。"); _segments[index] = segment; SegmentsGrid.SelectedIndex = index; DrawPreview();
        }

        private void SegmentsGrid_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateSegmentEditorState();
            if (!(SegmentsGrid?.SelectedItem is PathSegment segment) || KindSelector == null || CoordinateModeSelector == null) return;
            var selected = _rows.Where(row => row.Selected).ToArray();
            if (selected.Length != 2 || !segment.Axes.SequenceEqual(selected.Select(row => row.Name), StringComparer.OrdinalIgnoreCase)) return;
            _loadingSegment = true;
            try
            {
                KindSelector.SelectedIndex = segment.Kind; CoordinateModeSelector.SelectedIndex = segment.Relative ? 1 : 0;
                DirectionSelector.SelectedIndex = segment.Clockwise ? 0 : 1;
                for (int i = 0; i < 2; i++) { selected[i].Target = segment.Targets[i]; selected[i].Center = segment.Centers[i]; }
                ShowSegmentOutput(StartOutputSelector, segment.StartOutput);
                ShowSegmentOutput(EndOutputSelector, segment.EndOutput);
                StartOutputStateSelector.SelectedIndex = segment.StartValue ? 0 : 1;
                EndOutputStateSelector.SelectedIndex = segment.EndValue ? 0 : 1;
            }
            finally { _loadingSegment = false; }
        }

        /// <summary>复用段集合及当前选择显示编辑位置；无段时不占据一张空列表。</summary>
        private void UpdateSegmentEditorState()
        {
            if (SegmentEditorHeading == null || SegmentsGrid == null || SegmentsCard == null || UpdateSegmentButton == null) return;
            int index = SegmentsGrid.SelectedIndex;
            bool selected = index >= 0 && index < _segments.Count;
            SegmentEditorHeading.Text = selected ? "编辑第 " + (index + 1) + " 段" : "添加第 " + (_segments.Count + 1) + " 段";
            SegmentsCard.Visibility = _segments.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            UpdateSegmentButton.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            UpdateSegmentButton.IsEnabled = !_isCommandRunning;
            MoveSegmentUpButton.IsEnabled = !_isCommandRunning && selected && index > 0;
            MoveSegmentDownButton.IsEnabled = !_isCommandRunning && selected && index < _segments.Count - 1;
            CopySegmentButton.IsEnabled = DeleteSegmentButton.IsEnabled = !_isCommandRunning && selected;
        }

        private void MoveSegmentUp_Click(object sender, RoutedEventArgs e) { MoveSegment(-1); }
        private void MoveSegmentDown_Click(object sender, RoutedEventArgs e) { MoveSegment(1); }
        private void MoveSegment(int offset)
        {
            int index = SegmentsGrid.SelectedIndex, next = index + offset;
            if (index < 0 || next < 0 || next >= _segments.Count) return;
            StopTrial("路径已变化，预演已停止。"); _segments.Move(index, next); SegmentsGrid.SelectedIndex = next; DrawPreview();
        }
        private void DeleteSegment_Click(object sender, RoutedEventArgs e)
        {
            int index = SegmentsGrid.SelectedIndex; if (index < 0) return;
            StopTrial("路径已变化，预演已停止。"); _segments.RemoveAt(index); DrawPreview();
        }
        private void CopySegment_Click(object sender, RoutedEventArgs e)
        {
            if (!(SegmentsGrid.SelectedItem is PathSegment source)) { TrialStatusText.Text = "请选择要复制的段。"; return; }
            int index = SegmentsGrid.SelectedIndex + 1;
            var copy = new PathSegment { Controller = source.Controller, Axes = (string[])source.Axes.Clone(), Targets = (string[])source.Targets.Clone(),
                Centers = (string[])source.Centers.Clone(), Kind = source.Kind, Relative = source.Relative, Clockwise = source.Clockwise,
                StartOutput = source.StartOutput, EndOutput = source.EndOutput, StartValue = source.StartValue, EndValue = source.EndValue,
                OutputRuntime = source.OutputRuntime, OutputConnection = source.OutputConnection, OutputSession = source.OutputSession,
                OutputVersion = source.OutputVersion, OutputCatalog = source.OutputCatalog };
            StopTrial("路径已变化，预演已停止。"); _segments.Insert(index, copy); SegmentsGrid.SelectedIndex = index; DrawPreview();
        }
        private sealed class OutputReference
        {
            internal string Name, Controller;
            internal int Channel;
            internal bool ActiveHigh;
        }
        private sealed class PreviewEvent
        {
            internal double Progress;
            internal string Description;
        }
        private TaskResourceCatalog CurrentCatalog() => _publishedSession?.TaskDevice?.Catalog ?? _getCatalog?.Invoke();
        private List<OutputReference> ReadCurrentOutputs()
        {
            if (!IsCurrentFeedbackContext()) throw new InvalidOperationException("工程或连接未确认，不能使用输出事件。");
            var catalog = CurrentCatalog();
            var mappings = _getOutputs?.Invoke();
            if (catalog == null || mappings == null) throw new InvalidOperationException("输出映射未读取，请检查当前工程。");
            var group = (InterpolationCard)GroupSelector.SelectedItem;
            var result = new List<OutputReference>();
            foreach (var item in mappings)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Name) || string.IsNullOrWhiteSpace(item.ControllerId) || item.Channel < 0)
                    throw new InvalidOperationException("输出映射包含无效记录。");
                if (!catalog.Outputs.Contains(item.Name, StringComparer.OrdinalIgnoreCase)) continue;
                if (!string.Equals(item.ControllerId, group.Card.ControllerId, StringComparison.OrdinalIgnoreCase)) continue;
                if (result.Any(x => string.Equals(x.Name, item.Name, StringComparison.OrdinalIgnoreCase) || x.Channel == item.Channel))
                    throw new InvalidOperationException("输出映射名称或通道重复：" + item.Name);
                result.Add(new OutputReference { Name = item.Name, Controller = item.ControllerId, Channel = item.Channel, ActiveHigh = item.ActiveHigh });
            }
            return result;
        }
        private static bool OutputStillValid(OutputReference saved, List<OutputReference> current)
        {
            return saved == null || (current != null && current.Any(item => string.Equals(item.Name, saved.Name, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.Controller, saved.Controller, StringComparison.OrdinalIgnoreCase)
                && item.Channel == saved.Channel && item.ActiveHigh == saved.ActiveHigh));
        }
        private void RefreshOutputChoices()
        {
            if (StartOutputSelector == null || EndOutputSelector == null) return;
            string first = StartOutputSelector.SelectedItem as string, second = EndOutputSelector.SelectedItem as string;
            try
            {
                _availableOutputs = ReadCurrentOutputs();
                OutputOptionsStatus.Text = _availableOutputs.Count == 0 ? "当前轴组控制器没有已配置的逻辑输出。" : "可选择当前轴组控制器已配置的逻辑输出。";
            }
            catch (Exception error)
            {
                _availableOutputs = new List<OutputReference>();
                OutputOptionsStatus.Text = "输出不可用：" + error.GetBaseException().Message;
            }
            SetOutputChoices(StartOutputSelector, first);
            SetOutputChoices(EndOutputSelector, second);
        }
        private void SetOutputChoices(ComboBox selector, string selected)
        {
            var names = _availableOutputs.Select(item => item.Name).ToList();
            if (!string.IsNullOrEmpty(selected) && !names.Contains(selected, StringComparer.OrdinalIgnoreCase)) names.Add(selected);
            var choices = new List<object> { new ComboBoxItem { Content = NoOutput } };
            choices.AddRange(names.Cast<object>());
            selector.ItemsSource = choices;
            if (string.IsNullOrEmpty(selected)) selector.SelectedIndex = 0;
            else selector.SelectedItem = selected;
        }
        private void ShowSegmentOutput(ComboBox selector, OutputReference output)
        { SetOutputChoices(selector, output?.Name); }
        private OutputReference SelectedOutput(ComboBox selector)
        {
            string name = selector.SelectedItem as string;
            if (string.IsNullOrWhiteSpace(name)) return null;
            var value = _availableOutputs.SingleOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            if (value == null) throw new InvalidOperationException("输出引用已失效，请重新选择：" + name);
            return value;
        }
        private List<PreviewEvent> BuildPreviewEvents()
        {
            var events = new List<PreviewEvent>();
            for (int i = 0; i < _segments.Count; i++)
            {
                var segment = _segments[i];
                if (segment.StartOutput != null) events.Add(new PreviewEvent { Progress = (double)i / _segments.Count,
                    Description = "第 " + (i + 1) + " 段起点：" + segment.StartOutput.Name + " " + (segment.StartValue ? "ON" : "OFF") });
                if (segment.EndOutput != null) events.Add(new PreviewEvent { Progress = (double)(i + 1) / _segments.Count,
                    Description = "第 " + (i + 1) + " 段终点：" + segment.EndOutput.Name + " " + (segment.EndValue ? "ON" : "OFF") });
            }
            return events;
        }
        private void RecordPreviewEvents(double progress)
        {
            while (_trialEvents != null && _nextTrialEvent < _trialEvents.Count && _trialEvents[_nextTrialEvent].Progress <= progress)
            {
                if (OutputEventLog.Text.Length > 0) OutputEventLog.Text += "\n";
                OutputEventLog.Text += _trialEvents[_nextTrialEvent++].Description;
            }
            if (progress >= 1 && OutputEventLog.Text.Length == 0) OutputEventLog.Text = "本路径没有输出事件。";
        }

        private void CoordinateMode_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (CenterColumn == null || CoordinateModeSelector == null) return;
            CenterColumn.Header = CoordinateModeSelector.SelectedIndex == 1 ? "圆心偏移" : "圆心坐标";
            if (TargetColumn != null) TargetColumn.Header = CoordinateModeSelector.SelectedIndex == 1 ? "终点位移" : "终点坐标";
            if (_loadingSegment) return;
            _trialResult = null; _lastExecutionPlans = null; StopTrial("坐标模式已变化，预演已停止。"); DrawPreview();
        }

        private void CopyTarget_Click(object sender, RoutedEventArgs e) { CopyCurrent(false); }
        private void CopyCenter_Click(object sender, RoutedEventArgs e) { CopyCurrent(true); }
        private async void RefreshFeedback_Click(object sender, RoutedEventArgs e) { await RefreshFeedbackAsync(); RefreshOutputChoices(); }
        private void CopyCurrent(bool center)
        {
            AxesGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            AxesGrid.CommitEdit(DataGridEditingUnit.Row, true);
            var selected = _rows.Where(row => row.Selected).ToArray();
            if (center && selected.Length != 2) { DetailText.Text = "圆弧须选择两根轴后取圆心。"; return; }
            if (selected.Length != 2) { DetailText.Text = "请选择两根轴。"; return; }
            if (!IsCurrentFeedbackContext()
                || selected.Any(row => !row.Observed.HasValue || DateTime.UtcNow - row.SampleTime > TimeSpan.FromSeconds(3)))
            { DetailText.Text = "所选轴的位置反馈未知或已过期，请等待重新读取。"; return; }
            Point origin = new Point(selected[0].Observed.Value, selected[1].Observed.Value);
            if (CoordinateModeSelector.SelectedIndex == 1 && _segments.Count > 0)
            {
                int count = SegmentsGrid.SelectedIndex >= 0 ? SegmentsGrid.SelectedIndex : _segments.Count;
                var prefix = ReadPath(_segments.Take(count), out string reason);
                if (prefix == null) { DetailText.Text = reason; return; }
                if (prefix.Count > 0) origin = prefix[prefix.Count - 1].End;
            }
            for (int i = 0; i < selected.Length; i++)
            {
                var row = selected[i];
                double position = row.Observed.Value;
                if (CoordinateModeSelector.SelectedIndex == 1) position -= i == 0 ? origin.X : origin.Y;
                string value = position.ToString("G17", CultureInfo.InvariantCulture);
                if (center) row.Center = value; else row.Target = value;
            }
            DetailText.Text = (center ? "已将当前反馈填入圆心。" : "已将当前反馈填入目标。") + "取点只填写草稿，尚未发出设备动作。";
        }

        private sealed class InterpolationCard
        {
            public InterpolationCard(IMotionCard card) { Card = card; }
            public InterpolationCard(IMotionCard card, string[] axisNames, string stationId, string taskId, string stepId, string name)
            { Card = card; AxisNames = axisNames; StationId = stationId; TaskId = taskId; StepId = stepId; Name = name; }
            public IMotionCard Card { get; }
            public string[] AxisNames { get; }
            public string StationId { get; }
            public string TaskId { get; }
            public string StepId { get; }
            public string Name { get; }
            public string DisplayName => Name ?? Card.ControllerId + " · 自选同卡轴";
            // 页内下拉的收起模板使用对象文本，不能把内部类型名展示给操作员。
            public override string ToString() => DisplayName;
        }
    }

    /// <summary>只承载显示和编辑草稿，不保存工程配置，也不改变轴状态。</summary>
    public sealed class InterpolationAxisRow : INotifyPropertyChanged
    {
        private bool _selected;
        private string _unit = "未确认", _position = "未知", _target = "", _center = "";
        internal InterpolationAxisRow(IAxis axis) { Axis = axis; }
        internal IAxis Axis { get; }
        internal double? Observed { get; private set; }
        internal DateTime SampleTime { get; private set; }
        public string Name => Axis.Name;
        public bool Selected { get => _selected; set { _selected = value; Changed(nameof(Selected)); } }
        public string Unit { get => _unit; set { _unit = value; Changed(nameof(Unit)); } }
        public string Position { get => _position; private set { _position = value; Changed(nameof(Position)); } }
        public string Target { get => _target; set { _target = value; Changed(nameof(Target)); } }
        public string Center { get => _center; set { _center = value; Changed(nameof(Center)); } }
        internal void SetFeedback(AxisStatus status, DateTime? sampleTime = null)
        {
            Observed = status != null && !double.IsNaN(status.Position) && !double.IsInfinity(status.Position) ? status.Position : (double?)null;
            SampleTime = sampleTime ?? DateTime.UtcNow;
            Position = Observed.HasValue ? Observed.Value.ToString("G17", CultureInfo.InvariantCulture) : "未知";
        }
        public event PropertyChangedEventHandler PropertyChanged;
        private void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }
}
