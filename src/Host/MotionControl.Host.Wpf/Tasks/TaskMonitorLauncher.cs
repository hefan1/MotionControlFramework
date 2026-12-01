using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.MachineDevice;
using MotionControl.TaskEngine.Resources;
using MotionControl.TaskEngine.Wpf.Simulation;
using MotionControl.TaskEngine.Wpf.Views;
using MotionControl.TaskEngine.Device.Actions;

namespace MotionControl.Host.Wpf.Tasks
{
    /// <summary>在正式 Host 中加载任务、运行整机任务并显示现场步骤与报警。</summary>
    internal sealed partial class TaskMonitorLauncher : UserControl
    {
        /// <summary>复用当前设备配置服务。</summary>
        private readonly MachineConfigurationStore _store;
        private readonly DeviceActionRegistry _actions;
        private readonly Action _validateProject;
        /// <summary>当前设备标识。</summary>
        private readonly string _machineId;
        /// <summary>负责导航到已有配置和监控页面的主窗口。</summary>
        private readonly MainWindow _host;
        /// <summary>页面操作状态与目录读取结果。</summary>
        private readonly TextBlock _status;
        /// <summary>运行入口的当前状态说明。</summary>
        private readonly TextBlock _runStatus;
        /// <summary>当前整机转换原因，独立于任务启动提示。</summary>
        private readonly TextBlock _machineStateReason;
        /// <summary>依据设备状态显示下一步操作。</summary>
        private readonly TextBlock _nextAction;
        /// <summary>仅在需要操作员处理时显示的上下文提示，正常运行让出工位列表空间。</summary>
        private readonly Border _contextCard;
        /// <summary>有报警或来源未知时显示的摘要；无报警的正常状态不重复占据一张卡片。</summary>
        private readonly Border _alarmCard;
        /// <summary>未读取任务时的说明。</summary>
        private readonly TextBlock _emptyState;
        /// <summary>报警数据的读取状态。</summary>
        private readonly TextBlock _alarmState;
        /// <summary>供维护人员查看的资源目录。</summary>
        private readonly TextBlock _catalogDetails;
        /// <summary>上次读取的目录，用于切换语言时更新统计文字。</summary>
        private TaskResourceCatalog _catalog;
        /// <summary>当前目录是否来自已装载任务会话的冻结快照。</summary>
        private bool _catalogFromLoadedSession;
        /// <summary>供维护人员核对的任务来源。</summary>
        private readonly TextBlock _loadedSource;
        /// <summary>已读取任务的原始来源。</summary>
        private string _taskSource;
        /// <summary>默认收起的完整错误详情，供维护人员定位配置和异常来源。</summary>
        private readonly Expander _diagnostics;
        /// <summary>可复制的原始异常内容。</summary>
        private readonly TextBox _diagnosticText;
        /// <summary>最近一次失败，用于语言切换后重新生成操作提示。</summary>
        private Exception _lastError;
        /// <summary>最近一次失败所属的操作资源键。</summary>
        private string _failureOperationKey;
        /// <summary>最近一次失败后的建议资源键。</summary>
        private string _failureAdviceKey;
        /// <summary>保存任务关联目录读取失败，设备上下文更新时不能误清除该配置问题。</summary>
        private Exception _catalogReadError;
        /// <summary>最近成功操作的文字键，用于切换语言时重新显示。</summary>
        private string _successTextKey;
        /// <summary>成功提示对应的任务状态；任务关闭后的停止提示使用空值。</summary>
        private TaskMachineState? _successTaskState;
        /// <summary>当前诊断对应的配置页快捷入口。</summary>
        private readonly WrapPanel _nextStepButtons;
        /// <summary>尚未读取会话时提供明确的设备流程装载入口；装载本身不启动设备。</summary>
        private readonly Button _loadButton;
        /// <summary>工作台读取会话后隐藏空的任务工具条，工位筛选留在监控页。</summary>
        private readonly Border _toolbarCard;
        private readonly Button _preparationNavigationButton;
        private readonly Button _stationActionsNavigationButton;
        /// <summary>运行工作台已有整机摘要和侧栏导航；工位区仅保留工位相关信息。</summary>
        private bool _workbenchPresentation;
        /// <summary>复位按钮。</summary>
        private readonly Button _resetButton;
        /// <summary>启动按钮。</summary>
        private readonly Button _startButton;
        /// <summary>暂停按钮。</summary>
        private readonly Button _pauseButton;
        /// <summary>停止并关闭当前任务会话按钮。</summary>
        private readonly Button _stopButton;
        /// <summary>仅对已终止会话提供待确认资源的现场核查入口。</summary>
        private readonly Button _recoverResourcesButton;
        /// <summary>查看当前设备已写入的产品记录，不影响运行。</summary>
        private readonly Button _productRecordsButton;
        /// <summary>避免重复打开多个产品记录窗口。</summary>
        private ProductRecordWindow _productRecordsWindow;
        /// <summary>显示当前任务步骤监控页。</summary>
        private readonly ContentControl _monitorContent;
        /// <summary>仅导航至统一当前报警页，不改变设备状态。</summary>
        private readonly Button _currentAlarmsButton;
        /// <summary>连接后提供任务设备组合所需的当前 Runtime。</summary>
        private MachineRuntime _runtime;
        /// <summary>连接后的运动卡组。</summary>
        private MotionCardGroup _motionCards;
        /// <summary>连接后的逻辑 IO。</summary>
        private ILogicalIo _logicalIo;
        /// <summary>连接上下文每次更换或失效时递增，阻止异步读取的旧会话挂入新连接。</summary>
        private long _machineContextVersion;
        /// <summary>与 Host 其他页面共用的设备变量存储。</summary>
        private DeviceVariableStore _variables;
        /// <summary>当前任务运行会话；创建时取得设备控制权。</summary>
        private TaskMonitorSession _session;
        /// <summary>当前已发布任务的设备操作入口；撤销后不复用到新连接。</summary>
        private TaskMachineOperations _taskOperations;
        /// <summary>已发布任务实际安装的准备配置代次；变化后不能再当作该会话的准备范围。</summary>
        private long _publishedPreparationVersion = -1;
        /// <summary>任务关闭期间不再将其作为可提交准备的会话。</summary>
        private bool _closingTaskSession;
        /// <summary>仅实际关闭任务已失败且收尾结束时允许原会话现场核查；超时仍禁止。</summary>
        private bool _failedCloseSettledForReview;
        /// <summary>同一会话的 Host 收尾任务，供并发关闭入口共同等待。</summary>
        private Task _sessionCloseTask;
        private bool _sessionClosePreservesBlocked;
        /// <summary>归还任务控制权后恢复设备原准备定义，防止跳过 C# 准备条件。</summary>
        private IReadOnlyList<IStationPreparation> _equipmentPreparations = new IStationPreparation[0];
        /// <summary>当前正式设备任务监控视图。</summary>
        private TaskMonitorView _monitor;
        /// <summary>定时读取任务状态和报警；故障状态交接由任务设备入口负责。</summary>
        private readonly DispatcherTimer _stateTimer;
        /// <summary>防止多个任务按钮同时操作设备。</summary>
        private bool _commandInProgress;
        /// <summary>Host 恢复记录的启动保护检查，仅查询，不改变记录。</summary>
        private readonly Func<string> _recoveryStartBlockReason;
        /// <summary>连接异常丢失后须重新建立设备上下文，不能把旧任务监控当作实时状态。</summary>
        private bool _controllerConnectionLost;
        /// <summary>当前是否已装载一个整机任务会话。</summary>
        internal bool HasTaskSession { get { return _session != null; } }

        /// <summary>供退出与报警交接判断：包含在途装载、已发布会话和仍未结束的关闭。</summary>
        internal bool HasUnsettledTaskSession
        {
            get
            {
                return _session != null || _pendingTaskLoad != null
                    || (_sessionCloseTask != null && !_sessionCloseTask.IsCompleted);
            }
        }

        /// <summary>确认页面查看的是当前 Runtime 已发布的任务设备，而非装载中的定义。</summary>
        internal bool HasPublishedPreparationSession(MachineRuntime runtime, Guid? session)
        {
            var device = _session?.TaskDevice as MotionControl.TaskEngine.MachineDevice.MachineTaskDevice;
            return !_closingTaskSession && _sessionCloseTask?.IsFaulted != true && IsControllerConnected() && runtime != null
                && ReferenceEquals(runtime, _runtime) && runtime.IsConnectionSessionCurrent(session)
                && device?.BoundConnectionSessionId == session
                && runtime.PreparationConfigurationVersion == _publishedPreparationVersion;
        }

        /// <summary>返回当前会话身份，供恢复保护区分是否为同一次任务接管。</summary>
        internal object CurrentTaskSession { get { return _session; } }

        /// <summary>插补预览使用当前已加载目录或本工程保存的轴映射；不读取设备或加载任务。</summary>
        internal TaskResourceCatalog InterpolationCatalog
        {
            get { return !IsControllerConnected() || _closingTaskSession ? null
                : _session == null ? _catalog : CurrentPublishedTaskSession?.TaskDevice?.Catalog; }
        }

        /// <summary>仅返回仍绑定当前连接与准备配置的已发布任务会话，供只读页面展示。</summary>
        internal TaskMonitorSession CurrentPublishedTaskSession
        {
            get
            {
                var session = _session;
                var runtime = _runtime;
                return session != null && session.PublishedMetadata != null && runtime != null
                    && runtime.ControlOwner == MachineControlOwner.TaskEngine && runtime.IsTaskEngineControlClaimed
                    && HasPublishedPreparationSession(runtime, runtime.ConnectionSessionId) ? session : null;
            }
        }

        /// <summary>关闭失败后的原会话仅供现场资源核查，不恢复准备提交或任务动作资格。</summary>
        private bool HasCurrentResourceInspectionSession(TaskMonitorSession session, MachineRuntime runtime, Guid? connection)
        {
            var device = session?.TaskDevice as MotionControl.TaskEngine.MachineDevice.MachineTaskDevice;
            return ReferenceEquals(_session, session) && ReferenceEquals(_runtime, runtime)
                && runtime != null && runtime.ControlOwner == MachineControlOwner.TaskEngine
                && runtime.IsTaskEngineControlClaimed && runtime.IsConnectionSessionCurrent(connection)
                && device?.BoundConnectionSessionId == connection
                && runtime.PreparationConfigurationVersion == _publishedPreparationVersion
                && (!_closingTaskSession || (_failedCloseSettledForReview && _sessionCloseTask?.IsFaulted == true));
        }

        /// <summary>核对同一任务会话已完成暂停和故障处理；只读，不发设备命令。</summary>
        internal bool IsTaskSessionSettled(object session)
        {
            TaskMonitorSession current = _session;
            return current != null && ReferenceEquals(current, session)
                && current.Machine.IsPauseSettlementConfirmed;
        }

        /// <summary>任务命令正在读写或等待停稳，顶部按钮应避免并发提交。</summary>
        internal bool IsCommandInProgress { get { return _commandInProgress; } }

        /// <summary>任务入口是否已读取并处于可启动状态；实际启动仍由 Runtime 和任务执行器再次检查。</summary>
        internal bool CanStartFromHost
        {
            get
            {
                if (!IsControllerConnected() || _session == null || _commandInProgress || _sessionCloseTask?.IsFaulted == true
                    || _runtime == null || _runtime.State != MachineRunState.Ready || !_runtime.IsPrepared
                    || _runtime.ProductionStopReviewRequired || !string.IsNullOrWhiteSpace(_runtime.RecoveryBlockReason)
                    || !string.IsNullOrWhiteSpace(_recoveryStartBlockReason?.Invoke())) return false;
                var snapshot = _session.Machine.GetSnapshot();
                return snapshot.State == TaskMachineState.Ready && !snapshot.IsStepDebug;
            }
        }

        /// <summary>任务执行器已批准启动时，用同一会话的记录区分首次启动和继续。</summary>
        internal bool IsResumingFromHost
        {
            get { return CanStartFromHost && _session.Machine.GetSnapshot().HasStarted; }
        }

        /// <summary>任务生产运行中才允许从顶部发起保留工步的受控暂停。</summary>
        internal bool CanPauseFromHost
        {
            get { return _session != null && !_commandInProgress && _sessionCloseTask?.IsFaulted != true
                && _runtime != null && _runtime.State == MachineRunState.Running
                && _session.Machine.GetSnapshot().State == TaskMachineState.Running; }
        }

        /// <summary>运行或暂停的同一任务会话可由顶部停止生产，不直接销毁会话。</summary>
        internal bool CanStopFromHost
        {
            get
            {
                if (_session == null || _commandInProgress || _runtime == null || _sessionCloseTask?.IsFaulted == true) return false;
                var state = _session.Machine.GetSnapshot().State;
                return (_runtime.State == MachineRunState.Running && state == TaskMachineState.Running)
                    || (_runtime.State == MachineRunState.Paused && state == TaskMachineState.Paused);
            }
        }

        /// <summary>设备已就绪但任务仍等待复位时，顶部复位也应可用。</summary>
        internal bool NeedsResetFromHost
        {
            get
            {
                if (_session == null || _commandInProgress || _runtime == null || _runtime.IsPreparing
                    || _sessionCloseTask?.IsFaulted == true) return false;
                var state = _session.Machine.GetSnapshot().State;
                return state == TaskMachineState.NeedsReset || state == TaskMachineState.Paused || state == TaskMachineState.Faulted;
            }
        }

        /// <summary>说明任务入口尚不能从顶部启动的原因；仅查询状态，不发设备命令。</summary>
        internal string GetHostStartBlockReason(bool stepDebug = false)
        {
            if (_runtime?.ProductionStopReviewRequired == true) return "生产已停止，旧工步尚未明确核查。";
            if (!string.IsNullOrWhiteSpace(_runtime?.RecoveryBlockReason))
                return "设备恢复信息未确认，不能准备或启动：" + _runtime.RecoveryBlockReason;
            string recoveryReason = _recoveryStartBlockReason?.Invoke();
            if (!string.IsNullOrWhiteSpace(recoveryReason)) return recoveryReason;
            if (_session == null) return "请先进入任务运行页读取当前任务。";
            if (_commandInProgress) return "任务命令正在执行，请稍候。";
            if (_sessionCloseTask?.IsFaulted == true) return "任务关闭未完成；只允许核查待确认资源或重试关闭会话。";
            if (_runtime != null && !_runtime.IsPrepared) return "请先在设备准备页完成工位回零。";
            var snapshot = _session.Machine.GetSnapshot();
            if (snapshot.IsStepDebug && !stepDebug) return GetText("流程调试请在原页继续");
            if (stepDebug && snapshot.HasStarted && !snapshot.IsStepDebug) return GetText("流程调试自动会话提示");
            var state = snapshot.State;
            if (state == TaskMachineState.NeedsReset)
                return "任务尚未复位，请按顶部“复位”；复位不产生运动，之后再明确启动。";
            if (state == TaskMachineState.Paused)
                return "任务已暂停并保留工步；核对当前机构和等待条件后按顶部“复位”，再按“继续”。";
            if (state == TaskMachineState.Faulted)
                return "任务故障未复位；查看当前报警和工位反馈，排除原因后按顶部“复位”，再核对启动条件。";
            return state == TaskMachineState.Ready ? null : "任务当前不能启动，请查看任务运行状态。";
        }

        /// <summary>创建任务运行入口；不在此处连接控制卡或启动任务。</summary>
        internal TaskMonitorLauncher(MachineConfigurationStore store, string machineId, MainWindow host,
            DeviceActionRegistry actions, Action validateProject, Func<string> recoveryStartBlockReason = null)
        {
            _store = store; _machineId = machineId; _host = host; _actions = actions ?? throw new ArgumentNullException(nameof(actions));
            _validateProject = validateProject ?? throw new ArgumentNullException(nameof(validateProject));
            _recoveryStartBlockReason = recoveryStartBlockReason;
            Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri("/MotionControl.TaskEngine.Wpf;component/Styles/TaskMonitorStyles.xaml", UriKind.Relative)
            });
            Background = Brush("#F3F6FA");
            var root = new Grid { Margin = new Thickness(14, 8, 14, 12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 220 });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var toolbar = new WrapPanel();
            var engineeringToolbar = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            _loadButton = AddButton(toolbar, "任务执行读取任务", LoadTask_Click);
            _loadButton.Background = _loadButton.BorderBrush = Brush("#2375D1");
            _loadButton.Foreground = Brush("#FFFFFF");
            // 日常启停使用外壳顶部统一入口；任务会话的直接命令保留在工程区供维护。
            _resetButton = AddButton(engineeringToolbar, "任务执行复位", ResetTask_Click);
            _startButton = AddButton(engineeringToolbar, "任务执行启动", StartTask_Click);
            _pauseButton = AddButton(engineeringToolbar, "任务执行暂停", PauseTask_Click);
            _stopButton = AddButton(engineeringToolbar, "任务执行停止", StopTask_Click);
            _recoverResourcesButton = new Button { Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0),
                Background = Brush("#FFFFFF"), BorderBrush = Brush("#C9D5E3"), BorderThickness = new Thickness(1), Visibility = Visibility.Collapsed };
            _recoverResourcesButton.Click += RecoverResources_Click; toolbar.Children.Add(_recoverResourcesButton);
            _productRecordsButton = new Button { Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0),
                Background = Brush("#FFFFFF"), BorderBrush = Brush("#C9D5E3"), BorderThickness = new Thickness(1) };
            _productRecordsButton.Click += ProductRecords_Click; engineeringToolbar.Children.Add(_productRecordsButton);
            _preparationNavigationButton = AddButton(toolbar, "设备准备", EquipmentPreparation_Click);
            _stationActionsNavigationButton = AddButton(toolbar, "工位操作", StationActions_Click);
            _stepDebugEntry = AddButton(toolbar, "进入流程调试", StartStepDebug_Click);
            _stepDebugEntry.Visibility = Visibility.Collapsed;
            _stepDebugExit = AddButton(toolbar, "结束流程调试", StopTask_Click);
            _stepDebugExit.Visibility = Visibility.Collapsed;
            _runStatus = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8, 0, 0, 0),
                Foreground = Brush("#526987"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            var toolbarLayout = new DockPanel();
            DockPanel.SetDock(toolbar, Dock.Left);
            toolbarLayout.Children.Add(toolbar);
            toolbarLayout.Children.Add(_runStatus);
            _toolbarCard = new Border
            {
                Child = toolbarLayout, Background = Brush("#F7F9FC"), BorderBrush = Brush("#D8E2EE"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                Padding = new Thickness(7, 4, 7, 4), Margin = new Thickness(0, 0, 0, 8)
            };
            root.Children.Add(_toolbarCard);

            var summary = new StackPanel();
            _machineStateReason = new TextBlock { TextWrapping = TextWrapping.Wrap,
                Foreground = Brush("#526377"), Margin = new Thickness(0, 0, 0, 4), Visibility = Visibility.Collapsed };
            System.Windows.Automation.AutomationProperties.SetAutomationId(_machineStateReason, "MachineStateReason");
            summary.Children.Add(_machineStateReason);
            _nextAction = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brush("#40536A"), Margin = new Thickness(0, 0, 0, 4) };
            summary.Children.Add(_nextAction);
            _contextCard = new Border
            {
                Child = summary, Background = Brush("#EDF5FF"), BorderBrush = Brush("#BDD4ED"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 7, 10, 3), Margin = new Thickness(0, 0, 0, 8)
            };
            Grid.SetRow(_contextCard, 1); root.Children.Add(_contextCard);
            _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 5) };
            Grid.SetRow(_status, 2); root.Children.Add(_status);

            var monitorArea = new Grid();
            _monitorContent = new ContentControl();
            monitorArea.Children.Add(_monitorContent);
            _emptyState = new TextBlock { Margin = new Thickness(0, 0, 0, 12), TextWrapping = TextWrapping.Wrap, Foreground = Brush("#596B7D"), FontSize = 13 };
            var waitingArea = new StackPanel();
            waitingArea.Children.Add(_emptyState);
            waitingArea.Children.Add(CreateAppliedStationsCard());
            monitorArea.Children.Add(waitingArea);
            _nextStepButtons = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 2, 0, 4), Visibility = Visibility.Collapsed };
            summary.Children.Add(_nextStepButtons);
            _diagnosticText = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
                MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Visibility = Visibility.Collapsed };
            var details = new StackPanel();
            details.Children.Add(engineeringToolbar);
            var refresh = new WrapPanel();
            AddButton(refresh, "刷新关联配置目录", RefreshCatalog_Click);
            details.Children.Add(refresh);
            _catalogDetails = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
            details.Children.Add(_catalogDetails);
            _loadedSource = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
            details.Children.Add(_loadedSource);
            details.Children.Add(_diagnosticText);
            // 任务库较大时诊断区保持有界，完整显示内容可在区内滚动。
            var diagnosticsScroll = new ScrollViewer { Content = details, MaxHeight = 200,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            _diagnostics = new Expander { Margin = new Thickness(0, 6, 0, 0), Content = diagnosticsScroll };
            Grid.SetRow(_diagnostics, 5); root.Children.Add(_diagnostics);
            Grid.SetRow(monitorArea, 3); root.Children.Add(monitorArea);

            var alarmPanel = new DockPanel();
            _alarmState = new TextBlock { Foreground = Brush("#596B7D"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            _currentAlarmsButton = new Button { Padding = new Thickness(8, 3, 8, 3), VerticalAlignment = VerticalAlignment.Center };
            _currentAlarmsButton.Click += CurrentAlarms_Click;
            DockPanel.SetDock(_currentAlarmsButton, Dock.Right);
            alarmPanel.Children.Add(_currentAlarmsButton);
            alarmPanel.Children.Add(_alarmState);
            _alarmCard = new Border
            {
                Child = alarmPanel, Background = Brush("#FFFFFF"), BorderBrush = Brush("#D9E0E8"),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5),
                Padding = new Thickness(9, 4, 9, 4), Margin = new Thickness(0, 8, 0, 0)
            };
            Grid.SetRow(_alarmCard, 4); root.Children.Add(_alarmCard);
            Content = root;

            _stateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            _stateTimer.Tick += StateTimer_Tick;
            _host.LanguageChanged += Host_LanguageChanged;
            Loaded += Launcher_Loaded;
            UpdateRunStatus();
            UpdateCommandAvailability();
            RefreshPageText();
        }

        /// <summary>创建任务页面按钮并接入 Host 当前语言资源，返回按钮以便更新命令状态。</summary>
        private static Button AddButton(Panel panel, string key, RoutedEventHandler handler)
        {
            var button = new Button { Padding = new Thickness(12, 7, 12, 7), Margin = new Thickness(0, 0, 8, 0),
                Background = Brush("#FFFFFF"), BorderBrush = Brush("#C9D5E3"), BorderThickness = new Thickness(1) };
            button.SetResourceReference(ContentControl.ContentProperty, key);
            button.Click += handler; panel.Children.Add(button); return button;
        }

        /// <summary>提供连接后的设备实例；等待旧任务收尾后重新核对代次，失效请求不得恢复上下文。</summary>
        internal async Task SetMachineContextAsync(MachineRuntime runtime, MotionCardGroup motionCards,
            ILogicalIo logicalIo, DeviceVariableStore variables, IReadOnlyList<IStationPreparation> preparations = null)
        {
            long requestedContext = ++_machineContextVersion;
            _taskOperations?.Invalidate();
            if (_session != null || _pendingTaskLoad != null) await CloseTaskSessionAsync().ConfigureAwait(true);
            if (requestedContext != _machineContextVersion)
                throw new InvalidOperationException("任务收尾期间设备上下文已变化，未发布旧连接结果。");
            _runtime = runtime; _motionCards = motionCards; _logicalIo = logicalIo; _variables = variables;
            _equipmentPreparations = preparations ?? new IStationPreparation[0];
            _controllerConnectionLost = runtime == null;
            if (runtime == null)
            {
                _stateTimer.Stop();
            }
            _successTextKey = null;
            _status.Text = string.Empty;
            ClearError();
            RefreshAppliedStations();
            if (_catalogReadError != null)
                ShowError(_catalogReadError, "任务目录读取失败", "任务配置检查建议");
            UpdateRunStatus();
            UpdateCommandAvailability();
            RefreshPageText();
        }

        /// <summary>仅撤销仍绑定指定 Runtime 的任务入口，失败收尾不得影响后来安装的上下文。</summary>
        internal void RevokeMachineContext(MachineRuntime runtime)
        {
            if (runtime != null && ReferenceEquals(_runtime, runtime)) MarkControllerConnectionLost();
        }

        /// <summary>页面进入可见区域后刷新已保存的任务资源目录。</summary>
        private void Launcher_Loaded(object sender, RoutedEventArgs e)
        {
            RefreshCatalog();
            RefreshAppliedStations();
            RefreshConnectionDisplay();
        }
        /// <summary>控制器异常断开后立即隐藏旧任务画面；新上下文建立后才重新确认状态。</summary>
        internal void MarkControllerConnectionLost()
        {
            _machineContextVersion++;
            _taskOperations?.Invalidate();
            _controllerConnectionLost = true;
            _runtime?.InvalidateConnectionSessionOnLoss();
            RefreshConnectionDisplay();
        }
        /// <summary>同一工位视图在运行工作台与流程调试间切换时，只调整呈现，不改变任务会话。</summary>
        internal void SetWorkbenchPresentation(bool show)
        {
            if (_workbenchPresentation == show) return;
            _workbenchPresentation = show;
            _preparationNavigationButton.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            _stationActionsNavigationButton.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            RefreshConnectionDisplay();
        }
        /// <summary>依据实际连接与会话状态刷新显示，不修改任务或设备。</summary>
        private void RefreshConnectionDisplay()
        {
            bool connected = IsControllerConnected();
            _monitorContent.Visibility = connected && _session != null ? Visibility.Visible : Visibility.Collapsed;
            _appliedStationsCard.Visibility = _session == null ? Visibility.Visible : Visibility.Collapsed;
            _emptyState.Visibility = !connected || _session == null ? Visibility.Visible : Visibility.Collapsed;
            _emptyState.Text = _session != null && !connected
                ? PageText("控制器连接已失效；旧会话步骤不代表当前设备状态，重新连接后核查。",
                    "Controller connection was lost. Retained steps do not establish current equipment state; reconnect and inspect.")
                : !connected
                ? PageText("下方仅显示已应用工位配置；连接并读取设备流程后才会显示运行反馈。",
                    "Only applied station configuration is shown below. Connect and load the equipment flow to see runtime feedback.")
                : !string.IsNullOrWhiteSpace(_runtime?.RecoveryBlockReason)
                    ? PageText("任务尚未读取；设备恢复信息待确认，请先核查现场和设备准备页的恢复诊断。", "Tasks are not loaded; recovery requires inspection. Check the equipment and recovery diagnostics on the preparation page first.")
                    : PageText("任务尚未读取。读取后可在此查看工位步骤与运行状态。", "Tasks are not loaded. Load tasks to view station steps and run status.");
            // 整机摘要已经给出失联与恢复引导；工位行保留“流程未读取”，避免重复一整段提示。
            if (_workbenchPresentation && _session == null)
                _emptyState.Visibility = Visibility.Collapsed;
            UpdateRunStatus();
            UpdateCommandAvailability();
            RefreshAlarmState();
            RefreshSessionSource();
        }
        /// <summary>异常断线锁存到新设备上下文建立，避免心跳恢复就误认旧会话有效。</summary>
        private bool IsControllerConnected()
        { return !_controllerConnectionLost && _runtime != null && _motionCards != null && _motionCards.IsConnected; }
        /// <summary>重新读取其他页面已保存的配置。</summary>
        private void RefreshCatalog_Click(object sender, RoutedEventArgs e) { RefreshCatalog(); RefreshAppliedStations(); }
        /// <summary>打开实际展示设备运行状态的总览页。</summary>
        private void EquipmentOverview_Click(object sender, RoutedEventArgs e) { _host.ShowEquipmentOverview(); }
        /// <summary>进入同一 Runtime 的设备准备页面，不重建任务会话。</summary>
        private void EquipmentPreparation_Click(object sender, RoutedEventArgs e) { _host.ShowEquipmentPreparation(); }
        private void StationActions_Click(object sender, RoutedEventArgs e) { _host.ShowStationOperatorActions(); }
        /// <summary>非模态查看当前设备产品记录；窗口不接管运行或阻止主窗口暂停。</summary>
        private void ProductRecords_Click(object sender, RoutedEventArgs e)
        {
            if (_productRecordsWindow != null) { _productRecordsWindow.Activate(); return; }
            try
            {
                var window = new ProductRecordWindow(_store.GetMachineDirectory(_machineId), _machineId,
                    string.Equals(_host.CurrentLanguage, "en-US", StringComparison.OrdinalIgnoreCase));
                window.Owner = Window.GetWindow(this);
                window.Closed += (closedSender, closedArgs) => { if (ReferenceEquals(_productRecordsWindow, window)) _productRecordsWindow = null; };
                _productRecordsWindow = window; window.Show();
            }
            catch (Exception error)
            {
                _productRecordsWindow = null;
                MessageBox.Show(PageText("无法打开产品记录：", "Unable to open product records: ") + error.Message,
                    PageText("产品记录", "Product records"), MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>只对已终止的当前会话核查单个资源；不会自动复位、启动或关闭会话。</summary>
        private void RecoverResources_Click(object sender, RoutedEventArgs e)
        {
            if (_commandInProgress || _session == null || _runtime == null || !IsControllerConnected()) return;
            var session = _session;
            var runtime = _runtime;
            // 固定本次连接身份，即使断开后很快重连也不能复用原窗口的核查结果。
            Guid? connectionSession = runtime.ConnectionSessionId;
            if (!HasCurrentResourceInspectionSession(session, runtime, connectionSession)
                || session.Machine.GetSnapshot().State != TaskMachineState.Stopped || runtime.IsPreparing) return;
            _commandInProgress = true; UpdateCommandAvailability();
            try
            {
                var dialog = new ResourceRecoveryDialog(session.TaskDevice,
                    () => HasCurrentResourceInspectionSession(session, runtime, connectionSession)
                        && IsControllerConnected() && !runtime.IsPreparing
                        && runtime.State != MachineRunState.Running && runtime.State != MachineRunState.Pausing
                        && session.Machine.GetSnapshot().State == TaskMachineState.Stopped,
                    string.Equals(_host.CurrentLanguage, "en-US", StringComparison.OrdinalIgnoreCase));
                dialog.Owner = Window.GetWindow(this);
                dialog.ShowDialog();
            }
            catch (Exception error) { ShowResourceRecoveryOpenError(error); }
            finally { _commandInProgress = false; UpdateRunStatus(); UpdateCommandAvailability(); }
        }

        /// <summary>区分核查窗口打开失败和任务停止失败，保留隔离并提示重新核查。</summary>
        private void ShowResourceRecoveryOpenError(Exception error)
        {
            ShowError(error, "资源核查窗口打开失败", null);
        }

        /// <summary>在后台创建真实任务设备并载入已应用的任务定义，未装载时不接管设备。</summary>
        private async void LoadTask_Click(object sender, RoutedEventArgs e)
        {
            if (_runtime == null || _motionCards == null || _logicalIo == null || _variables == null)
            {
                ShowError(new InvalidOperationException("请先连接运动控制卡，再读取当前任务。"), "任务设备未连接", "任务配置检查建议");
                return;
            }

            await RunCommandAsync(LoadTaskSessionAsync, "任务装载失败", "任务配置检查建议").ConfigureAwait(true);
        }

        /// <summary>设备准备页复用当前正式任务会话，避免额外执行器争用控制卡。</summary>
        internal async Task EnsureTaskSessionAsync()
        {
            if (!IsControllerConnected())
                throw new InvalidOperationException("控制器连接未确认，请重新连接后读取设备准备配置。");
            if (_session != null) return;
            if (_commandInProgress) throw new InvalidOperationException("任务命令正在执行，请稍后再进入设备准备。");
            _commandInProgress = true;
            try { await LoadTaskSessionAsync(); }
            finally { _commandInProgress = false; UpdateCommandAvailability(); }
        }

        /// <summary>读取运行配置并建立同一设备会话；仅装配，不发送轴或 IO 命令。</summary>
        private async Task LoadTaskSessionAsync()
        {
            long requestedContext = _machineContextVersion;
            await RetryUnpublishedCleanupAsync().ConfigureAwait(true);
            if (requestedContext != _machineContextVersion)
                throw new InvalidOperationException("清理期间设备连接已变化，请在当前连接中重新读取任务。");
            if (_closingTaskSession || (_sessionCloseTask != null && !_sessionCloseTask.IsCompleted))
                throw new InvalidOperationException("任务会话正在关闭，请等待原会话收尾后重新读取。");
            if (!IsControllerConnected() || _logicalIo == null || _variables == null)
                throw new InvalidOperationException("请先连接控制器，再读取设备准备配置。");
            if (_session != null) return;

            var runtime = _runtime;
            var motionCards = _motionCards;
            var logicalIo = _logicalIo;
            var variables = _variables;
            Guid? sessionId = runtime.ConnectionSessionId;
            if (!runtime.IsConnectionSessionCurrent(sessionId))
                throw new InvalidOperationException("当前控制器连接会话未确认，请重新连接后读取任务。");
            long contextVersion = _machineContextVersion;
            // 此回调只核对页面仍属于原上下文；装载、准备安装和回滚由具体装载对象负责。
            void CheckContext()
            {
                if (contextVersion != _machineContextVersion || !ReferenceEquals(runtime, _runtime)
                    || !ReferenceEquals(motionCards, _motionCards) || !ReferenceEquals(logicalIo, _logicalIo)
                    || !ReferenceEquals(variables, _variables) || !IsControllerConnected()
                    || !runtime.IsConnectionSessionCurrent(sessionId))
                    throw new InvalidOperationException("设备连接在任务读取期间发生变化，本次读取已取消；请在当前连接中重新读取任务。");
            }
            var pending = new HostTaskSessionLoadOperation(runtime, _equipmentPreparations, CheckContext, _actions, _validateProject);
            // 必须在第一次后台读取前登记，关闭入口才能等到它归还实际设备控制权。
            _pendingTaskLoad = pending;
            try
            {
                await pending.LoadAsync(_store, _machineId, motionCards, logicalIo, variables, sessionId.Value).ConfigureAwait(true);
                pending.RequireCurrent();
            }
            catch (Exception loadError)
            {
                try { await RetryUnpublishedCleanupAsync(pending).ConfigureAwait(true); }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("任务装载未发布且收尾未完成；请重试关闭或读取。", loadError, cleanupError);
                }
                throw;
            }

            TaskMonitorSession loaded = pending.Session;
            TaskMachineOperations operations = pending.Operations;
            _publishedPreparationVersion = pending.InstalledPreparationVersion;
            _session = loaded;
            _taskOperations = operations;
            _pendingTaskLoad = null;
            _catalog = loaded.TaskDevice.Catalog;
            _catalogFromLoadedSession = true;
            _monitor = new TaskMonitorView(loaded);
            _monitor.SetOperatorActions(this);
            _monitor.ContentPadding = new Thickness(0, 8, 0, 0);
            _monitor.SetSessionValidityProvider(() => ReferenceEquals(CurrentPublishedTaskSession, loaded));
            _monitor.HideSourcePath();
            _taskSource = loaded.Source;
            _monitor.ReferenceRequested += Monitor_ReferenceRequested;
            _monitor.SetLanguage(_host.CurrentLanguage);
            _monitor.SetStepDebugPage(_showStepDebug, ExecuteDebugStepAsync);
            _monitorContent.Content = _monitor;
            _stateTimer.Start();
            ClearError();
            SetSuccessText("已读取当前任务");
            _emptyState.Visibility = Visibility.Collapsed;
            RefreshAlarms();
            RefreshPageText();
            UpdateRunStatus();
            UpdateCommandAvailability();
            _host.RefreshMachineStateDisplay();
        }

        /// <summary>顶部报警复位使用与任务页面相同的校验和复位顺序，不绕过任务故障锁存。</summary>
        internal async Task ResetFromHostAsync(bool confirmedStoppedProduction, long? identityVersion = null)
        {
            if (_commandInProgress) throw new InvalidOperationException("任务命令正在执行，请等待完成。");
            _commandInProgress = true;
            try { await ResetTaskCoreAsync(confirmedStoppedProduction, identityVersion).ConfigureAwait(true); }
            finally { _commandInProgress = false; UpdateCommandAvailability(); }
        }

        /// <summary>任务页面复位复用顶部按钮的同一执行过程，保留原有成功提示。</summary>
        private async void ResetTask_Click(object sender, RoutedEventArgs e)
        {
            await RunCommandAsync(async () =>
            {
                await ResetTaskCoreAsync(false).ConfigureAwait(true);
                SetSuccessText("任务执行复位完成");
            }, "任务复位失败", "任务运行复位建议").ConfigureAwait(true);
        }

        /// <summary>复位前后确认当前任务与连接未切换；只按原会话执行轴及报警准入。</summary>
        private async Task ResetTaskCoreAsync(bool confirmedStoppedProduction, long? identityVersion = null)
        {
            var operations = RequireTaskOperations();
            long version = identityVersion ?? _runtime.CaptureOperatorPermission(MotionControl.Framework.Runtime.Identity.IdentityPermission.Run, "station");
            await operations.ResetAsync(confirmedStoppedProduction, version).ConfigureAwait(true);
            operations.EnsureCurrent();
        }

        /// <summary>先让 Runtime 建立安全运行状态和急停监控，再启动任务工位。</summary>
        private async void StartTask_Click(object sender, RoutedEventArgs e)
        {
            await RunCommandAsync(() => StartTaskCoreAsync(), "任务启动失败", "任务运行复位建议").ConfigureAwait(true);
        }

        /// <summary>任务页和顶部启动复用同一流程，确认仍是原连接和任务会话后发放运行许可。</summary>
        private async Task StartTaskCoreAsync(long? originalIdentityVersion = null, bool fromFieldInput = false)
        {
            var operations = RequireTaskOperations();
            if (fromFieldInput)
                await operations.StartAsync().ConfigureAwait(true);
            else
            {
                long identityVersion = originalIdentityVersion ?? _runtime.CaptureOperatorPermission(MotionControl.Framework.Runtime.Identity.IdentityPermission.Run, "station");
                await operations.StartAsync(identityVersion).ConfigureAwait(true);
            }
            operations.EnsureCurrent();
            SetSuccessText("任务执行已启动");
        }

        /// <summary>现场启动输入与屏幕按钮使用同一任务装载和动作准入，不借用屏幕用户身份。</summary>
        internal async Task StartFromFieldInputAsync(CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                await EnsureTaskSessionAsync().ConfigureAwait(true);
                cancellationToken.ThrowIfCancellationRequested();
                if (_commandInProgress) throw new InvalidOperationException("任务命令正在执行，请等待完成。");
                _commandInProgress = true;
                UpdateCommandAvailability();
                try
                {
                    await StartTaskCoreAsync(fromFieldInput: true).ConfigureAwait(true);
                    cancellationToken.ThrowIfCancellationRequested();
                }
                finally
                {
                    _commandInProgress = false;
                    UpdateRunStatus();
                    UpdateCommandAvailability();
                    _host.RefreshMachineStateDisplay();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                // 现场按钮没有对话框：在任务页保留原因，Runtime 仍记录原异常。
                ShowError(error, "任务启动失败", "任务运行复位建议");
                throw;
            }
        }

        /// <summary>请求所有任务停步并等待真实轴受控停稳，再更新整机状态。</summary>
        private async void PauseTask_Click(object sender, RoutedEventArgs e)
        {
            await RunCommandAsync(PauseTaskCoreAsync, "任务暂停失败", "任务运行复位建议").ConfigureAwait(true);
        }

        /// <summary>受控停轴后只更新原运行时；停止失败时必须锁存故障，不能保留虚假的运行状态。</summary>
        private async Task PauseTaskCoreAsync()
        {
            var operations = RequireTaskOperations();
            await operations.PauseAsync().ConfigureAwait(true);
            operations.EnsureCurrent();
            SetSuccessText("任务执行已暂停");
        }

        /// <summary>从顶部执行任务启动或暂停；任务页的并发保护和诊断状态共用。</summary>
        internal async Task RunFromHostAsync(bool start, long? identityVersion = null)
        {
            if (_commandInProgress) throw new InvalidOperationException("任务命令正在执行，请等待完成。");
            ClearError();
            _commandInProgress = true;
            UpdateCommandAvailability();
            try
            {
                if (start) await StartTaskCoreAsync(identityVersion).ConfigureAwait(true);
                else await PauseTaskCoreAsync().ConfigureAwait(true);
            }
            finally
            {
                _commandInProgress = false;
                UpdateRunStatus();
                UpdateCommandAvailability();
                _host.RefreshMachineStateDisplay();
            }
        }

        /// <summary>取消并等待全部任务动作收尾，然后关闭会话并归还设备控制权。</summary>
        private async void StopTask_Click(object sender, RoutedEventArgs e)
        {
            await RunCommandAsync(async () =>
            {
                RequireTaskSession();
                await StopTaskSessionCoreAsync().ConfigureAwait(true);
                SetSuccessText("任务执行已停止");
            }, "任务停止失败", "任务运行复位建议").ConfigureAwait(true);
        }

        /// <summary>应用退出先处理未发布或关闭中的会话；正常任务才执行终止，不跳过持权与资源检查。</summary>
        internal async Task StopTaskSessionForShutdownAsync()
        {
            if (_commandInProgress) throw new InvalidOperationException("任务命令正在执行，请等待结束后重试关闭。");
            if (_session == null)
            {
                await CloseTaskSessionAsync(_sessionClosePreservesBlocked).ConfigureAwait(true);
                return;
            }
            if (_closingTaskSession || _sessionCloseTask?.IsFaulted == true)
            {
                // 已撤销任务命令后不再重入 Abort；退出时重新核对资源并升级为保留隔离的交接。
                // 执行中的关闭只能等待原任务，不能并发切换关闭方式。
                bool preserveBlocked = _sessionClosePreservesBlocked;
                if (_sessionCloseTask == null || _sessionCloseTask.IsCompleted)
                    preserveBlocked |= _session.TaskDevice.ReadResources()
                        .Any(resource => resource.State == TaskResourceState.Blocked);
                await CloseTaskSessionAsync(preserveBlocked).ConfigureAwait(true);
                return;
            }
            _commandInProgress = true;
            UpdateCommandAvailability();
            try { await StopTaskSessionCoreAsync(true).ConfigureAwait(true); }
            finally
            {
                _commandInProgress = false;
                UpdateRunStatus();
                UpdateCommandAvailability();
                _host.RefreshMachineStateDisplay();
            }
        }

        /// <summary>终止本次任务并等待收尾，不能让旧会话的完成结果改写新设备运行状态。</summary>
        private async Task StopTaskSessionCoreAsync(bool allowBlockedHandoff = false)
        {
            TaskMonitorSession session = _session;
            if (session == null) return;
            if (_sessionCloseTask?.IsFaulted != true)
            {
                var operations = RequireTaskOperations();
                await WaitForShutdownSettlementAsync(operations.AbortAsync(), "任务终止").ConfigureAwait(true);
                operations.EnsureCurrent();
            }
            // 上一次关闭失败后任务命令已撤销，仍可在现场核查后重试关闭当前会话。
            bool preserveBlocked = allowBlockedHandoff && session.TaskDevice.ReadResources()
                .Any(resource => resource.State == TaskResourceState.Blocked);
            await CloseTaskSessionAsync(preserveBlocked).ConfigureAwait(true);
        }

        /// <summary>等待在途操作有界结束；超时只提示未确认，后台任务和资源保护继续保留。</summary>
        private static async Task WaitForShutdownSettlementAsync(Task work, string operation)
        {
            if (await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(15))).ConfigureAwait(true) != work)
            {
                // 继续观察迟到异常；不能把超时理解为任务或轴已停止。
                _ = work.ContinueWith(task => { var ignored = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw new TimeoutException(operation + "尚未完成，设备状态待确认；请检查任务和轴状态后重试。");
            }
            await work.ConfigureAwait(true);
        }

        /// <summary>从读取开始即登记的任务装载操作；失败或超时保留它，直到原持权会话完成回滚。</summary>
        private HostTaskSessionLoadOperation _pendingTaskLoad;

        /// <summary>清理未发布的任务设备；仅在恢复或移除原定义并安全关闭后丢弃其引用。</summary>
        private async Task RetryUnpublishedCleanupAsync(HostTaskSessionLoadOperation pending = null)
        {
            // 装载失败方传入自己的对象，不能清理后来另一次装载的会话。
            pending = pending ?? _pendingTaskLoad;
            if (pending == null) return;
            await WaitForShutdownSettlementAsync(pending.RollbackAsync(), "未发布任务清理").ConfigureAwait(true);
            if (ReferenceEquals(_pendingTaskLoad, pending)) _pendingTaskLoad = null;
        }

        /// <summary>检查会话未运行后关闭任务执行器；断卡和应用退出均复用此安全收尾。</summary>
        internal Task CloseTaskSessionAsync(bool preserveBlockedForShutdown = false)
        {
            if (_sessionCloseTask != null && !_sessionCloseTask.IsCompleted)
            {
                if (_sessionClosePreservesBlocked != preserveBlockedForShutdown)
                    throw new InvalidOperationException("另一种任务关闭交接正在执行，请等待完成后重试。");
                return _sessionCloseTask;
            }
            _sessionClosePreservesBlocked = preserveBlockedForShutdown;
            return _sessionCloseTask = CloseTaskSessionCoreAsync(preserveBlockedForShutdown);
        }

        /// <summary>一次关闭只恢复一次准备配置，并保留失败后的会话与诊断。</summary>
        private async Task CloseTaskSessionCoreAsync(bool preserveBlockedForShutdown)
        {
            await RetryUnpublishedCleanupAsync();
            TaskMonitorSession session = _session;
            if (session == null) return;
            var runtime = _runtime;
            var equipmentPreparations = _equipmentPreparations;
            long publishedPreparationVersion = _publishedPreparationVersion;
            TaskMachineState state = session.Machine.GetSnapshot().State;
            if (state == TaskMachineState.Running || state == TaskMachineState.Pausing
                || runtime?.State == MachineRunState.Running || runtime?.State == MachineRunState.Pausing || runtime?.IsPreparing == true)
                throw new InvalidOperationException("任务仍在运行或等待停轴；先在任务运行页暂停或停止并确认安全状态。");

            _stateTimer.Stop();
            _closingTaskSession = true;
            _failedCloseSettledForReview = false;
            _taskOperations?.Invalidate();
            // 关闭期间可能长时间等待，立即撤销旧身份，不依赖已经停止的计时器。
            RefreshSessionSource();
            _monitor?.Refresh();
            Task close = null;
            try
            {
                close = preserveBlockedForShutdown ? session.Machine.CloseForShutdownAsync() : session.Machine.CloseAsync();
                // 超时后只观察执行器结果，禁止迟到续体清除仍需现场核查的会话。
                await WaitForShutdownSettlementAsync(close, "任务会话关闭").ConfigureAwait(true);
            }
            catch
            {
                // 仅实际关闭任务已失败时允许当前会话的现场资源核查。
                // 超时而后台仍在关闭时继续隔离；准备提交和任务动作入口始终保持失效。
                if (close != null && (close.IsFaulted || close.IsCanceled))
                    _failedCloseSettledForReview = true;
                _stateTimer.Start();
                throw;
            }
            if (!ReferenceEquals(_session, session) || !ReferenceEquals(_runtime, runtime))
                throw new InvalidOperationException("任务会话在关闭期间发生变化，未清理当前会话。");
            Exception restoreError = null;
            try
            {
                // 关闭前若已有其他安装代次，保留它，不用旧设备定义覆盖。
                if (runtime != null && !runtime.IsShutdownInProgress
                    && !runtime.TryConfigurePreparations(equipmentPreparations, publishedPreparationVersion, out _))
                    throw new InvalidOperationException("准备配置已变化，未覆盖当前配置。");
            }
            catch (Exception error) { restoreError = error; }
            _session = null;
            _taskOperations = null;
            _publishedPreparationVersion = -1;
            _closingTaskSession = false;
            _failedCloseSettledForReview = false;
            _monitor = null;
            _monitorContent.Content = null;
            _taskSource = null;
            RefreshCatalog();
            RefreshAppliedStations();
            _emptyState.Visibility = Visibility.Visible;
            UpdateRunStatus();
            UpdateCommandAvailability();
            RefreshPageText();
            _host.RefreshMachineStateDisplay();
            if (restoreError != null)
                throw new InvalidOperationException("任务会话已关闭，但设备准备配置未能恢复；请核对当前配置。", restoreError);
        }

        /// <summary>读取当前会话冻结目录，或在没有会话时读取当前保存配置。</summary>
        private void RefreshCatalog()
        {
            try
            {
                TaskResourceCatalog catalog;
                if (_session != null)
                {
                    catalog = _session.TaskDevice.Catalog;
                    if (catalog == null)
                        throw new InvalidOperationException("已加载任务会话未提供冻结资源目录，不能改用磁盘目录代替。");
                    _catalogFromLoadedSession = true;
                }
                else
                {
                    var namedResources = new MotionControl.TaskEngine.Configuration.TaskMachineConfigurationStore(_store)
                        .LoadNamedResources(_machineId);
                    catalog = new TaskResourceCatalogLoader(_store).Load(_machineId, namedResources);
                    _catalogFromLoadedSession = false;
                }
                if (_lastError != null) _status.Text = string.Empty;
                _catalogReadError = null;
                ClearError();
                _catalog = catalog;
                RefreshCatalogDetails();
            }
            catch (Exception error)
            {
                _catalog = null;
                _catalogFromLoadedSession = false;
                _catalogReadError = error;
                _catalogDetails.Text = string.Empty;
                ShowError(error, "任务目录读取失败", "任务配置检查建议");
            }
        }

        /// <summary>将任务步骤的关联对象交给 Host 已有配置和监控页面定位。</summary>
        private void Monitor_ReferenceRequested(object sender, TaskReferenceEventArgs e)
        {
            _host.OpenTaskReference(e.Page, e.Name, e.Direction);
        }

        /// <summary>在可见状态下刷新任务快照和 Runtime 当前报警。</summary>
        private void StateTimer_Tick(object sender, EventArgs e)
        {
            var session = _session;
            if (session == null) return;
            _monitor?.Refresh();
            RefreshSessionSource();
            RefreshAlarms();
            TaskMachineSnapshot snapshot = session.Machine.GetSnapshot();
            if (!ReferenceEquals(session, _session)) return;
            UpdateRunStatus(snapshot);
            UpdateCommandAvailability();
        }

        /// <summary>刷新设备级报警摘要，不对报警做复位或清除。</summary>
        private void RefreshAlarms()
        {
            // 仅展示设备级摘要，避免按不可靠名称把报警挂到工位。
            RefreshAlarmState();
        }

        /// <summary>更新任务整机和设备运行状态摘要。</summary>
        private void UpdateRunStatus(TaskMachineSnapshot snapshot = null)
        {
            if (_session != null && snapshot == null) snapshot = _session.Machine.GetSnapshot();
            bool connected = IsControllerConnected();
            _runStatus.Visibility = _workbenchPresentation || !_showStepDebug && (!connected || _session == null)
                ? Visibility.Collapsed : Visibility.Visible;
            RefreshMachineStateReason();
            UpdateSuccessFeedback(snapshot?.State, connected);
            if (!connected)
            {
                _runStatus.Text = GetText("任务执行等待连接");
                return;
            }
            if (_session == null)
            {
                _runStatus.Text = _runtime == null
                    ? GetText("任务执行等待连接")
                    : !string.IsNullOrWhiteSpace(_runtime.RecoveryBlockReason)
                        ? PageText("设备已连接 · 恢复信息待确认，任务尚未读取。", "Equipment connected · recovery requires inspection; tasks are not loaded.")
                        : string.Format(GetText("任务执行设备已连接"), GetControlOwnerText(_runtime.ControlOwner));
                return;
            }

            if (snapshot.State == TaskMachineState.Ready
                && !string.IsNullOrWhiteSpace(_recoveryStartBlockReason?.Invoke()))
            {
                _runStatus.Text = PageText("任务暂不能启动，请查看下方处理提示。", "Task start is blocked; see the guidance below.");
                return;
            }

            string taskState = _monitor?.T(snapshot.State.ToString()) ?? snapshot.State.ToString();
            string machineState = GetText(MainWindow.GetMachineStateResourceKey(_runtime?.State ?? MachineRunState.Disconnected));
            _runStatus.Text = taskState == machineState ? machineState : string.Format(GetText("任务执行运行状态"), taskState, machineState);
            if (snapshot.IsStepDebug) _runStatus.Text = GetText("流程调试") + " · " + _runStatus.Text;
        }

        /// <summary>状态变化时刷新原因；断连立即隐藏上一连接的提示。</summary>
        internal void RefreshMachineStateReason()
        {
            string reason = IsControllerConnected() ? _runtime?.StateReason : null;
            _machineStateReason.Text = reason ?? string.Empty;
            _machineStateReason.Visibility = string.IsNullOrWhiteSpace(reason) ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>将当前控制入口转换为操作员可读的本地化名称。</summary>
        private string GetControlOwnerText(MachineControlOwner owner)
        {
            switch (owner)
            {
                case MachineControlOwner.TaskEngine: return GetText("控制入口任务列表");
                default: return GetText("控制入口无");
            }
        }

        /// <summary>按任务整机状态启用命令，避免从其他页面并发启动或复位。</summary>
        private void UpdateCommandAvailability()
        {
            bool connected = IsControllerConnected()
                && _logicalIo != null && _variables != null;
            var snapshot = _session?.Machine.GetSnapshot();
            TaskMachineState? taskState = snapshot?.State;
            bool hasBlockedResources = snapshot != null && snapshot.Resources.Any(item => item.State == TaskResourceState.Blocked);
            _loadButton.IsEnabled = connected && _session == null && !_commandInProgress && !_runtime.IsPreparing;
            _loadButton.Visibility = _session == null ? Visibility.Visible : Visibility.Collapsed;
            _resetButton.IsEnabled = connected && taskState.HasValue && !_commandInProgress && _sessionCloseTask?.IsFaulted != true && !_runtime.ProductionStopReviewRequired
                && taskState != TaskMachineState.Running && taskState != TaskMachineState.Pausing
                && _runtime.State != MachineRunState.Running && _runtime.State != MachineRunState.Pausing && !_runtime.IsPreparing;
            _startButton.IsEnabled = connected && taskState == TaskMachineState.Ready && !snapshot.IsStepDebug && !_commandInProgress
                && _sessionCloseTask?.IsFaulted != true
                && _runtime.State == MachineRunState.Ready && _runtime.IsPrepared && !_runtime.ProductionStopReviewRequired
                && string.IsNullOrWhiteSpace(_runtime.RecoveryBlockReason)
                && string.IsNullOrWhiteSpace(_recoveryStartBlockReason?.Invoke());
            RefreshStepDebugEntry(snapshot);
            _pauseButton.IsEnabled = taskState == TaskMachineState.Running && !_commandInProgress
                && _sessionCloseTask?.IsFaulted != true && !_runtime.ProductionStopReviewRequired;
            _stopButton.IsEnabled = _session != null && !_commandInProgress && !_runtime.IsPreparing
                && (!_runtime.ProductionStopReviewRequired || _runtime.State == MachineRunState.Stopped);
            _recoverResourcesButton.Visibility = hasBlockedResources ? Visibility.Visible : Visibility.Collapsed;
            _recoverResourcesButton.IsEnabled = hasBlockedResources && connected && taskState == TaskMachineState.Stopped
                && !_commandInProgress && !_runtime.IsPreparing
                && (!_closingTaskSession || _failedCloseSettledForReview);
            _toolbarCard.Visibility = _workbenchPresentation && _loadButton.Visibility != Visibility.Visible
                && _recoverResourcesButton.Visibility != Visibility.Visible && _stepDebugEntry.Visibility != Visibility.Visible
                ? Visibility.Collapsed : Visibility.Visible;
            UpdateNextAction(connected, taskState, hasBlockedResources);
            RefreshContextVisibility(connected, taskState, hasBlockedResources);
            _host.RefreshMachineStateDisplay();
        }

        /// <summary>只收起已连接、已准备且任务与整机一致的正常提示；异常、收尾和未知状态继续直接可见。</summary>
        private void RefreshContextVisibility(bool connected, TaskMachineState? taskState, bool hasBlockedResources)
        {
            bool settledNormal = connected && _session != null && !_commandInProgress && _lastError == null
                && _runtime != null && _runtime.IsPrepared && !hasBlockedResources
                && !_runtime.ProductionStopReviewRequired && !_runtime.IsPreparing
                && string.IsNullOrWhiteSpace(_runtime.RecoveryBlockReason)
                && ((taskState == TaskMachineState.Ready && _runtime.State == MachineRunState.Ready
                     && string.IsNullOrWhiteSpace(_recoveryStartBlockReason?.Invoke())
                     && _host.HasConfirmedAutomaticStartReadiness)
                    || (taskState == TaskMachineState.Running && _runtime.State == MachineRunState.Running));
            _contextCard.Visibility = _workbenchPresentation || settledNormal || (!_showStepDebug && _session == null && _lastError == null)
                || (!connected && string.IsNullOrWhiteSpace(_nextAction.Text))
                ? Visibility.Collapsed : Visibility.Visible;
            // 读取成功已在当前会话和工位内容体现；其他操作结果仍在原位置显示。
            _status.Visibility = string.IsNullOrWhiteSpace(_status.Text)
                || (_lastError == null && _successTextKey == "已读取当前任务")
                ? Visibility.Collapsed : Visibility.Visible;
        }

        /// <summary>统一串行执行页面命令并在失败时保留完整诊断。</summary>
        private async Task RunCommandAsync(Func<Task> command, string operationKey, string adviceKey)
        {
            if (_commandInProgress) return;
            ClearError();
            _commandInProgress = true;
            UpdateCommandAvailability();
            try
            {
                await command().ConfigureAwait(true);
            }
            catch (Exception error)
            {
                ShowError(error, operationKey, adviceKey);
            }
            finally
            {
                _commandInProgress = false;
                UpdateRunStatus();
                UpdateCommandAvailability();
            }
        }

        /// <summary>确认当前连接上下文和任务会话均有效。</summary>
        private void RequireTaskSession()
        {
            if (_session == null || _runtime == null)
                throw new InvalidOperationException("请先连接运动控制卡并读取任务配置。");
        }

        /// <summary>取得当前已发布任务的操作入口，不在页面内编排设备运行状态。</summary>
        private TaskMachineOperations RequireTaskOperations()
        {
            RequireTaskSession();
            if (_taskOperations == null)
                throw new InvalidOperationException("当前任务尚未建立设备操作入口，请重新读取任务。");
            // 不在这里拒绝失效实例：Pause/Abort 仍需优先尝试停止其原任务。
            return _taskOperations;
        }

        /// <summary>向操作人员说明异常和下一步，并保留可复制的完整堆栈。</summary>
        private void ShowError(Exception error, string operationKey, string adviceKey)
        {
            _lastError = error;
            _successTextKey = null;
            _failureOperationKey = operationKey;
            _failureAdviceKey = adviceKey;
            _status.Foreground = Brush("#B23B3B");
            _diagnosticText.Text = error.ToString();
            _diagnostics.IsExpanded = false;
            _diagnosticText.Visibility = Visibility.Visible;
            UpdateNextStepButton(error);
            RefreshErrorText();
        }

        /// <summary>对已知缺失配置提供直达入口，不生成默认映射或自动保存。</summary>
        private void UpdateNextStepButton(Exception error)
        {
            _nextStepButtons.Children.Clear();
            _nextStepButtons.Visibility = Visibility.Collapsed;
            var missingFile = error as FileNotFoundException;
            if (missingFile == null || string.IsNullOrWhiteSpace(missingFile.FileName)) return;

            string fileName = Path.GetFileName(missingFile.FileName);
            string page;
            string buttonResource;
            if (string.Equals(fileName, "AxisParameters.json", StringComparison.OrdinalIgnoreCase))
            { page = "轴映射配置"; buttonResource = "打开轴映射配置"; }
            else if (string.Equals(fileName, "IoMapping.json", StringComparison.OrdinalIgnoreCase))
            { page = "IO映射"; buttonResource = "打开IO映射配置"; }
            else if (string.Equals(fileName, "TaskMachine.json", StringComparison.OrdinalIgnoreCase))
            { page = "任务配置"; buttonResource = "打开任务配置"; }
            else if (string.Equals(fileName, "DeviceVariables.json", StringComparison.OrdinalIgnoreCase))
            { page = "设备变量"; buttonResource = "打开设备变量"; }
            else return;

            AddButton(_nextStepButtons, buttonResource, (sender, args) => _host.ShowConfigurationPage(page));
            _nextStepButtons.Visibility = Visibility.Visible;
        }

        /// <summary>切换语言后更新页面文字和当前步骤，不重载或更改任务配置。</summary>
        private void Host_LanguageChanged(object sender, EventArgs e)
        {
            _monitor?.SetLanguage(_host.CurrentLanguage);
            RefreshAppliedStations();
            if (_lastError != null) RefreshErrorText();
            UpdateRunStatus();
            UpdateCommandAvailability();
            RefreshPageText();
        }

        /// <summary>显示失败操作、原因和建议，完整诊断保留在展开区。</summary>
        private void RefreshErrorText()
        {
            string reason = _lastError.Message;
            var missingFile = _lastError as FileNotFoundException;
            if (missingFile != null && !string.IsNullOrWhiteSpace(missingFile.FileName))
                reason = string.Format(GetText("任务配置文件不存在"), Path.GetFileName(missingFile.FileName));
            string operation = _failureOperationKey == "资源核查窗口打开失败"
                ? PageText("资源核查窗口打开失败", "Unable to open resource inspection")
                : GetText(_failureOperationKey);
            string advice = _failureOperationKey == "任务停止失败"
                ? PageText("请核查任务资源及现场状态；处理完成后重试停止并关闭。保持输出不会自动切换。",
                    "Inspect task resources and the equipment. Retry stop and close after inspection; holding outputs will not be switched automatically.")
                : _failureOperationKey == "资源核查窗口打开失败"
                    ? PageText("资源仍待确认，请检查连接及诊断信息后重试核查；保持输出不会自动切换。",
                        "Resources remain pending inspection. Check the connection and diagnostics, then retry inspection; holding outputs will not be switched automatically.")
                    : GetText(_failureAdviceKey);
            _status.Text = operation + "\n" + reason + "\n" + advice;
            _status.Visibility = Visibility.Visible;
        }

        /// <summary>清除旧错误详情；有错误提示时同步清空对应可见文字。</summary>
        private void ClearError()
        {
            bool wasShowingError = _lastError != null;
            _lastError = null;
            _failureOperationKey = null;
            _failureAdviceKey = null;
            if (wasShowingError)
                _status.Text = _successTextKey == null ? string.Empty : SuccessText(_successTextKey);
            _status.Foreground = Brush("#26384D");
            _diagnosticText.Text = string.Empty;
            _diagnosticText.Visibility = Visibility.Collapsed;
            _nextStepButtons.Children.Clear();
            _nextStepButtons.Visibility = Visibility.Collapsed;
        }

        /// <summary>根据连接和任务状态说明下一步，不改变原有按钮控制条件。</summary>
        private void UpdateNextAction(bool connected, TaskMachineState? state, bool hasBlockedResources)
        {
            string recoveryReason = connected && !_commandInProgress && _runtime.State != MachineRunState.Running
                && _runtime.State != MachineRunState.Pausing ? _recoveryStartBlockReason?.Invoke() : null;
            if (_commandInProgress)
                _nextAction.Text = PageText("正在处理，请稍候。", "Processing, please wait.");
            else if (!connected)
                _nextAction.Text = string.Empty;
            else if (!string.IsNullOrWhiteSpace(_runtime.RecoveryBlockReason))
                _nextAction.Text = PageText("设备恢复信息未确认，不能准备或启动：", "Recovery information is not verified; preparation and start are blocked: ")
                    + _runtime.RecoveryBlockReason;
            else if (hasBlockedResources)
                _nextAction.Text = GetBlockedResourceGuidance(state,
                    string.Equals(_host.CurrentLanguage, "en-US", StringComparison.OrdinalIgnoreCase));
            else if (_runtime.ProductionStopReviewRequired)
                _nextAction.Text = PageText("生产已请求停止，旧工步和输出仍保留；需要继续旧工步时，请从顶部报警复位核查。", "Production stop requested; steps and outputs are retained. Use the top reset to review before resuming.");
            else if (state == TaskMachineState.Paused && _runtime.State == MachineRunState.Paused
                && IsSettledPauseAwaitingReset(state, _runtime.State,
                _session != null && _session.Machine.IsPauseSettlementConfirmed,
                _runtime.AlarmService.HasLatchedStopAlarm, recoveryReason))
                _nextAction.Text = PageText("暂停后输出可能保持原状态；请检查机构和输出，再复位、启动。", "Outputs may remain active while paused. Check the equipment and outputs before reset and start.");
            else if (_runtime.State != MachineRunState.Running && _runtime.State != MachineRunState.Pausing
                && !string.IsNullOrWhiteSpace(recoveryReason))
                _nextAction.Text = recoveryReason;
            else if (_runtime.IsPreparing)
                _nextAction.Text = PageText("设备回零正在执行；可在设备准备页查看进度或停止。", "Preparation is running. View progress or stop on the preparation page.");
            else if (!_runtime.IsPrepared)
                _nextAction.Text = PageText("先在设备准备页完成工位回零，再复位并启动生产。", "Prepare the stations before resetting and starting production.");
            else if (!state.HasValue)
                _nextAction.Text = _runtime.State == MachineRunState.Running || _runtime.State == MachineRunState.Pausing
                    ? PageText("设备正在运行或停轴，请先确认停稳，再读取任务。", "Wait for the equipment to stop before loading tasks.")
                    : PageText("先读取当前任务，再检查现场、复位并启动。", "Load tasks, check the equipment, then reset and start.");
            else if (state == TaskMachineState.NeedsReset)
                _nextAction.Text = PageText("请检查现场及输出状态，然后复位。", "Check the equipment and outputs, then reset.");
            else if (state == TaskMachineState.Ready)
                _nextAction.Text = _runtime.State == MachineRunState.Ready
                    ? PageText("检查现场后按启动。", "Check the equipment, then start.")
                    : PageText("设备尚未就绪，请检查报警和复位条件。", "Equipment is not ready; check alarms and reset conditions.");
            else if (state == TaskMachineState.Running)
                _nextAction.Text = PageText("需要人工介入时请先暂停，并确认机构停稳。", "Before intervention, pause and confirm motion has stopped.");
            else if (state == TaskMachineState.Pausing)
                _nextAction.Text = PageText("正在等待停轴，请等待停稳。", "Waiting for motion to stop.");
            else if (state == TaskMachineState.Paused)
                _nextAction.Text = PageText("暂停后输出可能保持原状态；请检查机构和输出，再复位、启动。", "Outputs may remain active while paused. Check the equipment and outputs before reset and start.");
            else if (state == TaskMachineState.Faulted)
                _nextAction.Text = PageText("请处理报警并检查机构和输出，再复位、启动。", "Resolve alarms and check the equipment and outputs before reset and start.");
            else
                _nextAction.Text = PageText("请检查任务状态，必要时停止并重新读取任务。", "Check task status; stop and reload tasks if needed.");
        }

        /// <summary>待确认资源优先于回零提示；不会暗示保持输出可自动关闭。</summary>
        private static string GetBlockedResourceGuidance(TaskMachineState? state, bool english)
        {
            if (state == TaskMachineState.Stopped)
                return english
                    ? "Resources need inspection. Select Inspect blocked resources; active holding outputs will not be switched automatically."
                    : "任务资源待确认，请选择“核查待确认资源”检查现场；夹紧、吸附等保持输出不会自动关闭。";
            return english
                ? "Resources need inspection. Stop the task and confirm motion has stopped before inspecting them."
                : "任务资源待确认，请先停止任务并确认机构停稳，再核查待确认资源。";
        }

        /// <summary>只对已确认收尾的正常暂停隐藏等待复位的标记提示；其他保护原因继续显示。</summary>
        private static bool IsSettledPauseAwaitingReset(TaskMachineState? state, MachineRunState runtimeState,
            bool settlementConfirmed, bool hasStopAlarm, string recoveryReason)
        {
            return state == TaskMachineState.Paused && runtimeState == MachineRunState.Paused
                && settlementConfirmed && !hasStopAlarm && recoveryReason != null
                && recoveryReason.StartsWith("上次运行尚未确认安全收尾，", StringComparison.Ordinal);
        }

        /// <summary>区分未读取、通讯中断和已读取但没有报警。</summary>
        private void RefreshAlarmState()
        {
            _alarmCard.Visibility = Visibility.Visible;
            if (_runtime == null || !IsControllerConnected())
            {
                _alarmState.Text = PageText("控制器未连接，报警状态未知。", "Controller disconnected; alarm status is unknown.");
                // 整机摘要已经标明失联；工作台不再重复放一张“报警未知”卡片。
                if (!_showStepDebug) _alarmCard.Visibility = Visibility.Collapsed;
            }
            else
            {
                try
                {
                    var alarms = _runtime.AlarmService.Alarms.Where(item => item.ConditionActive || item.RequiresReset).ToArray();
                    int pending = alarms.Count(item => item.RequiresReset && !item.ConditionActive);
                    _alarmState.Text = PageText("设备级报警：", "Equipment alarms: ") + alarms.Length
                        + (pending > 0 ? PageText("；待复位：", "; awaiting reset: ") + pending : "")
                        + PageText("。工位关联与处理详情请查看当前报警页；零报警不代表可以启动。", ". See Current alarms for associations and guidance; zero alarms does not establish readiness.");
                    if (alarms.Length == 0) _alarmCard.Visibility = Visibility.Collapsed;
                }
                catch (Exception error)
                {
                    _alarmState.Text = PageText("报警读取失败，状态未知：", "Alarm read failed; status unknown: ") + error.GetBaseException().Message;
                }
            }
        }

        /// <summary>打开只读报警页面，不复位、清除或执行设备操作。</summary>
        private void CurrentAlarms_Click(object sender, RoutedEventArgs e)
        { _host.OpenTaskReference("当前报警", null); }

        /// <summary>切换语言或会话时刷新页面专用说明。</summary>
        private void RefreshPageText()
        {
            _currentAlarmsButton.Content = PageText("查看当前报警", "View current alarms");
            _stopButton.Content = PageText("终止任务并关闭会话", "Terminate task and close session");
            _stopButton.ToolTip = PageText("等待动作退出后尝试关闭会话；失败或超时仍保留会话与保护。", "Wait for actions to exit, then attempt to close the session; failure or timeout retains the session and protections.");
            _diagnostics.Header = PageText("工程操作与诊断", "Engineering operations and diagnostics");
            _loadButton.Content = PageText("读取设备流程", "Load equipment flow");
            _loadButton.ToolTip = PageText("读取已应用的工位与步骤，不执行复位、回零或启动。",
                "Load applied stations and steps without resetting, homing, or starting the equipment.");
            _recoverResourcesButton.Content = PageText("核查待确认资源", "Inspect blocked resources");
            _productRecordsButton.Content = PageText("产品记录", "Product records");
            RefreshSessionSource();
            if (_lastError == null && _successTextKey != null) _status.Text = SuccessText(_successTextKey);
            RefreshCatalogDetails();
            RefreshConnectionDisplay();
        }

        /// <summary>只展示当前连接内已发布的会话来源；失效时不沿用旧任务身份。</summary>
        private void RefreshSessionSource()
        {
            if (_loadedSource == null) return;
            var metadata = CurrentPublishedTaskSession?.PublishedMetadata;
            _loadedSource.Text = metadata == null
                ? PageText("当前没有可确认的任务会话。", "No task session is currently confirmed.")
                : metadata.FormatDetails(string.Equals(_host.CurrentLanguage, "en-US", StringComparison.OrdinalIgnoreCase));
            _runStatus.ToolTip = _loadedSource.Text;
        }

        /// <summary>按实际来源展示目录统计；已装载会话固定显示其冻结目录。</summary>
        private void RefreshCatalogDetails()
        {
            if (_catalog == null) return;
            string sourcePath = _catalogFromLoadedSession
                ? (string.IsNullOrWhiteSpace(_taskSource) ? PageText("会话来源未提供", "Session source not provided") : _taskSource)
                : _store.GetMachineDirectory(_machineId);
            string sourceDescription = _catalogFromLoadedSession
                ? PageText("目录来源：已加载会话的冻结快照；磁盘后续修改不会改变本次会话。",
                    "Catalog source: frozen snapshot of the loaded session; later disk changes do not alter this session.")
                : PageText("目录来源：当前保存配置；尚未装入任务会话，不代表运行时目录。",
                    "Catalog source: current saved configuration; no task session is loaded, so this is not the runtime catalog.");
            _catalogDetails.Text = string.Format(GetText("任务关联目录统计"), _catalog.Axes.Count, _catalog.Inputs.Count,
                _catalog.Outputs.Count, _catalog.Variables.Count, _catalog.TeachPoints.Count)
                + "\n" + sourceDescription + "\n" + sourcePath + "\n" + string.Join("\n", _catalog.Notices);
        }

        /// <summary>记录成功操作并根据当前语言显示反馈。</summary>
        private void SetSuccessText(string key)
        {
            if (_lastError != null) return;
            _successTextKey = key;
            switch (key)
            {
                case "任务执行复位完成": _successTaskState = TaskMachineState.Ready; break;
                case "任务执行已启动": _successTaskState = TaskMachineState.Running; break;
                case "任务执行已暂停": _successTaskState = TaskMachineState.Paused; break;
                case "任务执行已停止": _successTaskState = null; break;
                default: _successTaskState = _session?.Machine.GetSnapshot().State; break;
            }
            _status.Text = SuccessText(key);
        }

        /// <summary>返回成功操作在当前语言下的说明。</summary>
        private string SuccessText(string key)
        {
            return key == "已读取当前任务"
                ? PageText("已读取当前任务。", "Current tasks loaded.") : GetText(key);
        }

        /// <summary>状态变化或连接中断后移除过期成功提示，错误提示不受影响。</summary>
        private void UpdateSuccessFeedback(TaskMachineState? state, bool connected)
        {
            if (_successTextKey == null || (connected && state == _successTaskState)) return;
            _successTextKey = null;
            _status.Text = string.Empty;
        }

        /// <summary>选择当前页面语言对应的说明。</summary>
        private string PageText(string chinese, string english)
        {
            return string.Equals(_host.CurrentLanguage, "en-US", StringComparison.OrdinalIgnoreCase) ? english : chinese;
        }

        /// <summary>按当前 Host 语言读取界面文字。</summary>
        private string GetText(string key)
        {
            return _host.TryFindResource(key) as string ?? key;
        }

        /// <summary>创建明确颜色的工具栏和数据表画刷。</summary>
        private static System.Windows.Media.Brush Brush(string color)
        {
            return (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFromString(color);
        }

    }
}
