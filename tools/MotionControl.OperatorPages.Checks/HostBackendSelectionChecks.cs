using System;
using System.IO;
using System.Reflection;
using System.Runtime.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Adapter.MotionCard.Virtual;
using MotionControl.EquipmentProjects;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Equipment;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Wpf.Configuration;
using MotionControl.Host.Wpf;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>验证控制器后端选择必须明确，不能悄悄切换设备，以及设备映射只读保护。</summary>
    internal static class HostBackendSelectionChecks
    {
        /// <summary>在隔离目录检查缺省、明确选择、错误配置和轴映射只读控件。</summary>
        internal static void Run()
        {
            HostClearanceCompositionChecks.Run();
            HostFailedConnectionCleanupChecks.Run();
            string root = Path.Combine(Path.GetTempPath(), "motion-backend-check-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var store = new MachineConfigurationStore(root);
                CheckConfiguredTaskMachine(store);
                CheckProjectControllerCommands(Path.Combine(root, "IndependentProject"));
                Type selector = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.HostMotionCardBackendSelection", true);
                MethodInfo create = selector.GetMethod("Create", BindingFlags.Static | BindingFlags.NonPublic);
                if (create == null) throw new InvalidOperationException("找不到后端选择入口。");
                MethodInfo createVirtual = selector.GetMethod("CreateVirtualOnly", BindingFlags.Static | BindingFlags.NonPublic);
                if (createVirtual == null) throw new InvalidOperationException("找不到默认仿真项目的软件控制器保护入口。");
                Func<IMotionCardHostConnection> select = () => (IMotionCardHostConnection)create.Invoke(null, new object[] { store, "Machine01" });
                IMotionCardHostConnection unconfigured = select();
                if (unconfigured.IsConnected || unconfigured.ConnectedMotionCard != null || unconfigured.SupportedMotionCards.Count != 0)
                    throw new InvalidOperationException("缺省后端时产生了隐式控制器选择或连接。");
                try
                {
                    unconfigured.ConnectAsync(new MotionCardSettingsDocument(), CancellationToken.None).GetAwaiter().GetResult();
                    throw new InvalidOperationException("尚未选择后端的工程仍允许发起连接。");
                }
                catch (InvalidOperationException error) when (error.Message.Contains("设备工程页")) { }
                try { createVirtual.Invoke(null, new object[] { store, "Machine01" }); throw new InvalidOperationException("缺少后端时默认仿真项目错误连接其他控制器。"); }
                catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { }
                string folder = Path.Combine(root, "Machine01", "Parameters");
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "ControllerBackend.json");
                File.WriteAllText(path, "{\"backend\":\"Virtual\",\"port\":18520}");
                IMotionCardHostConnection virtualConnection = select();
                if (!(virtualConnection is VirtualAxisMappingCardConnection)) throw new InvalidOperationException("明确选择后未使用独立控制器。");
                if (!(createVirtual.Invoke(null, new object[] { store, "Machine01" }) is VirtualAxisMappingCardConnection))
                    throw new InvalidOperationException("默认仿真项目没有使用软件控制器。");
                var page = new AxisMappingConfigurationView(store, "Machine01", virtualConnection);
                page.SetHardwareConfigurationReadOnly(true);
                if (((Button)page.FindName("SaveConfigurationButton")).IsEnabled
                    || !((DataGrid)page.FindName("AxisMappingGrid")).IsReadOnly)
                    throw new InvalidOperationException("独立控制器未保护原设备轴映射。");
                page.SetHardwareConfigurationReadOnly(false);
                if (!((Button)page.FindName("SaveConfigurationButton")).IsEnabled)
                    throw new InvalidOperationException("退出只读后不能恢复正常配置编辑。");
                page.ReportCardConnectionLost("连接中断，状态未确认。");
                if (((Button)page.FindName("ConnectCardButton")).IsEnabled)
                    throw new InvalidOperationException("会话异常中断后不应允许旧运行时直接重连。");

                var oldCard = new VirtualMotionCard("MotionCard01", new AxisHardwareDefinition[0],
                    new DigitalIoHardwareDefinition[0], new DigitalIoHardwareDefinition[0]);
                typeof(VirtualAxisMappingCardConnection).GetField("_card", BindingFlags.NonPublic | BindingFlags.Instance)
                    .SetValue(virtualConnection, oldCard);
                try
                {
                    virtualConnection.ConnectAsync(new MotionCardSettingsDocument(), CancellationToken.None).GetAwaiter().GetResult();
                    throw new InvalidOperationException("旧会话状态未知时错误允许重新连接。");
                }
                catch (InvalidOperationException error) when (error.Message.Contains("原会话已中断")) { }

                var window = new MainWindow();
                try
                {
                    var footer = (TextBlock)window.FindName("MotionCardConnectionStatus");
                    window.SetMotionCardConnectionStatus(true, null, true);
                    if (!footer.Text.Contains("软件控制器") || !footer.Text.Contains("已连接"))
                        throw new InvalidOperationException("连接后没有显示软件控制器身份。");
                    window.SetMotionCardConnectionStatus(false, "通信中断", true);
                    if (!footer.Text.Contains("软件控制器") || !footer.Text.Contains("未连接"))
                        throw new InvalidOperationException("会话中断后没有显示软件控制器未连接。");
                    window.SetMotionCardConnectionStatus(true);
                    if (footer.Text.Contains("软件控制器"))
                        throw new InvalidOperationException("正运动连接错误沿用软件控制器标识。");
                }
                finally { window.Close(); }

                File.WriteAllText(path, "{\"backend\":\"ZMotion\"}");
                if (!(select() is ZMotionAxisMappingCardConnection)) throw new InvalidOperationException("正运动配置未选择厂商适配器。");
                try { createVirtual.Invoke(null, new object[] { store, "Machine01" }); throw new InvalidOperationException("默认仿真项目错误连接正运动。"); }
                catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { }
                foreach (string json in new[] { "{}", "{\"backend\":\"Unknown\"}", "{\"backend\":\"Virtual\",\"port\":0}" })
                {
                    File.WriteAllText(path, json);
                    try { select(); throw new InvalidOperationException("非法后端配置被接受：" + json); }
                    catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { }
                }
            }
            finally { Directory.Delete(root, true); }
        }

        /// <summary>空白工程不继承示例工艺、报警或缺失参数；保存的空变量只按自身文件加载。</summary>
        private static void CheckConfiguredTaskMachine(MachineConfigurationStore store)
        {
            const string machineId = "Machine01";
            string root = store.GetMachineDirectory(machineId);
            string parameters = Path.Combine(root, "Parameters");
            Directory.CreateDirectory(parameters);
            string equipmentPath = Path.Combine(parameters, "Equipment.json");
            string variablePath = Path.Combine(parameters, "DeviceVariables.json");
            File.WriteAllText(equipmentPath, "{\"schemaVersion\":1,\"definition\":\"ConfiguredTaskMachine\",\"name\":\"空白装配设备\",\"executionOwner\":\"TaskEngine\"}");
            Type selection = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.HostEquipmentSelection", true);
            var resolve = selection.GetMethod("ResolveEquipmentDefinition", BindingFlags.Static | BindingFlags.NonPublic);
            var definition = (IEquipmentDefinition)resolve.Invoke(null, new object[] { store, machineId });
            if (definition.CreateDefaultAlarms().Count != 0 || definition.CreateStationFlows(null).Count != 0)
                throw new InvalidOperationException("空白任务工程错误继承了示例报警或 C# 工艺。");
            var owner = selection.GetMethod("ResolveExecutionOwner", BindingFlags.Static | BindingFlags.NonPublic);
            if ((MachineControlOwner)owner.Invoke(null, new object[] { store, machineId }) != MachineControlOwner.TaskEngine)
                throw new InvalidOperationException("空白任务工程未保持显式的任务列表入口。");

            var app = (App)FormatterServices.GetUninitializedObject(typeof(App));
            typeof(App).GetField("_configurationStore", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(app, store);
            MethodInfo loadVariables = typeof(App).GetMethod("CreateDeviceVariableStore", BindingFlags.Instance | BindingFlags.NonPublic);
            int filesBefore = Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length;
            try
            {
                loadVariables.Invoke(app, null);
                throw new InvalidOperationException("空白工程缺少变量文件时错误使用了默认变量。");
            }
            catch (TargetInvocationException error) when (error.InnerException is FileNotFoundException) { }
            if (Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length != filesBefore)
                throw new InvalidOperationException("读取空白工程时自动补入了模板文件。");
            File.WriteAllText(variablePath, "{\"schemaVersion\":1,\"variables\":[]}");
            loadVariables.Invoke(app, null);
            if (Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length != filesBefore + 1
                || Directory.Exists(Path.Combine(root, "Tasks")))
                throw new InvalidOperationException("空白工程启动时生成了示例配置或任务。");

            // 使用正式页面但不提供可连接的卡声明，验证 Host 的初开路径连页面连接入口都不调用。
            var connection = new VirtualAxisMappingCardConnection(store, machineId, 18520);
            var page = new AxisMappingConfigurationView(store, machineId, connection);
            int connectionUpdates = 0;
            page.CardConnectionChanged += (sender, args) => connectionUpdates++;
            typeof(App).GetField("_axisMappingPage", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(app, page);
            typeof(App).GetField("_configuredTaskMachine", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(app, true);
            var initialize = typeof(App).GetMethod("InitializeProjectControllerAsync", BindingFlags.Instance | BindingFlags.NonPublic);
            ((Task)initialize.Invoke(app, null)).GetAwaiter().GetResult();
            if (connectionUpdates != 0 || connection.IsConnected)
                throw new InvalidOperationException("空白工程初开错误调用了自动连接。");
            typeof(App).GetField("_cardConnection", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(app, connection);
            var updateAccess = typeof(App).GetMethod("UpdateHardwareConfigurationAccess", BindingFlags.Instance | BindingFlags.NonPublic);
            updateAccess.Invoke(app, null);
            if (((DataGrid)page.FindName("AxisMappingGrid")).IsReadOnly)
                throw new InvalidOperationException("通用任务工程不能在已有轴映射页补齐参数。");

            string marker = Path.Combine(Path.GetDirectoryName(root), "EquipmentProject.json");
            File.WriteAllText(marker, "{\"schemaVersion\":1,\"format\":\"MotionControlEquipmentProject\",\"machineId\":\"Machine01\",\"name\":\"空白装配设备\"}");
            File.WriteAllText(Path.Combine(parameters, "ControllerBackend.json"), "{\"backend\":\"Virtual\",\"port\":18520}");
            File.Delete(equipmentPath);
            try
            {
                resolve.Invoke(null, new object[] { store, machineId });
                throw new InvalidOperationException("独立工程缺少设备定义时错误回退到 Demo。");
            }
            catch (TargetInvocationException error) when (error.InnerException is IOException) { }
            if (File.Exists(equipmentPath))
                throw new InvalidOperationException("独立工程缺少设备定义时自动补入了 Demo 配置。");
            File.Delete(marker);
            File.Delete(Path.Combine(parameters, "ControllerBackend.json"));
        }

        /// <summary>真实新工程保持软件控制器身份隔离，后端或端口变化须拒绝，忙碌时不发出连接命令。</summary>
        private static void CheckProjectControllerCommands(string projectRoot)
        {
            new MachineProjectCreationService().Create(projectRoot, new MachineProjectCreationSettings
            {
                MachineName = "控制器连接检查", PhysicalAxisCount = 8, UsedAxisCount = 0,
                DigitalInputCount = 0, DigitalOutputCount = 0, StationCount = 0, SoftwarePort = 18521
            });
            var store = new MachineConfigurationStore(projectRoot);
            CheckQueuedOperatorAuthorization(store);
            var connection = new VirtualAxisMappingCardConnection(store, "Machine01", 18521);
            var app = (App)FormatterServices.GetUninitializedObject(typeof(App));
            const BindingFlags instance = BindingFlags.Instance | BindingFlags.NonPublic;
            typeof(App).GetField("_configurationStore", instance).SetValue(app, store);
            typeof(App).GetField("_cardConnection", instance).SetValue(app, connection);
            typeof(App).GetField("_configuredTaskMachine", instance).SetValue(app, true);
            typeof(App).GetMethod("BindConfiguredProjectSoftwareController", instance).Invoke(app, new object[] { connection });
            string session = (string)typeof(VirtualAxisMappingCardConnection).GetProperty("VerifiedProjectSession", instance).GetValue(connection);
            string program = (string)typeof(VirtualAxisMappingCardConnection).GetProperty("VerifiedControllerPath", instance).GetValue(connection);
            if (session == null || session.Length != 64 || Path.GetFileName(program) != "MotionControl.VirtualController.exe")
                throw new InvalidOperationException("独立工程没有绑定本程序的软件控制器和工程会话。");
            var beforeConnect = (Action)typeof(VirtualAxisMappingCardConnection).GetProperty("BeforeConnect", instance).GetValue(connection);
            try { beforeConnect(); throw new InvalidOperationException("身份尚未核对便允许其他页面连接软件控制器。"); }
            catch (InvalidOperationException error) when (error.Message.Contains("先在设备工程页")) { }
            int navigationConnectCount = 0;
            typeof(VirtualAxisMappingCardConnection).GetProperty("BeforeConnect", instance).SetValue(connection, (Action)(() =>
            {
                navigationConnectCount++;
                beforeConnect();
            }));
            var page = new AxisMappingConfigurationView(store, "Machine01", connection);
            page.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
            if (navigationConnectCount != 0)
                throw new InvalidOperationException("打开轴映射页面时仍会自动尝试连接软件控制器。");
            var readSettings = typeof(App).GetMethod("ReadEquipmentProjectControllerSettings", instance);
            readSettings.Invoke(app, null);
            string backendPath = Path.Combine(store.GetMachineDirectory("Machine01"), "Parameters", "ControllerBackend.json");
            foreach (string json in new[] { "{\"backend\":\"ZMotion\"}", "{\"backend\":\"Virtual\",\"port\":18522}" })
            {
                File.WriteAllText(backendPath, json);
                try { readSettings.Invoke(app, null); throw new InvalidOperationException("控制器后端或端口改变后仍使用旧连接器。"); }
                catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { }
            }
            typeof(App).GetField("_equipmentProjectConnectionBusy", instance).SetValue(app, true);
            foreach (string method in new[] { "ConnectEquipmentProjectControllerAsync", "DisconnectEquipmentProjectControllerAsync" })
            {
                try
                {
                    ((Task)typeof(App).GetMethod(method, instance).Invoke(app, null)).GetAwaiter().GetResult();
                    throw new InvalidOperationException("控制器操作忙碌时仍接受重复操作。");
                }
                catch (InvalidOperationException error) when (error.Message.Contains("操作尚未完成")) { }
            }
            if (connection.IsConnected) throw new InvalidOperationException("离线配置检查意外连接了控制器。");
        }

        /// <summary>工程门排队期间权限失效时，软件控制器连接在接触控制器前必须被拒绝。</summary>
        internal static void RunQueuedOperatorAuthorization()
        {
            string root = Path.Combine(Path.GetTempPath(), "motion-connect-auth-" + Guid.NewGuid().ToString("N"));
            new MachineProjectCreationService().Create(root, new MachineProjectCreationSettings
            { MachineName = "权限排队检查", PhysicalAxisCount = 8, UsedAxisCount = 0, DigitalInputCount = 0, DigitalOutputCount = 0, StationCount = 0, SoftwarePort = 18521 });
            CheckQueuedOperatorAuthorization(new MachineConfigurationStore(root));
        }

        /// <summary>执行带人工身份回调的隔离连接检查，不连接实体控制器。</summary>
        private static void CheckQueuedOperatorAuthorization(MachineConfigurationStore store)
        {
            Type gateType = typeof(MainWindow).Assembly.GetType("MotionControl.Host.Wpf.HostProjectOperationGate", true);
            var enter = gateType.GetMethod("EnterImportAsync", BindingFlags.Static | BindingFlags.NonPublic);
            var hold = ((Task<IDisposable>)enter.Invoke(null, new object[] { CancellationToken.None })).GetAwaiter().GetResult();
            var connection = new VirtualAxisMappingCardConnection(store, "Machine01", 18521);
            var settings = store.LoadJson<MotionCardSettingsDocument>("Machine01", "HardwareConfig/MotionCards.json");
            bool current = true;
            Task pending = connection.ConnectAsync(settings, () =>
            {
                if (!current) throw new InvalidOperationException("测试身份已变化");
            }, CancellationToken.None);
            if (pending.IsCompleted) throw new InvalidOperationException("连接未等待工程门。");
            current = false;
            hold.Dispose();
            try { pending.GetAwaiter().GetResult(); throw new InvalidOperationException("身份切换后错误允许连接。"); }
            catch (InvalidOperationException error) when (error.Message == "测试身份已变化") { }
            if (connection.IsConnected) throw new InvalidOperationException("身份失效时意外连接控制器。");
        }
    }
}
