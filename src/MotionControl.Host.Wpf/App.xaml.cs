using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using MotionControl.Adapter.MotionCard.ZMotion;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Clearance;
using MotionControl.Framework.Contracts.Equipment;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Safety;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.Framework.Wpf.ManualDebug;
using MotionControl.Framework.Wpf.Monitoring;
using MotionControl.Framework.Wpf.Variables;
using MotionControl.Host.Wpf.Recovery;

namespace MotionControl.Host.Wpf
{
    /// <summary>Host 应用启动入口，负责创建配置服务、页面和控制卡连接。</summary>
    public partial class App : Application
    {
        /// <summary>当前 Host 示例所使用设备的稳定编号。</summary>
        private const string MachineId = "Machine01";

        /// <summary>限制同一 Windows 登录会话只运行一个 Host，避免多个实例争用控制卡。</summary>
        private const string SingleInstanceMutexName = @"Local\MotionControl.Host.Wpf.Machine01";

        /// <summary>恢复已有主窗口时使用的 Win32 显示方式。</summary>
        private const int RestoreWindowCommand = 9;

        /// <summary>当前 Host 持有的单实例互斥锁。</summary>
        private Mutex _singleInstanceMutex;

        /// <summary>标记当前进程是否创建并持有单实例互斥锁。</summary>
        private bool _ownsSingleInstanceMutex;

        /// <summary>由 Host 创建并在应用退出时释放的运动卡连接服务。</summary>
        private IMotionCardHostConnection _cardConnection;
        /// <summary>本次打开的是独立配置的通用任务工程；非默认工程初开保持离线。</summary>
        private bool _configuredTaskMachine;
        /// <summary>本次启动打开了已保存或首次创建的默认软件工程，只允许软件控制器。</summary>
        private bool _usingDefaultSoftwareProject;
        /// <summary>绑定默认项目目录和独有编号的软件控制器会话标识。</summary>
        private string _savedControllerSession;
        /// <summary>当前独立软件工程的本机控制器身份已经确认。</summary>
        private volatile bool _savedControllerReady;
        /// <summary>软件工程是否已经开始接触控制器；未尝试时关闭可安全结束空会话。</summary>
        private volatile bool _savedControllerConnectionAttempted;
        /// <summary>当前自动连接失败时的说明，供设备工程页显示并引导重试。</summary>
        private string _startupControllerConnectionError;

        /// <summary>同步软件控制器心跳状态，不对其他厂商连接主动发起探测。</summary>
        private DispatcherTimer _softwareConnectionTimer;

        /// <summary>最近一次已显示的软件控制器会话状态。</summary>
        private bool _lastSoftwareConnectionStatus;

        /// <summary>当前 Host 使用的轴映射页面，用于在应用启动时恢复控制卡连接。</summary>
        private AxisMappingConfigurationView _axisMappingPage;

        /// <summary>当前 Host 使用的 IO 映射页面，按设备配置目录读写 DI/DO 映射。</summary>
        private IoMappingConfigurationView _ioMappingPage;

        /// <summary>当前 Host 使用的安全联锁页面，独立读写急停 DI 设置。</summary>
        private SafetyInterlockConfigurationView _safetyInterlockPage;

        /// <summary>当前设备报警目录的配置读写入口。</summary>
        private MachineAlarmCatalogStore _alarmCatalogStore;

        /// <summary>当前设备可维护报警目录的 Host 页面。</summary>
        private Configuration.AlarmCatalogConfigurationView _alarmCatalogPage;

        /// <summary>当前设备配置读写服务，也为示教位置提供持久化。</summary>
        private MachineConfigurationStore _configurationStore;

        /// <summary>当前单机的全局设备变量运行表，供页面和工艺流程共用。</summary>
        private DeviceVariableStore _deviceVariableStore;

        /// <summary>协调单机变量、工位步骤和应用生命周期的恢复处理。</summary>
        private MachineRecoveryCoordinator _machineRecoveryCoordinator;
        /// <summary>报警会话独立持久保护，不能由历史日志代替。</summary>
        private AlarmContinuityStore _alarmContinuity;
        /// <summary>上次连接中可读取到的停机报警名称，仅作为待核查线索。</summary>
        private string _retainedAlarmDetails;
        /// <summary>当前连接周期的报警服务，旧服务迟到的停机事件会转为未知交接报警。</summary>
        private MachineAlarmService _currentAlarmService;
        /// <summary>当前设备项目是否明确声明报警来源都受已跟踪流程管理。</summary>
        private bool _trackedAlarmSources;
        /// <summary>最近一次正常断卡是否满足本运行时和设备项目的报警来源收尾条件。</summary>
        private bool _alarmHandoffSettled;
        /// <summary>当前设备报警历史写入器，随控制器连接创建并在断开时收尾。</summary>
        private AlarmHistoryJournal _alarmHistoryJournal;
        /// <summary>未确认写入完成的旧会话；断卡或重连期间保留在内存中以便重试。</summary>
        private readonly List<AlarmHistoryJournal> _unfinishedAlarmHistories = new List<AlarmHistoryJournal>();
        /// <summary>避免断卡与重连重复并发收尾同一个历史写入器。</summary>
        private readonly HashSet<AlarmHistoryJournal> _closingAlarmHistories = new HashSet<AlarmHistoryJournal>();

        /// <summary>启动时发现的恢复限制或恢复文件问题，供主窗口显示。</summary>
        private string _recoveryWarningMessage;

        /// <summary>由当前连接卡创建的设备运行时，供自动示例流程与手动调试页共同使用。</summary>
        private volatile MachineRuntime _machineRuntime;

        /// <summary>运行时正在使用的软件急停 DI 状态读取器。</summary>
        private LogicalIoEmergencyStopStatus _machineSafetyStatus;

        /// <summary>当前已映射逻辑轴对应的手动调试页面。</summary>
        private ManualMotionDebugView _manualMotionDebugPage;

        /// <summary>当前控制卡 DI/DO 物理通道对应的 IO 监控页面。</summary>
        private IoMonitorView _ioMonitorPage;

        /// <summary>当前设备已映射逻辑轴对应的只读轴状态页面。</summary>
        private AxisMonitorView _axisMonitorPage;

        /// <summary>与轴手动和 IO 监控共用当前 Runtime 的工位状态页面。</summary>
        private FlowStatusView _flowStatusPage;

        /// <summary>显示和维护当前单机变量定义及运行值的监控页面。</summary>
        private DeviceVariableView _deviceVariablePage;

        /// <summary>当前 Host 主窗口，用于显示控制卡的统一连接状态。</summary>
        private MainWindow _mainWindow;
        /// <summary>现有配置与任务仿真工作台的组合入口。</summary>
        private Tasks.TaskMonitorLauncher _taskMonitorLauncher;
        /// <summary>本机任务草稿与列表编辑页面。</summary>
        private MotionControl.TaskEngine.Wpf.Editing.TaskConfigurationView _taskConfigurationPage;

        /// <summary>创建当前单机的 JSON 配置存储，并接入轴映射和 IO 映射页面。</summary>
        protected override void OnStartup(StartupEventArgs e)
        {
            // 仅供显式传参的显示排障；正常启动继续使用系统默认渲染。
            if (Array.Exists(e.Args, argument => string.Equals(argument, "--diagnostic-software-render", StringComparison.Ordinal)))
                System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
            base.OnStartup(e);

            string productionRoot = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "MotionControlFramework", "Configurations");
            string simulationRoot;
            try
            {
                string preferenceFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "MotionControlFramework", "DefaultSimulationProject.txt");
                simulationRoot = SimulationConfigurationRoot.Resolve(e.Args, productionRoot, preferenceFile, out _usingDefaultSoftwareProject);
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "启动工程配置错误", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }

#if MOTIONCONTROL_OFFLINE_SUPPORT
            // 四页离线预览先于控制卡、现场配置和恢复服务创建。
            if (e.Args.Contains("--ui-workspace-preview"))
            {
                MainWindow = new Operation.FourWorkspacesPreviewWindow();
                MainWindow.Show(); return;
            }

            // 独立编辑预览使用单独数据目录，不创建正常 Host 的控制卡服务。
            if (e.Args.Contains("--task-editing-preview"))
            {
                MainWindow = new MotionControl.TaskEngine.Wpf.Simulation.TaskEditingPreviewWindow();
                MainWindow.Show(); return;
            }

            // 独立任务仿真入口在任何控制卡服务和现场恢复服务创建前返回。
            if (e.Args.Contains("--task-simulation"))
            {
                MainWindow = new MotionControl.TaskEngine.Wpf.Views.TaskSimulationWindow(
                    MotionControl.TaskEngine.Wpf.Simulation.TaskMonitorExample.Create());
                MainWindow.Show();
                return;
            }
#else
            if (e.Args.Contains("--ui-workspace-preview") || e.Args.Contains("--task-editing-preview") || e.Args.Contains("--task-simulation"))
            {
                MessageBox.Show("当前构建未包含外部离线验证工具，请先准备验证工具并重新构建。", "离线预览不可用", MessageBoxButton.OK, MessageBoxImage.Information);
                Shutdown();
                return;
            }
#endif

            _singleInstanceMutex = new Mutex(true, SingleInstanceMutexName, out _ownsSingleInstanceMutex);
            if (!_ownsSingleInstanceMutex)
            {
                bool existingWindowActivated = TryActivateExistingInstance();
                if (!existingWindowActivated)
                {
                    MessageBox.Show(
                        "运动控制上位机已经运行，但未能自动切换到现有窗口。请从任务栏切换到已打开的程序。",
                        "程序已在运行",
                        MessageBoxButton.OK,
                        MessageBoxImage.Information);
                }

                Shutdown();
                return;
            }

            try
            {
                if (simulationRoot == null)
                {
                    simulationRoot = SimulationConfigurationRoot.ResolveFirstLaunchProject(e.Args, productionRoot);
                    _usingDefaultSoftwareProject = simulationRoot != null;
                }
                if (_usingDefaultSoftwareProject)
                    _savedControllerSession = SimulationConfigurationRoot.ReadProjectSession(simulationRoot);
            }
            catch (Exception error)
            {
                MessageBox.Show("无法打开本机软件工程：" + error.Message, "启动工程配置错误", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }

            string configurationRoot = simulationRoot ?? productionRoot;
            _configurationStore = new MachineConfigurationStore(configurationRoot);
            // 加载任何设备配置前先完成中断的工程导入恢复，避免使用混合版本。
            if (!RecoverEquipmentProjectAtStartup()) { Shutdown(); return; }
            try
            {
                _configuredTaskMachine = HostEquipmentSelection.IsConfiguredTaskMachine(_configurationStore, MachineId);
                // 设备定义必须在建立控制器连接前可用；不能以空工位继续加载不受支持的旧工程。
                HostEquipmentSelection.ResolveEquipmentDefinition(_configurationStore, MachineId);
            }
            catch (Exception error)
            {
                MessageBox.Show("设备工程定义无法读取，未连接控制器。\n" + error.Message,
                    "设备工程配置错误", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }
            _alarmContinuity = new AlarmContinuityStore(_configurationStore, MachineId);
            // 控制卡页面会先连接并可能应用参数，再通知 Host 创建 Runtime；记录必须先于页面和控制卡创建。
            _alarmContinuity.Open();
            _alarmCatalogStore = new MachineAlarmCatalogStore(_configurationStore);
            try
            {
                _alarmCatalogStore.LoadOrCreate(
                    MachineId,
                    CreateDefaultAlarmCatalog(HostEquipmentSelection.ResolveEquipmentDefinition(_configurationStore, MachineId).CreateDefaultAlarms()));
            }
            catch (Exception error)
            {
                MessageBox.Show(
                    "设备报警库无法读取，自动工位报警配置不会加载；可在设置的报警库页面修复。\n" + error.Message,
                    "设备报警库",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
            try { _deviceVariableStore = CreateDeviceVariableStore(); }
            catch (Exception error)
            {
                MessageBox.Show("设备变量配置无法读取，未补入示例变量或连接控制器。\n" + error.Message,
                    "设备变量配置错误", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }
            var recoveryStore = new MachineRecoveryStore(_configurationStore, MachineId);
            _machineRecoveryCoordinator = new MachineRecoveryCoordinator(
                recoveryStore,
                _deviceVariableStore,
                MachineId);
            _machineRecoveryCoordinator.Load(out _recoveryWarningMessage);
            try
            {
                _cardConnection = CreateMotionCardConnection();
                if (_usingDefaultSoftwareProject)
                {
                    var connection = (VirtualAxisMappingCardConnection)_cardConnection;
                    connection.BeforeConnect = BeforeSavedSimulationConnect;
                    connection.VerifiedControllerPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MotionControl.VirtualController.exe");
                    connection.VerifiedProjectSession = _savedControllerSession;
                }
                else if (_configuredTaskMachine && _cardConnection is VirtualAxisMappingCardConnection configuredSoftware)
                {
                    BindConfiguredProjectSoftwareController(configuredSoftware);
                }
            }
            catch (Exception error)
            {
                MessageBox.Show(error.Message, "设备连接配置错误", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown();
                return;
            }
            _axisMappingPage = new AxisMappingConfigurationView(
                _configurationStore,
                MachineId,
                _cardConnection);
            _axisMappingPage.SetHardwareConfigurationReadOnly(_cardConnection is VirtualAxisMappingCardConnection && !_configuredTaskMachine);
            _axisMappingPage.PrepareCardDisconnectAsync = DisconnectMachineBeforeCardAsync;
            _axisMappingPage.ApplyConnectedConfigurationAsync = ApplyConnectedConfigurationAsync;
            _axisMappingPage.RequiresDisconnectedForAxisReconnect = true;
            _axisMappingPage.CardConnectionChanged += AxisMappingPage_CardConnectionChanged;
            _axisMappingPage.AxisMappingApplied += AxisMappingPage_AxisMappingApplied;
            _ioMappingPage = new IoMappingConfigurationView(_configurationStore, MachineId, _cardConnection);
            _ioMappingPage.ApplyConnectedConfigurationAsync = ApplyConnectedConfigurationAsync;
            _ioMappingPage.IoMappingApplied += IoMappingPage_IoMappingApplied;
            _ioMappingPage.FeedbackAssociationsChanged += IoMappingPage_FeedbackAssociationsChanged;
            _safetyInterlockPage = new SafetyInterlockConfigurationView(_configurationStore, MachineId);
            _safetyInterlockPage.SaveConfigurationAsync = SaveSafetyInterlockAsync;
            _alarmCatalogPage = new Configuration.AlarmCatalogConfigurationView(_alarmCatalogStore, MachineId);
            _alarmCatalogPage.SetChangeJournal(new ConfigurationChangeJournal(_configurationStore, MachineId));
            _deviceVariablePage = new DeviceVariableView(
                _deviceVariableStore,
                _configurationStore,
                MachineId);
            _mainWindow = new MainWindow();
            _axisMappingPage.OperatorIdentity = _mainWindow.IdentityService;
            _ioMappingPage.OperatorIdentity = _mainWindow.IdentityService;
            _safetyInterlockPage.OperatorIdentity = _mainWindow.IdentityService;
            _alarmCatalogPage.OperatorIdentity = _mainWindow.IdentityService;
            _deviceVariablePage.OperatorIdentity = _mainWindow.IdentityService;
            _mainWindow.SetDisconnectedManualMotionPageFactory(() =>
                new DisconnectedManualMotionPage(_configurationStore, MachineId,
                    () => _mainWindow.ShowConfigurationPage("轴映射配置")));
            _mainWindow.SetRecoveryStartBlockReason(() => _machineRecoveryCoordinator.GetAutomaticStartBlockReason(_machineRuntime));
            _mainWindow.SetRecoveryEvidenceDirectory(_configurationStore.GetMachineDirectory(MachineId));
            if (simulationRoot != null) _mainWindow.SetSimulationConfiguration(simulationRoot);
            _mainWindow.Loaded += MainWindow_Loaded;
            _mainWindow.Closing += MainWindow_Closing;
            _mainWindow.LanguageChanged += MainWindow_LanguageChanged;
            _mainWindow.SetAxisMappingConfigurationPage(_axisMappingPage);
            _mainWindow.SetIoMappingConfigurationPage(_ioMappingPage);
            _mainWindow.SetSafetyInterlockConfigurationPage(_safetyInterlockPage);
            _mainWindow.SetAlarmCatalogConfigurationPage(_alarmCatalogPage);
            _mainWindow.SetDeviceVariablePage(_deviceVariablePage);
            _taskMonitorLauncher = new Tasks.TaskMonitorLauncher(_configurationStore, MachineId, _mainWindow,
                () => _machineRecoveryCoordinator.GetAutomaticStartBlockReason(_machineRuntime));
            // 任务在后台读取目录时还未接管 Runtime；此查询也锁住这段时间里的变量定义保存。
            _deviceVariablePage.HasTaskSessionOrCommand = () => _taskMonitorLauncher.HasTaskSession
                || _taskMonitorLauncher.IsCommandInProgress;
            _machineRecoveryCoordinator.SetTaskSessionSettlementQueries(
                () => _taskMonitorLauncher.CurrentTaskSession,
                session => _taskMonitorLauncher.IsTaskSessionSettled(session));
            _mainWindow.SetTaskMonitorPage(_taskMonitorLauncher);
            _taskConfigurationPage = new MotionControl.TaskEngine.Wpf.Editing.TaskConfigurationView(
                _configurationStore,
                MachineId,
                GetTaskApplyBlockedReason,
                GetTaskRuntimeStateText,
                GetTaskRuntimeStationNames,
                GetTaskRuntimeReadinessReason,
                IsTaskEngineOwner,
                MotionControl.TaskEngine.MachineDevice.MachineTaskDevice.ExecutionCapabilities);
            _taskConfigurationPage.OperatorIdentity = _mainWindow.IdentityService;
            _taskConfigurationPage.SetCurrentTaskSessionProvider(() => _taskMonitorLauncher.CurrentPublishedTaskSession);
            _taskConfigurationPage.SetPreparationUpdateGuard(GetPreparationUpdateBlockedReason, AcquireEquipmentProjectApplyGateAsync);
            _taskConfigurationPage.ReferenceRequested += TaskEditorReferenceRequested;
            _taskConfigurationPage.CurrentFlowRequested += (sender, args) =>
            {
                if (IsTaskEngineOwner()) _mainWindow.ShowTaskRun();
                else _mainWindow.ShowFlowStatus();
            };
            _mainWindow.SetTaskConfigurationPage(_taskConfigurationPage);
            RefreshIoMonitorPage();
            RefreshAxisMonitorPage(null);

            MainWindow = _mainWindow;
            // 新建或导入后的首次打开停留设备工程；普通打开沿用设备总览，不触发页面动作。
            if (e.Args.Contains(EquipmentProjectPageOption)) _mainWindow.ShowEquipmentProject();
            _mainWindow.Show();
            ShowRecoveryWarningIfNeeded();
        }

        /// <summary>查找同一会话的 Host 主窗口，将其恢复并切到前台。</summary>
        private bool TryActivateExistingInstance()
        {
            int currentProcessId = Process.GetCurrentProcess().Id;
            DateTime retryUntil = DateTime.UtcNow.AddSeconds(2);

            do
            {
                Process[] runningProcesses = Process.GetProcessesByName("MotionControl.Host.Wpf");
                foreach (Process runningProcess in runningProcesses)
                {
                    using (runningProcess)
                    {
                        if (runningProcess.Id == currentProcessId)
                        {
                            continue;
                        }

                        try
                        {
                            runningProcess.Refresh();
                            IntPtr windowHandle = runningProcess.MainWindowHandle;
                            if (windowHandle == IntPtr.Zero)
                            {
                                continue;
                            }

                            ShowWindowAsync(windowHandle, RestoreWindowCommand);
                            if (SetForegroundWindow(windowHandle))
                            {
                                return true;
                            }
                        }
                        catch (InvalidOperationException error)
                        {
                            Trace.TraceWarning("读取已有 Host 窗口失败：" + error.Message);
                        }
                        catch (System.ComponentModel.Win32Exception error)
                        {
                            Trace.TraceWarning("切换到已有 Host 窗口失败：" + error.Message);
                        }
                    }
                }

                if (DateTime.UtcNow < retryUntil)
                {
                    Thread.Sleep(100);
                }
            }
            while (DateTime.UtcNow < retryUntil);

            return false;
        }

        /// <summary>通过 Windows 窗口句柄恢复已有 Host 主窗口。</summary>
        [DllImport("user32.dll")]
        private static extern bool ShowWindowAsync(IntPtr windowHandle, int command);

        /// <summary>请求 Windows 将已有 Host 主窗口切换到前台。</summary>
        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr windowHandle);

        /// <summary>在 Host 组合入口选择本次运行使用的运动卡连接实现。</summary>
        private IMotionCardHostConnection CreateMotionCardConnection()
        {
            return _usingDefaultSoftwareProject
                ? HostMotionCardBackendSelection.CreateVirtualOnly(_configurationStore, MachineId)
                : HostMotionCardBackendSelection.Create(_configurationStore, MachineId);
        }

        /// <summary>加载设备自己的变量；仅历史工程继续复制首次部署模板，通用任务工程缺文件时明确拒绝。</summary>
        private DeviceVariableStore CreateDeviceVariableStore()
        {
            if (!HostEquipmentSelection.IsConfiguredTaskMachine(_configurationStore, MachineId))
            {
                string templateDirectory = Path.Combine(
                    AppDomain.CurrentDomain.BaseDirectory,
                    "EquipmentTemplates");
                _configurationStore.CopyMissingJsonFilesFromTemplate(MachineId, templateDirectory);
            }

            DeviceVariableConfigurationDocument document = _configurationStore.LoadJson<DeviceVariableConfigurationDocument>(
                MachineId,
                "Parameters/DeviceVariables.json");
            document.Validate();
            return new DeviceVariableStore(document.Variables);
        }

        /// <summary>在主窗口显示恢复文件失效或部分变量无法恢复的原因。</summary>
        private void ShowRecoveryWarningIfNeeded()
        {
            if (string.IsNullOrWhiteSpace(_recoveryWarningMessage))
            {
                return;
            }

            MessageBox.Show(
                _recoveryWarningMessage,
                "设备恢复状态",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            _recoveryWarningMessage = null;
        }

        /// <summary>主窗口显示后同步连接状态；自动连接由 Host 在本次启动中统一发起。</summary>
        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (_cardConnection is VirtualAxisMappingCardConnection)
            {
                _lastSoftwareConnectionStatus = _cardConnection.IsConnected;
                _mainWindow.SetMotionCardConnectionStatus(_lastSoftwareConnectionStatus, null, true);
                _softwareConnectionTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
                _softwareConnectionTimer.Tick += SoftwareConnectionTimer_Tick;
                _softwareConnectionTimer.Start();
            }
            await InitializeProjectControllerAsync();
        }

        /// <summary>默认软件工程自动连接；其他通用任务工程初开离线。旧工程只使用明确保存的后端。</summary>
        private async Task InitializeProjectControllerAsync()
        {
            if (_cardConnection is UnconfiguredMotionCardHostConnection)
            {
                _mainWindow.SetMotionCardConnectionStatus(false, UnconfiguredMotionCardHostConnection.ConfigurationRequired);
                return;
            }
            if (_configuredTaskMachine && !_usingDefaultSoftwareProject) return;

            _equipmentProjectConnectionBusy = true;
            _mainWindow.SetEquipmentProjectNavigationBusy(true);
            try
            {
                if (_usingDefaultSoftwareProject)
                {
                    ReadEquipmentProjectControllerSettings();
                    await VerifyProjectSoftwareControllerAsync((VirtualAxisMappingCardConnection)_cardConnection);
                    ReadEquipmentProjectControllerSettings();
                }
                await _axisMappingPage.InitializeSavedCardConnectionAsync();
                if (!_cardConnection.IsConnected)
                    ReportStartupControllerError(_axisMappingPage.CardConnectionStatusMessage);
            }
            catch (Exception error)
            {
                if (!_exitingApplication) ReportStartupControllerError(error.Message);
            }
            finally
            {
                _equipmentProjectConnectionBusy = false;
                _mainWindow.SetEquipmentProjectNavigationBusy(false);
            }
        }

        /// <summary>保留当前工程，记录自动连接失败原因并允许在设备工程页重试。</summary>
        private void ReportStartupControllerError(string reason)
        {
            _startupControllerConnectionError = string.IsNullOrWhiteSpace(reason)
                ? "控制器连接未确认，请在设备工程页检查配置。"
                : reason;
            Trace.TraceWarning("启动时控制器连接未完成：" + _startupControllerConnectionError);
            _mainWindow.SetMotionCardConnectionStatus(_cardConnection.IsConnected, _startupControllerConnectionError,
                _cardConnection is VirtualAxisMappingCardConnection);
        }

        /// <summary>只有确认本程序的软件控制器及工程会话后才允许独立软件工程连接。</summary>
        private void BeforeSavedSimulationConnect()
        {
            if (!_savedControllerReady)
                throw new InvalidOperationException("请先在设备工程页连接软件控制器，核对当前工程和控制器身份。");
            _savedControllerConnectionAttempted = true;
        }

        /// <summary>软件控制器心跳中断后及时显示断线，保留旧运行时并禁止误认状态。</summary>
        private void SoftwareConnectionTimer_Tick(object sender, EventArgs e)
        {
            bool connected = _cardConnection != null && _cardConnection.IsConnected;
            if (connected == _lastSoftwareConnectionStatus || _mainWindow == null) return;
            _lastSoftwareConnectionStatus = connected;
            if (!connected)
            {
                _alarmContinuity?.MarkUnconfirmed("控制器连接意外中断，旧报警来源及设备状态不可确认。 ");
                string reason = _mainWindow.TryFindResource("软件控制器通讯中断") as string
                    ?? "软件控制器通讯已中断，轴和输出状态未确认。";
                _axisMappingPage.ReportCardConnectionLost(reason);
                _flowStatusPage?.MarkControllerConnectionLost();
                _taskMonitorLauncher?.MarkControllerConnectionLost();
                _mainWindow.SetMotionCardConnectionStatus(false, reason, true);
            }
        }

        /// <summary>Host 语言切换后刷新轴映射页和 IO 映射页中由代码生成的文字。</summary>
        private void MainWindow_LanguageChanged(object sender, EventArgs e)
        {
            _taskConfigurationPage?.SetLanguage(_mainWindow.CurrentLanguage);
            _alarmCatalogPage?.RefreshLocalizedText();
            if (_axisMappingPage != null)
            {
                _axisMappingPage.RefreshLocalizedText();
            }

            if (_ioMappingPage != null)
            {
                _ioMappingPage.RefreshLocalizedText();
            }

            if (_safetyInterlockPage != null)
            {
                _safetyInterlockPage.RefreshLocalizedText();
            }

            if (_ioMonitorPage != null)
            {
                _ioMonitorPage.RefreshLocalizedText();
            }

            if (_axisMonitorPage != null)
            {
                _axisMonitorPage.RefreshLocalizedText();
            }

            if (_flowStatusPage != null)
            {
                _flowStatusPage.RefreshLocalizedText();
            }

            if (_deviceVariablePage != null)
            {
                _deviceVariablePage.RefreshLocalizedText();
            }
        }

        /// <summary>在线下发经过整机命令锁；需要重连的轴映射必须先断卡，避免旧 Runtime 持有旧卡。</summary>
        private async Task ApplyConnectedConfigurationAsync(Func<Task> change, bool requiresReconnect, CancellationToken cancellationToken)
        {
            if (requiresReconnect)
                throw new InvalidOperationException("此轴映射更改需要重新连接；请先停止设备并断开控制卡，再保存配置。");
            IDisposable lease = await HostProjectOperationGate.EnterConfigurationAsync(_configurationStore, MachineId, cancellationToken);
            try
            {
                if (HasPendingMotionCardCleanup())
                    throw new InvalidOperationException("控制卡原连接的清理尚未确认，不能应用硬件配置。");
                MachineRuntime runtime = _machineRuntime;
                if (runtime == null)
                    throw new InvalidOperationException("设备运行时尚未就绪，不能在线应用控制卡配置。");
                await runtime.RunConnectedConfigurationChangeAsync(change, cancellationToken).ConfigureAwait(true);
            }
            finally
            {
                // 页面外层 catch 可能还要恢复旧文件；必须等其 UI 续体结束才能允许工程导入。
                HostProjectOperationGate.ReleaseAfterUiContinuation(lease, _mainWindow?.Dispatcher);
            }
        }

        /// <summary>轴映射页断卡前先通过 Runtime 的同一命令锁检查并断开整机。</summary>
        private async Task DisconnectMachineBeforeCardAsync(CancellationToken cancellationToken)
        {
            MachineRuntime runtime = _machineRuntime;
            var tasks = _taskMonitorLauncher;
            var connection = _cardConnection;
            Guid? session = runtime?.ConnectionSessionId;
            if (tasks != null)
                await tasks.CloseTaskSessionAsync().ConfigureAwait(true);
            if (!ReferenceEquals(runtime, _machineRuntime) || !ReferenceEquals(tasks, _taskMonitorLauncher)
                || !ReferenceEquals(connection, _cardConnection) || session != runtime?.ConnectionSessionId)
                throw new InvalidOperationException("任务收尾期间连接上下文已变化，未断开新的设备。");
            if (runtime != null && runtime.State != MachineRunState.Disconnected)
            {
                RetainUnconfirmedAlarms(runtime);
                await runtime.DisconnectAsync(cancellationToken).ConfigureAwait(true);
                if (!ReferenceEquals(runtime, _machineRuntime) || !ReferenceEquals(connection, _cardConnection))
                    throw new InvalidOperationException("原设备已请求断卡，但当前连接上下文已变化，未提交旧交接结果。");
                _alarmHandoffSettled = runtime.IsAlarmHandoffSettled && _trackedAlarmSources;
                if (!runtime.IsAlarmHandoffSettled)
                    _alarmContinuity?.MarkUnconfirmed("旧连接的停机报警、流程或通知收尾未确认。 ");
            }
        }

        /// <summary>记录尚未复位的旧报警名称，不能把其原始条件当成新连接的实时状态。</summary>
        private void RetainUnconfirmedAlarms(MachineRuntime runtime)
        {
            try
            {
                var alarms = runtime.AlarmService.Alarms.Where(item => item.RequiresReset).ToArray();
                if (alarms.Length == 0 && !runtime.AlarmService.HasLatchedStopAlarm) return;
                _retainedAlarmDetails = string.Join("、", alarms.Select(item => item.SourceName + "/" + item.Definition.Code));
                _alarmContinuity?.MarkUnconfirmed("旧连接仍有停机报警尚未完成复位。 " + _retainedAlarmDetails);
            }
            catch (Exception error)
            {
                _alarmContinuity?.MarkUnconfirmed("旧报警列表无法读取：" + error.Message);
            }
        }

        /// <summary>旧连接来源迟到时立即锁定新会话，并通过当前服务请求停机。</summary>
        private void AlarmService_StopAlarmRaised(object sender, MachineAlarmRaisedEventArgs e)
        {
            MachineAlarmService current = Volatile.Read(ref _currentAlarmService);
            if (ReferenceEquals(sender, current)) return;
            string reason = "旧连接的报警来源在交接后才报告停机：" + e.Alarm.SourceName + "/" + e.Alarm.Definition.Code;
            _alarmContinuity?.MarkUnconfirmed(reason);
            _machineRuntime?.MarkAlarmContinuityUnconfirmed(reason);
            if (current != null)
                ReportUnconfirmedAlarm(current, reason);
        }

        /// <summary>以独立停机报警表示交接未知，不把旧条件冒充为当前实时输入。</summary>
        private static void ReportUnconfirmedAlarm(MachineAlarmService alarms, string detail)
        {
            var definition = new MachineAlarmDefinition("ALARM_HANDOFF_UNCONFIRMED", "旧连接报警交接未确认", MachineAlarmKind.StopMachine,
                "由设备维护人员核查旧报警来源和现场。", "设备项目提供可信核查后，仍需人工复位。");
            alarms.ReportCondition(definition, "报警交接", true, detail);
        }

        /// <summary>连接状态变化后同步整机运行时、连接状态和映射对应的手动调试页。</summary>
        private async void AxisMappingPage_CardConnectionChanged(object sender, EventArgs e)
        {
            await SynchronizeCardConnectionAsync();
        }

        /// <summary>待清理时锁定轴映射和 IO 配置，清理后恢复原后端的编辑范围。</summary>
        private void UpdateHardwareConfigurationAccess()
        {
            bool pendingCleanup = HasPendingMotionCardCleanup();
            if (_axisMappingPage != null)
                _axisMappingPage.SetHardwareConfigurationReadOnly(
                    _cardConnection is VirtualAxisMappingCardConnection && !_configuredTaskMachine || pendingCleanup);
            if (_ioMappingPage != null)
                _ioMappingPage.IsEnabled = !pendingCleanup;
        }

        /// <summary>在 Host 同步门内装配或清理运行时；关窗断卡也须等待本次清理完成。</summary>
        private async Task SynchronizeCardConnectionCoreAsync()
        {
            if (_mainWindow == null)
            {
                return;
            }

            if (_safetyInterlockPage != null)
            {
                _safetyInterlockPage.RefreshDigitalInputNames();
            }

            bool softwareController = _cardConnection is VirtualAxisMappingCardConnection;
            UpdateHardwareConfigurationAccess();
            if (softwareController) _lastSoftwareConnectionStatus = _cardConnection.IsConnected;
            _mainWindow.SetMotionCardConnectionStatus(
                _cardConnection.IsConnected,
                _equipmentProjectConnectionBusy
                    ? (_cardConnection.IsConnected ? ProjectText("控制器已连接", "Controller connected") : ProjectText("未连接", "Disconnected"))
                    : _axisMappingPage.CardConnectionStatusMessage,
                softwareController);
            if (!_cardConnection.IsConnected)
            {
                ClearSynchronizedRuntimeConnection();
                _taskMonitorLauncher?.MarkControllerConnectionLost();
                if (_taskMonitorLauncher != null)
                {
                    try
                    {
                        await _taskMonitorLauncher.SetMachineContextAsync(null, null, null, null);
                    }
                    catch (Exception taskSessionError)
                    {
                        Trace.TraceError("控制卡断开后关闭任务会话失败：" + taskSessionError);
                    }
                }

                if (_machineRuntime != null)
                {
                    if (_machineRuntime.State != MachineRunState.Disconnected)
                    {
                        RetainUnconfirmedAlarms(_machineRuntime);
                        _alarmContinuity?.MarkUnconfirmed("控制器未经过已确认的断开交接。 ");
                    }
                    _machineRuntime.StatusChanged -= MachineRuntime_RecoveryStatusChanged;
                    try
                    {
                        await _machineRuntime.StopControlInputMonitoringAsync();
                    }
                    catch (Exception monitorError)
                    {
                        Trace.TraceWarning("控制卡断开后停止现场按钮监控失败：" + monitorError.Message);
                    }
                    DrainMachineStateLog(_machineRuntime);
                }

                _machineRuntime = null;
                Volatile.Write(ref _currentAlarmService, null);
                CloseAlarmHistory();
                _machineSafetyStatus = null;
                _manualMotionDebugPage = null;
                _flowStatusPage = null;
                _mainWindow.SetMachineRuntime(null);
                _deviceVariablePage.SetMachineRuntime(null);
                _mainWindow.SetFlowStatusPage(null);
                _mainWindow.SetManualMotionDebugPage(null);
                RefreshAxisMonitorPage(null);
                RefreshIoMonitorPage();
                return;
            }

            string recoveryMessage = string.Empty;
            MachineRuntime createdRuntime = null;
            try
            {
                IMotionCardHostConnection connection = _cardConnection;
                IMotionCard connectedCard = _cardConnection.ConnectedMotionCard;
                if (connectedCard == null)
                {
                    throw new InvalidOperationException("控制卡连接状态有效，但没有可供手动调试使用的卡对象。");
                }

                ILogicalIo connectedLogicalIo = _cardConnection.ConnectedLogicalIo;
                if (connectedLogicalIo == null)
                {
                    throw new InvalidOperationException("控制卡已连接，但没有可供设备运行时使用的逻辑 IO 服务。");
                }

                var motionCards = new MotionCardGroup(new IMotionCard[] { connectedCard });
                _alarmHandoffSettled = false;
                _trackedAlarmSources = false;
                _alarmContinuity.Open();
                SafetyInterlockConfigurationDocument controlInputConfiguration;
                _machineSafetyStatus = CreateSafetyStatus(connectedLogicalIo, out controlInputConfiguration);
                var alarmService = new MachineAlarmService();
                alarmService.StopAlarmRaised += AlarmService_StopAlarmRaised;
                Volatile.Write(ref _currentAlarmService, alarmService);
                if (!string.IsNullOrWhiteSpace(_alarmContinuity.BlockReason))
                {
                    ReportUnconfirmedAlarm(alarmService, _alarmContinuity.BlockReason
                        + (string.IsNullOrWhiteSpace(_retainedAlarmDetails) ? string.Empty : " 旧报警线索：" + _retainedAlarmDetails));
                }
                CloseAlarmHistory();
                _alarmHistoryJournal = new AlarmHistoryJournal(alarmService, _configurationStore, MachineId);
                IStationFlow[] stationFlows;
                IReadOnlyList<IStationPreparation> preparations;
                IReadOnlyList<ControlledClearanceProfile> clearanceProfiles;
                try
                {
                    stationFlows = CreateEquipmentStationFlows(
                        motionCards, connectedLogicalIo, alarmService, out preparations, out clearanceProfiles);
                }
                catch (Exception error)
                {
                    stationFlows = new IStationFlow[0];
                    preparations = new IStationPreparation[0];
                    clearanceProfiles = new ControlledClearanceProfile[0];
                    MessageBox.Show(
                        "设备工位配置无法启用，自动流程已关闭；轴手动和 IO 监控仍可使用。\n"
                        + error.Message,
                        "设备工位配置",
                        MessageBoxButton.OK,
                        MessageBoxImage.Warning);
                }

                _machineRecoveryCoordinator.TryRestoreStationFlows(stationFlows, out recoveryMessage);

                createdRuntime = new MachineRuntime(
                    motionCards,
                    stationFlows,
                    alarmService,
                    _machineSafetyStatus,
                    controlInputIo: connectedLogicalIo,
                    startInputName: controlInputConfiguration.StartInputName,
                    pauseInputName: controlInputConfiguration.PauseInputName,
                    resetInputName: controlInputConfiguration.ResetInputName,
                    controlOwner: HostEquipmentSelection.ResolveExecutionOwner(_configurationStore, MachineId));
                createdRuntime.ConfigurePanelMode(controlInputConfiguration.ModeSource, controlInputConfiguration.StartSource);
                // 运行时和身份页面共用同一会话，等待后下发动作时仍需重新校验。
                createdRuntime.OperatorIdentity = _mainWindow.IdentityService;
                createdRuntime.RequestInitializationRecovery(
                    _machineRecoveryCoordinator.HasCompletedInitializationCheckpoint);
                // 恢复数据不可信时保留原文件，并阻止自动准备和生产；手动排查仍可用。
                createdRuntime.SetRecoveryBlockReason(_machineRecoveryCoordinator.RecoveryBlockReason);
                createdRuntime.SetAlarmContinuityBlockReason(_alarmContinuity.BlockReason);
                createdRuntime.SetBeforeAutomaticRun(() => _machineRecoveryCoordinator.InvalidateBeforeAutomaticRun(createdRuntime));
                createdRuntime.SetPreparationRecordCallbacks(() => _machineRecoveryCoordinator.MarkBeforePreparation(createdRuntime),
                    _machineRecoveryCoordinator.SaveAfterSafePreparation);
                createdRuntime.SetClearanceRecordCallbacks(_machineRecoveryCoordinator.MarkBeforeClearance,
                    _machineRecoveryCoordinator.SaveClearanceActionsObserved, _machineRecoveryCoordinator.RecordClearanceInspection);
                createdRuntime.ConfigureControlledClearanceProfiles(clearanceProfiles);
                createdRuntime.ConfigurePreparations(preparations);
                AttachMachineStateLog(createdRuntime);
                await createdRuntime.ConnectAsync(CancellationToken.None);
                if (!IsCurrentConnectionNotification(connection, true, connectedCard, connectedLogicalIo))
                    throw new InvalidOperationException("运行时装配期间控制器连接已变化，本次运行时未发布。");

                _machineRuntime = createdRuntime;
                if (!string.IsNullOrWhiteSpace(_alarmContinuity.BlockReason))
                    createdRuntime.MarkAlarmContinuityUnconfirmed(_alarmContinuity.BlockReason);
                _machineRuntime.StatusChanged += MachineRuntime_RecoveryStatusChanged;
                _deviceVariablePage.SetMachineRuntime(createdRuntime);
                _flowStatusPage = new FlowStatusView(createdRuntime, () => _taskMonitorLauncher != null && _taskMonitorLauncher.HasTaskSession);
                _mainWindow.SetFlowStatusPage(_flowStatusPage);
                RefreshManualDebugPages(createdRuntime, motionCards, connectedLogicalIo);
                await _taskMonitorLauncher.SetMachineContextAsync(
                    createdRuntime, motionCards, connectedLogicalIo, _deviceVariableStore, preparations);
                if (!IsCurrentConnectionNotification(connection, true, connectedCard, connectedLogicalIo))
                    throw new InvalidOperationException("任务上下文装配期间控制器连接已变化，本次运行时未确认。");
                // 任务上下文先就位，再让可见的设备准备页读取对应入口，避免误用上一会话。
                _mainWindow.SetMachineRuntime(createdRuntime);
                RememberSynchronizedRuntimeConnection(connection, connectedCard, connectedLogicalIo, createdRuntime);
            }
            catch (Exception error)
            {
                ClearSynchronizedRuntimeConnection();
                _alarmContinuity?.MarkUnconfirmed("运行时初始化未完成：" + error.Message);
                if (createdRuntime != null)
                {
                    try
                    {
                        await createdRuntime.StopControlInputMonitoringAsync();
                    }
                    catch (Exception monitorError)
                    {
                        Trace.TraceWarning("运行时初始化失败后停止现场按钮监控失败：" + monitorError.Message);
                    }
                }

                _machineRuntime = null;
                Volatile.Write(ref _currentAlarmService, null);
                CloseAlarmHistory();
                _machineSafetyStatus = null;
                _manualMotionDebugPage = null;
                _flowStatusPage = null;
                _mainWindow.SetMachineRuntime(null);
                _deviceVariablePage.SetMachineRuntime(null);
                _mainWindow.SetFlowStatusPage(null);
                _mainWindow.SetManualMotionDebugPage(null);
                RefreshAxisMonitorPage(null);
                RefreshIoMonitorPage();
                MessageBox.Show(
                    "控制卡已连接，但创建运行时或调试页面失败：" + error.Message,
                    "设备运行时",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            if (!string.IsNullOrWhiteSpace(recoveryMessage))
            {
                MessageBox.Show(
                    recoveryMessage,
                    "设备流程恢复",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        /// <summary>暂停后保存工位步骤与变量；自动运行开始时先写入不可续跑标记。</summary>
        private void MachineRuntime_RecoveryStatusChanged(object sender, EventArgs e)
        {
            MachineRuntime runtime = sender as MachineRuntime;
            if (runtime == null || _machineRecoveryCoordinator == null)
            {
                return;
            }

            if (runtime.State == MachineRunState.Paused)
            {
                try
                {
                    _machineRecoveryCoordinator.SavePausedCheckpoint(runtime);
                }
                catch (Exception error)
                {
                    ShowRecoverySaveWarning(error);
                }
            }
        }

        /// <summary>更新任务文件前要求控制卡会话断开，不替人员自动断卡。</summary>
        private string GetTaskApplyBlockedReason()
        {
            if (HasPendingMotionCardCleanup())
                return ProjectText("控制卡原连接的清理尚未确认，请核查并重试断开。", "The previous controller session is not confirmed closed. Inspect it and retry disconnection.");
            if (_cardConnection != null && (_cardConnection.IsConnected || _cardConnection.ConnectedMotionCard != null))
                return _mainWindow.TryFindResource("任务配置先断开会话") as string ?? "当前控制卡会话仍连接。本阶段请先在轴映射页断开会话，再应用任务文件；草稿可以随时保存。";
            return null;
        }

        /// <summary>返回与顶部状态栏一致的正式 Runtime 状态；没有运行时则返回空值。</summary>
        private string GetTaskRuntimeStateText()
        {
            if (_machineRuntime == null || _mainWindow == null)
            {
                return null;
            }

            return _mainWindow.GetTaskConfigurationRuntimeStateText();
        }

        /// <summary>返回正式 Runtime 当前的启动拦截原因，供任务配置页显示处理方向。</summary>
        private string GetTaskRuntimeReadinessReason()
        {
            return _machineRuntime == null || _mainWindow == null
                ? null
                : _mainWindow.GetTaskConfigurationReadinessReason();
        }

        /// <summary>复制正式 Host 当前 Runtime 的工位名称供任务配置页只读对照。</summary>
        private IEnumerable<string> GetTaskRuntimeStationNames()
        {
            return _machineRuntime == null || _machineRuntime.ControlOwner != MachineControlOwner.StationFlows
                ? Enumerable.Empty<string>()
                : _machineRuntime.StationFlows.Select(flow => flow.StationName).ToArray();
        }

        /// <summary>识别设备当前采用的任务列表控制入口。</summary>
        private bool IsTaskEngineOwner()
        {
            return _machineRuntime != null && _machineRuntime.ControlOwner == MachineControlOwner.TaskEngine;
        }

        /// <summary>保留编辑页对象并导航，返回任务配置时仍有原任务与草稿。</summary>
        private void TaskEditorReferenceRequested(object sender, MotionControl.TaskEngine.Wpf.Views.TaskReferenceEventArgs e)
        { _mainWindow.OpenTaskReference(e.Page, e.Name, e.Direction); }

        /// <summary>把恢复文件保存错误显示到 WPF 界面线程，不隐藏数据写入失败。</summary>
        private void ShowRecoverySaveWarning(Exception error)
        {
            Action showWarning = () => MessageBox.Show(
                "设备已暂停，但恢复状态未能保存；关闭软件前会再次尝试。\n" + error.Message,
                "恢复状态保存失败",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);

            if (Dispatcher.CheckAccess())
            {
                showWarning();
            }
            else
            {
                Dispatcher.BeginInvoke(showWarning);
            }
        }

        /// <summary>按设备配置选择设备定义，并创建本设备的工位流程。</summary>
        private IStationFlow[] CreateEquipmentStationFlows(
            MotionCardGroup motionCards,
            ILogicalIo logicalIo,
            IMachineAlarmService alarmService,
            out IReadOnlyList<IStationPreparation> preparations,
            out IReadOnlyList<ControlledClearanceProfile> clearanceProfiles)
        {
            IEquipmentDefinition equipment = HostEquipmentSelection.ResolveEquipmentDefinition(_configurationStore, MachineId);
            var declaration = equipment as IAlarmSourceSettlementDeclaration;
            var context = new HostEquipmentContext(
                _configurationStore,
                MachineId,
                _alarmCatalogStore.Load(MachineId),
                _cardConnection.AxisHardwareDefinitions,
                _cardConnection.DigitalInputs,
                _cardConnection.DigitalOutputs,
                motionCards,
                logicalIo,
                alarmService);
            IStationFlow[] flows = equipment.CreateStationFlows(context).ToArray();
            var provider = equipment as IEquipmentPreparationProvider;
            preparations = provider == null ? new IStationPreparation[0] : provider.CreatePreparations(context, flows);
            clearanceProfiles = CreateClearanceProfiles(equipment);
            _trackedAlarmSources = declaration != null && declaration.AllAlarmSourcesOwnedByTrackedFlows;
            return flows;
        }

        /// <summary>只接受当前设备实例提供的固定清料配置；复制集合避免设备稍后替换。</summary>
        private static IReadOnlyList<ControlledClearanceProfile> CreateClearanceProfiles(IEquipmentDefinition equipment)
        {
            if (equipment == null) throw new ArgumentNullException(nameof(equipment));
            var provider = equipment as IEquipmentClearanceProvider;
            if (provider == null) return new ControlledClearanceProfile[0];
            var provided = provider.CreateClearanceProfiles();
            if (provided == null) throw new InvalidOperationException("设备清料配置提供器返回空集合对象。");
            var snapshot = provided.ToArray();
            if (snapshot.Any(item => item == null)
                || snapshot.Select(item => item.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != snapshot.Length)
                throw new InvalidOperationException("设备清料配置包含空项或重复编号。");
            return Array.AsReadOnly(snapshot);
        }

        /// <summary>为首次运行的设备目录按设备定义预置报警，框架不内置任何设备的报警代码。</summary>
        private static MachineAlarmCatalogDocument CreateDefaultAlarmCatalog(
            IReadOnlyList<MachineAlarmDefinition> definitions)
        {
            var document = new MachineAlarmCatalogDocument();
            foreach (MachineAlarmDefinition definition in definitions ?? new MachineAlarmDefinition[0])
            {
                document.Alarms.Add(new MachineAlarmCatalogEntry
                {
                    Code = definition.Code,
                    Message = definition.Message,
                    Kind = definition.Kind,
                    CheckGuidance = definition.CheckGuidance,
                    RecoveryGuidance = definition.RecoveryGuidance
                });
            }

            return document;
        }

        /// <summary>使用当前运行时和映射重建轴手动及 IO 监控页，不创建或连接新的 Runtime。</summary>
        private void RefreshManualDebugPages(
            MachineRuntime machineRuntime,
            MotionCardGroup motionCards,
            ILogicalIo connectedLogicalIo)
        {
            ManualMotionDebugView manualPage = new ManualMotionDebugView(
                machineRuntime,
                motionCards,
                _cardConnection.AxisHardwareDefinitions,
                connectedLogicalIo,
                _cardConnection.DigitalInputs,
                _cardConnection.DigitalOutputs,
                _configurationStore,
                MachineId);
            manualPage.AxisMappingRequested += (sender, args) => _mainWindow.ShowConfigurationPage("轴映射配置");

            _manualMotionDebugPage = manualPage;
            _mainWindow.SetManualMotionDebugPage(manualPage);
            RefreshAxisMonitorPage(motionCards);
            RefreshIoMonitorPage();
        }

        /// <summary>按当前轴映射和连接状态创建只读监控页，不执行任何运动或伺服操作。</summary>
        private void RefreshAxisMonitorPage(MotionCardGroup motionCards)
        {
            if (_mainWindow == null || _cardConnection == null)
            {
                return;
            }

            bool isCardConnected = _cardConnection.IsConnected
                && motionCards != null
                && motionCards.IsConnected;
            _axisMonitorPage = new AxisMonitorView(
                isCardConnected,
                isCardConnected ? motionCards : null,
                _cardConnection.AxisHardwareDefinitions,
                () => _machineRuntime?.ConnectionSessionId);
            _mainWindow.SetAxisMonitorPage(_axisMonitorPage);
        }

        /// <summary>按当前连接对象和 IO 映射刷新监控页，不连接控制卡或发送 IO 命令。</summary>
        private void RefreshIoMonitorPage()
        {
            if (_mainWindow == null || _cardConnection == null)
            {
                return;
            }

            IMotionCard connectedCard = _cardConnection.ConnectedMotionCard;
            bool isCardConnected = _cardConnection.IsConnected && connectedCard != null;
            IoFeedbackAssociationConfiguration feedbackConfiguration = null;
            string feedbackError = null;
            try
            {
                feedbackConfiguration = new IoFeedbackAssociationStore(_configurationStore, MachineId).Load();
            }
            catch (Exception error)
            {
                feedbackError = error.Message;
            }
            _ioMonitorPage = new IoMonitorView(
                isCardConnected,
                _machineRuntime,
                isCardConnected ? _cardConnection as IMotionCardIoCapabilityProvider : null,
                isCardConnected ? connectedCard as IPhysicalDigitalIoMonitor : null,
                _cardConnection.DigitalInputs,
                _cardConnection.DigitalOutputs,
                isCardConnected ? _cardConnection.ConnectedLogicalIo : null,
                feedbackConfiguration,
                feedbackError);
            _mainWindow.SetIoMonitorPage(_ioMonitorPage);
        }

        /// <summary>关联配置保存后只刷新 IO 监控，保留当前控制卡连接。</summary>
        private void IoMappingPage_FeedbackAssociationsChanged(object sender, EventArgs e)
        {
            RefreshIoMonitorPage();
        }

        /// <summary>IO 映射热更新后刷新安全 DI 选项、手动页和 IO 监控页，保留现有控制卡与 Runtime。</summary>
        private void IoMappingPage_IoMappingApplied(object sender, EventArgs e)
        {
            if (_safetyInterlockPage != null)
            {
                _safetyInterlockPage.RefreshDigitalInputNames();
            }

            if (_mainWindow == null || !_cardConnection.IsConnected || _machineRuntime == null)
            {
                return;
            }

            try
            {
                IMotionCard connectedCard = _cardConnection.ConnectedMotionCard;
                ILogicalIo connectedLogicalIo = _cardConnection.ConnectedLogicalIo;
                if (connectedCard == null || connectedLogicalIo == null)
                {
                    throw new InvalidOperationException("当前控制卡连接缺少手动调试所需的轴或逻辑 IO 对象。");
                }

                // IO 映射更新不应用安全页尚未保存的输入草稿。
                var motionCards = new MotionCardGroup(new[] { connectedCard });
                RefreshManualDebugPages(_machineRuntime, motionCards, connectedLogicalIo);
            }
            catch (Exception error)
            {
                MessageBox.Show(
                    "IO 映射已应用，但刷新手动调试页面失败：" + error.Message,
                    "IO 映射",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        /// <summary>轴映射在线应用后更新调试页显示，并保留当前控制卡和运行时对象。</summary>
        private void AxisMappingPage_AxisMappingApplied(object sender, EventArgs e)
        {
            if (_mainWindow == null || !_cardConnection.IsConnected || _machineRuntime == null)
            {
                return;
            }

            try
            {
                IMotionCard connectedCard = _cardConnection.ConnectedMotionCard;
                ILogicalIo connectedLogicalIo = _cardConnection.ConnectedLogicalIo;
                if (connectedCard == null || connectedLogicalIo == null)
                {
                    throw new InvalidOperationException("当前控制卡连接缺少手动调试所需的轴或逻辑 IO 对象。");
                }

                var motionCards = new MotionCardGroup(new[] { connectedCard });
                RefreshManualDebugPages(_machineRuntime, motionCards, connectedLogicalIo);
            }
            catch (Exception error)
            {
                MessageBox.Show(
                    "轴映射已在线应用，但刷新手动调试页面失败：" + error.Message,
                    "轴映射",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        /// <summary>读取独立保存的急停与现场按钮 DI；留空急停时保持软件监控关闭。</summary>
        private LogicalIoEmergencyStopStatus CreateSafetyStatus(
            ILogicalIo logicalIo,
            out SafetyInterlockConfigurationDocument controlInputConfiguration)
        {
            const string safetyInterlockFilePath = "HardwareConfig/SafetyInterlock.json";
            string fullPath = Path.Combine(
                _configurationStore.GetMachineDirectory(MachineId),
                safetyInterlockFilePath.Replace('/', Path.DirectorySeparatorChar));
            var configuration = new SafetyInterlockConfigurationDocument();

            if (File.Exists(fullPath))
            {
                configuration = _configurationStore.LoadJson<SafetyInterlockConfigurationDocument>(
                    MachineId,
                    safetyInterlockFilePath);
                if (configuration == null || configuration.SchemaVersion != 1)
                {
                    throw new InvalidOperationException(
                        "SafetyInterlock.json 格式无效，只支持 schemaVersion 为 1。");
                }
            }

            controlInputConfiguration = configuration;

            string emergencyStopInputName = configuration.EmergencyStopInputName ?? string.Empty;
            if (string.IsNullOrWhiteSpace(emergencyStopInputName))
            {
                return new LogicalIoEmergencyStopStatus(logicalIo, string.Empty);
            }

            if (!_cardConnection.DigitalInputs.Any(point => string.Equals(
                point.Name,
                emergencyStopInputName,
                StringComparison.OrdinalIgnoreCase)))
            {
                System.Diagnostics.Trace.TraceWarning(
                    "安全联锁配置中的急停输入 '" + emergencyStopInputName
                    + "' 没有对应的 DI 映射，运行时会将已配置的安全输入标记为不可读取并闭锁动作。");
            }

            return new LogicalIoEmergencyStopStatus(logicalIo, emergencyStopInputName);
        }

        /// <summary>核对提交时的连接、运行时及卡身份，避免排队后保存到另一次连接。</summary>
        private async Task<string> SaveSafetyInterlockAsync(SafetyInterlockConfigurationDocument configuration, long identityVersion)
        {
            var runtime = _machineRuntime;
            var source = _machineSafetyStatus;
            var card = _cardConnection?.ConnectedMotionCard;
            bool connected = _cardConnection?.IsConnected == true;
            Guid? session = runtime?.ConnectionSessionId;
            bool offline = !connected && card == null && runtime == null && source == null;
            if (!offline && (!connected || card == null || source == null || !session.HasValue))
                throw new InvalidOperationException("控制器连接正在变化，安全输入配置未保存。");

            // 在工程门和设备命令门内重复核对最初提交的连接身份。
            bool Current()
            {
                return _mainWindow.IdentityService != null
                    && _mainWindow.IdentityService.IsCurrent(identityVersion, MotionControl.Framework.Runtime.Identity.IdentityPermission.Configure)
                    && !HasPendingMotionCardCleanup()
                    && ReferenceEquals(runtime, _machineRuntime) && ReferenceEquals(source, _machineSafetyStatus)
                    && ReferenceEquals(card, _cardConnection?.ConnectedMotionCard)
                    && connected == (_cardConnection?.IsConnected == true) && session == runtime?.ConnectionSessionId;
            }
            // 在线改变急停配置前先让控制器丢弃旧绑定；保存失败也不能继续使用过期绑定。
            var virtualCard = card as MotionControl.Adapter.MotionCard.Virtual.VirtualMotionCard;
            if (connected && virtualCard != null)
            {
                if (!Current()) throw new InvalidOperationException("连接会话已变化，安全输入配置未保存。");
                await virtualCard.InvalidateCoordinatedEmergencyInputAsync(CancellationToken.None);
                if (!Current()) throw new InvalidOperationException("连接会话已变化，安全输入配置未保存。");
            }
            return await SaveSafetyInterlockConfigurationAsync(_configurationStore, MachineId, runtime, source,
                configuration, Current, CancellationToken.None);
        }

        /// <summary>在工程门和在线命令门内核对、保存、应用同一快照；断开状态仅保存文件。</summary>
        internal static async Task<string> SaveSafetyInterlockConfigurationAsync(MachineConfigurationStore store, string machineId,
            MachineRuntime runtime, LogicalIoEmergencyStopStatus source, SafetyInterlockConfigurationDocument configuration,
            Func<bool> current, CancellationToken token)
        {
            using (await HostProjectOperationGate.EnterConfigurationAsync(store, machineId, token))
            {
                if (!current()) throw new InvalidOperationException("连接会话已变化，安全输入配置未保存。");
                bool committed = false;
                // 文件替换与内存更新连续执行，不在两者之间运行外部代码。
                void SaveAndApply()
                {
                    token.ThrowIfCancellationRequested();
                    if (!current()) throw new InvalidOperationException("连接会话已变化，安全输入配置未保存。");
                    store.SaveJson(machineId, "HardwareConfig/SafetyInterlock.json", configuration);
                    if (runtime != null)
                    {
                        // 原子替换成功后只设置内存字段；不再检查取消，也不调用外部通知。
                        source.UpdateEmergencyStopInputName(configuration.EmergencyStopInputName);
                        runtime.UpdateControlInputNames(configuration.StartInputName, configuration.PauseInputName, configuration.ResetInputName);
                        runtime.ConfigurePanelMode(configuration.ModeSource, configuration.StartSource);
                    }
                    committed = true;
                }
                try
                {
                    if (runtime == null) SaveAndApply();
                    else await runtime.SaveSafetyInputConfigurationAsync(SaveAndApply, token);
                }
                catch (Exception error) when (committed)
                {
                    return error.Message;
                }
                return null;
            }
        }

        /// <summary>结束当前报警日志会话，后台收尾并保留未写入对象，不让磁盘等待阻断设备停机。</summary>
        private void CloseAlarmHistory()
        {
            var history = _alarmHistoryJournal;
            _alarmHistoryJournal = null;
            if (history != null) _unfinishedAlarmHistories.Add(history);
            if (_exitingApplication) return;
            foreach (var item in _unfinishedAlarmHistories.ToArray())
            {
                if (_closingAlarmHistories.Add(item)) FinishAlarmHistoryAsync(item, !ReferenceEquals(item, history));
            }
        }

        /// <summary>断卡和重连时在后台等待历史写入，不占用界面线程或延迟停机。</summary>
        private async void FinishAlarmHistoryAsync(AlarmHistoryJournal history, bool retry)
        {
            try
            {
                var result = await Task.Run(() => retry
                    ? history.RetryPending(TimeSpan.FromSeconds(3))
                    : history.Close(TimeSpan.FromSeconds(3)));
                if (_exitingApplication) return;
                if (result.IsComplete) _unfinishedAlarmHistories.Remove(history);
                else ShowAlarmHistoryWarning(result.Error, result.PendingCount, result.WriterStopped, false);
            }
            catch (Exception error)
            {
                Trace.TraceError("报警历史收尾异常：" + error);
                if (!_exitingApplication) ShowAlarmHistoryWarning(error.Message, history.GetPendingSnapshot().Count, false, false);
            }
            finally { _closingAlarmHistories.Remove(history); }
        }

        /// <summary>关闭程序时控制卡已断开，最后等待并报告所有未完成历史。</summary>
        private void FinishAlarmHistoryAtExit()
        {
            foreach (var history in _unfinishedAlarmHistories.ToArray())
            {
                try
                {
                    var result = history.Close(TimeSpan.FromSeconds(3));
                    if (!result.IsComplete && result.WriterStopped) result = history.RetryPending(TimeSpan.FromSeconds(3));
                    if (result.IsComplete) _unfinishedAlarmHistories.Remove(history);
                    else ShowAlarmHistoryWarning(result.Error, result.PendingCount, result.WriterStopped, true);
                }
                catch (Exception error)
                {
                    Trace.TraceError("退出时报警历史收尾异常：" + error);
                    ShowAlarmHistoryWarning(error.Message, history.GetPendingSnapshot().Count, false, true);
                }
            }
        }

        /// <summary>明确说明历史未确认保存及退出后内存记录可能丢失，不干预设备停机。</summary>
        private static void ShowAlarmHistoryWarning(string error, int pending, bool stopped, bool exiting)
        {
            string status = stopped ? "未写入 " + pending + " 条。" : "后台写入尚未确认结束，当前待写 " + pending + " 条。";
            string action = exiting ? "程序退出后内存中的未写记录可能丢失。请检查磁盘并联系维护人员。"
                : "记录暂保留在本程序内存中；检查磁盘后重新连接可重试，程序退出后仍可能丢失。";
            MessageBox.Show("报警历史可能不完整。" + status + "\n" + (error ?? "未提供具体错误。") + "\n" + action,
                "报警历史保存异常", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        /// <summary>应用退出时释放本进程持有的单实例互斥锁。</summary>
        private void ReleaseSingleInstanceMutex()
        {
            if (_singleInstanceMutex == null)
            {
                return;
            }

            if (_ownsSingleInstanceMutex)
            {
                _singleInstanceMutex.ReleaseMutex();
            }

            _singleInstanceMutex.Dispose();
            _singleInstanceMutex = null;
            _ownsSingleInstanceMutex = false;
        }

    }
}
