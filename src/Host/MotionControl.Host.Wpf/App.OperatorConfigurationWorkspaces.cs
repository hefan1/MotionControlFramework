using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.EquipmentProjects.Communications;
using MotionControl.EquipmentProjects.Wpf.Communications;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Materials;
using MotionControl.Framework.Runtime.Variables;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.Framework.Wpf.Materials;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.Host.Wpf
{
    /// <summary>在组合根绑定设备工程功能入口；页面不持有配置路径或控制卡会话。</summary>
    public partial class App
    {
        private MaterialPositionConfigurationView _materialPositionPage;
        private CommunicationConfigurationView _communicationConfigurationPage;

        private bool ConfirmAuxiliaryConfigurationClose()
        {
            return (_materialPositionPage == null || _materialPositionPage.ConfirmClose())
                && (_communicationConfigurationPage == null || _communicationConfigurationPage.ConfirmClose());
        }

        private void CreateAuxiliaryConfigurationPages()
        {
            _materialPositionPage = new MaterialPositionConfigurationView(new MaterialPositionWorkspace(this));
            _communicationConfigurationPage = new CommunicationConfigurationView(new CommunicationConfigurationWorkspace(this));
            _mainWindow.SetMaterialPositionPage(_materialPositionPage);
            _mainWindow.SetCommunicationConfigurationPage(_communicationConfigurationPage);
        }

        private MaterialPositionCatalog ReadMaterialPositionCatalog()
        {
            string machineDirectory = _configurationStore.GetMachineDirectory(MachineId);
            string taskFile = Path.Combine(machineDirectory, "Parameters", "TaskMachine.json");
            string variableFile = Path.Combine(machineDirectory, "Parameters", "DeviceVariables.json");
            string ioFile = Path.Combine(machineDirectory, "HardwareConfig", "IoMapping.json");
            var stations = File.Exists(taskFile)
                ? _configurationStore.LoadJson<TaskMachineConfiguration>(MachineId, "Parameters/TaskMachine.json")
                    ?.Stations ?? throw new InvalidDataException("设备任务清单无效，无法读取物料位置的所属工位。")
                : null;
            var stationIds = stations?.Select(item => item.StationId).ToList();
            var stationNames = stations?.Where(item => !string.IsNullOrWhiteSpace(item.StationId))
                .GroupBy(item => item.StationId, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key,
                    group => string.IsNullOrWhiteSpace(group.First().Name) ? group.Key : group.First().Name,
                    StringComparer.OrdinalIgnoreCase);
            var variables = File.Exists(variableFile)
                ? _configurationStore.LoadJson<DeviceVariableConfigurationDocument>(MachineId, "Parameters/DeviceVariables.json")
                    ?? throw new InvalidDataException("设备变量配置无效，无法读取物料位置的占料变量。")
                : new DeviceVariableConfigurationDocument();
            variables.Validate();
            var inputs = File.Exists(ioFile)
                ? _configurationStore.LoadJson<IoMappingConfigurationDocument>(MachineId, "HardwareConfig/IoMapping.json")
                    ?.DigitalInputs?.Where(item => item != null && !string.IsNullOrWhiteSpace(item.Name))
                    .Select(item => item.Name).ToList()
                : null;
            if (File.Exists(ioFile) && inputs == null)
                throw new InvalidDataException("IO 映射配置无效，无法读取物料位置的无料输入。");
            return new MaterialPositionCatalog(stationIds ?? new System.Collections.Generic.List<string>(),
                variables?.Variables ?? new System.Collections.Generic.List<MotionControl.Framework.Contracts.Variables.DeviceVariableDefinition>(),
                inputs ?? new System.Collections.Generic.List<string>(), stationNames);
        }

        private string GetAuxiliaryConfigurationBlockReason()
        {
            if (_mainWindow?.IdentityService?.Can(IdentityPermission.Configure) != true)
                return "当前用户没有设备配置权限。";
            return GetPreparationUpdateBlockedReason();
        }

        private sealed class MaterialPositionWorkspace : IMaterialPositionWorkspace
        {
            private readonly App _app;
            internal MaterialPositionWorkspace(App app) { _app = app; }
            public bool CanConfigure => string.IsNullOrWhiteSpace(_app.GetAuxiliaryConfigurationBlockReason());
            public MaterialPositionConfiguration Load()
                => new MaterialPositionStore(_app._configurationStore, MachineId).Load();
            public MaterialPositionCatalog GetCatalog() => _app.ReadMaterialPositionCatalog();

            public async Task SaveAsync(MaterialPositionConfiguration configuration)
            {
                long identity = OperatorPermissionCheck.Capture(_app._mainWindow.IdentityService, IdentityPermission.Configure);
                using (await HostProjectOperationGate.EnterConfigurationAsync(_app._configurationStore, MachineId,
                    CancellationToken.None))
                {
                    OperatorPermissionCheck.Ensure(_app._mainWindow.IdentityService, identity, IdentityPermission.Configure);
                    string issue = _app.GetAuxiliaryConfigurationBlockReason();
                    if (!string.IsNullOrWhiteSpace(issue)) throw new InvalidOperationException(issue);
                    MaterialPositionCatalog catalog = _app.ReadMaterialPositionCatalog();
                    new MaterialPositionStore(_app._configurationStore, MachineId).Save(configuration,
                        catalog.StationIds, catalog.Variables, catalog.DigitalInputNames);
                }
            }

            public async Task<MaterialPositionObservation> ObserveAsync(MaterialPositionDefinition position,
                CancellationToken cancellationToken)
            {
                var connection = _app._cardConnection;
                var runtime = _app._machineRuntime;
                ILogicalIo io = connection?.ConnectedLogicalIo;
                if (connection?.IsConnected != true || runtime == null || io == null)
                    throw new InvalidOperationException("控制器未连接，无法读取当前物料位置反馈。");
                MaterialPositionDefinition saved = ReadCurrentBinding(position);
                MaterialPositionObservation result = await MaterialPositionObserver.ObserveAsync(saved,
                    _app._deviceVariableStore, io, cancellationToken);
                ReadCurrentBinding(saved);
                if (!ReferenceEquals(connection, _app._cardConnection)
                    || !ReferenceEquals(runtime, _app._machineRuntime)
                    || !ReferenceEquals(io, connection.ConnectedLogicalIo) || !connection.IsConnected)
                    throw new InvalidOperationException("读取期间设备连接已变化，请重新读取物料位置反馈。");
                return result;
            }

            /// <summary>读取前后核对当前已保存绑定，防止旧弹窗把过期 DI 或变量反馈显示成当前配置。</summary>
            private MaterialPositionDefinition ReadCurrentBinding(MaterialPositionDefinition expected)
            {
                if (expected == null || string.IsNullOrWhiteSpace(expected.Id))
                    throw new InvalidOperationException("物料位置标识未确认，请重新读取配置。");
                MaterialPositionDefinition saved = new MaterialPositionStore(_app._configurationStore, MachineId)
                    .Load().Positions.SingleOrDefault(item => string.Equals(item.Id, expected.Id,
                        StringComparison.OrdinalIgnoreCase));
                if (saved == null
                    || !string.Equals(saved.StationId, expected.StationId, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(saved.OccupiedVariableName, expected.OccupiedVariableName, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(saved.EmptyInputName, expected.EmptyInputName, StringComparison.OrdinalIgnoreCase)
                    || saved.EmptyInputExpected != expected.EmptyInputExpected)
                    throw new InvalidOperationException("已保存的物料位置绑定已变化，请关闭编辑窗口并重新读取配置。");
                return saved;
            }
        }

        private sealed class CommunicationConfigurationWorkspace : ICommunicationConfigurationWorkspace
        {
            private readonly App _app;
            internal CommunicationConfigurationWorkspace(App app) { _app = app; }
            public MachineCommunicationConfiguration Load()
                => new MachineCommunicationConfigurationStore(_app._configurationStore).Load(MachineId);
            public string GetEditBlockReason()
            {
                string issue = _app.GetAuxiliaryConfigurationBlockReason();
                return !string.IsNullOrWhiteSpace(issue) ? issue
                    : _app._mainWindow.IdentityService.CanPage("communication") ? null
                    : "当前用户没有通讯配置页面的操作权限。";
            }

            public async Task<MachineCommunicationConfiguration> SaveAsync(MachineCommunicationConfiguration configuration)
            {
                long identity = OperatorPermissionCheck.Capture(_app._mainWindow.IdentityService, IdentityPermission.Configure, "communication");
                using (await HostProjectOperationGate.EnterConfigurationAsync(_app._configurationStore, MachineId,
                    CancellationToken.None))
                {
                    OperatorPermissionCheck.Ensure(_app._mainWindow.IdentityService, identity, IdentityPermission.Configure, "communication");
                    string issue = _app.GetAuxiliaryConfigurationBlockReason();
                    if (!string.IsNullOrWhiteSpace(issue)) throw new InvalidOperationException(issue);
                    var store = new MachineCommunicationConfigurationStore(_app._configurationStore);
                    store.Save(MachineId, configuration);
                    return store.Load(MachineId);
                }
            }
        }
    }
}
