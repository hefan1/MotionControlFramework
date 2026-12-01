using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Monitoring;
using MotionControl.TaskEngine.Wpf.Simulation;

namespace MotionControl.TaskEngine.Wpf.Views
{
    /// <summary>只读运行监控页；界面刷新只读取快照，不推进设备动作。</summary>
    public partial class TaskMonitorView : UserControl
    {
        /// <summary>本页处理提示跟随主窗口语言。</summary>
        private bool _guidanceEnglish;
        /// <summary>正式 Host 隐藏内部路径，但仍显示故障与资源状态提示。</summary>
        private bool _hideSourcePath;
        /// <summary>提供当前任务定义、设备端口和整机状态的监控会话。</summary>
        private readonly TaskMonitorSession _session;
        /// <summary>Host 用于确认该任务仍属于当前连接和控制入口的只读查询。</summary>
        private Func<bool> _sessionValidityProvider;
        /// <summary>本次刷新确认的会话身份状态；未确认时保留步骤供核查。</summary>
        private bool _sessionIdentityCurrent = true;
        /// <summary>稳定的工位行集合。</summary>
        private readonly ObservableCollection<TaskStationRow> _stations = new ObservableCollection<TaskStationRow>();
        /// <summary>当前工位定义树；同工位切换请求任务时也要重建。</summary>
        private IReadOnlyList<TaskStepRow> _steps = new TaskStepRow[0];
        private string _viewedTaskId;
        /// <summary>用于关联资源和工位的最新整机快照。</summary>
        private TaskMachineSnapshot _snapshot;
        /// <summary>页面显示时刷新，卸载后停止。</summary>
        private readonly DispatcherTimer _timer;
        /// <summary>区分跟随选择与用户手动选择。</summary>
        private bool _following;
        /// <summary>最近一次步骤选择是否由现场人员输入触发。</summary>
        private bool _operatorSelectionPending;
        /// <summary>故障定位后，首次恢复运行时自动回到当前工步。</summary>
        private bool _followAfterFaultRecovery;
        /// <summary>标记代码正在更新跟随复选框，避免覆盖操作员的恢复选择。</summary>
        private bool _updatingFollowBox;
        /// <summary>当前显示详情的稳定步骤行。</summary>
        private TaskStepRow _selected;
        /// <summary>防止刷新失败后继续把旧数据称为当前状态。</summary>
        private bool _refreshFailed;
        /// <summary>保持无法关联工位的报警提示，避免定时刷新立即覆盖。</summary>
        private TaskMachineFault _unlocatedFault;
        /// <summary>请求 Host 定位关联配置；示例模式不跳转现场同名对象。</summary>
        public event EventHandler<TaskReferenceEventArgs> ReferenceRequested;

        /// <summary>独立窗口有自己的页边距，嵌入正式工位页时由容器提供边距。</summary>
        public Thickness ContentPadding { get => MonitorContent.Margin; set => MonitorContent.Margin = value; }

        /// <summary>创建监控页；构造和定时刷新均不启动任务。</summary>
        public TaskMonitorView(TaskMonitorSession session)
        {
            _session = session ?? throw new ArgumentNullException(nameof(session));
            InitializeComponent();
            UpdateStationColumnHeaders();
            StationsGrid.ItemsSource = _stations;
            InitializeStationFilters();
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
            _timer.Tick += RefreshTick;
            Loaded += View_Loaded;
            Unloaded += View_Unloaded;
        }

        /// <summary>接入 Host 的会话有效性查询；失效只改变显示，不关闭或控制会话。</summary>
        public void SetSessionValidityProvider(Func<bool> provider)
        {
            _sessionValidityProvider = provider;
            Refresh();
        }

        /// <summary>由正式 Host 将来源路径收纳到诊断区，保留监控刷新时间。</summary>
        public void HideSourcePath()
        {
            _hideSourcePath = true;
            Refresh();
        }

        /// <summary>窗口变化时保留工位运行和流程调试各自的阅读顺序。</summary>
        private void TaskRunWorkspace_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateWorkspaceLayout(e.NewSize.Width);
        }

        /// <summary>流程调试宽屏为工位、步骤、详情三列；窄屏按同一顺序排列。</summary>
        private void UpdateWorkspaceLayout(double width)
        {
            bool narrow = width < (_showStepDebug ? 1050 : 700);
            bool showMiddle = _showStepDebug && !narrow;
            TaskStationColumn.Width = new GridLength(_showStepDebug && !narrow ? 0.8 : 1.23, GridUnitType.Star);
            TaskFirstGapColumn.Width = new GridLength(narrow ? 0 : 12);
            TaskStepsColumn.Width = showMiddle ? new GridLength(1.1, GridUnitType.Star) : new GridLength(0);
            TaskSecondGapColumn.Width = new GridLength(showMiddle ? 12 : 0);
            TaskDetailsColumn.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            Grid.SetColumn(TaskStationStatusCard, narrow ? 0 : 4);
            Grid.SetRow(TaskStationStatusCard, narrow ? (_showStepDebug ? 3 : 2) : 1);
            TaskStationStatusCard.Margin = narrow ? new Thickness(0, 8, 0, 0) : new Thickness(0);
            Grid.SetColumn(TaskFlowExpander, showMiddle ? 2 : 0);
            Grid.SetColumnSpan(TaskFlowExpander, showMiddle || narrow ? 1 : 5);
            Grid.SetRow(TaskFlowExpander, _showStepDebug ? (narrow ? 2 : 1) : 3);
            TaskFlowExpander.Margin = showMiddle ? new Thickness(0) : new Thickness(0, _showStepDebug ? 8 : 12, 0, 0);
            TaskStepsCard.Height = _showStepDebug ? 465 : 325;
            StationStatusScroll.MaxHeight = _showStepDebug ? 650 : 396;
        }

        /// <summary>按唯一工位标识或名称定位实际工位，并显示该工位的故障或当前活动步骤。</summary>
        public bool FocusStationByName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return false;
            // 先验证来源，未知或重名时不让 Refresh 的默认选择改变操作员正在查看的对象。
            var source = _session.Machine.GetSnapshot();
            var candidates = source.Stations.ToList();
            if (source.Initialization != null) candidates.Add(source.Initialization);
            var matches = candidates.Where(station => string.Equals(station.StationId, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count == 0)
                matches = candidates.Where(station => string.Equals(station.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1) return false;
            Refresh();
            if (_refreshFailed || !_sessionIdentityCurrent || _snapshot == null) return false;

            TaskStationRow selectedStation = _stations.FirstOrDefault(row => row.Id == matches[0].StationId);
            if (selectedStation == null) return false;
            ShowStationForNavigation(selectedStation);
            _unlocatedFault = null;
            StationsGrid.SelectedItem = selectedStation;
            StationsGrid.ScrollIntoView(selectedStation);
            SetFollowExecution(true);
            RefreshSteps();
            var faults = _snapshot.Faults.Where(fault => string.Equals(fault.Source, selectedStation.Id, StringComparison.OrdinalIgnoreCase)
                || string.Equals(fault.Source, selectedStation.Name, StringComparison.OrdinalIgnoreCase)).ToList();
            TaskMachineFault faultForStation = faults.FirstOrDefault();
            var failed = faultForStation?.Error == null ? null : TaskStepTree.Flatten(_steps)
                .FirstOrDefault(step => step.Snapshot?.ExecutionId == faultForStation.Error.ExecutionId);
            if (failed == null)
                failed = TaskStepTree.Flatten(_steps).FirstOrDefault(step => step.Snapshot?.State == TaskNodeState.Failed);
            if (failed != null)
            {
                SetFollowExecution(false);
                SelectFollowing(failed);
                _followAfterFaultRecovery = true;
            }
            if (faultForStation != null) DetailNotice.Text = faultForStation.Message + "\n" + T("故障恢复提示");
            BringFocusedStepIntoView(_selected);
            return true;
        }

        /// <summary>定位已发布会话中唯一的原始步骤；只改变查看选择，不申请执行许可。</summary>
        public bool FocusConfiguredStep(string stationId, string taskId, string stepId)
        {
            var actual = _session.Machine.ReadTaskLibrarySnapshot();
            if (actual.Count != _session.Library.Count || actual.Any(item => !_session.Library.TryGetValue(item.Key, out var shown)
                || MotionControl.TaskEngine.Configuration.TaskDefinitionJson.Serialize(item.Value)
                    != MotionControl.TaskEngine.Configuration.TaskDefinitionJson.Serialize(shown))) return false;
            if (!FocusStationByName(stationId)) return false;
            var matches = TaskStepTree.Flatten(_steps).Where(row =>
                string.Equals(row.TaskId, taskId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(row.Node.Id, stepId, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length != 1) return false;
            SetFollowExecution(false);
            SelectFollowing(matches[0]);
            BringFocusedStepIntoView(matches[0]);
            return true;
        }

        /// <summary>等待已展开步骤生成容器后滚动到定位行，不抢回操作员随后选择的其他步骤。</summary>
        private void BringFocusedStepIntoView(TaskStepRow row)
        {
            if (row == null) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!ReferenceEquals(_selected, row)) return;
                var path = new Stack<TaskStepRow>();
                for (TaskStepRow item = row; item != null; item = item.Parent) path.Push(item);
                ItemsControl parent = StepsTree;
                TreeViewItem container = null;
                while (path.Count > 0)
                {
                    container = parent.ItemContainerGenerator.ContainerFromItem(path.Pop()) as TreeViewItem;
                    if (container == null) return;
                    parent = container;
                }
                container?.BringIntoView();
            }));
        }

        /// <summary>页面进入可见区域后开始采样。</summary>
        private void View_Loaded(object sender, RoutedEventArgs e) { Refresh(); _timer.Start(); }
        /// <summary>移出界面后停止采样，后台任务仍由所属窗口管理。</summary>
        private void View_Unloaded(object sender, RoutedEventArgs e) { _timer.Stop(); }
        /// <summary>界面线程每次读取一份快照。</summary>
        private void RefreshTick(object sender, EventArgs e) { Refresh(); }

        /// <summary>手动刷新只重新获取监控快照，读回恢复后重新开启轮询。</summary>
        private void RefreshStations_Click(object sender, RoutedEventArgs e)
        {
            Refresh();
            if (!_refreshFailed && IsLoaded) _timer.Start();
        }

        /// <summary>刷新工位和步骤；失败时明确标记陈旧数据，保留原始错误。</summary>
        public void Refresh()
        {
            try
            {
                string sessionValidityError = null;
                try { _sessionIdentityCurrent = _sessionValidityProvider == null || _sessionValidityProvider(); }
                catch (Exception error) { _sessionIdentityCurrent = false; sessionValidityError = error.GetBaseException().Message; }
                // 先撤销旧身份，再读取快照；即使读取抛错也不能继续显示旧会话。
                if (!_sessionIdentityCurrent)
                {
                    SourceText.Text = _guidanceEnglish
                        ? "Task session is not confirmed. Retained steps are for inspection and do not establish current equipment state."
                        : "任务会话未确认；保留步骤仅供核查，不能代表当前设备状态。";
                    if (!string.IsNullOrWhiteSpace(sessionValidityError))
                        SourceText.Text += (_guidanceEnglish ? " Session check failed: " : " 会话核查失败：") + sessionValidityError;
                    SourceText.ToolTip = SourceText.Text;
                    SourceText.Visibility = Visibility.Visible;
                    foreach (var button in ReferencesPanel.Children.OfType<Button>()) button.IsEnabled = false;
                    // 下一次成功读取时按最新身份重建关联入口。
                    _referenceRow = null;
                }
                _snapshot = _session.Machine.GetSnapshot();
                var stations = new List<StationTaskSnapshot>();
                // 初始化是整机准备任务，不计入运行工作台的生产工位；流程调试仍可查看它。
                if (_showStepDebug && _snapshot.Initialization != null) stations.Add(_snapshot.Initialization);
                stations.AddRange(_snapshot.Stations);
                var listedIds = new HashSet<string>(stations.Select(item => item.StationId), StringComparer.OrdinalIgnoreCase);
                foreach (var obsolete in _stations.Where(item => !listedIds.Contains(item.Id)).ToArray())
                    _stations.Remove(obsolete);
                if (_viewedStation != null && !_stations.Contains(_viewedStation))
                {
                    _viewedStation = null;
                    _selected = null;
                    _steps = new TaskStepRow[0];
                    _viewedTaskId = null;
                    StepsTree.ItemsSource = _steps;
                    StationsGrid.SelectedItem = null;
                }
                foreach (var station in stations)
                {
                    var row = _stations.FirstOrDefault(item => item.Id == station.StationId);
                    string displayedTaskId = DisplayedTaskId(station);
                    string taskName = displayedTaskId != null && _session.Library.TryGetValue(displayedTaskId, out var task)
                        && !string.IsNullOrWhiteSpace(task.Name) ? task.Name : displayedTaskId;
                    if (row == null) { row = new TaskStationRow(station.StationId) { TaskName = taskName }; row.Update(station, _snapshot.State, T); _stations.Add(row); }
                    else { row.TaskName = taskName; row.Update(station, _snapshot.State, T); }
                }
                if (_viewedStation == null && _stations.Count > 0) StationsGrid.SelectedIndex = 0;
                var source = _session.IsExample ? T("内置示例来源") : _session.Source;
                var metadata = _sessionIdentityCurrent ? _session.PublishedMetadata : null;
                SourceText.Text = !_sessionIdentityCurrent
                    ? (_guidanceEnglish ? "Task session is not confirmed. Retained steps are for inspection and do not establish current equipment state."
                        : "任务会话未确认；保留步骤仅供核查，不能代表当前设备状态。")
                    : metadata == null
                        ? (_hideSourcePath ? T("任务来源摘要") : string.Format(T("流程数据来源格式"), source))
                        : _hideSourcePath
                            ? (_guidanceEnglish ? "Equipment: " : "设备：") + metadata.MachineId
                                + (_guidanceEnglish ? " · Task list · manifest R" : " · 任务列表 · 设备任务清单 R")
                                + metadata.MachineConfigurationRevision
                                + (_guidanceEnglish ? " · task snapshots: " : " · 任务快照：") + metadata.TaskRevisions.Count
                            : (_guidanceEnglish ? "Execution source: task list · " : "执行来源：任务列表 · ") + metadata.FormatSummary(_guidanceEnglish);
                if (!_sessionIdentityCurrent && !string.IsNullOrWhiteSpace(sessionValidityError))
                    SourceText.Text += (_guidanceEnglish ? " Session check failed: " : " 会话核查失败：") + sessionValidityError;
                if (metadata != null && !_hideSourcePath)
                    SourceText.Text += "\n" + string.Format(T("流程数据来源格式"), source);
                if (_snapshot.State == TaskMachineState.Stopped)
                    SourceText.Text += (SourceText.Text.Length == 0 ? string.Empty : "\n") + (_guidanceEnglish ? "Task session terminated. Review the retained steps; this session cannot restart. Termination alone does not confirm stopped axes or safe fixtures." : "任务会话已终止：保留步骤供核查，本会话不能再次启动。任务终止不等于轴已停稳或夹具安全。");
                if (_snapshot.State == TaskMachineState.Faulted)
                    SourceText.Text += (SourceText.Text.Length == 0 ? string.Empty : "\n") + (_guidanceEnglish ? "Fault latched: locate the cause and inspect the site. Maintenance must resolve stop failures or unknown feedback before recovery." : "故障已锁存：先定位当前原因并核查现场；停止失败或反馈未知时，由设备维护人员处理后再恢复。");
                var blockedResources = _snapshot.Resources.Where(item => item.State == MotionControl.TaskEngine.Resources.TaskResourceState.Blocked).ToList();
                if (blockedResources.Count > 0)
                    SourceText.Text += (SourceText.Text.Length == 0 ? string.Empty : "\n") + (_guidanceEnglish ? "Resources awaiting confirmation: " : "资源待确认：")
                        + blockedResources.Count + (_guidanceEnglish ? " total · " : " 项 · ") + string.Join("；", blockedResources.Take(2).Select(item => item.TaskName + " · " + item.NodeName))
                        + (blockedResources.Count > 2 ? (_guidanceEnglish ? "; additional items: " : "；其余待确认：") + (blockedResources.Count - 2) : string.Empty)
                        + (_guidanceEnglish ? ". Next: inspect each resource using the session resource-inspection entry. Isolation remains until confirmed." : "。下一步：从任务会话的资源核查入口逐项核查；未确认前继续保留隔离。");
                SourceText.ToolTip = SourceText.Text;
                SourceText.Visibility = string.IsNullOrWhiteSpace(SourceText.Text) ? Visibility.Collapsed : Visibility.Visible;
                // 正常会话也展示确切的设备与流程身份；来源路径仍留在 Host 工程诊断区。
                SourceBanner.Visibility = string.IsNullOrWhiteSpace(SourceText.Text) ? Visibility.Collapsed : Visibility.Visible;
                RefreshStatus.Text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
                _refreshFailed = false;
                RefreshStationFilters();
                if (_followAfterFaultRecovery && _snapshot.State == TaskMachineState.Running)
                {
                    _followAfterFaultRecovery = false;
                    SetFollowExecution(true);
                }
                RefreshCurrentCauseButton();
                RefreshSteps();
            }
            catch (Exception error)
            {
                _refreshFailed = true;
                foreach (TaskStepRow row in TaskStepTree.Flatten(_steps)) row.SetPositionAvailable(false);
                UpdateStepDebugControls();
                if (!_sessionIdentityCurrent)
                {
                    // 同时失效并读取失败时移除旧定义来源，保留的其他数据已标注为旧数据。
                    FlowDetails.ItemsSource = null;
                    GlobalProjectionDiagnostics.ItemsSource = null;
                    GlobalProjectionDiagnosticsExpander.Visibility = Visibility.Collapsed;
                    _projectionDiagnosticsSource = null;
                }
                UpdateNodeSummary(null);
                LocateCurrentCauseButton.IsEnabled = false;
                RefreshStatus.Text = T("刷新失败，以下为旧数据");
                SourceBanner.Visibility = Visibility.Visible;
                SourceText.Text = (!_sessionIdentityCurrent ? SourceText.Text + Environment.NewLine : string.Empty)
                    + T("刷新失败，以下为旧数据") + " · " + error.Message;
                DetailSummary.Text = error.Message;
                System.Diagnostics.Trace.TraceError("任务监控刷新失败：" + error);
                _timer.Stop();
            }
        }

        /// <summary>切换工位时恢复自动跟随，并显示该工位当前活动步骤。</summary>
        private void Station_Selected(object sender, SelectionChangedEventArgs e)
        {
            if (!(StationsGrid.SelectedItem is TaskStationRow station)) return;
            if (ReferenceEquals(_viewedStation, station)) return;
            _viewedStation = station;
            _viewedTaskId = DisplayedTaskId(station.Snapshot);
            _steps = TaskStepTree.Build(_viewedTaskId, _session.Library);
            RefreshStepTypes();
            _selected = null;
            StepsTree.ItemsSource = _steps;
            SetFollowExecution(true);
            UpdateStepsTitle(station);
            RefreshStationFilters();
            RefreshSteps();
        }

        /// <summary>应用整机状态、循环待执行提示并选择当前活动末端；多个并行步骤仍同时显示状态。</summary>
        private void RefreshSteps()
        {
            if (!(_viewedStation is TaskStationRow station))
            {
                UpdateStepDebugControls();
                UpdateNodeSummary(null);
                return;
            }
            string taskId = DisplayedTaskId(station.Snapshot);
            if (!string.Equals(_viewedTaskId, taskId, StringComparison.OrdinalIgnoreCase))
            {
                _viewedTaskId = taskId;
                _steps = TaskStepTree.Build(taskId, _session.Library);
                RefreshStepTypes();
                _selected = null;
                StepsTree.ItemsSource = _steps;
                UpdateStepsTitle(station);
            }
            TaskStepTree.Update(_steps, station.Snapshot.Run, _snapshot.State, T);
            foreach (TaskStepRow row in TaskStepTree.Flatten(_steps)) row.SetPositionAvailable(_sessionIdentityCurrent);
            if (FollowBox.IsChecked == true)
            {
                var flat = TaskStepTree.Flatten(_steps).ToList();
                var active = flat.Where(row => row.Snapshot != null &&
                    (row.Snapshot.State == TaskNodeState.Running || row.Snapshot.State == TaskNodeState.Waiting
                        || row.Snapshot.State == TaskNodeState.Moving)).ToList();
                var target = flat.FirstOrDefault(row => row.Snapshot?.State == TaskNodeState.Failed)
                    ?? _steps.FirstOrDefault(row => row.Node.Id == station.Snapshot.PendingDebugNodeId)
                    ?? active.FirstOrDefault(row => !active.Any(child => child.Parent == row));
                if (target != null && target != _selected) SelectFollowing(target);
            }
            if (station.Snapshot.Mode == StationTaskMode.Cyclic
                && station.Snapshot.State == StationTaskState.Executing
                && station.Snapshot.CompletedCycles > 0 && station.Snapshot.Run != null)
            {
                foreach (var pending in TaskStepTree.Flatten(_steps).Where(row => row.Snapshot == null && !row.NotSelected))
                    pending.Update(null, false, pending.StateText, T("本周期尚未进入本步骤"), pending.StateColor);
            }
            ShowDetails(_selected);
            UpdateStepDebugControls();
            if (_unlocatedFault != null && _snapshot.Faults.Contains(_unlocatedFault))
                DetailNotice.Text = _unlocatedFault.Message + "\n" + T("报警无法定位工位");
            else _unlocatedFault = null;
        }

        /// <summary>代码选择不会关闭跟随；人工查看另一行时才关闭跟随。</summary>
        private void SelectFollowing(TaskStepRow row)
        {
            _following = true;
            try
            {
                for (var parent = row.Parent; parent != null; parent = parent.Parent) parent.IsExpanded = true;
                foreach (var item in TaskStepTree.Flatten(_steps)) item.IsSelected = item == row;
                _selected = row;
                ShowDetails(row);
            }
            finally { _following = false; }
        }

        /// <summary>按键盘方向键时标记接下来的步骤切换来自现场人员。</summary>
        private void StepsTree_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Up || e.Key == Key.Down || e.Key == Key.Home || e.Key == Key.End ||
                e.Key == Key.PageUp || e.Key == Key.PageDown)
                MarkOperatorSelection();
        }

        /// <summary>点击步骤行时标记接下来的步骤切换来自现场人员。</summary>
        private void StepsTree_PreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || !IsStepRow(e.OriginalSource as DependencyObject)) return;
            MarkOperatorSelection();
        }

        /// <summary>在本次输入处理完成后清除标记，避免误认后续后台选择。</summary>
        private void MarkOperatorSelection()
        {
            _operatorSelectionPending = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => _operatorSelectionPending = false));
        }

        /// <summary>沿界面元素树向上查找被点击的步骤行。</summary>
        private bool IsStepRow(DependencyObject element)
        {
            while (element != null && element != StepsTree)
            {
                if (element is TreeViewItem) return true;
                element = LogicalTreeHelper.GetParent(element) ??
                    (element is Visual ? VisualTreeHelper.GetParent(element) : null);
            }
            return false;
        }

        /// <summary>保留操作员选择，避免后台运行不断抢回正在查看的步骤。</summary>
        private void Step_Selected(object sender, RoutedPropertyChangedEventArgs<object> e)
        {
            _selected = e.NewValue as TaskStepRow;
            if (!_following && _operatorSelectionPending) FollowBox.IsChecked = false;
            ShowDetails(_selected);
            UpdateStepDebugControls();
        }

        /// <summary>操作员手动切换跟随时，保留其选择并取消待恢复的自动跟随。</summary>
        private void FollowBox_Changed(object sender, RoutedEventArgs e)
        {
            if (_updatingFollowBox) return;
            _followAfterFaultRecovery = false;
        }

        /// <summary>更新跟随复选框而不误认为这是操作员的手动选择。</summary>
        private void SetFollowExecution(bool enabled)
        {
            _updatingFollowBox = true;
            try { FollowBox.IsChecked = enabled; }
            finally { _updatingFollowBox = false; }
        }

        /// <summary>定位所选工位当前节点，保留设备实际执行位置。</summary>
        private void ViewCurrentNode_Click(object sender, RoutedEventArgs e)
        {
            if (!_sessionIdentityCurrent || _refreshFailed || _snapshot?.State != TaskMachineState.Running
                || !(_viewedStation is TaskStationRow station) || station.Snapshot.State != StationTaskState.Executing)
            {
                DetailNotice.Text = T("所选工位暂无活动节点");
                return;
            }
            var active = TaskStepTree.Flatten(_steps).Where(row =>
                row.Snapshot?.State == TaskNodeState.Running || row.Snapshot?.State == TaskNodeState.Moving
                || row.Snapshot?.State == TaskNodeState.Waiting).ToList();
            var current = _steps.FirstOrDefault(row => row.Node.Id == station.Snapshot.PendingDebugNodeId)
                ?? active.FirstOrDefault(row => !active.Any(child => child.Parent == row));
            if (current == null)
            {
                DetailNotice.Text = T("所选工位暂无活动节点");
                return;
            }
            SetFollowExecution(false);
            SelectFollowing(current);
            BringFocusedStepIntoView(current);
        }

        /// <summary>有停机故障时定位故障步骤；无故障时定位当前等待步骤。</summary>
        private void LocateCurrentCause_Click(object sender, RoutedEventArgs e)
        {
            if (_snapshot == null || _refreshFailed || !_sessionIdentityCurrent) return;
            _unlocatedFault = null;
            // 报警代码可能先于工位故障入列；先找选中工位，再找能明确对应工位的故障。
            var selectedStation = _viewedStation;
            var fault = _snapshot.Faults.FirstOrDefault(item => selectedStation != null
                && string.Equals(item.Source, selectedStation.Id, StringComparison.OrdinalIgnoreCase))
                ?? _snapshot.Faults.FirstOrDefault(item => _stations.Any(station =>
                    string.Equals(item.Source, station.Id, StringComparison.OrdinalIgnoreCase)))
                ?? _snapshot.Faults.FirstOrDefault();
            if (fault != null)
            {
                var faultStation = _stations.FirstOrDefault(item =>
                    string.Equals(item.Id, fault.Source, StringComparison.OrdinalIgnoreCase));
                if (faultStation == null)
                {
                    _followAfterFaultRecovery = false;
                    _unlocatedFault = fault;
                    DetailNotice.Text = fault.Message + "\n" + T("报警无法定位工位");
                    return;
                }
                ShowStationForNavigation(faultStation);
                StationsGrid.SelectedItem = faultStation;
                SetFollowExecution(false);
                var faultStep = fault.Error == null ? null : TaskStepTree.Flatten(_steps).FirstOrDefault(item => item.Snapshot?.ExecutionId == fault.Error.ExecutionId);
                if (faultStep != null)
                {
                    TaskFlowExpander.IsExpanded = true;
                    SelectFollowing(faultStep);
                    BringFocusedStepIntoView(faultStep);
                }
                _followAfterFaultRecovery = faultStation != null;
                DetailNotice.Text = fault.Message + "\n" + T("故障恢复提示");
                return;
            }

            _followAfterFaultRecovery = false;
            var waitingStation = FindWaitingStation();
            if (waitingStation == null)
            {
                DetailNotice.Text = T("当前无等待或停机故障");
                return;
            }

            ShowStationForNavigation(waitingStation);
            StationsGrid.SelectedItem = waitingStation;
            SetFollowExecution(false);
            var waitingNode = FindWaitingLeaf(waitingStation.Snapshot.Run);
            var waitingStep = waitingNode == null ? null : TaskStepTree.Flatten(_steps)
                .FirstOrDefault(item => item.Snapshot?.ExecutionId == waitingNode.ExecutionId);
            if (waitingStep != null)
            {
                TaskFlowExpander.IsExpanded = true;
                SelectFollowing(waitingStep);
                BringFocusedStepIntoView(waitingStep);
            }
            else DetailNotice.Text = waitingStation.Detail;
        }

        /// <summary>按当前选择优先查找等待工位，避免跳到无关工位。</summary>
        private TaskStationRow FindWaitingStation()
        {
            var selected = _viewedStation;
            if (HasActionableWaitingStep(selected)) return selected;
            return _stations.FirstOrDefault(HasActionableWaitingStep)
                ?? (HasActiveWaitingStep(selected) ? selected : _stations.FirstOrDefault(HasActiveWaitingStep));
        }

        /// <summary>判断工位是否存在等待中的执行节点。</summary>
        private bool HasActiveWaitingStep(TaskStationRow station)
        {
            return station?.Snapshot?.Run?.Nodes?.Any(node => node.State == TaskNodeState.Waiting) == true;
        }

        /// <summary>普通工艺延时属于正常节拍；定位原因时优先查看需要排查的等待条件。</summary>
        private bool HasActionableWaitingStep(TaskStationRow station)
        {
            var waiting = FindWaitingLeaf(station?.Snapshot?.Run);
            return waiting != null && !IsNormalProcessDelay(waiting);
        }

        /// <summary>识别无需操作员介入的节拍延时。</summary>
        private bool IsNormalProcessDelay(TaskNodeSnapshot node)
        {
            return node?.Detail?.StartsWith("等待工艺延时", StringComparison.Ordinal) == true;
        }

        /// <summary>优先返回最深层等待节点，使步骤树定位到具体等待动作。</summary>
        private TaskNodeSnapshot FindWaitingLeaf(TaskRunSnapshot run)
        {
            var nodes = run?.Nodes;
            if (nodes == null) return null;
            var waitingLeaves = nodes.Where(node => node.State == TaskNodeState.Waiting
                && !nodes.Any(child => string.Equals(child.ParentExecutionId, node.ExecutionId, StringComparison.OrdinalIgnoreCase)
                    && (child.State == TaskNodeState.Running || child.State == TaskNodeState.Waiting || child.State == TaskNodeState.Moving))).ToList();
            return waitingLeaves.FirstOrDefault(node => !IsNormalProcessDelay(node))
                ?? waitingLeaves.FirstOrDefault()
                ?? nodes.FirstOrDefault(node => node.State == TaskNodeState.Waiting && !IsNormalProcessDelay(node))
                ?? nodes.FirstOrDefault(node => node.State == TaskNodeState.Waiting);
        }

        /// <summary>只有存在故障或等待步骤时才启用原因定位入口。</summary>
        private void RefreshCurrentCauseButton()
        {
            LocateCurrentCauseButton.IsEnabled = _sessionIdentityCurrent && (_snapshot.Faults.Any() || _stations.Any(HasActiveWaitingStep));
        }

        /// <summary>按中文资源键读取文字，方便开发者从页面搜索到代码。</summary>
        public string T(string key) { return TryFindResource("任务监控." + key) as string ?? key; }

        /// <summary>为全部层级步骤刷新类型文字，保留原有行对象及展开和选中状态。</summary>
        private void RefreshStepTypes()
        {
            foreach (TaskStepRow row in TaskStepTree.Flatten(_steps)) row.SetKindText(KindName(row.Node));
        }

        /// <summary>切换静态标签与动态状态文字；设备自定义名称保留原文。</summary>
        public void SetLanguage(string language)
        {
            _guidanceEnglish = language == "en-US";
            var dictionaries = Resources.MergedDictionaries;
            dictionaries[1] = new ResourceDictionary { Source = new Uri("/MotionControl.TaskEngine.Wpf;component/Localization/Strings."
                + (language == "en-US" ? "en-US" : "zh-CN") + ".xaml", UriKind.Relative) };
            UpdateStationColumnHeaders();
            RefreshStepTypes();
            if (_viewedStation is TaskStationRow station)
                UpdateStepsTitle(station);
            Refresh();
        }

        /// <summary>多请求工位优先显示当前绑定；空闲时保留最近一次执行的步骤定义。</summary>
        private static string DisplayedTaskId(StationTaskSnapshot station)
        { return station.ActiveTaskId ?? station.Run?.TaskId ?? station.TaskId; }

        private void UpdateStepsTitle(TaskStationRow station)
        {
            bool differentTask = !string.Equals(DisplayedTaskId(station.Snapshot), station.Snapshot.TaskId, StringComparison.OrdinalIgnoreCase);
            StepsTitle.Text = station.Name + " · " + (differentTask ? station.TaskName + " · " : string.Empty) + T("运行步骤");
        }
    }

    /// <summary>关联入口只携带已有页面键和对象名，不携带硬件控制委托。</summary>
    public sealed class TaskReferenceEventArgs : EventArgs
    {
        /// <summary>既有导航中文资源键。</summary>
        public string Page { get; }
        /// <summary>当前步骤引用的逻辑名称。</summary>
        public string Name { get; }
        /// <summary>IO 输入或输出方向；轴和变量引用为空。</summary>
        public string Direction { get; }
        /// <summary>创建明确的只读导航请求。</summary>
        public TaskReferenceEventArgs(string page, string name, string direction = null)
        { Page = page; Name = name; Direction = direction; }
    }
}
