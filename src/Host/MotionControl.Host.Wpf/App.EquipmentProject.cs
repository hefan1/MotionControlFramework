using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.Host.Wpf.Configuration;
using MotionControl.EquipmentProjects;
using Newtonsoft.Json.Linq;

namespace MotionControl.Host.Wpf
{
    /// <summary>设备工程服务、启动恢复和正式 Host 的组合入口。</summary>
    public partial class App
    {
        /// <summary>单机工程包服务；与设备配置根目录和设备编号绑定。</summary>
        private MachineProjectPackageService _equipmentProjectService;
        /// <summary>本进程的配置已替换，必须正常退出后重新创建运行时。</summary>
        private bool _equipmentProjectRestartRequired;

        /// <summary>复用 Host 支持的设备定义和控制卡后端，不接受未安装的代码或适配器。</summary>
        private MachineProjectPackageService GetEquipmentProjectService()
        {
            if (_equipmentProjectService == null)
                _equipmentProjectService = new MachineProjectPackageService(_configurationStore, MachineId,
                    HostMotionCardBackendSelection.SupportedBackends,
                    null,
                    selection => HostEquipmentProjectCardValidation.Validate(selection, _configurationStore, MachineId),
                    HostTaskCapabilities.ForCurrentProject(_configurationStore, MachineId),
                    ValidateEquipmentProjectBackend, _deviceActions, HostTaskCapabilities.ForBackend,
                    () => _alarmContinuity?.IsOwnedPendingCurrent() == true);
            return _equipmentProjectService;
        }

        /// <summary>任何配置或控制器加载前检查中断应用；恢复失败或人员取消时禁止继续启动。</summary>
        private bool RecoverEquipmentProjectAtStartup()
        {
            try
            {
                MachineProjectPackageService service = GetEquipmentProjectService();
                if (!service.HasPendingApply) return true;
                service.RecoverPendingApply(() => _cardConnection == null && _machineRuntime == null);
                if (service.HasPendingApply) throw new InvalidOperationException("中断记录仍然存在，不能使用设备配置。");
                MessageBox.Show("上次设备工程应用未完成，已从导入前的备份恢复配置。请核查设备工程后再连接控制器。",
                    "设备工程已恢复", MessageBoxButton.OK, MessageBoxImage.Information);
                return true;
            }
            catch (Exception error)
            {
                MessageBox.Show("设备工程恢复失败，软件不会连接控制器。请保留备份和恢复记录并检查存储。\n" + error.Message,
                    "设备工程恢复失败", MessageBoxButton.OK, MessageBoxImage.Error);
                return false;
            }
        }

        /// <summary>按需创建工程页面并与主窗口当前语言同步。</summary>
        internal EquipmentProjectView CreateEquipmentProjectPage()
        {
            var page = new EquipmentProjectView(GetEquipmentProjectService(), GetEquipmentProjectApplyBlockedReason,
                AcquireEquipmentProjectApplyGateAsync, RequireEquipmentProjectRestart,
                new ConfigurationChangeJournal(_configurationStore, MachineId));
            page.OperatorIdentity = _mainWindow.IdentityService;
            page.SetLanguage(_mainWindow.CurrentLanguage);
            page.SetCurrentContextProvider(ReadEquipmentProjectContext);
            page.SetControllerDialogFactory(CreateControllerConfigurationDialog);
            page.SetProjectOpenHandler(RequestOpenEquipmentProject, ValidateEquipmentProjectDestination);
            page.SetImportedProjectServiceFactory(CreateImportedEquipmentProjectService);
            page.SetProjectSaveHandler(SaveEquipmentProjectSnapshotAsync);
            page.SetControllerOperations(ConnectEquipmentProjectControllerAsync, DisconnectEquipmentProjectControllerAsync,
                ReadEquipmentProjectConnectionState, ReadEquipmentProjectResources, () => _mainWindow.ShowConfigurationPage("轴映射配置"));
            _mainWindow.LanguageChanged += (sender, args) => page.SetLanguage(_mainWindow.CurrentLanguage);
            return page;
        }

        /// <summary>按导入目标和已安装的设备与控制卡能力检查新工程，不复用当前工程的配置目录。</summary>
        private MachineProjectPackageService CreateImportedEquipmentProjectService(MachineConfigurationStore store)
        {
            return new MachineProjectPackageService(store, MachineProjectCreationService.DefaultMachineId,
                HostMotionCardBackendSelection.SupportedBackends,
                null,
                selection => HostEquipmentProjectCardValidation.Validate(selection, store, MachineProjectCreationService.DefaultMachineId),
                HostTaskCapabilities.ForCurrentProject(store, MachineProjectCreationService.DefaultMachineId),
                HostEquipmentProjectCardValidation.ValidateBackendConfiguration, _deviceActions, HostTaskCapabilities.ForBackend);
        }

        /// <summary>将已提交配置保存为工程根目录下的快照；保留任务草稿和现场记录，不替页面提交编辑。</summary>
        private async Task<string> SaveEquipmentProjectSnapshotAsync()
        {
            long identityVersion = MotionControl.Framework.Runtime.Identity.OperatorPermissionCheck.Capture(_mainWindow.IdentityService,
                MotionControl.Framework.Runtime.Identity.IdentityPermission.Configure, "project");
            using (await AcquireEquipmentProjectApplyGateAsync())
            {
                if (_equipmentProjectRestartRequired) throw new InvalidOperationException(ProjectText("工程已变更，请重新打开后保存。", "Reopen the changed project before saving."));
                string root = Directory.GetParent(_configurationStore.GetMachineDirectory(MachineId)).FullName;
                string path = Path.Combine(root, MachineId + ".mcpkg.json");
                MachineProjectPackageService service = GetEquipmentProjectService();
                await Task.Run(() => { MotionControl.Framework.Runtime.Identity.OperatorPermissionCheck.Ensure(_mainWindow.IdentityService,
                    identityVersion, MotionControl.Framework.Runtime.Identity.IdentityPermission.Configure, "project"); service.Export(path); });
                return path;
            }
        }

        /// <summary>同样限制导入包及就地候选，免得默认软件项目应用后无法正常启动。</summary>
        private void ValidateEquipmentProjectBackend(string backend, MachineConfigurationStore store, string machineId)
        {
            if (_usingDefaultSoftwareProject)
            {
                if (!string.Equals(backend, "Virtual", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("当前本机软件控制器项目只接受软件控制器配置，请在单独设备工程中配置实物控制器。");
                var selectedBackend = store.LoadJson<JObject>(machineId, HostMotionCardBackendSelection.ConfigurationPath);
                if (selectedBackend?["port"]?.Type != JTokenType.Integer || (int)selectedBackend["port"] < 1 || (int)selectedBackend["port"] > 65535)
                    throw new InvalidDataException("当前本机软件控制器项目必须明确配置本机端口（1 至 65535）。");
            }
            HostEquipmentProjectCardValidation.ValidateBackendConfiguration(backend, store, machineId);
        }

        /// <summary>按当前已保存的映射与 Host 已安装适配器构造配置对话框，读取过程不连接控制器。</summary>
        private EquipmentControllerConfigurationDialog CreateControllerConfigurationDialog()
        {
            var card = _configurationStore.LoadJson<MotionCardSettingsDocument>(MachineId, "HardwareConfig/MotionCards.json");
            var axes = _configurationStore.LoadJson<AxisMappingConfigurationDocument>(MachineId, "HardwareConfig/AxisParameters.json");
            var backend = HostMotionCardBackendSelection.ReadSaved(_configurationStore, MachineId)
                ?? new HostMotionCardBackendSettings();
            var options = HostMotionCardBackendSelection.SupportedBackends
                .Where(name => !_usingDefaultSoftwareProject || name == "Virtual")
                .ToDictionary(name => name, name => HostEquipmentProjectCardValidation.CreateCardOptionsSource(
                    name, _configurationStore, MachineId).SupportedMotionCards);
            int mappedAxisCount = axes.Axes.Count(axis => axis != null && !string.IsNullOrWhiteSpace(axis.Name));
            return new EquipmentControllerConfigurationDialog(_mainWindow.CurrentLanguage, options, backend, card, mappedAxisCount);
        }

        /// <summary>读取设备显示标识及已创建的控制器类型；设备标识不改变 Machine01 的运行配置目录，也不宣称已连接。</summary>
        private (string MachineId, string EquipmentName, string ExecutionOwner, string ControllerBackend) ReadEquipmentProjectContext()
        {
            string root = Directory.GetParent(_configurationStore.GetMachineDirectory(MachineId)).FullName;
            var identity = MachineProjectCreationService.ReadProjectIdentity(
                Path.Combine(root, MachineProjectCreationService.ProjectFileName));
            string backend = null;
            if (_cardConnection is VirtualAxisMappingCardConnection) backend = "Virtual";
            else if (_cardConnection is ZMotionAxisMappingCardConnection) backend = "ZMotion";
            else if (_cardConnection is LeadshineAxisMappingCardConnection) backend = "Leadshine";
            else if (_cardConnection is GenAxisMappingCardConnection) backend = "GoogolGen";
            return (identity.EquipmentId, identity.Name, "TaskEngine", backend);
        }

        /// <summary>在 UI 线程复查设备、任务与草稿状态；未知或尚未收尾不能应用。</summary>
        private string GetEquipmentProjectApplyBlockedReason(bool applying)
        {
            try { return ReadEquipmentProjectApplyBlockedReason(applying); }
            catch (Exception error)
            {
                return ProjectText("无法确认设备工程应用条件：", "Cannot verify project application conditions: ") + error.Message;
            }
        }

        /// <summary>准备配置独立写入，沿用已断连、会话停止及恢复门禁，可保留其他任务草稿。</summary>
        private string GetPreparationUpdateBlockedReason()
        {
            try { return ReadEquipmentProjectApplyBlockedReasonCore(false, true); }
            catch (Exception error) { return ProjectText("无法确认准备配置更新条件：", "Cannot verify preparation update conditions: ") + error.Message; }
        }

        /// <summary>原控制卡连接清理未确认时阻止工程、任务应用和关窗。</summary>
        private bool HasPendingMotionCardCleanup()
        {
            var zmotion = _cardConnection as ZMotionAxisMappingCardConnection;
            if (zmotion != null) return zmotion.HasPendingCleanup;
            var leadshine = _cardConnection as LeadshineAxisMappingCardConnection;
            if (leadshine != null) return leadshine.HasPendingCleanup;
            var googol = _cardConnection as GenAxisMappingCardConnection;
            return googol != null && googol.HasPendingCleanup;
        }

        /// <summary>读取当前门禁；调用方将任何未预期的读取异常转换为禁止应用。</summary>
        private string ReadEquipmentProjectApplyBlockedReason(bool applying)
        {
            return ReadEquipmentProjectApplyBlockedReasonCore(applying, false);
        }

        /// <summary>设备工程与准备配置共用状态门禁，并按调用方决定是否保留任务草稿。</summary>
        private string ReadEquipmentProjectApplyBlockedReasonCore(bool applying, bool keepTaskDraft)
        {
            if (_equipmentProjectConnectionBusy) return ProjectText("控制器连接操作尚未完成。", "A controller connection operation is still in progress.");
            if (HasPendingMotionCardCleanup()) return ProjectText("控制卡原连接的清理尚未确认，请核查并重试断开。", "The previous controller session is not confirmed closed. Inspect it and retry disconnection.");
            if (_equipmentProjectRestartRequired) return ProjectText("设备工程已经变更，请先关闭并重新打开软件。", "Equipment project changed. Close and reopen the application.");
            if (_cardConnection == null || _mainWindow == null || _machineRecoveryCoordinator == null)
                return ProjectText("设备连接或恢复状态尚未就绪，不能应用工程。", "Connection or recovery status is not available; the project cannot be applied.");
            if (!applying && GetEquipmentProjectService().HasPendingApply)
                return ProjectText("上次设备工程应用未完成，请重新启动软件恢复配置。", "The previous project application is incomplete. Restart to recover the configuration.");
            string taskPendingPath = Path.Combine(_configurationStore.GetMachineDirectory(MachineId), "Drafts", "TaskApplyPending.json");
            bool taskPending;
            try
            {
                File.GetAttributes(taskPendingPath);
                taskPending = true;
            }
            catch (FileNotFoundException) { taskPending = false; }
            catch (DirectoryNotFoundException) { taskPending = false; }
            catch (Exception error) { return ProjectText("无法确认任务配置恢复状态：", "Cannot verify task recovery status: ") + error.Message; }
            if (taskPending) return ProjectText("上次任务应用未完成，请先在任务配置页恢复。", "A task configuration application is incomplete. Recover it from the task configuration page first.");
            if (_cardConnection.IsConnected || _cardConnection.ConnectedMotionCard != null)
                return ProjectText("控制器仍连接，请先停止设备并安全断开控制器。", "Controller is connected. Stop the equipment and safely disconnect it first.");
            if (_mainWindow.HasMachineCommandInProgress)
                return ProjectText("整机命令仍在执行，请等待收尾。", "A machine command is still settling.");
            if (_taskMonitorLauncher == null || _taskMonitorLauncher.HasTaskSession || _taskMonitorLauncher.IsCommandInProgress)
                return ProjectText("任务会话仍在执行或尚未关闭，请先停止并关闭任务会话。", "A task session is active or still closing. Stop and close it first.");
            if (_machineRuntime != null && (_machineRuntime.State != MachineRunState.Disconnected
                || _machineRuntime.IsPreparing || _machineRuntime.IsClearing
                || _machineRuntime.GetTaskResourceRecoveryState() != TaskResourceRecoveryState.Clear))
                return ProjectText("设备动作、清料或资源状态尚未确认，不能应用工程。", "Equipment motion, clearing or resources are not confirmed.");
            string recovery = _machineRecoveryCoordinator.GetAutomaticStartBlockReason(_machineRuntime);
            if (!string.IsNullOrWhiteSpace(recovery)) return ProjectText("设备恢复状态待确认，不能应用工程：", "Recovery status requires inspection: ") + recovery;
            if (!keepTaskDraft && _taskConfigurationPage != null && _taskConfigurationPage.HasUnsavedChanges)
                return ProjectText("任务配置有未保存的编辑，请先保存草稿。", "Task changes are not saved. Save the draft first.");
            if (_alarmCatalogPage != null && _alarmCatalogPage.HasUnsavedChanges)
                return ProjectText("报警库有未保存的编辑，请先保存。", "Alarm changes are not saved. Save them first.");
            if (!keepTaskDraft && _materialPositionPage?.HasUnsavedChanges == true)
                return ProjectText("物料位置有未保存的编辑，请先保存。", "Material position changes are not saved.");
            if (!keepTaskDraft && _communicationConfigurationPage?.HasUnsavedChanges == true)
                return ProjectText("通讯配置有未保存的编辑，请先保存。", "Communication changes are not saved.");
            return null;
        }

        /// <summary>按主窗口语言显示工程应用的阻断原因。</summary>
        private string ProjectText(string chinese, string english)
        { return _mainWindow != null && string.Equals(_mainWindow.CurrentLanguage, "en-US", StringComparison.OrdinalIgnoreCase) ? english : chinese; }

        /// <summary>从当前工程读取规模；工位包含尚未参与运行的草稿，轴只计算已命名映射。</summary>
        private EquipmentProjectResources ReadEquipmentProjectResources()
        {
            var card = _configurationStore.LoadJson<MotionCardSettingsDocument>(MachineId, "HardwareConfig/MotionCards.json");
            var axes = _configurationStore.LoadJson<AxisMappingConfigurationDocument>(MachineId, "HardwareConfig/AxisParameters.json");
            var io = _configurationStore.LoadJson<IoMappingConfigurationDocument>(MachineId, "HardwareConfig/IoMapping.json");
            var workspace = new MotionControl.TaskEngine.Editing.TaskWorkspaceStore(_configurationStore).Load(MachineId, true);
            if (card == null || axes?.Axes == null || io?.DigitalInputs == null || io.DigitalOutputs == null || workspace?.Machine?.Stations == null)
                throw new InvalidDataException("工程映射或工位配置不完整。");
            return new EquipmentProjectResources
            {
                Capacity = card.AxisCount,
                Axes = axes.Axes.Count(axis => axis != null && !string.IsNullOrWhiteSpace(axis.Name)),
                Inputs = io.DigitalInputs.Count, Outputs = io.DigitalOutputs.Count,
                Stations = workspace.Machine.Stations.Count
            };
        }

        /// <summary>与控制卡连接使用同一排他门，取得许可后页面再次检查设备状态。</summary>
        private Task<IDisposable> AcquireEquipmentProjectApplyGateAsync()
        { return HostProjectOperationGate.EnterImportAsync(CancellationToken.None); }

        /// <summary>应用后在释放排他门前锁定连接，要求通过正常关闭流程重启。</summary>
        private void RequireEquipmentProjectRestart()
        {
            _equipmentProjectRestartRequired = true;
            InvalidateCommunicationRuntime("设备工程已变化，请按新工程重新连接通讯设备。");
            HostProjectOperationGate.RequireRestart();
            _mainWindow.RequireRestartForEquipmentProject();
        }
    }
}
