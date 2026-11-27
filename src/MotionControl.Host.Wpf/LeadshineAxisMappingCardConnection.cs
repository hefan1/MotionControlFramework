using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Adapter.MotionCard.Leadshine;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Wpf.Configuration;

namespace MotionControl.Host.Wpf
{
    /// <summary>以单机已保存的轴和 IO 映射组装雷赛 LTDMC 总线控制卡。</summary>
    public sealed class LeadshineAxisMappingCardConnection : IMotionCardHostConnection, IOperatorCheckedControllerConnection
    {
        /// <summary>设备工程明确选择的雷赛 SDK 家族及页面可用轴数。</summary>
        private static readonly IReadOnlyList<MotionCardSelectionOption> CardOptions =
            new List<MotionCardSelectionOption>
            {
                new MotionCardSelectionOption
                {
                    VendorCode = "雷赛", VendorDisplayResourceKey = "厂商雷赛",
                    CardTypeCode = "总线型", CardTypeDisplayResourceKey = "总线型",
                    AdapterType = "Leadshine", SupportedAxisCounts = Array.AsReadOnly(new[] { 8, 16, 32, 64 }),
                    DefaultAxisCount = 32
                }
            }.AsReadOnly();

        /// <summary>设备配置存储。</summary>
        private readonly MachineConfigurationStore store;
        /// <summary>当前单机配置标识。</summary>
        private readonly string machineId;
        /// <summary>包括未完成清理的当前 SDK 会话。</summary>
        private volatile LeadshineBusMotionCard card;
        /// <summary>序列化同一连接器的连接和断开，避免覆盖待清理实例。</summary>
        private readonly SemaphoreSlim lifecycleGate = new SemaphoreSlim(1, 1);
        /// <summary>完成停稳复核并对 Host 发布连接时为真。</summary>
        private volatile bool connectionPublished;
        /// <summary>成功连接后供 Runtime 使用的逻辑轴配置。</summary>
        private IReadOnlyList<AxisHardwareDefinition> axes = Array.Empty<AxisHardwareDefinition>();
        /// <summary>成功连接后供 Runtime 使用的 DI 配置。</summary>
        private IReadOnlyList<DigitalIoHardwareDefinition> inputs = Array.Empty<DigitalIoHardwareDefinition>();
        /// <summary>成功连接后供 Runtime 使用的 DO 配置。</summary>
        private IReadOnlyList<DigitalIoHardwareDefinition> outputs = Array.Empty<DigitalIoHardwareDefinition>();

        /// <summary>绑定单机配置目录，不加载 SDK 或连接设备。</summary>
        public LeadshineAxisMappingCardConnection(MachineConfigurationStore store, string machineId)
        {
            this.store = store ?? throw new ArgumentNullException(nameof(store));
            if (string.IsNullOrWhiteSpace(machineId)) throw new ArgumentException("设备编号不能为空。", nameof(machineId));
            this.machineId = machineId;
        }

        /// <summary>当前连接器的雷赛卡型选择。</summary>
        public IReadOnlyList<MotionCardSelectionOption> SupportedMotionCards { get { return CardOptions; } }
        /// <summary>当前是否已建立卡连接。</summary>
        public bool IsConnected { get { var current = card; return connectionPublished && current != null && current.IsConnected && !current.HasPendingCleanup; } }
        /// <summary>保留 SDK 尚未确认清理的同一实例，以便重试断开。</summary>
        public bool HasPendingCleanup { get { var current = card; return current != null && (current.HasPendingCleanup || !connectionPublished); } }
        /// <summary>当前 SDK 家族标识，不推断实际卡型号。</summary>
        public string ActualControllerType { get { return IsConnected ? "Leadshine LTDMC" : string.Empty; } }
        /// <summary>目前没有已验证的固件版本读取接口。</summary>
        public string ActualControllerVersion { get { return string.Empty; } }
        /// <summary>成功发布后供整机运行时使用的卡实例。</summary>
        public IMotionCard ConnectedMotionCard { get { return IsConnected ? card : null; } }
        /// <summary>成功连接后提供逻辑 IO。</summary>
        public ILogicalIo ConnectedLogicalIo { get { return IsConnected ? card : null; } }
        /// <summary>已装载逻辑轴配置。</summary>
        public IReadOnlyList<AxisHardwareDefinition> AxisHardwareDefinitions { get { return axes; } }
        /// <summary>已装载输入配置。</summary>
        public IReadOnlyList<DigitalIoHardwareDefinition> DigitalInputs { get { return inputs; } }
        /// <summary>已装载输出配置。</summary>
        public IReadOnlyList<DigitalIoHardwareDefinition> DigitalOutputs { get { return outputs; } }

        /// <summary>在工程门禁中验证配置并连接；失败后保留未清理会话。</summary>
        public Task ConnectAsync(MotionCardSettingsDocument settings, CancellationToken cancellationToken)
        { return ConnectAsync(settings, null, cancellationToken); }

        /// <summary>连接门和配置检查后复核人工请求身份。</summary>
        public async Task ConnectAsync(MotionCardSettingsDocument settings, Action checkOperator, CancellationToken cancellationToken)
        {
            using (await HostProjectOperationGate.EnterConnectAsync(store, machineId, cancellationToken).ConfigureAwait(false))
            {
                await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try { await ConnectCoreAsync(settings, cancellationToken, false, checkOperator).ConfigureAwait(false); }
                finally { lifecycleGate.Release(); }
            }
        }

        /// <summary>校验控制卡映射与轴、IO 配置后构造 SDK 适配器。</summary>
        private async Task ConnectCoreAsync(MotionCardSettingsDocument settings, CancellationToken cancellationToken, bool validateOnly = false, Action checkOperator = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (card != null)
            {
                if (IsConnected) return;
                throw new InvalidOperationException("雷赛 SDK 上次会话尚未清理，请先重试断开。");
            }
            if (settings.SchemaVersion != 1 || settings.MotionCards == null || settings.MotionCards.Count != 1
                || settings.MotionCards[0] == null)
                throw new InvalidOperationException("雷赛后端需要一张已配置的控制卡。");
            MotionCardConnectionDefinition selection = settings.MotionCards[0];
            if (settings.MotionCardVendor != "雷赛" || settings.MotionCardType != "总线型"
                || selection.AdapterType != "Leadshine" || string.IsNullOrWhiteSpace(selection.ControllerId))
                throw new InvalidOperationException("控制卡映射与雷赛总线后端不一致。");
            if (settings.AxisCount < 1 || settings.AxisCount > 64)
                throw new InvalidOperationException("雷赛控制卡轴数量须在 1 至 64 之间。");
            string configPath = selection.ConnectionConfigurationFile;
            if (string.IsNullOrWhiteSpace(configPath) || !configPath.Replace('\\', '/').StartsWith("HardwareConfig/", StringComparison.Ordinal)
                || !configPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("雷赛连接配置须显式指定 HardwareConfig 下的 JSON 文件。");
            LeadshineBusConfiguration config = store.LoadJson<LeadshineBusConfiguration>(machineId, configPath);
            if (config == null || config.SchemaVersion != 1 || !config.CardNumber.HasValue || !config.BusPort.HasValue || config.Axes == null || config.SupportedHomeModes == null
                || config.SupportedHomeModes.Count == 0 || config.SupportedHomeModes.Any(mode => mode < 0 || mode > ushort.MaxValue)
                || config.SupportedHomeModes.Distinct().Count() != config.SupportedHomeModes.Count)
                throw new InvalidOperationException("雷赛连接配置缺少 schemaVersion、卡号、总线端口、回零模式列表或轴参数。");
            AxisMappingConfigurationDocument axisDocument = store.LoadJson<AxisMappingConfigurationDocument>(machineId, "HardwareConfig/AxisParameters.json");
            if (axisDocument == null || axisDocument.SchemaVersion != 1 || axisDocument.Axes == null)
                throw new InvalidOperationException("轴映射配置无效。");
            var axisList = new List<AxisHardwareDefinition>();
            var equivalents = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var homeProfiles = new Dictionary<string, LeadshineHomeProfile>(StringComparer.OrdinalIgnoreCase);
            var axisNodes = new Dictionary<string, LeadshineAxisNodeAddress>(StringComparer.OrdinalIgnoreCase);
            foreach (AxisMappingEntry axis in axisDocument.Axes)
            {
                if (axis == null) throw new InvalidOperationException("轴映射包含空记录。");
                if (!axis.IsConfigured) continue;
                if (!string.Equals(axis.ControllerId, selection.ControllerId, StringComparison.OrdinalIgnoreCase)
                    || axis.AxisNumber < 0 || axis.AxisNumber >= settings.AxisCount)
                    throw new InvalidOperationException("雷赛轴 '" + axis.Name + "' 不属于当前卡或物理轴号越界。");
                if (!axis.UnitsPerEngineeringUnit.HasValue || !axis.MinimumPosition.HasValue || !axis.MaximumPosition.HasValue
                    || !axis.SoftLimitEnabled.HasValue || !axis.ManualSpeed.HasValue || !axis.HomeMode.HasValue
                    || !axis.HomeSearchSpeed.HasValue || !axis.HomeCreepSpeed.HasValue || !axis.HomeAcceleration.HasValue
                    || !axis.HomeDeceleration.HasValue || axis.HomeMode.Value < 0 || axis.HomeMode.Value > ushort.MaxValue)
                    throw new InvalidOperationException("雷赛轴 '" + axis.Name + "' 的当量、行程、手动或回零参数不完整。");
                if (!config.SupportedHomeModes.Contains(axis.HomeMode.Value))
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 回零模式不在设备项目显式登记的列表中。");
                if (!string.Equals(axis.HomeModeAdapterType, "Leadshine", StringComparison.Ordinal)
                    && !(string.IsNullOrWhiteSpace(axis.HomeModeAdapterType) && string.Equals(axis.HomeModeVendor, "雷赛", StringComparison.Ordinal)))
                    throw new InvalidOperationException("雷赛轴 '" + axis.Name + "' 的回零模式未明确标记为 Leadshine，不能复用其他厂商编号。");
                LeadshineBusAxisConfiguration[] matching = config.Axes.Where(item => item != null
                    && string.Equals(item.Name, axis.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matching.Length != 1 || !matching[0].HomeOffset.HasValue)
                    throw new InvalidOperationException("雷赛轴 '" + axis.Name + "' 缺少唯一的回零偏移配置。");
                if (!matching[0].SlaveAddress.HasValue || !matching[0].SubAddress.HasValue)
                    throw new InvalidOperationException("雷赛轴 '" + axis.Name + "' 缺少明确的 EtherCAT 从站地址或子地址。");
                axisNodes.Add(axis.Name, new LeadshineAxisNodeAddress(matching[0].SlaveAddress.Value, matching[0].SubAddress.Value));
                double manualSpeed = axis.ManualSpeed.Value;
                if (double.IsNaN(manualSpeed) || double.IsInfinity(manualSpeed) || manualSpeed <= 0)
                    throw new InvalidOperationException("雷赛轴 '" + axis.Name + "' 的手动速度无效。");
                double search = axis.HomeSearchSpeed.Value;
                double acceleration = axis.HomeAcceleration.Value;
                double deceleration = axis.HomeDeceleration.Value;
                if (double.IsNaN(search) || double.IsInfinity(search) || search <= 0
                    || double.IsNaN(acceleration) || double.IsInfinity(acceleration) || acceleration <= 0
                    || double.IsNaN(deceleration) || double.IsInfinity(deceleration) || deceleration <= 0)
                    throw new InvalidOperationException("雷赛轴 '" + axis.Name + "' 的回零速度或加减速度无效。");
                if (equivalents.ContainsKey(axis.Name))
                    throw new InvalidOperationException("雷赛轴名称重复：" + axis.Name);
                equivalents.Add(axis.Name, axis.UnitsPerEngineeringUnit.Value);
                homeProfiles.Add(axis.Name, new LeadshineHomeProfile((ushort)axis.HomeMode.Value,
                    axis.HomeCreepSpeed.Value, search, search / acceleration, search / deceleration, matching[0].HomeOffset.Value));
                axisList.Add(new AxisHardwareDefinition
                {
                    ControllerId = axis.ControllerId, Name = axis.Name, AxisNumber = axis.AxisNumber,
                    EngineeringUnit = axis.EngineeringUnit, MinimumPosition = axis.MinimumPosition.Value,
                    MaximumPosition = axis.MaximumPosition.Value, SoftLimitEnabled = axis.SoftLimitEnabled,
                    ManualSpeed = axis.ManualSpeed.Value, PositionTolerance = axis.PositionTolerance ?? AxisHardwareDefinition.DefaultPositionTolerance,
                    ManualAcceleration = acceleration, ManualDeceleration = deceleration
                });
            }
            if (config.Axes.Any(item => item == null || string.IsNullOrWhiteSpace(item.Name)
                || !axisList.Any(axis => string.Equals(axis.Name, item.Name, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException("雷赛连接配置包含未映射轴或无效轴记录。");
            IoMappingConfigurationDocument io = store.LoadJson<IoMappingConfigurationDocument>(machineId, "HardwareConfig/IoMapping.json");
            if (io == null || io.SchemaVersion != 1 || io.DigitalInputs == null || io.DigitalOutputs == null)
                throw new InvalidOperationException("IO 映射配置无效。");
            var nextInputs = io.DigitalInputs.ToList().AsReadOnly();
            var nextOutputs = io.DigitalOutputs.ToList().AsReadOnly();
            var nextAxes = axisList.AsReadOnly();
            var preparedCard = new LeadshineBusMotionCard(selection.ControllerId, config.CardNumber.Value, config.BusPort.Value,
                nextAxes, equivalents, homeProfiles, nextInputs, nextOutputs, axisNodes);
            if (validateOnly) return;
            checkOperator?.Invoke();
            card = preparedCard;
            try
            {
                await card.ConnectAsync(cancellationToken).ConfigureAwait(false);
                foreach (IAxis axis in card.Axes)
                {
                    AxisStatus state = await axis.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
                    if (state == null || !state.HasStoppedMotionFeedback())
                        throw new InvalidOperationException("雷赛轴 '" + axis.Name + "' 未确认停稳，不能接管。");
                }
                axes = nextAxes;
                inputs = nextInputs;
                outputs = nextOutputs;
                connectionPublished = true;
            }
            catch (Exception connectError)
            {
                LeadshineBusMotionCard failedCard = card;
                try
                {
                    if (failedCard.IsConnected || failedCard.HasPendingCleanup)
                        await failedCard.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
                    if (!failedCard.HasPendingCleanup && !failedCard.IsConnected) card = null;
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("雷赛连接失败且安全收尾未完成，保留原会话以便重试。", connectError, cleanupError);
                }
                throw;
            }
        }

        /// <summary>复用连接前的映射及厂商配置校验，不初始化 SDK 或连接控制器。</summary>
        internal void ValidateConfiguration()
        {
            MotionCardSettingsDocument settings = store.LoadJson<MotionCardSettingsDocument>(machineId, "HardwareConfig/MotionCards.json");
            ConnectCoreAsync(settings, CancellationToken.None, true).GetAwaiter().GetResult();
        }

        /// <summary>安全停止后释放 SDK，失败时保留当前实例供重试。</summary>
        public async Task DisconnectAsync(CancellationToken cancellationToken)
        {
            await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (card == null) return;
                await card.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                card = null;
                connectionPublished = false;
                axes = Array.Empty<AxisHardwareDefinition>();
                inputs = Array.Empty<DigitalIoHardwareDefinition>();
                outputs = Array.Empty<DigitalIoHardwareDefinition>();
            }
            finally
            {
                lifecycleGate.Release();
            }
        }

        /// <summary>完成旧会话收尾后重新读取映射并连接。</summary>
        public async Task ReconnectAsync(MotionCardSettingsDocument settings, CancellationToken cancellationToken)
        {
            await DisconnectAsync(cancellationToken).ConfigureAwait(false);
            await ConnectAsync(settings, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>尚未提供整组参数读回，不用本地配置伪装控制器反馈。</summary>
        public Task<AxisMappingCardParameters> ReadAxisParametersAsync(int axisNumber, CancellationToken cancellationToken)
        {
            throw new NotSupportedException("雷赛控制器整组轴参数读取尚未接入。");
        }

        /// <summary>读取已保存的设备工程回零模式清单；模式含义由对应驱动器与设备工程确定。</summary>
        public IReadOnlyList<AxisHomeModeOption> GetSupportedHomeModes(MotionCardSelectionOption motionCard, int axisNumber)
        {
            if (motionCard == null || motionCard.VendorCode != "雷赛" || motionCard.CardTypeCode != "总线型"
                || motionCard.AdapterType != "Leadshine" || axisNumber < 0)
                return Array.Empty<AxisHomeModeOption>();
            string root = store.GetMachineDirectory(machineId);
            string selectionPath = Path.Combine(root, "HardwareConfig", "MotionCards.json");
            if (!File.Exists(selectionPath)) return Array.Empty<AxisHomeModeOption>();
            MotionCardSettingsDocument selection = store.LoadJson<MotionCardSettingsDocument>(machineId, "HardwareConfig/MotionCards.json");
            if (selection == null || selection.MotionCards == null || selection.MotionCards.Count != 1 || selection.MotionCards[0] == null)
                return Array.Empty<AxisHomeModeOption>();
            string path = selection.MotionCards[0].ConnectionConfigurationFile;
            if (string.IsNullOrWhiteSpace(path) || !path.Replace('\\', '/').StartsWith("HardwareConfig/", StringComparison.Ordinal)
                || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                return Array.Empty<AxisHomeModeOption>();
            string fullPath = Path.Combine(root, path.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath)) return Array.Empty<AxisHomeModeOption>();
            LeadshineBusConfiguration config = store.LoadJson<LeadshineBusConfiguration>(machineId, path);
            if (config == null || config.SchemaVersion != 1 || config.SupportedHomeModes == null
                || config.SupportedHomeModes.Any(mode => mode < 0 || mode > ushort.MaxValue)
                || config.SupportedHomeModes.Distinct().Count() != config.SupportedHomeModes.Count)
                return Array.Empty<AxisHomeModeOption>();
            return config.SupportedHomeModes.Select(mode => new AxisHomeModeOption
            {
                ModeNumber = mode,
                DisplayNameResourceKey = "雷赛回零模式" + mode + "名称",
                DescriptionResourceKey = "雷赛回零模式" + mode + "说明"
            }).ToList().AsReadOnly();
        }
    }

    /// <summary>设备工程中雷赛总线连接配置，缺省值不得替代显式配置。</summary>
    internal sealed class LeadshineBusConfiguration
    {
        /// <summary>配置文件版本，当前要求 1。</summary>
        public int SchemaVersion { get; set; }
        /// <summary>LTDMC 卡号。</summary>
        public ushort? CardNumber { get; set; }
        /// <summary>EtherCAT 总线端口号。</summary>
        public ushort? BusPort { get; set; }
        /// <summary>按所用驱动器明确登记的可选择回零模式编号。</summary>
        public List<int> SupportedHomeModes { get; set; }
        /// <summary>每个逻辑轴的雷赛专属参数。</summary>
        public List<LeadshineBusAxisConfiguration> Axes { get; set; }
    }

    /// <summary>单个轴需要单独配置的雷赛参数。</summary>
    internal sealed class LeadshineBusAxisConfiguration
    {
        /// <summary>与 AxisParameters 轴名称一致的逻辑名称。</summary>
        public string Name { get; set; }
        /// <summary>回零偏移，单位为该轴工程单位。</summary>
        public double? HomeOffset { get; set; }
        /// <summary>与控制器读取结果核对的 EtherCAT 从站地址。</summary>
        public ushort? SlaveAddress { get; set; }
        /// <summary>与控制器读取结果核对的 EtherCAT 轴子地址。</summary>
        public ushort? SubAddress { get; set; }
    }
}
