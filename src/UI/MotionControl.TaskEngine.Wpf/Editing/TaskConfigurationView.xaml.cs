using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Preparation;
using MotionControl.TaskEngine.Validation;
using MotionControl.TaskEngine.Wpf.Monitoring;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Wpf.Views;

namespace MotionControl.TaskEngine.Wpf.Editing
{
    /// <summary>设备任务草稿的明确入口，工位安排与任务库分为两个页签。</summary>
    public partial class TaskConfigurationView : UserControl
    {
        /// <summary>Host 注入的当前用户身份，与设备工程独立。</summary>
        public LocalIdentityService OperatorIdentity
        {
            get { return _operatorIdentity; }
            set
            {
                _operatorIdentity = value;
                if (PreparationEditor != null) PreparationEditor.OperatorIdentity = value;
                if (ApplyButton != null) RefreshPermission(null, EventArgs.Empty);
            }
        }
        /// <summary>当前工作区所使用的本机身份服务。</summary>
        private LocalIdentityService _operatorIdentity;
        /// <summary>确认配置操作前捕获用户会话，供对话框关闭后再次核对。</summary>
        private bool TryCaptureConfigurationIdentity(out long version, string pageId = null)
        {
            try
            {
                version = pageId == null ? CaptureWorkspaceConfigurationIdentity()
                    : OperatorPermissionCheck.Capture(OperatorIdentity, IdentityPermission.Configure, pageId);
                return true;
            }
            catch (Exception error) { version = 0; ShowError(error); return false; }
        }

        // 完整草稿/运行文件同时包含工位、工位操作、任务和共享资源；不能按当前页签授权整包写入。
        private static readonly string[] WorkspacePermissionPages =
            { "taskStations", "taskOperations", "taskLibrary", "taskResources" };

        private long CaptureWorkspaceConfigurationIdentity()
        {
            long version = OperatorPermissionCheck.Capture(OperatorIdentity, IdentityPermission.Configure, WorkspacePermissionPages[0]);
            EnsureWorkspaceConfigurationIdentity(version);
            return version;
        }

        private void EnsureWorkspaceConfigurationIdentity(long version)
        {
            foreach (string pageId in WorkspacePermissionPages)
                OperatorPermissionCheck.Ensure(OperatorIdentity, version, IdentityPermission.Configure, pageId);
        }

        /// <summary>请求定位现有页面；此事件不代表设备动作。</summary>
        public event EventHandler<TaskReferenceEventArgs> ReferenceRequested;
        /// <summary>请求查看当前正式 Runtime 流程；导航不会应用草稿或执行设备动作。</summary>
        public event EventHandler CurrentFlowRequested;
        /// <summary>内页切换或进入任务编辑器时通知 Host 同步侧栏与标题，不保存草稿。</summary>
        public event Action<TaskConfigurationArea> ConfigurationAreaChanged;
        /// <summary>草稿与运行文件的具体存储。</summary>
        private readonly TaskWorkspaceStore _store;
        /// <summary>正式 Host 提供的真实任务能力；预览工具未提供时明确只检查定义。</summary>
        private readonly TaskDeviceCapabilities _executionCapabilities;
        private readonly DeviceActionRegistry _actions;
        /// <summary>当前设备稳定标识。</summary>
        private readonly string _machineId;
        /// <summary>由 Host 返回应用受阻原因，空值才允许应用。</summary>
        private readonly Func<string> _getBlockedReason;
        /// <summary>由 Host 提供当前正式 Runtime 的本地化状态文字。</summary>
        private readonly Func<string> _getRuntimeStateText;
        /// <summary>由 Host 提供当前正式 Runtime 的工位名称。</summary>
        private readonly Func<IEnumerable<string>> _getRuntimeStationNames;
        /// <summary>由 Host 提供与总览一致的自动启动拦截原因。</summary>
        private readonly Func<string> _getRuntimeReadinessReason;
        /// <summary>由 Host 判断当前是否使用任务列表控制。</summary>
        private readonly Func<bool> _isTaskEngineOwner;
        /// <summary>Host 提供的当前有效已发布任务会话；不从磁盘猜测运行来源。</summary>
        private Func<TaskMonitorSession> _getCurrentTaskSession;
        /// <summary>完整设备草稿。</summary>
        private TaskWorkspaceDocument _workspace;
        /// <summary>已应用文件的快照，仅供显示版本与草稿差异。</summary>
        private TaskWorkspaceDocument _activeWorkspace;
        /// <summary>最近一次明确检查的结果；任何编辑后失效。</summary>
        private IReadOnlyList<TaskValidationIssue> _lastCheckIssues;
        /// <summary>筛选隐藏当前行时仍按稳定标识操作原任务，不把首个筛选结果误当作目标。</summary>
        private TaskWorkspaceTask SelectedLibraryTask
        {
            get
            {
                var visible = (TasksGrid.SelectedItem as TaskLibraryRow)?.Source;
                if (visible != null) return visible;
                if (_workspace == null || string.IsNullOrWhiteSpace(LibrarySearchBox?.Text)
                    || string.IsNullOrEmpty(_librarySelectionId)) return null;
                return _workspace.Tasks.FirstOrDefault(task => string.Equals(task.Definition.TaskId,
                    _librarySelectionId, StringComparison.OrdinalIgnoreCase));
            }
        }
        /// <summary>已有逻辑对象目录。</summary>
        private TaskResourceCatalog _catalog;
        /// <summary>正在编辑的任务视图。</summary>
        private TaskEditorView _editor;
        /// <summary>保留文件应用返回的提醒，供重新进入的任务编辑页显示。</summary>
        private string _lastApplyWarning;
        /// <summary>任务编辑器返回时恢复的侧栏区域。</summary>
        private TaskConfigurationArea _requestedConfigurationArea;
        /// <summary>编辑器对应的草稿条目。</summary>
        private TaskWorkspaceTask _editingEntry;
        /// <summary>当前工位对象，表单提交时写回。</summary>
        private StationTaskConfiguration _station;
        /// <summary>构造和刷新时不记录为人员编辑。</summary>
        private bool _loading;
        /// <summary>设备清单或任务库是否存在未保存修改。</summary>
        private bool _dirty;
        /// <summary>草稿基准已失效时禁止应用，避免界面仍暗示可以覆盖。</summary>
        private bool _sourceChanged;
        /// <summary>页面当前语言。</summary>
        private string _language = "zh-CN";
        /// <summary>用于及时解释应用按钮禁用原因的页面计时器。</summary>
        private readonly DispatcherTimer _timer;
        /// <summary>工位名称输入。</summary>
        private TextBox _stationName;
        /// <summary>周期轮询间隔输入。</summary>
        private TextBox _interval;
        /// <summary>间隔标签随工位的执行方式显示实际含义。</summary>
        private TextBlock _intervalLabel;
        /// <summary>工位任务与运行方式选择。</summary>
        private ComboBox _stationTask, _mode;
        /// <summary>请求与完成变量选择。</summary>
        private ComboBox _request, _complete;
        /// <summary>工位是否参与运行的布尔值选择。</summary>
        private ComboBox _enabled;
        /// <summary>仅请求模式可见的字段容器。</summary>
        private StackPanel _signals;
        /// <summary>设备显示名称。</summary>
        private TextBox _machineName;
        /// <summary>共享资源名称，每行一项。</summary>
        private TextBox _resources;
        /// <summary>可选初始化任务。</summary>
        private ComboBox _initialization;

        /// <summary>接入设备目录、Host 应用边界和正式 Runtime 状态，不持有运动卡。</summary>
        public TaskConfigurationView(
            MachineConfigurationStore store,
            string machineId,
            Func<string> getBlockedReason,
            Func<string> getRuntimeStateText = null,
            Func<IEnumerable<string>> getRuntimeStationNames = null,
            Func<string> getRuntimeReadinessReason = null,
            Func<bool> isTaskEngineOwner = null,
            TaskDeviceCapabilities executionCapabilities = null,
            DeviceActionRegistry actions = null)
        {
            _executionCapabilities = executionCapabilities;
            _actions = actions;
            _store = new TaskWorkspaceStore(store, executionCapabilities, actions); _machineId = machineId; _getBlockedReason = getBlockedReason ?? (() => "未提供运行会话状态，暂不能应用。");
            _getRuntimeStateText = getRuntimeStateText;
            _getRuntimeStationNames = getRuntimeStationNames;
            _getRuntimeReadinessReason = getRuntimeReadinessReason;
            _isTaskEngineOwner = isTaskEngineOwner;
            _preparationStore = new TaskStationPreparationStore(store);
            InitializeComponent();
            PreparationEditor.OpenTask += OpenPreparationTask;
            PreparationEditor.Applied += PreparationFileChanged;
            UpdateHeaders(); IssuesGrid.Visibility = Visibility.Collapsed; ConfigIssueRow.Height = new GridLength(0);
            AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler(TextChanged));
            AddHandler(Selector.SelectionChangedEvent, new SelectionChangedEventHandler(ChoiceChanged));
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) }; _timer.Tick += RefreshPermission;
            Loaded += ViewLoaded; Unloaded += ViewUnloaded;
            LoadWorkspace();
        }
        /// <summary>接入当前有效任务会话的只读查询，不加载配置或控制设备。</summary>
        public void SetCurrentTaskSessionProvider(Func<TaskMonitorSession> provider)
        {
            _getCurrentTaskSession = provider;
            RefreshPermission(null, EventArgs.Empty);
        }

        /// <summary>兼容原有两个侧栏入口；三个区域始终复用同一任务草稿。</summary>
        public bool SelectConfigurationArea(bool taskLibrary)
        {
            return SelectConfigurationArea(taskLibrary ? TaskConfigurationArea.Library : TaskConfigurationArea.Stations);
        }

        /// <summary>Host 选择工位、任务库或共享资源；离开未保存的任务编辑器前先走原确认路径。</summary>
        public bool SelectConfigurationArea(TaskConfigurationArea area)
        {
            if (_editor != null && area != TaskConfigurationArea.Library && !ReturnToConfiguration())
            {
                ConfigurationAreaChanged?.Invoke(TaskConfigurationArea.Library);
                return false;
            }
            if (_editor != null) return true;
            _requestedConfigurationArea = area;
            MainTabs.SelectedItem = area == TaskConfigurationArea.Library ? LibraryTab
                : area == TaskConfigurationArea.Resources ? SharedResourcesTab : StationsTab;
            UpdateTaskLibraryActions();
            if (_editor == null && !ReferenceEquals(ContentHost.Content, MainTabs))
                ContentHost.Content = MainTabs;
            ConfigurationAreaChanged?.Invoke(area);
            return true;
        }

        /// <summary>当前真正展示的区域；任务编辑器属于任务库，防止侧栏留在工位或资源。</summary>
        public TaskConfigurationArea CurrentConfigurationArea => _editor != null ? TaskConfigurationArea.Library
            : ReferenceEquals(MainTabs.SelectedItem, SharedResourcesTab) ? TaskConfigurationArea.Resources
            : ReferenceEquals(MainTabs.SelectedItem, LibraryTab) ? TaskConfigurationArea.Library : TaskConfigurationArea.Stations;

        /// <summary>从工位操作页定位配置中的工位；定位只选择草稿，不应用配置或发设备命令。</summary>
        public bool FocusStationConfiguration(string stationId)
        {
            if (string.IsNullOrWhiteSpace(stationId) || !SelectConfigurationArea(TaskConfigurationArea.Stations)) return false;
            // 引用按工位 ID 定位；先取消搜索，避免目标工位被当前筛选隐藏。
            StationSearchBox.Clear();
            var row = StationsGrid.Items.Cast<TaskStationEditRow>().FirstOrDefault(item =>
                string.Equals(item.Source.StationId, stationId, StringComparison.OrdinalIgnoreCase));
            if (row == null) return false;
            StationsGrid.SelectedItem = row;
            StationsGrid.ScrollIntoView(row);
            return true;
        }

        /// <summary>只翻译界面，稳定对象名称与 ID 保持原值。</summary>
        public void SetLanguage(string language)
        {
            _language = language; TaskEditingUi.SetLanguage(this, language);
            ClearLibraryReferences();
            if (_preparationEditorDetached) TaskEditingUi.SetLanguage(PreparationEditor, language);
            if (_preparationEditorDetached || MainTabs.SelectedItem == PreparationTab) PreparationEditor.RefreshLanguage();
            UpdateHeaders();
            if (_editor != null) _editor.SetLanguage(language);
            else if (ReadSettings()) Rebuild();
            if (_workspace != null && _editor == null) SetStatusText(_dirty ? T("有未保存修改，运行版本未改变")
                : _workspace.SavedAt == default(DateTime) ? T("已从运行文件载入，尚无草稿") : T("草稿与现有目录已载入") + " · " + _workspace.SavedAt.ToString("yyyy-MM-dd HH:mm:ss"));
            RefreshPermission(null, EventArgs.Empty);
        }
        /// <summary>读取本页语言文字。</summary>
        private string T(string value) { return TaskEditingUi.T(this, value); }
        /// <summary>更新普通状态并清除已过期的错误详情。</summary>
        private void SetStatusText(string text)
        {
            StatusText.Text = text ?? string.Empty;
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0x17, 0x6B, 0xD0));
            if (_sourceReadFailed && _sourceReadError != null)
            {
                ErrorDiagnosticsText.Text = new InvalidOperationException(T("任务来源无法读取，请先恢复读取"), _sourceReadError).ToString();
                ErrorDiagnosticsExpander.Visibility = Visibility.Visible;
            }
            else
            {
                ErrorDiagnosticsText.Clear();
                ErrorDiagnosticsExpander.IsExpanded = false;
                ErrorDiagnosticsExpander.Visibility = Visibility.Collapsed;
            }
        }
        /// <summary>主动操作的结果需要可见；输入时的普通状态更新不改变人员滚动位置。</summary>
        private void SetActionStatusText(string text)
        {
            SetStatusText(text);
            RevealStatusText();
        }
        /// <summary>回到消息首行，并将消息带入状态区视口。</summary>
        private void RevealStatusText()
        {
            StatusMessageScroll.ScrollToTop();
            ConfigurationStatusScroll.UpdateLayout();
            StatusText.BringIntoView();
        }
        /// <summary>缺少轴参数文件时提示操作员去映射页处理；完整异常留在默认收起的详情里。</summary>
        private void ShowError(Exception error)
        {
            string message = error.Message;
            var missingFile = error as FileNotFoundException;
            string missingPath = missingFile?.FileName?.Replace(
                Path.AltDirectorySeparatorChar,
                Path.DirectorySeparatorChar);
            string axisParametersSuffix = Path.Combine("HardwareConfig", "AxisParameters.json");
            if (missingPath != null && missingPath.EndsWith(axisParametersSuffix, StringComparison.OrdinalIgnoreCase))
                message = T("缺少轴参数配置操作指引");

            StatusText.Text = message;
            StatusText.Foreground = new SolidColorBrush(Color.FromRgb(0xB4, 0x23, 0x18));
            ErrorDiagnosticsText.Text = error.ToString();
            ErrorDiagnosticsExpander.IsExpanded = false;
            ErrorDiagnosticsExpander.Visibility = Visibility.Visible;
            RevealStatusText();
        }
        /// <summary>完整读取草稿、目录与来源状态后再替换页面；读取失败保留本窗口的编辑内容。</summary>
        public void LoadWorkspace()
        {
            try
            {
                var loaded = _store.Load(_machineId);
                var catalog = _store.LoadCatalog(loaded);
                var active = _store.Load(_machineId, false);
                bool sourceChanged = _store.ComputeSignature(_machineId) != loaded.BaseSignature;
                string preparationSignature = _store.ComputePreparationSignature(_machineId);

                _workspace = loaded;
                _catalog = catalog;
                _activeWorkspace = active;
                _lastCheckIssues = null;
                _sourceChanged = sourceChanged;
                _observedPreparationSignature = preparationSignature;
                _sourceReadFailed = false;
                _sourceReadError = null;
                _workspaceLoadError = null;
                _editor = null;
                ContentHost.Content = MainTabs;
                ShowEditor(false);
                _dirty = false;
                ClearLibraryReferences();
                Rebuild();
                SetStatusText(_workspace.SavedAt == default(DateTime)
                    ? T("已从运行文件载入，尚无草稿")
                    : T("草稿与现有目录已载入") + " · " + _workspace.SavedAt.ToString("yyyy-MM-dd HH:mm:ss"));
            }
            catch (Exception error) { _workspaceLoadError = error; ShowError(error); }
            RefreshPermission(null, EventArgs.Empty);
        }
        /// <summary>页面可见时更新按钮边界。</summary>
        private void ViewLoaded(object sender, RoutedEventArgs e) { RefreshPermission(sender, e); _timer.Start(); }
        /// <summary>移出页面停止轮询，草稿仍保留在页面对象中。</summary>
        private void ViewUnloaded(object sender, RoutedEventArgs e) { _timer.Stop(); }
        /// <summary>宽屏并列工位与草稿表单，窄屏上下排列并保留足够的可滚动高度。</summary>
        private void StationWorkspace_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            bool narrow = e.NewSize.Width < 1000;
            if ((Grid.GetColumn(StationSettingsCard) == 0) == narrow) return;
            StationWorkspaceScroll.VerticalScrollBarVisibility = narrow ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled;
            NarrowStationIdentity.Visibility = narrow ? Visibility.Visible : Visibility.Collapsed;
            StationWorkspace.Height = narrow ? 760 : double.NaN;
            StationListColumn.Width = new GridLength(narrow ? 1 : 1.45, GridUnitType.Star);
            StationGapColumn.Width = new GridLength(narrow ? 0 : 12);
            StationSettingsColumn.Width = narrow ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
            StationListRow.Height = narrow ? new GridLength(300) : new GridLength(1, GridUnitType.Star);
            StationGapRow.Height = new GridLength(narrow ? 12 : 0);
            StationSettingsRow.Height = narrow ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
            Grid.SetColumn(StationSettingsCard, narrow ? 0 : 2);
            Grid.SetRow(StationSettingsCard, narrow ? 2 : 0);
        }

        /// <summary>即时更新草稿状态，不改变当前会话的只读来源。</summary>
        private void RefreshDraftSummaryCard()
        {
            DraftSummaryText.Text = T(_workspace == null ? "编辑状态未知" : _dirty ? "有未保存编辑" : "无待保存编辑")
                + (_workspace != null && _sourceChanged ? " · " + T("草稿基准待核查") : string.Empty);
            DraftTaskCountText.Text = _workspace == null ? string.Empty
                : string.Format(T("任务数量格式"), _workspace.Tasks.Count);
        }

        /// <summary>从 Host 查询当前有效会话；查询失败时保留原因并使旧身份失效。</summary>
        private TaskSessionMetadata ReadCurrentSessionMetadata(out string sessionError)
        {
            sessionError = null;
            if (_getCurrentTaskSession == null) return null;
            try { return _getCurrentTaskSession()?.PublishedMetadata; }
            catch (Exception error) { sessionError = error.GetBaseException().Message; return null; }
        }

        /// <summary>刷新三张来源卡片，供编辑状态变化时使用。</summary>
        private void RefreshSummaryCards()
        {
            var metadata = ReadCurrentSessionMetadata(out string sessionError);
            DisplaySummaryCards(metadata, sessionError);
        }

        /// <summary>分别展示草稿、文件快照和当前有效会话，不用文件版本代替运行会话。</summary>
        private void DisplaySummaryCards(TaskSessionMetadata metadata, string sessionError)
        {
            RefreshDraftSummaryCard();
            FileSummaryText.Text = _activeWorkspace?.Tasks == null ? T("文件快照未提供")
                : string.Format(T("已载入文件快照数量格式"), _activeWorkspace.Tasks.Count);
            bool english = _language == "en-US";
            SessionSummaryText.Text = sessionError != null
                ? (english ? "Task session read failed: " : "任务会话信息读取失败：") + sessionError
                : metadata != null ? T("设备流程已读取") + " · " + string.Format(T("任务数量格式"), metadata.TaskRevisions.Count)
                : _getCurrentTaskSession == null ? T("会话信息未提供")
                : english ? "No task session is currently confirmed." : "当前没有可确认的任务会话。";
            SessionBadgeText.Text = T(metadata == null ? "未确认" : "任务引擎");
            SessionSummaryText.ToolTip = metadata == null ? SessionSummaryText.Text : metadata.FormatDetails(english);
        }

        /// <summary>显示应用禁用原因，并在来源变化时提供保留草稿或重新载入入口。</summary>
        private void RefreshPermission(object sender, EventArgs e)
        {
            RefreshPreparationSource();
            RefreshRuntimeContext();
            bool english = _language == "en-US";
            TaskSessionMetadata metadata = ReadCurrentSessionMetadata(out string sessionError);
            string sourceSummary = metadata == null
                ? TaskSourceSummary.Build(_workspace, _activeWorkspace, _dirty, _sourceChanged, english)
                : TaskSourceSummary.BuildWithSession(_workspace, _activeWorkspace, _dirty, _sourceChanged, english, metadata);
            if (metadata == null && _getCurrentTaskSession != null)
                sourceSummary += sessionError == null
                    ? (english ? "\nNo task session is currently confirmed." : "\n当前没有可确认的任务会话。")
                    : (english ? "\nTask session read failed: " : "\n任务会话信息读取失败：") + sessionError;
            SourceSummaryText.Text = sourceSummary;
            DisplaySummaryCards(metadata, sessionError);
            _editor?.SetSourceSummary(sourceSummary);
            string reason = _getBlockedReason();
            bool pending;
            string pendingError = null;
            try { pending = _store.HasPendingApply(_machineId); }
            catch (Exception error) { pending = true; pendingError = error.Message; }
            if (_editor != null)
            {
                string machineName = string.IsNullOrWhiteSpace(_workspace?.Machine?.Name) ? _machineId : _workspace.Machine.Name;
                string sessionState = sessionError != null ? T("任务会话信息读取失败")
                    : metadata == null ? T(_getCurrentTaskSession == null ? "会话信息未提供" : "未确认")
                    : string.Equals(metadata.MachineId, _machineId, StringComparison.OrdinalIgnoreCase)
                        ? T("设备流程已读取") : T("任务会话设备不一致");
                string sourceState = _sourceReadFailed ? T("任务来源读取失败")
                    : _sourceChanged ? T("草稿基准待核查")
                    : pending ? T("上次应用未完成") : string.Empty;
                string[] assignedStations = _workspace.Machine.Stations
                    .Where(station => string.Equals(station.TaskId, _editingEntry.Definition.TaskId, StringComparison.OrdinalIgnoreCase)
                        || station.OperatorActions?.Any(action => string.Equals(action.TaskId, _editingEntry.Definition.TaskId, StringComparison.OrdinalIgnoreCase)) == true)
                    .Select(station => station.Name).Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
                bool initializationTask = string.Equals(_workspace.Machine.InitializationTaskId,
                    _editingEntry.Definition.TaskId, StringComparison.OrdinalIgnoreCase);
                string assignment = assignedStations.Length == 0 ? T(initializationTask ? "设备初始化任务" : "未关联工位")
                    : T("工位") + (english ? ": " : "：") + string.Join(english ? ", " : "、", assignedStations)
                        + (initializationTask ? " · " + T("设备初始化任务") : string.Empty);
                _editor.SetWorkspaceContext(machineName + " · " + _machineId + " · " + assignment + " · " + sessionState
                    + (sourceState.Length == 0 ? string.Empty : " · " + sourceState));
            }
            if (_workspace == null) reason = T("任务配置尚未成功加载，请先处理上方错误提示");
            if (_editor != null) reason = T("请先保存并返回任务配置");
            if (_sourceChanged) reason = T(_sourceReadFailed ? "任务来源无法读取，请先恢复读取" : "来源文件已经变化，请先同步草稿或重新载入运行文件");
            if (pending) reason = pendingError == null ? T("上次应用未完成，请先恢复")
                : (_language == "en-US" ? "Cannot verify task recovery marker: " : "无法确认任务恢复标记：") + pendingError;
            string deniedPage = WorkspacePermissionPages.FirstOrDefault(pageId => OperatorIdentity?.CanPage(pageId) != true);
            string permissionReason = deniedPage == null ? null
                : T("当前身份缺少完整任务配置的页面操作权限；仍可查看，保存或应用需要相应权限。");
            if (reason == null) reason = permissionReason;
            ApplyButton.IsEnabled = _workspace != null && string.IsNullOrEmpty(reason); ApplyButton.ToolTip = reason;
            RebaseDraftButton.Visibility = _workspace != null && _sourceChanged ? Visibility.Visible : Visibility.Collapsed;
            RebaseDraftButton.IsEnabled = _workspace != null && _editor == null && !pending && !_sourceReadFailed && deniedPage == null;
            ReloadRuntimeButton.Visibility = _workspace != null && _sourceChanged ? Visibility.Visible : Visibility.Collapsed;
            ReloadRuntimeButton.IsEnabled = !_sourceReadFailed && deniedPage == null;
            RebaseDraftButton.ToolTip = T(_sourceReadFailed ? "任务来源无法读取，请先恢复读取" : "保留草稿并同步来源提示");
            ReloadRuntimeButton.ToolTip = T(_sourceReadFailed ? "任务来源无法读取，请先恢复读取" : "重新载入运行文件提示");
            SaveAndCheckButton.IsEnabled = _workspace != null && deniedPage == null;
            BackupRestoreButton.IsEnabled = _workspace != null;
            LibraryExportBackupButton.IsEnabled = _workspace != null;
            bool canEditBackup = _workspace != null && deniedPage == null && _editor == null;
            LibraryRestoreBackupButton.IsEnabled = canEditBackup;
            LibraryLoadLatestDraftButton.IsEnabled = canEditBackup;
            LibraryReloadRuntimeButton.IsEnabled = canEditBackup && !_sourceReadFailed;
            ContentHost.IsEnabled = _workspace != null;
            var identitySession = OperatorIdentity?.CurrentSession;
            bool canEditStation = _workspace != null && _editor == null && identitySession != null
                && OperatorIdentity.IsCurrent(identitySession.Version, IdentityPermission.Configure, "taskStations");
            bool canEditActions = canEditStation
                && OperatorIdentity.IsCurrent(identitySession.Version, IdentityPermission.Configure, "taskOperations");
            AddStationButton.IsEnabled = canEditStation;
            RemoveStationButton.IsEnabled = canEditStation && _station != null;
            AddStationButton.ToolTip = canEditStation ? null : T("当前身份没有工位配置权限");
            RemoveStationButton.ToolTip = !canEditStation ? T("当前身份没有工位配置权限")
                : _station == null ? T("请先选择工位") : null;
            StationDetails.IsEnabled = canEditStation;
            MachineDetails.IsEnabled = canEditStation;
            StationOperatorActionsDetails.IsEnabled = canEditActions;
            ApplyReasonText.Text = reason ?? T("仅更新任务文件，不启动设备");
            RecoverButton.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
            ConfigurationStateText.Text = T(_workspace == null ? "任务配置未载入"
                : pending ? "上次应用未完成"
                : _sourceReadFailed ? "任务来源读取失败"
                : _sourceChanged ? "草稿基准待核查"
                : _lastCheckIssues?.Any(issue => issue.Severity == TaskIssueSeverity.Error) == true ? "检查未通过"
                : _dirty ? "有未保存编辑"
                : "任务配置草稿");
        }
        /// <summary>展示正式 Runtime 状态、启动拦截原因和工位清单，避免把当前草稿误认为正在运行。</summary>
        private void RefreshRuntimeContext()
        {
            if (_getRuntimeStateText == null || _getRuntimeStationNames == null)
            {
                RuntimeContextPanel.Visibility = Visibility.Collapsed;
                return;
            }

            RuntimeContextPanel.Visibility = Visibility.Visible;
            string stateText = _getRuntimeStateText();
            RuntimeStateText.Text = T("正式设备当前状态") + "："
                + (string.IsNullOrWhiteSpace(stateText) ? T("没有连接运行时") : T(stateText));
            string readinessReason = _getRuntimeReadinessReason == null ? null : _getRuntimeReadinessReason();
            RuntimeReadinessText.Text = string.IsNullOrWhiteSpace(readinessReason)
                ? string.Empty
                : T("启动拦截原因") + "：" + readinessReason;
            RuntimeReadinessText.Visibility = string.IsNullOrWhiteSpace(readinessReason)
                ? Visibility.Collapsed
                : Visibility.Visible;
            bool taskEngineOwner = _isTaskEngineOwner != null && _isTaskEngineOwner();
            string[] stationNames = (taskEngineOwner ? Enumerable.Empty<string>() : _getRuntimeStationNames() ?? Enumerable.Empty<string>())
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .ToArray();
            RuntimeStationsText.Text = taskEngineOwner ? T("任务运行工位查看指引")
                : T("设备流程工位") + "：" + (stationNames.Length == 0 ? T("没有自动工位") : string.Join("、", stationNames));
            RuntimeStationsText.ToolTip = taskEngineOwner ? RuntimeStationsText.Text : T("运行工位说明");

            StationTaskConfiguration[] draftStations = _workspace?.Machine?.Stations?
                .Where(station => station != null)
                .ToArray() ?? new StationTaskConfiguration[0];
            TaskWorkspaceTask[] draftTasks = _workspace?.Tasks?
                .Where(item => item != null)
                .ToArray() ?? new TaskWorkspaceTask[0];
            int enabledDraftStations = draftStations.Count(station => station.Enabled);
            var draftAssignments = new List<string>();
            foreach (StationTaskConfiguration station in draftStations)
            {
                string stationName = string.IsNullOrWhiteSpace(station.Name) ? station.StationId : station.Name;
                TaskWorkspaceTask assignedTask = draftTasks.FirstOrDefault(item => item.Definition != null
                    && string.Equals(item.Definition.TaskId, station.TaskId, StringComparison.OrdinalIgnoreCase));
                string taskName = assignedTask?.Definition?.Name;
                if (string.IsNullOrWhiteSpace(taskName))
                {
                    taskName = string.IsNullOrWhiteSpace(station.TaskId)
                        ? T("任务未分配")
                        : station.TaskId + "（" + T("任务定义未找到") + "）";
                }

                draftAssignments.Add(stationName + " → " + taskName + "（"
                    + T(station.Enabled ? "工位参与运行" : "工位已停用") + "）");
            }

            TaskDraftStationsText.Text = T("任务草稿工位") + "（"
                + string.Format(T("草稿工位参与数量"), enabledDraftStations, draftStations.Length) + "）："
                + (draftAssignments.Count == 0 ? T("草稿没有工位") : string.Join("；", draftAssignments));
            TaskDraftStationsText.ToolTip = TaskDraftStationsText.Text;
            TaskDraftBoundaryText.Text = T("草稿工位运行边界");
            TaskDraftStationsText.Visibility = _workspace == null ? Visibility.Collapsed : Visibility.Visible;
            TaskDraftBoundaryText.Visibility = _workspace == null ? Visibility.Collapsed : Visibility.Visible;
            CurrentFlowButton.Content = T(taskEngineOwner ? "查看任务运行" : "查看当前流程状态");
            CurrentFlowButton.IsEnabled = taskEngineOwner || stationNames.Length > 0;
            CurrentFlowButton.ToolTip = taskEngineOwner ? T("查看任务运行")
                : stationNames.Length > 0 ? T("查看当前流程状态") : T("没有自动工位");
        }
        /// <summary>只读跳转到 Host 当前流程页，不更改草稿或运行状态。</summary>
        private void CurrentFlow_Click(object sender, RoutedEventArgs e)
        {
            CurrentFlowRequested?.Invoke(this, EventArgs.Empty);
        }
        /// <summary>只标记当前配置表单修改；搜索和只读诊断不修改草稿。</summary>
        private void TextChanged(object sender, TextChangedEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, _newOperatorActionName)
                || ReferenceEquals(e.OriginalSource, _newAutomaticTaskName)) return;
            if (e.OriginalSource is DependencyObject source
                && (StationDetails.IsAncestorOf(source) || StationOperatorActionsDetails.IsAncestorOf(source)
                    || MachineDetails.IsAncestorOf(source) || SharedResourceDetails.IsAncestorOf(source))) MarkDirty();
        }
        /// <summary>下拉只在详情区变更时标记，选择列表行不算编辑。</summary>
        private void ChoiceChanged(object sender, SelectionChangedEventArgs e)
        { if (ReferenceEquals(e.OriginalSource, _newOperatorActionTask)
            || ReferenceEquals(e.OriginalSource, _newAutomaticTaskTask)
            || ReferenceEquals(e.OriginalSource, _newAutomaticTaskRequest)
            || ReferenceEquals(e.OriginalSource, _newAutomaticTaskComplete)) return;
          if (e.OriginalSource is DependencyObject source && (StationDetails.IsAncestorOf(source)
            || StationOperatorActionsDetails.IsAncestorOf(source) || MachineDetails.IsAncestorOf(source))) MarkDirty(); }
        /// <summary>直接显示未保存状态，避免旧成功提示误导。</summary>
        private void MarkDirty()
        {
            if (_loading || _editor != null || _workspace == null) return;
            bool refreshRows = !_dirty || _lastCheckIssues != null;
            _dirty = true; _lastCheckIssues = null;
            ClearLibraryReferences();
            RefreshSummaryCards();
            SetStatusText(T("有未保存修改，运行版本未改变")); ShowIssues(new TaskValidationIssue[0]);
            if (refreshRows) RefreshLibraryRows();
        }

        /// <summary>列本身不在可视树中，明确赋值表头以可靠切换局部语言资源。</summary>
        private void UpdateHeaders()
        {
            string[][] texts = { new[] { "工位", "执行任务", "运行方式", "参与", "操作" },
                new[] { "任务", "标识", "任务文件", "草稿状态", "步骤" },
                new[] { "等级", "任务", "动作步骤", "字段", "说明" } };
            DataGrid[] grids = { StationsGrid, TasksGrid, IssuesGrid };
            for (int g = 0; g < grids.Length; g++) for (int i = 0; i < texts[g].Length; i++) grids[g].Columns[i].Header = T(texts[g][i]);
            string[] resourceHeaders = { "资源名称", "任务引用", "状态" };
            for (int i = 0; i < resourceHeaders.Length; i++) ResourcesGrid.Columns[i].Header = T(resourceHeaders[i]);
        }
        /// <summary>没有问题时收起空表，给工位和参数留出空间。</summary>
        private void ShowIssues(IReadOnlyList<TaskValidationIssue> issues)
        {
            IssuesGrid.ItemsSource = issues.Select(issue => new TaskEditingIssueRow(issue, _workspace?.Tasks.FirstOrDefault(task => task.Definition.TaskId == issue.TaskId)?.Definition, T(issue.Severity == TaskIssueSeverity.Error ? "错误" : "提醒"), T)).ToList();
            bool show = issues.Count > 0 && _editor == null;
            IssuesGrid.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            ConfigIssueRow.Height = new GridLength(show ? 140 : 0);
        }
        /// <summary>更新列表并按稳定标识恢复工位和任务选择；保存或换语言不跳回第一行。</summary>
        private void Rebuild()
        {
            if (_workspace == null) return;
            _lastCheckIssues = null;
            string stationId = _station?.StationId;
            _loading = true; _station = null;
            RefreshLibraryRows();
            StationsGrid.Items.Filter = null;
            StationsGrid.ItemsSource = _workspace.Machine.Stations.Select(item =>
            {
                var task = _workspace.Tasks.FirstOrDefault(entry => string.Equals(entry.Definition.TaskId, item.TaskId, StringComparison.OrdinalIgnoreCase));
                string taskName = task?.Definition.Name ?? (string.IsNullOrWhiteSpace(item.TaskId)
                    ? T("任务未分配") : T("任务引用失效") + "（" + item.TaskId + "）");
                if (item.AutomaticTasks?.Count > 1)
                    taskName += " " + string.Format(T("还有自动任务数量格式"), item.AutomaticTasks.Count);
                return new TaskStationEditRow(item, taskName, T(ModeName(item.Mode)),
                    T(item.Enabled ? "参与" : "工位已停用"), task != null);
            }).ToList();
            BuildMachine();
            RefreshResourceRows();
            var selected = StationsGrid.Items.Cast<TaskStationEditRow>().FirstOrDefault(item => string.Equals(item.Source.StationId, stationId, StringComparison.OrdinalIgnoreCase));
            if (selected != null) StationsGrid.SelectedItem = selected;
            else if (StationsGrid.Items.Count > 0) StationsGrid.SelectedIndex = 0;
            _loading = false; BuildStation((StationsGrid.SelectedItem as TaskStationEditRow)?.Source);
            ApplyStationSearch();
        }
        /// <summary>按工位或任务名称及标识筛选，只调整列表视图。</summary>
        private void StationSearchChanged(object sender, TextChangedEventArgs e) { ApplyStationSearch(); }
        /// <summary>筛选只改变左侧可见行，右侧仍编辑原工位，清除筛选后恢复表中选择。</summary>
        private void ApplyStationSearch()
        {
            if (StationsGrid?.ItemsSource == null) return;
            string query = StationSearchBox.Text.Trim();
            var selected = (StationsGrid.ItemsSource as IEnumerable<TaskStationEditRow>)?.FirstOrDefault(row => ReferenceEquals(row.Source, _station));
            int total = _workspace.Machine.Stations.Count;
            bool wasLoading = _loading;
            _loading = true;
            try
            {
                StationsGrid.Items.Filter = query.Length == 0 ? (Predicate<object>)null
                    : item => item is TaskStationEditRow row && StationMatchesSearch(row, query);
                if (selected != null && StationsGrid.Items.Contains(selected)) StationsGrid.SelectedItem = selected;
            }
            finally { _loading = wasLoading; }
            StationCountText.Text = query.Length == 0 ? string.Format(T("工位数量格式"), total)
                : string.Format(T("工位筛选数量格式"), StationsGrid.Items.Count, total);
            bool hiddenSelection = selected != null && !StationsGrid.Items.Contains(selected);
            StationSelectionNote.Text = hiddenSelection ? T("当前所选工位不在筛选结果中") : string.Empty;
            StationSelectionNote.Visibility = hiddenSelection ? Visibility.Visible : Visibility.Collapsed;
            StationEmptyText.Text = total == 0 ? T("草稿中没有工位") : T("没有匹配的工位");
            StationEmptyText.Visibility = StationsGrid.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        /// <summary>对可读名称、文件名与稳定标识使用一致的大小写无关搜索。</summary>
        private static bool MatchesSearch(string value, string query)
        { return value != null && value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0; }
        private bool StationMatchesSearch(TaskStationEditRow row, string query)
        {
            if (MatchesSearch(row.Source.Name, query) || MatchesSearch(row.Source.StationId, query)
                || MatchesSearch(row.TaskName, query) || MatchesSearch(row.Source.TaskId, query)) return true;
            return row.Source.AutomaticTasks?.Any(binding => binding != null
                && (MatchesSearch(binding.Name, query) || MatchesSearch(binding.TaskId, query)
                    || MatchesSearch(_workspace.Tasks.FirstOrDefault(task =>
                        string.Equals(task.Definition.TaskId, binding.TaskId, StringComparison.OrdinalIgnoreCase))?.Definition.Name, query))) == true;
        }
        /// <summary>筛选隐藏选择后保留真实TaskId，不把首个匹配任务改成编辑目标。</summary>
        private string _librarySelectionId;
        /// <summary>列表重绑期间忽略自动产生的选择通知。</summary>
        private bool _refreshingLibraryFilter;
        /// <summary>实际选择变化时更新稳定标识；筛选隐藏行不丢失原选择。</summary>
        private void LibrarySelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_refreshingLibraryFilter) return;
            string selectedId = (TasksGrid.SelectedItem as TaskLibraryRow)?.Definition.TaskId;
            bool formerTargetStillVisible = _librarySelectionId != null && TasksGrid.Items
                .OfType<TaskLibraryRow>().Any(row => string.Equals(row.Definition.TaskId,
                    _librarySelectionId, StringComparison.OrdinalIgnoreCase));
            if (selectedId != null || string.IsNullOrWhiteSpace(LibrarySearchBox.Text) || formerTargetStillVisible)
            {
                if (!string.Equals(_librarySelectionId, selectedId, StringComparison.OrdinalIgnoreCase))
                    ClearLibraryReferences();
                _librarySelectionId = selectedId;
            }
            RefreshLibrarySelectionText(); RefreshLibraryActionAvailability(); RefreshTaskDeletePermission();
        }
        /// <summary>搜索只改变可见任务，删除按钮仍按所选任务的真实引用刷新。</summary>
        private void LibrarySearchChanged(object sender, TextChangedEventArgs e) { if (_workspace != null) RefreshLibraryRows(); }
        /// <summary>只清查询文本，不修改任务定义或保存状态。</summary>
        private void ClearLibrarySearch_Click(object sender, RoutedEventArgs e) { LibrarySearchBox.Clear(); }
        /// <summary>首次显示选中首项；筛选期间沿稳定标识保留原目标，不改变草稿。</summary>
        private void RefreshLibraryRows()
        {
            if (_workspace == null) return;
            string id = SelectedLibraryTask?.Definition.TaskId ?? _librarySelectionId;
            string query = LibrarySearchBox.Text.Trim();
            var rows = _workspace.Tasks.Where(task => query.Length == 0 || MatchesSearch(task.Definition.Name, query)
                    || MatchesSearch(task.Definition.TaskId, query) || MatchesSearch(task.FileName, query))
                .Select(task => new TaskLibraryRow(task, AppliedVersion(task.Definition.TaskId), DraftState(task))).ToList();
            if (string.IsNullOrEmpty(id) || !_workspace.Tasks.Any(task =>
                    string.Equals(task.Definition.TaskId, id, StringComparison.OrdinalIgnoreCase)))
                id = rows.FirstOrDefault()?.Definition.TaskId;
            if (!string.Equals(_librarySelectionId, id, StringComparison.OrdinalIgnoreCase))
                ClearLibraryReferences();
            _refreshingLibraryFilter = true;
            try
            {
                TasksGrid.ItemsSource = rows;
                TasksGrid.SelectedItem = rows.FirstOrDefault(row => string.Equals(row.Definition.TaskId, id, StringComparison.OrdinalIgnoreCase));
            }
            finally { _refreshingLibraryFilter = false; }
            AdjustLibraryColumns(rows);
            _librarySelectionId = id;
            TaskCountText.Text = string.Format(T("任务数量格式"), _workspace.Tasks.Count);
            LibraryMatchText.Text = query.Length == 0 ? string.Empty : string.Format(T("任务筛选数量格式"), rows.Count, _workspace.Tasks.Count);
            LibraryEmptyText.Text = _workspace.Tasks.Count == 0 ? T("空任务库配置指引") : rows.Count == 0 ? T("没有匹配任务") : string.Empty;
            LibraryEmptyText.Visibility = LibraryEmptyText.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            ClearLibrarySearchButton.IsEnabled = LibrarySearchBox.Text.Length > 0;
            RefreshLibrarySelectionText();
            RefreshLibraryActionAvailability();
            RefreshTaskDeletePermission();
        }
        /// <summary>显示选中任务及筛选隐藏状态；只读展示稳定任务标识对应的名称。</summary>
        private void RefreshLibrarySelectionText()
        {
            if (LibrarySelectionText == null) return;
            TaskWorkspaceTask selected = SelectedLibraryTask;
            bool hidden = selected != null && TasksGrid.SelectedItem == null
                && !string.IsNullOrWhiteSpace(LibrarySearchBox.Text);
            if (selected == null) { LibrarySelectionText.Text = T("当前未选中任务"); return; }
            string name = string.IsNullOrWhiteSpace(selected.Definition.Name) ? selected.Definition.TaskId : selected.Definition.Name;
            LibrarySelectionText.Text = string.Format(T("当前选中任务格式"), name) + (hidden ? T("选中任务不在筛选结果") : string.Empty);
        }
        /// <summary>有稳定任务目标时开放操作，包括目标暂被筛选隐藏的情况。</summary>
        private void RefreshLibraryActionAvailability()
        {
            bool selected = SelectedLibraryTask != null;
            foreach (Button button in new[] { CopyTaskButton, EditTaskButton, ReferencesButton })
            {
                button.IsEnabled = selected;
                button.ToolTip = selected ? null : T("请先选择任务");
            }
        }
        /// <summary>显示已应用文件修订号，新任务没有已应用版本。</summary>
        private string AppliedVersion(string taskId)
        {
            var active = _activeWorkspace?.Tasks.FirstOrDefault(task => string.Equals(task.Definition.TaskId, taskId, StringComparison.OrdinalIgnoreCase));
            return active == null ? T("未应用") : "R" + active.Definition.Revision;
        }
        /// <summary>明确区分草稿差异与最近检查结果，不把保存当成应用。</summary>
        private string DraftState(TaskWorkspaceTask task)
        {
            if (_lastCheckIssues != null)
            {
                var taskIssues = _lastCheckIssues.Where(issue => string.Equals(issue.TaskId, task.Definition.TaskId, StringComparison.OrdinalIgnoreCase)).ToList();
                return T(taskIssues.Any(issue => issue.Severity == TaskIssueSeverity.Error) ? "任务检查有错误"
                    : taskIssues.Count > 0 ? "任务检查有提醒" : "任务检查通过");
            }
            var active = _activeWorkspace?.Tasks.FirstOrDefault(item => string.Equals(item.FileName, task.FileName, StringComparison.OrdinalIgnoreCase));
            bool changed = active == null || TaskDefinitionJson.Serialize(active.Definition) != TaskDefinitionJson.Serialize(task.Definition);
            return T(!changed ? "无修改" : _dirty ? "未保存修改" : "草稿待检查");
        }
        /// <summary>设备设置使用现有任务标识和明确的一行一资源。</summary>
        private void BuildMachine()
        {
            MachineDetails.Children.Clear();
            SharedResourceDetails.Children.Clear();
            _machineName = TaskEditingUi.Text(_workspace.Machine.Name); AddMachine("设备名称", _machineName);
            _initialization = TaskChoices(_workspace.Machine.InitializationTaskId); AddMachine("初始化任务(可选)", _initialization);
            _resources = TaskEditingUi.Text(string.Join(Environment.NewLine, _workspace.Machine.NamedResources ?? new List<string>())); _resources.AcceptsReturn = true; _resources.MinHeight = 65;
            _resources.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            _resources.MaxHeight = 250;
            SharedResourceDetails.Children.Add(_resources);
        }
        /// <summary>设备字段按固定顺序排列。</summary>
        private void AddMachine(string name, FrameworkElement control) { MachineDetails.Children.Add(TaskEditingUi.Label(this, name)); MachineDetails.Children.Add(control); }
        /// <summary>工位选择变化前提交原表单，错误数值保持原选择。</summary>
        private void StationSelected(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || StationsGrid.SelectedItem == null) return;
            if (!ReadSettings())
            {
                _loading = true;
                StationsGrid.SelectedItem = StationsGrid.Items.Cast<TaskStationEditRow>().FirstOrDefault(item => ReferenceEquals(item.Source, _station));
                _loading = false;
                ApplyStationSearch();
                return;
            }
            BuildStation((StationsGrid.SelectedItem as TaskStationEditRow)?.Source);
            ApplyStationSearch();
        }
        /// <summary>工位的请求字段仅在请求触发方式下显示。</summary>
        private void BuildStation(StationTaskConfiguration station)
        {
            _loading = true; _station = station; _stationName = null; StationDetails.Children.Clear();
            StationOperatorActionsDetails.Children.Clear();
            StationOperatorActionsCard.Visibility = station == null ? Visibility.Collapsed : Visibility.Visible;
            _operatorActionEditors.Clear();
            if (station == null) { StationDetails.Children.Add(TaskEditingUi.Label(this, "暂无工位，请新增工位")); UpdateStationIdentity(); _loading = false; RefreshPermission(null, EventArgs.Empty); return; }
            var identity = new DockPanel();
            var idLabel = new TextBlock { Text = T("工位标识"), Foreground = Brushes.SlateGray, Margin = new Thickness(0, 0, 8, 0) };
            DockPanel.SetDock(idLabel, Dock.Left);
            identity.Children.Add(idLabel);
            identity.Children.Add(new TextBlock { Text = station.StationId, FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = station.StationId });
            StationDetails.Children.Add(identity);
            _stationName = TaskEditingUi.Text(station.Name);
            _stationName.TextChanged += StationNameChanged;
            _stationTask = TaskChoices(station.TaskId);
            StationDetails.Children.Add(StationFieldPair("工位名称", _stationName, "执行任务", _stationTask));
            _mode = TaskEditingUi.Choices(this, new object[] { StationTaskMode.OnRequest, StationTaskMode.Once, StationTaskMode.Cyclic },
                new[] { "请求触发", "单次执行", "独立循环" }, station.Mode);
            _enabled = TaskEditingUi.Choices(this, new object[] { true, false }, new[] { "参与", "工位已停用" }, station.Enabled);
            StationDetails.Children.Add(StationFieldPair("运行方式", _mode, "参与运行", _enabled));
            var variables = _catalog.Variables.Where(item => item.Value == DeviceVariableType.Boolean).Select(item => item.Key).ToList();
            _request = HandshakeVariableChoices(variables, station.RequestVariable); _complete = HandshakeVariableChoices(variables, station.CompletedVariable);
            _signals = new StackPanel();
            _signals.Children.Add(StationFieldPair("请求变量", _request, "完成变量", _complete));
            if (variables.Count == 0)
                _signals.Children.Add(new TextBlock { Text = T("请求变量为空配置指引"), Foreground = Brushes.DarkGoldenrod,
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
            StationDetails.Children.Add(_signals);
            _intervalLabel = TaskEditingUi.Label(this, "周期间隔(ms)");
            _interval = TaskEditingUi.Text(station.CycleIntervalMs.ToString());
            var interval = new StackPanel { Margin = new Thickness(0, 0, 7, 0) };
            interval.Children.Add(_intervalLabel);
            interval.Children.Add(_interval);
            var intervalRow = new UniformGrid { Columns = 2 };
            intervalRow.Children.Add(interval);
            StationDetails.Children.Add(intervalRow);
            BuildStationAutomaticTasks(station);
            _signals.Children.Add(new Border { Margin = new Thickness(0, 8, 0, 0), Padding = new Thickness(9, 7, 9, 7),
                Background = (Brush)new BrushConverter().ConvertFromString("#F5F8FC"), CornerRadius = new CornerRadius(4),
                Child = new TextBlock { Text = T("请求置位后执行一次。请求方撤销请求后，工位复归完成信号。"),
                    FontSize = 12, TextWrapping = TextWrapping.Wrap } });
            _mode.SelectionChanged += ModeChanged;
            UpdateModeFields(station.Mode);
            BuildStationOperatorActions(station);
            UpdateStationIdentity();
            _loading = false;
            RefreshPermission(null, EventArgs.Empty);
        }
        /// <summary>握手变量只调整显示名称；空值、旧引用拼写和失效引用仍按原稳定名称保存。</summary>
        private ComboBox HandshakeVariableChoices(IReadOnlyCollection<string> names, string value)
        {
            var box = new ComboBox { MinHeight = 30, Padding = new Thickness(5), SelectedValuePath = "Tag" };
            box.Items.Add(new ComboBoxItem { Content = T("未配置"), Tag = string.Empty });
            foreach (string name in names)
            {
                TaskVariableInfo variable;
                string displayName = _catalog.VariableDefinitions.TryGetValue(name, out variable) ? variable.DisplayName : null;
                string label = !string.IsNullOrWhiteSpace(displayName) && !string.Equals(displayName, name, StringComparison.Ordinal)
                    ? displayName + "（" + name + "）" : name;
                string storedName = string.Equals(name, value, StringComparison.OrdinalIgnoreCase) ? value : name;
                box.Items.Add(new ComboBoxItem { Content = label, Tag = storedName });
            }
            if (!string.IsNullOrEmpty(value) && !names.Contains(value, StringComparer.OrdinalIgnoreCase))
                box.Items.Add(new ComboBoxItem { Content = value, Tag = value });
            box.SelectedValue = value ?? string.Empty;
            return box;
        }
        /// <summary>窄屏固定显示当前真实工位的名称与稳定标识，随表单输入同步。</summary>
        private void UpdateStationIdentity()
        {
            string name = _stationName?.Text ?? _station?.Name;
            NarrowStationIdentityText.Text = _station == null ? T("未选择工位")
                : T("正在编辑工位") + "：" + (string.IsNullOrWhiteSpace(name) ? T("工位名称未填写") : name)
                    + " · " + _station.StationId;
        }
        /// <summary>输入名称只改变表单和身份提示，不提交配置。</summary>
        private void StationNameChanged(object sender, TextChangedEventArgs e) { UpdateStationIdentity(); }
        /// <summary>两个相关的工位字段并排，保留原输入控件供校验和保存。</summary>
        private UniformGrid StationFieldPair(string leftLabel, FrameworkElement left, string rightLabel, FrameworkElement right)
        {
            var pair = new UniformGrid { Columns = 2 };
            pair.Children.Add(StationField(leftLabel, left, new Thickness(0, 0, 7, 0)));
            pair.Children.Add(StationField(rightLabel, right, new Thickness(7, 0, 0, 0)));
            return pair;
        }
        /// <summary>让工位字段标签与输入成组，较长的标签可以换行。</summary>
        private StackPanel StationField(string label, FrameworkElement input, Thickness margin)
        {
            var field = new StackPanel { Margin = margin };
            field.Children.Add(TaskEditingUi.Label(this, label));
            field.Children.Add(input);
            return field;
        }
        /// <summary>模式切换保留未提交输入，保存时清除不适用的握手引用。</summary>
        private void ModeChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || !(_mode.SelectedValue is StationTaskMode mode)) return;
            if (mode != StationTaskMode.OnRequest && _station?.AutomaticTasks?.Count > 1)
            {
                _loading = true;
                _mode.SelectedValue = StationTaskMode.OnRequest;
                _loading = false;
                ShowError(new InvalidOperationException(T("请先移除其他自动任务再切换运行方式")));
                return;
            }
            UpdateModeFields(mode);
        }
        /// <summary>显示当前模式实际使用的工位参数，不改写未提交的输入。</summary>
        private void UpdateModeFields(StationTaskMode mode)
        {
            _signals.Visibility = mode == StationTaskMode.OnRequest ? Visibility.Visible : Visibility.Collapsed;
            if (_automaticTasksPanel != null)
                _automaticTasksPanel.Visibility = mode == StationTaskMode.OnRequest ? Visibility.Visible : Visibility.Collapsed;
            _intervalLabel.Visibility = _interval.Visibility = Visibility.Visible;
            _intervalLabel.Text = T(mode == StationTaskMode.OnRequest ? "复归后间隔(ms)" : "周期间隔(ms)");
        }
        /// <summary>显示任务名称，同时稳定保存 TaskId。</summary>
        private ComboBox TaskChoices(string id)
        {
            var box = new ComboBox { MinHeight = 30, SelectedValuePath = "Tag" }; box.Items.Add(new ComboBoxItem { Content = "", Tag = "" });
            foreach (var task in _workspace.Tasks)
                box.Items.Add(new ComboBoxItem { Content = task.Definition.Name + " [" + task.Definition.TaskId + "]",
                    Tag = string.Equals(task.Definition.TaskId, id, StringComparison.OrdinalIgnoreCase) ? id : task.Definition.TaskId });
            if (!string.IsNullOrEmpty(id) && !_workspace.Tasks.Any(task => string.Equals(task.Definition.TaskId, id, StringComparison.OrdinalIgnoreCase))) box.Items.Add(new ComboBoxItem { Content = id + " (?)", Tag = id });
            box.SelectedValue = id ?? ""; return box;
        }
        /// <summary>读取设备和工位字段，整数失败时不继续切换或保存。</summary>
        private bool ReadSettings()
        {
            if (_workspace == null || _machineName == null) return true;
            try
            {
                if (_station != null && !(_mode.SelectedValue is StationTaskMode))
                    throw new InvalidOperationException(T("请选择运行方式"));
                var mode = _station == null ? StationTaskMode.Once : (StationTaskMode)_mode.SelectedValue;
                if (_station?.AutomaticTasks?.Count > 1 && mode != StationTaskMode.OnRequest)
                    throw new InvalidOperationException(T("请先移除其他自动任务再切换运行方式"));
                int interval = _station == null ? 20
                    : _interval.Visibility == Visibility.Collapsed ? _station.CycleIntervalMs : TaskEditingUi.Integer(_interval, _intervalLabel.Text);
                if (_station?.AutomaticTasks?.Count > 1)
                {
                    string selectedTaskId = _stationTask.SelectedValue as string;
                    string primaryName = _workspace.Tasks.FirstOrDefault(item =>
                        string.Equals(item.Definition.TaskId, selectedTaskId, StringComparison.OrdinalIgnoreCase))?.Definition.Name ?? selectedTaskId;
                    if (_station.AutomaticTasks.Skip(1).Any(binding => string.Equals(binding?.Name, primaryName, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException(T("首个自动任务与其他任务名称重复"));
                }
                _workspace.Machine.Name = _machineName.Text;
                _workspace.Machine.InitializationTaskId = string.IsNullOrEmpty(_initialization.SelectedValue as string) ? null : (string)_initialization.SelectedValue;
                _workspace.Machine.NamedResources = _resources.Text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(value => value.Trim()).ToList();
                if (_station != null)
                {
                    _station.Name = _stationName.Text; _station.TaskId = _stationTask.SelectedValue as string ?? ""; _station.Mode = mode;
                    _station.Enabled = Equals(_enabled.SelectedValue, true); _station.CycleIntervalMs = interval;
                    _station.RequestVariable = _station.Mode == StationTaskMode.OnRequest ? _request.SelectedValue as string : null;
                    _station.CompletedVariable = _station.Mode == StationTaskMode.OnRequest ? _complete.SelectedValue as string : null;
                    SyncPrimaryAutomaticTask();
                    SaveStationOperatorActions();
                }
                return true;
            }
            catch (Exception error) { ShowError(error); return false; }
        }
        /// <summary>新增单次工位草稿；任务留待配置，默认不参与运行。</summary>
        private void AddStation_Click(object sender, RoutedEventArgs e)
        {
            if (_workspace == null || !TryCaptureConfigurationIdentity(out long version, "taskStations") || !ReadSettings()) return;
            try
            {
                OperatorPermissionCheck.Ensure(OperatorIdentity, version, IdentityPermission.Configure, "taskStations");
                var station = new StationTaskConfiguration
                {
                    StationId = "Station_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                    Name = T("新工位"), TaskId = string.Empty, Enabled = false,
                    Mode = StationTaskMode.Once, CycleIntervalMs = 20
                };
                _workspace.Machine.Stations.Add(station);
                _station = station;
                MarkDirty();
                Rebuild();
            }
            catch (Exception error) { ShowError(error); }
        }
        /// <summary>移除仅改变草稿清单，需要明确确认。</summary>
        private void RemoveStation_Click(object sender, RoutedEventArgs e)
        {
            if (_station == null || _workspace == null || !TryCaptureConfigurationIdentity(out long version, "taskStations")) return;
            StationTaskConfiguration selected = _station;
            if (MessageBox.Show(T("确认移除工位") + "：" + selected.Name, T("移除工位"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!ReadSettings()) return;
            try
            {
                OperatorPermissionCheck.Ensure(OperatorIdentity, version, IdentityPermission.Configure, "taskStations");
                if (!ReferenceEquals(selected, _station) || !_workspace.Machine.Stations.Remove(selected))
                    throw new InvalidOperationException(T("工位配置已变化，请重新选择"));
                _station = null;
                MarkDirty();
                Rebuild();
            }
            catch (Exception error) { ShowError(error); }
        }
        /// <summary>新增独立任务草稿后留在任务库；筛选隐藏新行时仍保留其身份，待人员明确进入编辑。</summary>
        private void NewTask_Click(object sender, RoutedEventArgs e)
        {
            if (_workspace == null || !ReadSettings()) return; string id = "Task_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var root = (SequenceNode)TaskEditorNodes.New("Sequence");
            var initialStep = TaskEditorNodes.New("Delay"); initialStep.Name = T("延时"); root.Children.Add(initialStep);
            var entry = new TaskWorkspaceTask { FileName = id + ".json", Definition = new TaskDefinition { TaskId = id, Name = T("新任务"), Root = root } };
            _workspace.Tasks.Add(entry);
            _librarySelectionId = id;
            _refreshingLibraryFilter = true;
            try { TasksGrid.SelectedItem = null; }
            finally { _refreshingLibraryFilter = false; }
            MarkDirty(); Rebuild(); MainTabs.SelectedIndex = 1;
            RefreshPermission(null, EventArgs.Empty);
        }
        /// <summary>复制完整任务但更新任务与内部节点 ID，子任务目标仍为原引用。</summary>
        private void CopyTask_Click(object sender, RoutedEventArgs e)
        {
            var source = SelectedLibraryTask;
            if (source == null || !ReadSettings()) return;
            var copy = TaskEditorNodes.CopyTask(source.Definition); copy.TaskId = "Task_" + Guid.NewGuid().ToString("N").Substring(0, 8); copy.Name += " " + T("副本"); copy.Revision = 1; TaskEditorNodes.RenewIds(copy.Root);
            var entry = new TaskWorkspaceTask { FileName = copy.TaskId + ".json", Definition = copy }; _workspace.Tasks.Add(entry); _dirty = true; OpenEditor(entry);
        }
        /// <summary>只导入受限 JSON 任务，不加载程序集或执行脚本。</summary>
        private void ImportTask_Click(object sender, RoutedEventArgs e)
        {
            if (_workspace == null || !ReadSettings()) return; var picker = new OpenFileDialog { Filter = "Task JSON|*.json", Multiselect = false };
            if (picker.ShowDialog() != true) return;
            try
            {
                if (new FileInfo(picker.FileName).Length > 4 * 1024 * 1024) throw new InvalidDataException("任务文件超过 4MB，拒绝导入。");
                TaskDefinition task = TaskDefinitionJson.Deserialize(File.ReadAllText(picker.FileName));
                var nodes = AllNodes(task.Root).ToList();
                if (string.IsNullOrWhiteSpace(task.TaskId) || task.TaskId != task.TaskId.Trim() || !(task.Root is SequenceNode)
                    || nodes.Any(node => string.IsNullOrWhiteSpace(node.Id) || node.Id != node.Id.Trim())
                    || nodes.Select(node => node.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != nodes.Count)
                    throw new InvalidDataException("导入任务的标识、顺序根或节点 ID 无效，请先修正源文件。");
                if (_workspace.Tasks.Any(item => string.Equals(item.Definition.TaskId, task.TaskId, StringComparison.OrdinalIgnoreCase))) throw new InvalidOperationException("任务 ID 已存在，请使用复制任务建立独立任务。");
                var entry = new TaskWorkspaceTask { FileName = "Task_" + Guid.NewGuid().ToString("N") + ".json", Definition = task }; _workspace.Tasks.Add(entry); _dirty = true; OpenEditor(entry);
            }
            catch (Exception error) { ShowError(error); }
        }
        /// <summary>选中任务后打开独立定义副本，重复双击空白行无作用。</summary>
        private void EditTask_Click(object sender, RoutedEventArgs e)
        {
            TaskWorkspaceTask task = SelectedLibraryTask;
            if (ReferenceEquals(sender, TasksGrid))
            {
                // 双击只作用于鼠标所在的可见行；工具栏仍可编辑筛选外保留的任务。
                var row = ItemsControl.ContainerFromElement(TasksGrid, e.OriginalSource as DependencyObject) as DataGridRow;
                task = (row?.Item as TaskLibraryRow)?.Source;
            }
            if (task != null && ReadSettings()) OpenEditor(task);
        }
        /// <summary>工位行内直接进入其任务，仍先提交当前有效配置字段。</summary>
        private void EditStationTask_Click(object sender, RoutedEventArgs e)
        {
            if (!ReadSettings() || !(((Button)sender).Tag is StationTaskConfiguration station)) return;
            OpenTaskById(station.TaskId);
        }
        /// <summary>按稳定标识进入已有任务，供工位行和独立四页预览共用。</summary>
        public bool OpenTaskById(string taskId)
        {
            if (_workspace == null || !ReadSettings()) return false;
            if (_editor != null)
            {
                if (string.Equals(_editingEntry.Definition.TaskId, taskId, StringComparison.OrdinalIgnoreCase)) return true;
                if (!_editor.ConfirmLeave()) return false;
            }
            var task = _workspace.Tasks.FirstOrDefault(item => string.Equals(item.Definition.TaskId, taskId, StringComparison.OrdinalIgnoreCase));
            if (task == null) { SetActionStatusText(T("未选择或引用失效")); return false; }
            OpenEditor(task);
            return _editor != null && ReferenceEquals(_editingEntry, task)
                && string.Equals(_editor.Definition.TaskId, taskId, StringComparison.OrdinalIgnoreCase);
        }
        /// <summary>外部预览导航返回配置页时，仍先让人员决定如何处理未保存任务。</summary>
        public bool ReturnToConfiguration()
        {
            if (_editor == null) return true;
            if (!_editor.ConfirmLeave()) return false;
            EditorBack(this, EventArgs.Empty); return true;
        }
        /// <summary>编辑器占用同一工作区，已有页面跳转后可以返回原草稿。</summary>
        private void OpenEditor(TaskWorkspaceTask entry)
        {
            try
            {
                // 从工位行或任务库进入时保留原页签；侧栏再次选择可覆盖返回位置。
                _requestedConfigurationArea = CurrentConfigurationArea;
                var catalog = _store.LoadCatalog(_workspace);
                var editor = new TaskEditorView(entry.Definition, catalog,
                    () => _store.LoadCatalog(_workspace),
                    _workspace.Tasks.Where(item => !ReferenceEquals(item, entry)).Select(item => item.Definition), _actions);
                editor.SetLanguage(_language); editor.DraftSaved += EditorSaved; editor.CheckAndUpdateRequested += EditorCheckAndUpdate;
                editor.BackRequested += EditorBack; editor.ReferenceRequested += EditorReference;
                editor.BackupExportRequested += EditorExportBackup;
                editor.BackupRestoreRequested += EditorBackupRestore;
                editor.ReadCurrentFlowRequested += EditorReadCurrentFlow;
                editor.SetTaskNavigator(_workspace.Tasks, OpenTaskById);
                // 构造失败时保留原编辑器和原任务身份，不能让后续保存写到另一个任务。
                _catalog = catalog; _editingEntry = entry; _editor = editor;
                ContentHost.Content = editor; ShowEditor(true); RefreshPermission(null, EventArgs.Empty);
                ConfigurationAreaChanged?.Invoke(TaskConfigurationArea.Library);
            }
            catch (Exception error) { ShowError(error); }
        }
        /// <summary>先把完整设备草稿写成功，编辑器才显示保存成功。</summary>
        private void EditorSaved(object sender, EventArgs e)
        {
            var previous = _editingEntry.Definition;
            try { CaptureWorkspaceConfigurationIdentity(); _editingEntry.Definition = TaskEditorNodes.CopyTask(_editor.Definition); _store.SaveDraft(_workspace); _dirty = false; _lastCheckIssues = null; ClearLibraryReferences(); SetStatusText(T("草稿已保存，未改变运行版本")); }
            catch { _editingEntry.Definition = previous; throw; }
        }
        /// <summary>编辑页的组合入口复用工作区检查与更新路径。</summary>
        private void EditorCheckAndUpdate(object sender, EventArgs e)
        {
            CheckAndUpdate_Click(sender, new RoutedEventArgs());
        }
        /// <summary>导出完整设备工作区并带入编辑器未保存的任务字段。</summary>
        private void EditorExportBackup(object sender, EventArgs e)
        {
            var editedTask = new TaskWorkspaceTask { FileName = _editingEntry.FileName, Definition = _editor.Definition };
            ExportWorkspaceBackup(editedTask);
        }
        /// <summary>导出保留当前编辑，恢复或重载前先走既有离开确认。</summary>
        private void EditorBackupRestore(object sender, EventArgs e)
        {
            var dialog = new TaskBackupActionsWindow(_language) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true) return;
            if (dialog.SelectedAction == TaskBackupAction.Export) { EditorExportBackup(sender, e); return; }
            if (!ReturnToConfiguration()) return;
            if (dialog.SelectedAction == TaskBackupAction.Restore) RestoreWorkspaceBackup();
            else if (dialog.SelectedAction == TaskBackupAction.LoadLatestDraft) LoadLatestDraft();
            else if (dialog.SelectedAction == TaskBackupAction.ReloadRuntimeFiles) ReloadRuntimeFiles();
        }
        private void EditorReadCurrentFlow(object sender, EventArgs e)
        {
            CurrentFlowRequested?.Invoke(this, EventArgs.Empty);
        }
        /// <summary>返回任务库；没有保存任务修改时保留仍然有效的整机检查结果。</summary>
        private void EditorBack(object sender, EventArgs e)
        {
            IReadOnlyList<TaskValidationIssue> previousCheckIssues = _lastCheckIssues;

            // 返回目标是刚编辑的真实任务；即使被当前筛选隐藏，也不回退到进入前的旧选择。
            _librarySelectionId = _editingEntry?.Definition.TaskId;
            _refreshingLibraryFilter = true;
            try { TasksGrid.SelectedItem = null; }
            finally { _refreshingLibraryFilter = false; }
            ContentHost.Content = MainTabs;
            _editor = null;
            ShowEditor(false);
            Rebuild();

            if (previousCheckIssues != null)
            {
                _lastCheckIssues = previousCheckIssues;
                ShowIssues(_lastCheckIssues);
                RefreshLibraryRows();
            }

            MainTabs.SelectedItem = _requestedConfigurationArea == TaskConfigurationArea.Resources ? SharedResourcesTab
                : _requestedConfigurationArea == TaskConfigurationArea.Library ? LibraryTab : StationsTab;
            UpdateTaskLibraryActions();
            ConfigurationAreaChanged?.Invoke(_requestedConfigurationArea);
            TasksGrid.SelectedItem = TasksGrid.Items.Cast<TaskLibraryRow>()
                .FirstOrDefault(row => ReferenceEquals(row.Source, _editingEntry));
            SetStatusText(_dirty ? T("有未保存修改，运行版本未改变") : T("草稿与现有目录已载入"));
            RefreshPermission(null, EventArgs.Empty);
        }
        /// <summary>编辑器显示自己的工具栏和问题表，避免同屏重复两套保存检查。</summary>
        private void ShowEditor(bool visible)
        {
            SetPreparationSectionVisibility(visible || MainTabs.SelectedItem == PreparationTab);
            ShowIssues(new TaskValidationIssue[0]);
        }
        /// <summary>只传递已有对象定位请求。</summary>
        private void EditorReference(object sender, TaskReferenceEventArgs e) { ReferenceRequested?.Invoke(this, e); }
        /// <summary>查看引用与删除保护使用同一来源，包含独立准备项及具体文件字段。</summary>
        private List<string> References(string id)
        {
            return _store.FindTaskReferences(_workspace, id).Select(ReferenceText).ToList();
        }
        /// <summary>沿明确子节点关系遍历，不反射读取对象。</summary>
        private static IEnumerable<TaskNode> AllNodes(TaskNode node)
        { yield return node; foreach (var child in TaskEditorNodes.Children(node)) foreach (var item in AllNodes(child)) yield return item; }
        /// <summary>引用窗口只显示关系，不改变任务。</summary>
        private void References_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedLibraryTask == null || !ReadSettings()) return;
            try { ShowLibraryReferences(SelectedLibraryTask); }
            catch (Exception error) { ShowError(error); }
        }
        /// <summary>被引用任务不能删除；确认后只从草稿移除。</summary>
        private void RemoveTask_Click(object sender, RoutedEventArgs e)
        {
            var task = SelectedLibraryTask;
            if (task == null || !ReadSettings()) return;
            try
            {
                var references = References(task.Definition.TaskId);
                if (references.Count > 0) { SetActionStatusText(T("任务仍被引用，不能删除") + "\n" + string.Join("\n", references)); return; }
                if (MessageBox.Show(T("确认删除任务") + "：" + task.Definition.Name, T("删除任务"), MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                // 确认窗口停留期间准备文件可能被外部修改，删除草稿前再读一次真实引用。
                references = References(task.Definition.TaskId);
                if (references.Count > 0) { SetActionStatusText(T("任务仍被引用，不能删除") + "\n" + string.Join("\n", references)); return; }
                _workspace.Tasks.Remove(task); _dirty = true; Rebuild();
            }
            catch (Exception error) { RefreshTaskDeletePermission(); ShowError(error); }
        }
        /// <summary>一次完成草稿保存和完整检查；检查发现问题时仍保留草稿供修改。</summary>
        private void SaveAndCheck_Click(object sender, RoutedEventArgs e)
        {
            if (!SaveDraft() || _editor != null) return;
            Check_Click(sender, e);
            if (_lastCheckIssues != null) SetStatusText(T("草稿已保存") + "；" + StatusText.Text);
            RevealStatusText();
        }
        /// <summary>先留存完整草稿，再核对整机任务；只有检查通过才进入文件更新确认。</summary>
        private void CheckAndUpdate_Click(object sender, RoutedEventArgs e)
        {
            if (_workspace == null || !SaveDraft()) return;
            string editedTaskId = _editor?.Definition.TaskId;
            if (_editor != null)
            {
                // 工作区检查涵盖工位与其他任务；返回任务库后才能完整显示定位列表。
                _requestedConfigurationArea = TaskConfigurationArea.Library;
                EditorBack(this, EventArgs.Empty);
            }

            Check_Click(this, new RoutedEventArgs());
            if (_lastCheckIssues == null) return;
            if (_lastCheckIssues.Any(issue => issue.Severity == TaskIssueSeverity.Error))
            {
                SetActionStatusText(T("草稿已保存但检查未通过"));
                return;
            }
            if (_sourceChanged)
            {
                SetActionStatusText(T("来源文件已经变化，请先同步草稿或重新载入运行文件"));
                return;
            }
            if (!ApplyWorkspace() || editedTaskId == null) return;
            var updated = _workspace.Tasks.FirstOrDefault(task =>
                string.Equals(task.Definition.TaskId, editedTaskId, StringComparison.OrdinalIgnoreCase));
            if (updated != null)
            {
                OpenEditor(updated);
                _editor?.ShowUpdatedNotice(_lastApplyWarning);
            }
        }
        /// <summary>打开低频维护操作，不把备份和草稿恢复按钮放在日常工具栏。</summary>
        private void BackupRestore_Click(object sender, RoutedEventArgs e)
        {
            if (_editor == null && ReferenceEquals(MainTabs.SelectedItem, LibraryTab))
            {
                bool show = LibraryBackupActions.Visibility != Visibility.Visible;
                LibraryBackupActions.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (show) Dispatcher.BeginInvoke(new Action(() => LibraryBackupActions.BringIntoView()), DispatcherPriority.Loaded);
                return;
            }
            var dialog = new TaskBackupActionsWindow(_language) { Owner = Window.GetWindow(this) };
            if (dialog.ShowDialog() != true) return;

            if (dialog.SelectedAction == TaskBackupAction.Export) ExportWorkspaceBackup(null);
            else if (dialog.SelectedAction == TaskBackupAction.Restore) RestoreWorkspaceBackup();
            else if (dialog.SelectedAction == TaskBackupAction.LoadLatestDraft) LoadLatestDraft();
            else if (dialog.SelectedAction == TaskBackupAction.ReloadRuntimeFiles) ReloadRuntimeFiles();
        }
        /// <summary>从来源变更提示旁直接进入安全重载流程；重载前仍会确认并保留草稿副本。</summary>
        private void ReloadRuntimeFiles_Click(object sender, RoutedEventArgs e)
        {
            ReloadRuntimeFiles();
        }
        /// <summary>先保留完整草稿副本，再把草稿绑定到当前来源并立即检查引用。</summary>
        private void RebaseDraft_Click(object sender, RoutedEventArgs e)
        {
            if (_workspace == null || _editor != null || !CanResolveTaskSources() || !ReadSettings()) return;
            if (!TryCaptureConfigurationIdentity(out long identityVersion)) return;
            if (MessageBox.Show(T("保留草稿并同步来源确认说明"), T("保留草稿并同步来源"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!CanResolveTaskSources()) return;

            try
            {
                EnsureWorkspaceConfigurationIdentity(identityVersion);
                _store.SaveDraft(_workspace);
                _dirty = false;
                string backupPath = _store.RebaseDraftToCurrentSources(_workspace);
                _activeWorkspace = _store.Load(_machineId, false);
                _catalog = _store.LoadCatalog(_workspace);
                string preparationSignature;
                _sourceChanged = ComputeSourceSignatureForAction(out preparationSignature) != _workspace.BaseSignature;
                Rebuild();

                _lastCheckIssues = _store.Check(_workspace);
                ShowIssues(_lastCheckIssues);
                RefreshLibraryRows();
                _sourceChanged = ComputeSourceSignatureForAction(out preparationSignature) != _workspace.BaseSignature;
                _observedPreparationSignature = preparationSignature;
                _sourceReadFailed = false;
                _sourceReadError = null;
                bool hasErrors = _lastCheckIssues.Any(issue => issue.Severity == TaskIssueSeverity.Error);
                SetActionStatusText(T("草稿来源已同步") + "；" + T(hasErrors ? "检查发现问题" : _lastCheckIssues.Count > 0 ? "检查有提醒" : "检查通过")
                    + (_sourceChanged ? "；" + T("来源文件再次变化，请重新检查") : "") + "\n"
                    + T("同步前草稿备份") + "：" + backupPath);
                RefreshPermission(null, EventArgs.Empty);
            }
            catch (Exception error) { RefreshSourceAfterActionFailure(); ShowError(error); RefreshPermission(null, EventArgs.Empty); }
        }
        /// <summary>把当前页面内容导出到人员选择的 JSON 文件，可选带入尚未保存的任务。</summary>
        private void ExportWorkspaceBackup(TaskWorkspaceTask editedTask)
        {
            if (_workspace == null || !ReadSettings()) return;
            var dialog = new SaveFileDialog
            {
                Title = T("请选择任务配置备份保存位置"),
                Filter = T("任务配置备份文件过滤器"),
                DefaultExt = ".json",
                AddExtension = true,
                OverwritePrompt = true,
                FileName = "TaskBackup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".json"
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;

            try
            {
                _store.ExportBackup(_workspace, dialog.FileName, editedTask);
                SetActionStatusText(T("任务配置备份已导出") + "\n" + dialog.FileName);
                if (editedTask != null) _editor?.ShowBackupExported(dialog.FileName);
            }
            catch (Exception error) { ShowError(error); }
        }
        /// <summary>确认后把所选备份恢复为草稿，自动检查且不改写运行任务文件。</summary>
        private void RestoreWorkspaceBackup()
        {
            if (!TryCaptureConfigurationIdentity(out long identityVersion)) return;
            var dialog = new OpenFileDialog
            {
                Title = T("请选择要恢复的任务配置备份"),
                Filter = T("任务配置备份文件过滤器"),
                CheckFileExists = true,
                Multiselect = false
            };
            if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
            if (MessageBox.Show(T("恢复备份确认说明") + "\n" + dialog.FileName, T("从备份恢复为草稿"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (_workspace == null || !ReadSettings()) return;

            try
            {
                EnsureWorkspaceConfigurationIdentity(identityVersion);
                string currentCopy = _store.SaveLocalCopy(_workspace);
                _store.ImportBackupAsDraft(_machineId, dialog.FileName);
                TaskWorkspaceDocument previousWorkspace = _workspace;
                LoadWorkspace();
                if (_workspace == null || ReferenceEquals(_workspace, previousWorkspace)) return;

                Check_Click(this, new RoutedEventArgs());
                if (_lastCheckIssues != null)
                {
                    bool hasErrors = _lastCheckIssues.Any(item => item.Severity == TaskIssueSeverity.Error);
                    SetActionStatusText(T(hasErrors ? "备份已恢复为草稿，检查发现问题"
                        : _lastCheckIssues.Count > 0 ? "备份已恢复为草稿，检查有提醒" : "备份已恢复为草稿，检查通过")
                        + "\n" + T("恢复前草稿已自动保留") + "：" + currentCopy);
                }
            }
            catch (Exception error) { ShowError(error); }
        }
        /// <summary>读取其他窗口刚保存的草稿前，自动保留本窗口当前内容。</summary>
        private void LoadLatestDraft()
        {
            if (!TryCaptureConfigurationIdentity(out long identityVersion)) return;
            if (MessageBox.Show(T("读取最新草稿确认说明"), T("重新读取最新草稿"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            try
            {
                EnsureWorkspaceConfigurationIdentity(identityVersion);
                string currentCopy = null;
                if (_workspace != null)
                {
                    if (!ReadSettings()) return;
                    currentCopy = _store.SaveLocalCopy(_workspace);
                }
                TaskWorkspaceDocument previousWorkspace = _workspace;
                LoadWorkspace();
                if (currentCopy != null && !ReferenceEquals(_workspace, previousWorkspace))
                    SetActionStatusText(T("草稿已重新读取，当前内容已保留") + "\n" + currentCopy);
            }
            catch (Exception error) { ShowError(error); }
        }
        /// <summary>编辑器打开时由编辑器提交字段；否则保存完整工位清单。</summary>
        private bool SaveDraft()
        {
            if (_editor != null) return _editor.SaveDraft();
            if (_workspace == null || !ReadSettings()) return false;
            try { CaptureWorkspaceConfigurationIdentity(); _store.SaveDraft(_workspace); _dirty = false; SetStatusText(T("草稿已保存，未改变运行版本")); Rebuild(); return true; }
            catch (Exception error) { ShowError(error); return false; }
        }
        /// <summary>使用最新目录与准备配置检查；检查过程中来源再次变化时不保留过期的成功结论。</summary>
        private void Check_Click(object sender, RoutedEventArgs e)
        {
            if (_editor != null) { SetStatusText(T("请先保存并返回任务配置")); return; }
            if (_workspace == null || !ReadSettings()) return;
            try
            {
                string preparationSignature;
                string before = ComputeSourceSignatureForAction(out preparationSignature);
                var issues = _store.Check(_workspace);
                var catalog = _store.LoadCatalog(_workspace);
                string after = ComputeSourceSignatureForAction(out preparationSignature);
                _observedPreparationSignature = preparationSignature;
                _sourceReadFailed = false;
                _sourceReadError = null;
                _sourceChanged = after != _workspace.BaseSignature;
                // 已先读取当前工位输入；刷新目录只更新可选项，来源变化仍须显式同步。
                _catalog = catalog;
                BuildStation(_station);
                _lastCheckIssues = before == after ? issues : null;
                ShowIssues(_lastCheckIssues ?? new TaskValidationIssue[0]);
                RefreshLibraryRows();
                SetStatusText(_lastCheckIssues == null ? T("来源文件再次变化，请重新检查")
                    : T("检查完成，双击问题定位") + " · " + CapabilityCheckScope()
                        + (_sourceChanged ? " · " + T("来源文件已经变化，请重新载入") : ""));
                RefreshPermission(null, EventArgs.Empty);
            }
            catch (Exception error)
            {
                RefreshSourceAfterActionFailure();
                ShowError(error);
                RefreshPermission(null, EventArgs.Empty);
            }
        }
        /// <summary>说明检查覆盖的范围；后端能力通过不等于现场准备或动作已完成。</summary>
        private string CapabilityCheckScope()
        {
            bool english = string.Equals(_language, "en-US", StringComparison.OrdinalIgnoreCase);
            if (_executionCapabilities == null)
                return english ? "Definition check only; backend capabilities not supplied." : "仅核对定义；未提供当前后端能力。";
            return (english ? "Includes backend capability checks: " : "已纳入后端能力检查：")
                + _executionCapabilities.BackendName
                + (english ? "; loading and preparation remain required." : "；仍需重新装载和设备准备。");
        }

        /// <summary>更新正式任务文件前后都核对会话状态；存储层复核能力、引用及来源签名。</summary>
        private void Apply_Click(object sender, RoutedEventArgs e) { ApplyWorkspace(); }
        private bool ApplyWorkspace()
        {
            if (_workspace == null || _editor != null || !ReadSettings()) return false;
            try
            {
                long identityVersion = CaptureWorkspaceConfigurationIdentity();
                string blocked = _getBlockedReason(); if (!string.IsNullOrEmpty(blocked)) throw new InvalidOperationException(blocked);
                var issues = _store.Check(_workspace); ShowIssues(issues);
                if (issues.Any(item => item.Severity == TaskIssueSeverity.Error)) { SetActionStatusText(T("存在错误，不能应用")); return false; }
                if (MessageBox.Show(T("确认更新以下任务文件") + "\n" + string.Join("\n", _workspace.Tasks.Select(item => item.Definition.Name)), T("更新任务文件"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return false;
                EnsureWorkspaceConfigurationIdentity(identityVersion);
                blocked = _getBlockedReason(); if (!string.IsNullOrEmpty(blocked)) throw new InvalidOperationException(blocked);
                string warning; _workspace = _store.Apply(_workspace, out warning); _lastApplyWarning = warning; _activeWorkspace = _store.Load(_machineId, false); _catalog = _store.LoadCatalog(_workspace); _dirty = false; _sourceChanged = false; _lastCheckIssues = null; Rebuild();
                SetActionStatusText(T("任务文件已更新") + (warning == null ? "" : "\n" + warning));
                return true;
            }
            catch (Exception error) { ShowError(error); return false; }
        }
        /// <summary>明确放弃草稿并重新读取运行任务文件，执行前保留当前页面内容。</summary>
        private void ReloadRuntimeFiles()
        {
            if (!CanResolveTaskSources()) return;
            if (!TryCaptureConfigurationIdentity(out long identityVersion)) return;
            if (MessageBox.Show(T("放弃草稿并读取运行版本确认说明"), T("放弃草稿并读取运行版本"), MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            if (!CanResolveTaskSources()) return;
            try
            {
                string currentCopy = null;
                if (_workspace != null)
                {
                    if (!ReadSettings()) return;
                    currentCopy = _store.SaveLocalCopy(_workspace);
                }
                EnsureWorkspaceConfigurationIdentity(identityVersion);
                _store.DiscardDraft(_machineId);
                _editor = null;
                ContentHost.Content = MainTabs;
                TaskWorkspaceDocument previousWorkspace = _workspace;
                LoadWorkspace();
                if (currentCopy != null && !ReferenceEquals(_workspace, previousWorkspace))
                    SetActionStatusText(T("已读取运行版本，草稿内容已保留") + "\n" + currentCopy);
            }
            catch (Exception error) { ShowError(error); }
        }
        /// <summary>恢复上次半应用前同样要求没有活动会话。</summary>
        private void Recover_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                long identityVersion = CaptureWorkspaceConfigurationIdentity();
                string blocked = _getBlockedReason(); if (!string.IsNullOrEmpty(blocked)) throw new InvalidOperationException(blocked);
                if (MessageBox.Show(T("确认恢复上次应用前的任务文件"), T("恢复上次应用"), MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                blocked = _getBlockedReason(); if (!string.IsNullOrEmpty(blocked)) throw new InvalidOperationException(blocked);
                EnsureWorkspaceConfigurationIdentity(identityVersion);
                _store.RecoverPendingApply(_machineId); LoadWorkspace();
            }
            catch (Exception error) { ShowError(error); }
        }
        /// <summary>双击检查问题进入对应任务，清单问题保留在工位安排页。</summary>
        private void IssueOpen(object sender, RoutedEventArgs e)
        {
            if (!(IssuesGrid.SelectedItem is TaskEditingIssueRow row) || _workspace == null || !ReadSettings()) return;
            TaskValidationIssue issue = row.Issue;
            var task = _workspace.Tasks.FirstOrDefault(item => item.Definition.TaskId == issue.TaskId);
            if (task != null) { OpenEditor(task); _editor?.FocusIssue(issue); } else { MainTabs.SelectedIndex = 0; SetStatusText(issue.Message); }
        }
        /// <summary>任务清单或当前编辑器存在尚未保存的内容时为真。</summary>
        public bool HasUnsavedChanges { get { return _dirty || (_editor != null && _editor.IsDirty) || PreparationEditor.IsDirty; } }

        /// <summary>允许自动检查提供关闭选择；正式页面默认使用现场确认窗口。</summary>
        private Func<MessageBoxResult> _preparationClosePrompt = null;

        /// <summary>Host 关闭时允许保存、放弃或取消；不能因关闭丢失人员编辑。</summary>
        public bool ConfirmClose()
        {
            if (PreparationEditor.IsDirty)
            {
                var preparationAnswer = _preparationClosePrompt != null ? _preparationClosePrompt()
                    : MessageBox.Show(T("准备配置关闭确认说明"), T("准备配置未保存"),
                        MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                if (preparationAnswer != MessageBoxResult.No)
                {
                    if (preparationAnswer == MessageBoxResult.Yes)
                    {
                        if (_preparationEditorDetached) PreparationConfigurationRequested?.Invoke();
                        else if (_editor == null) MainTabs.SelectedItem = PreparationTab;
                    }
                    return false;
                }
            }
            if (_editor != null && !_editor.ConfirmLeave()) return false;
            if (!_dirty) return true;
            var answer = MessageBox.Show(T("是否保存设备任务草稿"), T("未保存修改"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            return answer == MessageBoxResult.No || answer == MessageBoxResult.Yes && SaveDraft();
        }
        /// <summary>运行方式使用现场易懂文字。</summary>
        private static string ModeName(StationTaskMode mode)
        { return mode == StationTaskMode.Once ? "单次执行" : mode == StationTaskMode.Cyclic ? "独立循环" : "请求触发"; }
    }
    /// <summary>工位表只读显示行，编辑值继续存于原清单模型。</summary>
    internal sealed class TaskStationEditRow
    {
        /// <summary>工位配置原对象。</summary>
        public StationTaskConfiguration Source { get; private set; }
        /// <summary>任务的可读显示名称。</summary>
        public string TaskName { get; private set; }
        /// <summary>翻译后的运行方式。</summary>
        public string Mode { get; private set; }
        /// <summary>草稿工位的参与状态，已按页面语言翻译。</summary>
        public string Participation { get; private set; }
        /// <summary>失效或未绑定的任务不能从工位表直接进入编辑器。</summary>
        public bool CanEditTask { get; private set; }
        /// <summary>构造只读显示，不复制另一份可写配置。</summary>
        internal TaskStationEditRow(StationTaskConfiguration source, string task, string mode, string participation, bool canEditTask)
        { Source = source; TaskName = task; Mode = mode; Participation = participation; CanEditTask = canEditTask; }
    }
}
