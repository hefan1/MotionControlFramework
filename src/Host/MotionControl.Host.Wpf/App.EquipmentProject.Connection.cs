using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Wpf.Configuration;

namespace MotionControl.Host.Wpf
{
    /// <summary>设备工程页的正式控制器连接入口，与映射页面共用连接对象和整机收尾。</summary>
    public partial class App
    {
        /// <summary>工程页的连接或断开正在等待，阻止重复提交、应用工程和切换设备。</summary>
        private bool _equipmentProjectConnectionBusy;

        /// <summary>读取保存的控制器配置后连接；软件控制器先核对本程序及当前工程身份。</summary>
        private async Task ConnectEquipmentProjectControllerAsync()
        {
            RequireEquipmentProjectConnectionOperation(false);
            long identityVersion = OperatorPermissionCheck.Capture(_mainWindow.IdentityService, IdentityPermission.Configure, "project");
            if (_cardConnection.IsConnected)
            {
                if (_machineRuntime == null || !_machineRuntime.ConnectionSessionId.HasValue
                    || _machineRuntime.State == MachineRunState.Disconnected)
                    throw new InvalidOperationException("控制卡仍连接，但设备运行时未就绪。请先安全断开原连接，修复配置后重新连接。");
                ReadEquipmentProjectControllerSettings();
                return;
            }
            IMotionCardHostConnection connection = _cardConnection;
            ReadEquipmentProjectControllerSettings();
            _equipmentProjectConnectionBusy = true;
            _mainWindow.SetEquipmentProjectNavigationBusy(true);
            try
            {
                var software = connection as VirtualAxisMappingCardConnection;
                if (software != null && (_taskOnlyProject || _usingDefaultSoftwareProject))
                    await VerifyProjectSoftwareControllerAsync(software);
                // 连接器内部取得工程门并重新读取轴和 IO；此处不重复持有同一门，避免嵌套等待。
                MotionCardSettingsDocument settings = ReadEquipmentProjectControllerSettings();
                OperatorPermissionCheck.Ensure(_mainWindow.IdentityService, identityVersion, IdentityPermission.Configure, "project");
                var checkedConnection = connection as IOperatorCheckedControllerConnection;
                if (checkedConnection == null)
                    throw new InvalidOperationException("当前控制器连接器不支持排队后的身份复核，未连接控制器。");
                await checkedConnection.ConnectAsync(settings,
                    () => OperatorPermissionCheck.Ensure(_mainWindow.IdentityService, identityVersion, IdentityPermission.Configure, "project"),
                    CancellationToken.None);
                if (connection.IsConnected) _startupControllerConnectionError = null;
            }
            finally
            {
                try
                {
                    if (ReferenceEquals(connection, _cardConnection)) await SynchronizeCardConnectionAsync();
                }
                finally
                {
                    _equipmentProjectConnectionBusy = false;
                    _mainWindow.SetEquipmentProjectNavigationBusy(false);
                }
            }
            if (!connection.IsConnected || _machineRuntime == null)
                throw new InvalidOperationException("控制器连接或设备运行时未确认就绪，请核查连接提示和设备配置。");
        }

        /// <summary>自动启动和设备工程重试均先核对同一工程的软件控制器进程、端口及会话。</summary>
        private async Task VerifyProjectSoftwareControllerAsync(VirtualAxisMappingCardConnection software)
        {
            _savedControllerReady = false;
            await Task.Run(() => DefaultSimulationController.EnsureRunning(
                software.Port, software.VerifiedControllerPath, software.VerifiedProjectSession));
            if (!ReferenceEquals(software, _cardConnection) || _exitingApplication || _shutdownDisconnectInProgress)
                throw new InvalidOperationException("软件控制器身份核对期间设备上下文已变化，未继续连接。");
            _savedControllerReady = true;
        }

        /// <summary>先走任务与整机受控收尾，再释放控制卡；断开失败时保留现有运行时及恢复证据。</summary>
        private async Task DisconnectEquipmentProjectControllerAsync()
        {
            RequireEquipmentProjectConnectionOperation(true);
            IMotionCardHostConnection connection = _cardConnection;
            _equipmentProjectConnectionBusy = true;
            _mainWindow.SetEquipmentProjectNavigationBusy(true);
            IDisposable lease = null;
            try
            {
                lease = await HostProjectOperationGate.EnterImportAsync(CancellationToken.None);
                if (!ReferenceEquals(connection, _cardConnection) || _exitingApplication || _shutdownDisconnectInProgress)
                    throw new InvalidOperationException("等待断开期间设备上下文已变化，未操作新的控制器。");
                if (connection.IsConnected && _machineRuntime == null)
                {
                    var tasks = _taskMonitorLauncher;
                    // 运行时初始化失败并不代表设备已停稳；仅对无任务会话的原连接核查并释放。
                    void CheckUninitializedContext()
                    {
                        if (!ReferenceEquals(connection, _cardConnection) || _machineRuntime != null
                            || !ReferenceEquals(tasks, _taskMonitorLauncher) || tasks == null
                            || tasks.HasTaskSession || tasks.HasUnsettledTaskSession || tasks.IsCommandInProgress
                            || _exitingApplication || _shutdownDisconnectInProgress)
                            throw new InvalidOperationException("运行时未就绪的连接上下文或任务收尾状态无法确认，不能安全断开。");
                    }
                    await DisconnectUninitializedControllerAsync(connection, CheckUninitializedContext);
                    _alarmContinuity?.MarkUnconfirmed("设备运行时初始化失败后的控制器已停止并断开；原报警及恢复状态仍须核查。");
                }
                else
                {
                    await DisconnectMachineBeforeCardAsync(CancellationToken.None);
                    await connection.DisconnectAsync(CancellationToken.None);
                }
                if (connection.IsConnected || connection.ConnectedMotionCard != null || HasPendingMotionCardCleanup())
                    throw new InvalidOperationException("控制卡原连接仍未确认释放，请保留当前会话并重试断开。");
                if (_taskOnlyProject) _savedControllerReady = false;
            }
            finally
            {
                try
                {
                    // 拒绝断开时不能重建仍在使用的 Runtime，否则会丢失任务、资源与报警归属。
                    if (ReferenceEquals(connection, _cardConnection) && !connection.IsConnected)
                        await SynchronizeCardConnectionAsync();
                }
                finally
                {
                    lease?.Dispose();
                    _equipmentProjectConnectionBusy = false;
                    _mainWindow.SetEquipmentProjectNavigationBusy(false);
                }
            }
        }

        /// <summary>未建立运行时的原连接只允许受控停止；确认每轴停稳及输出保持后释放，任何失败保留连接。</summary>
        private static async Task DisconnectUninitializedControllerAsync(IMotionCardHostConnection connection, Action checkContext)
        {
            if (connection == null) throw new ArgumentNullException(nameof(connection));
            if (checkContext == null) throw new ArgumentNullException(nameof(checkContext));
            IMotionCard card = connection.ConnectedMotionCard;
            void RequireOriginalCard()
            {
                checkContext();
                if (card == null || !connection.IsConnected || !card.IsConnected
                    || !ReferenceEquals(card, connection.ConnectedMotionCard))
                    throw new InvalidOperationException("原控制卡连接上下文已变化或反馈不可用，不能安全断开。");
            }
            RequireOriginalCard();
            IAxis[] axes = card.Axes?.ToArray();
            if (axes == null || axes.Any(axis => axis == null))
                throw new InvalidOperationException("原控制卡轴集合无法确认，不能核查停稳和断开。");
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
            {
                // 所有已映射轴都尝试停止；单轴失败不能使后续轴跳过停止请求。
                await Task.WhenAll(axes.Select(async axis =>
                    await axis.StopAsync(AxisStopMode.Controlled, timeout.Token).ConfigureAwait(false)));
                RequireOriginalCard();
                foreach (IAxis axis in axes)
                {
                    AxisStatus status = await axis.ReadStatusAsync(timeout.Token);
                    RequireOriginalCard();
                    if (status == null || !status.HasStoppedMotionFeedback())
                        throw new InvalidOperationException("轴 '" + axis.Name + "' 未确认停稳，保留原控制器连接。");
                }
                var outputBehavior = card as IOutputStatePreservingDisconnect;
                if (outputBehavior == null || !outputBehavior.PreservesDigitalOutputsOnDisconnect)
                    throw new InvalidOperationException("运行时未就绪且控制卡未声明断开后保持输出，不能确认夹持等输出状态；保留原连接。");
                RequireOriginalCard();
                await connection.DisconnectAsync(timeout.Token);
                if (connection.IsConnected || connection.ConnectedMotionCard != null)
                    throw new InvalidOperationException("原控制器连接仍未确认释放，请保留现场记录并重试。");
            }
        }

        /// <summary>显示连接对象和运行时的实际状态，不把已选后端或保存配置当作连接成功。</summary>
        private string ReadEquipmentProjectConnectionState()
        {
            if (_equipmentProjectConnectionBusy) return ProjectText("连接操作进行中", "Controller operation in progress");
            if (_cardConnection == null || _cardConnection is UnconfiguredMotionCardHostConnection)
                return ProjectText(UnconfiguredMotionCardHostConnection.ConfigurationRequired,
                    "Controller is not configured. Select and apply a controller in Equipment Project.");
            if (HasPendingMotionCardCleanup()) return ProjectText("原连接清理待确认", "Previous connection cleanup is unconfirmed");
            if (!_cardConnection.IsConnected)
            {
                if (_cardConnection.ConnectedMotionCard == null && !string.IsNullOrWhiteSpace(_startupControllerConnectionError))
                    return ProjectText("未连接 · ", "Disconnected · ") + _startupControllerConnectionError;
                return _cardConnection.ConnectedMotionCard == null
                    ? ProjectText("未连接", "Disconnected") : ProjectText("连接中断，原会话待确认", "Connection lost; original session requires inspection");
            }
            if (_machineRuntime == null) return ProjectText("控制卡已连接，设备运行时未就绪", "Controller connected; equipment runtime is unavailable");
            return _cardConnection is VirtualAxisMappingCardConnection
                ? ProjectText("软件控制器已连接", "Software controller connected")
                : ProjectText("控制器已连接", "Controller connected");
        }

        /// <summary>在操作入口复核当前会话和设备命令；断开允许清理失败的原连接，连接不能继承它。</summary>
        private void RequireEquipmentProjectConnectionOperation(bool disconnecting)
        {
            if (_equipmentProjectConnectionBusy || _exitingApplication || _shutdownDisconnectInProgress
                || !string.IsNullOrEmpty(_pendingEquipmentProjectRoot))
                throw new InvalidOperationException("设备工程或控制器操作尚未完成，请等待收尾。");
            if (_mainWindow == null || _cardConnection == null)
                throw new InvalidOperationException("设备连接上下文尚未创建，不能操作控制器。");
            if (_mainWindow.HasMachineCommandInProgress || _taskMonitorLauncher?.IsCommandInProgress == true)
                throw new InvalidOperationException("设备命令仍在执行，请等待收尾后再操作控制器。");
            if (!disconnecting)
            {
                if (_equipmentProjectRestartRequired || GetEquipmentProjectService().HasPendingApply)
                    throw new InvalidOperationException("设备工程已改变或仍待恢复，请正常关闭并重新打开软件。");
                if (HasPendingMotionCardCleanup())
                    throw new InvalidOperationException("控制器原连接清理尚未确认，请先断开原连接。");
                if (!_cardConnection.IsConnected && (_taskMonitorLauncher?.HasTaskSession == true
                    || _machineRuntime != null && _machineRuntime.State != MachineRunState.Disconnected))
                    throw new InvalidOperationException("旧任务或设备连接状态尚未交接，不能建立新的控制器会话。");
            }
        }

        /// <summary>确认保存的后端、软件端口和卡型仍属于本次 Host 连接器，再返回当前文件中的卡设置。</summary>
        private MotionCardSettingsDocument ReadEquipmentProjectControllerSettings()
        {
            var backend = HostMotionCardBackendSelection.ReadSaved(_configurationStore, MachineId);
            if (backend == null)
                throw new InvalidOperationException(UnconfiguredMotionCardHostConnection.ConfigurationRequired);
            string actualBackend = _cardConnection is VirtualAxisMappingCardConnection ? "Virtual"
                : _cardConnection is ZMotionAxisMappingCardConnection ? "ZMotion"
                : _cardConnection is LeadshineAxisMappingCardConnection ? "Leadshine"
                : _cardConnection is GenAxisMappingCardConnection ? "GoogolGen" : null;
            if (actualBackend == null || !string.Equals(actualBackend, backend.Backend, StringComparison.OrdinalIgnoreCase)
                || _cardConnection is VirtualAxisMappingCardConnection software && software.Port != backend.Port)
                throw new InvalidOperationException("保存的控制器后端或端口与当前 Host 不一致，请关闭并重新打开工程。");
            var settings = _configurationStore.LoadJson<MotionCardSettingsDocument>(MachineId, "HardwareConfig/MotionCards.json");
            if (settings == null || settings.SchemaVersion != 1 || settings.MotionCards == null
                || settings.MotionCards.Count != 1 || settings.MotionCards[0] == null)
                throw new InvalidOperationException("当前工程需要一张有效的控制卡配置，请先完成控制器设置。");
            var selected = new MachineProjectCardSelection(actualBackend, settings.MotionCardVendor,
                settings.MotionCardType, settings.MotionCards[0].AdapterType, settings.AxisCount);
            string reason = HostEquipmentProjectCardValidation.Validate(selected, _configurationStore, MachineId);
            if (!string.IsNullOrWhiteSpace(reason)) throw new InvalidOperationException(reason);
            return settings;
        }

        /// <summary>独立通用工程的软件连接只接受本程序及当前工程会话，初开不启动任何控制器进程。</summary>
        private void BindConfiguredProjectSoftwareController(VirtualAxisMappingCardConnection connection)
        {
            string root = Path.GetDirectoryName(_configurationStore.GetMachineDirectory(MachineId));
            _savedControllerSession = SimulationConfigurationRoot.ReadProjectSession(root);
            connection.VerifiedControllerPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MotionControl.VirtualController.exe");
            connection.VerifiedProjectSession = _savedControllerSession;
            connection.BeforeConnect = BeforeSavedSimulationConnect;
        }
    }
}
