using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Adapter.MotionCard.Googol.Gen;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.Framework.Wpf.Configuration;

namespace MotionControl.Host.Wpf
{
    /// <summary>按设备工程显式映射组装固高 GEN EtherCAT 控制卡。</summary>
    public sealed class GenAxisMappingCardConnection : IMotionCardHostConnection, IOperatorCheckedControllerConnection
    {
        /// <summary>本连接器选择的 SDK 家族，不代表已经验证厂商卡型。</summary>
        private static readonly IReadOnlyList<MotionCardSelectionOption> CardOptions =
            new List<MotionCardSelectionOption>
            {
                new MotionCardSelectionOption
                {
                    VendorCode = "固高", VendorDisplayResourceKey = "厂商固高",
                    CardTypeCode = "总线型", CardTypeDisplayResourceKey = "总线型",
                    AdapterType = "GoogolGen", SupportedAxisCounts = Array.AsReadOnly(new[] { 8, 16, 32, 64 }),
                    DefaultAxisCount = 32
                }
            }.AsReadOnly();

        /// <summary>单机配置存储。</summary>
        private readonly MachineConfigurationStore store;
        /// <summary>当前设备配置标识。</summary>
        private readonly string machineId;
        /// <summary>连接和断开串行门禁。</summary>
        private readonly SemaphoreSlim lifecycleGate = new SemaphoreSlim(1, 1);
        /// <summary>已创建的卡实例；失败清理未完成时保留。</summary>
        private volatile GenMotionCard card;
        /// <summary>轴反馈已核验并向 Host 发布时为真。</summary>
        private volatile bool published;
        /// <summary>成功连接后的轴映射。</summary>
        private IReadOnlyList<AxisHardwareDefinition> axes = Array.Empty<AxisHardwareDefinition>();
        /// <summary>成功连接后的逻辑输入映射。</summary>
        private IReadOnlyList<DigitalIoHardwareDefinition> inputs = Array.Empty<DigitalIoHardwareDefinition>();
        /// <summary>成功连接后的逻辑输出映射。</summary>
        private IReadOnlyList<DigitalIoHardwareDefinition> outputs = Array.Empty<DigitalIoHardwareDefinition>();

        /// <summary>绑定设备配置目录，构造时不连接 SDK。</summary>
        public GenAxisMappingCardConnection(MachineConfigurationStore store, string machineId)
        {
            this.store = store ?? throw new ArgumentNullException(nameof(store));
            if (string.IsNullOrWhiteSpace(machineId)) throw new ArgumentException("设备编号不能为空。", nameof(machineId));
            this.machineId = machineId;
        }

        /// <summary>此连接器提供的固高 GEN 卡选项。</summary>
        public IReadOnlyList<MotionCardSelectionOption> SupportedMotionCards { get { return CardOptions; } }
        /// <summary>只有会话和轴反馈均通过检查后才发布连接。</summary>
        public bool IsConnected { get { var current = card; return published && current != null && current.IsConnected && !current.HasPendingCleanup; } }
        /// <summary>连接失败且会话尚未安全清理时保持为真。</summary>
        public bool HasPendingCleanup { get { var current = card; return current != null && (current.HasPendingCleanup || !published); } }
        /// <summary>SDK 家族名称，不推断卡型号。</summary>
        public string ActualControllerType { get { return IsConnected ? "Googol GEN" : string.Empty; } }
        /// <summary>固件版本读取尚未接入。</summary>
        public string ActualControllerVersion { get { return string.Empty; } }
        /// <summary>成功发布的卡实例。</summary>
        public IMotionCard ConnectedMotionCard { get { return IsConnected ? card : null; } }
        /// <summary>成功发布的逻辑 IO 入口。</summary>
        public ILogicalIo ConnectedLogicalIo { get { return IsConnected ? card : null; } }
        /// <summary>成功连接后的轴映射。</summary>
        public IReadOnlyList<AxisHardwareDefinition> AxisHardwareDefinitions { get { return axes; } }
        /// <summary>成功连接后的逻辑输入映射。</summary>
        public IReadOnlyList<DigitalIoHardwareDefinition> DigitalInputs { get { return inputs; } }
        /// <summary>成功连接后发布输出映射，未知会话不提供输出入口。</summary>
        public IReadOnlyList<DigitalIoHardwareDefinition> DigitalOutputs
        {
            get { return IsConnected ? outputs : Array.Empty<DigitalIoHardwareDefinition>(); }
        }

        /// <summary>在工程配置门禁和连接门禁下装载并连接卡。</summary>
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

        /// <summary>校验配置并连接；失败时保留未清理的原会话。</summary>
        private async Task ConnectCoreAsync(MotionCardSettingsDocument settings, CancellationToken cancellationToken, bool validateOnly = false, Action checkOperator = null)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));
            if (card != null)
            {
                if (IsConnected) return;
                throw new InvalidOperationException("固高 GEN 上次 SDK 会话尚未安全清理，不能覆盖原会话。");
            }
            if (settings.SchemaVersion != 1 || settings.MotionCards == null || settings.MotionCards.Count != 1 || settings.MotionCards[0] == null)
                throw new InvalidOperationException("固高 GEN 后端要求一张已配置运动卡。");
            var selection = settings.MotionCards[0];
            if (settings.MotionCardVendor != "固高" || settings.MotionCardType != "总线型"
                || selection.AdapterType != "GoogolGen" || string.IsNullOrWhiteSpace(selection.ControllerId))
                throw new InvalidOperationException("运动卡映射与固高 GEN 总线后端不一致。");
            if (settings.AxisCount < 1 || settings.AxisCount > 64)
                throw new InvalidOperationException("轴映射页面通道数量必须在 1 至 64 之间。");
            GenHostConfiguration config = LoadConfiguration(selection.ConnectionConfigurationFile);
            AxisMappingConfigurationDocument axisDocument = store.LoadJson<AxisMappingConfigurationDocument>(machineId, "HardwareConfig/AxisParameters.json");
            if (axisDocument == null || axisDocument.SchemaVersion != 1 || axisDocument.Axes == null)
                throw new InvalidOperationException("固高 GEN 轴映射配置无效。");
            var runtimeAxes = new List<AxisHardwareDefinition>();
            var genAxes = new List<GenAxisConfiguration>();
            foreach (var entry in axisDocument.Axes)
            {
                if (entry == null) throw new InvalidOperationException("轴映射包含空记录。");
                if (!entry.IsConfigured) continue;
                if (!string.Equals(entry.ControllerId, selection.ControllerId, StringComparison.OrdinalIgnoreCase)
                    || entry.AxisNumber < 0 || entry.AxisNumber >= settings.AxisCount)
                    throw new InvalidOperationException("轴 '" + entry.Name + "' 不属于当前卡或页面通道越界。");
                if (!entry.UnitsPerEngineeringUnit.HasValue || !entry.MinimumPosition.HasValue || !entry.MaximumPosition.HasValue
                    || !entry.SoftLimitEnabled.HasValue || !entry.ManualSpeed.HasValue)
                    throw new InvalidOperationException("轴 '" + entry.Name + "' 的反馈当量、行程、软限位或手动速度未配置。");
                GenHostAxisConfiguration[] matches = config.Axes.Where(item => item != null
                    && string.Equals(item.Name, entry.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1) throw new InvalidOperationException("固高 GEN 轴 '" + entry.Name + "' 未找到唯一的专属轴配置。");
                GenHostAxisConfiguration itemConfig = matches[0];
                if (!itemConfig.AxisNumber.HasValue || !itemConfig.ProfileNumber.HasValue
                    || !itemConfig.ProfileUnitsPerEngineeringUnit.HasValue || !itemConfig.DriveEncoderUnitsPerEngineeringUnit.HasValue
                    || !itemConfig.HomingConfigured.HasValue)
                    throw new InvalidOperationException("固高 GEN 轴 '" + entry.Name + "' 缺少实际轴号、规划器、当量或回零配置标志。");
                if (itemConfig.AxisNumber.Value != entry.AxisNumber)
                    throw new InvalidOperationException("固高 GEN 轴 '" + entry.Name + "' 的轴映射页面通道与专属配置中的实际轴号不一致，拒绝连接。");
                if (itemConfig.ProfileNumber.Value < 1 || itemConfig.ProfileNumber.Value > 64
                    || !IsPositive(itemConfig.ProfileUnitsPerEngineeringUnit.Value)
                    || !IsPositive(itemConfig.DriveEncoderUnitsPerEngineeringUnit.Value)
                    || !IsPositive(entry.UnitsPerEngineeringUnit.Value)
                    || !IsPositive(entry.ManualSpeed.Value)
                    || !IsPositive(entry.PositionTolerance ?? AxisHardwareDefinition.DefaultPositionTolerance)
                    || double.IsNaN(entry.MinimumPosition.Value) || double.IsInfinity(entry.MinimumPosition.Value)
                    || double.IsNaN(entry.MaximumPosition.Value) || double.IsInfinity(entry.MaximumPosition.Value)
                    || entry.MinimumPosition.Value >= entry.MaximumPosition.Value)
                    throw new InvalidOperationException("固高 GEN 轴 '" + entry.Name + "' 的规划器、当量、速度、容差或行程无效。");
                if (itemConfig.HomingConfigured.Value && (!itemConfig.HomingMethod.HasValue || !itemConfig.HomingSpeedHigh.HasValue
                    || !itemConfig.HomingSpeedLow.HasValue || !itemConfig.HomingAcceleration.HasValue
                    || !itemConfig.HomingOffset.HasValue || !itemConfig.HomingProbeFunction.HasValue))
                    throw new InvalidOperationException("固高 GEN 轴 '" + entry.Name + "' 的驱动器回零参数不完整。");
                if (itemConfig.HomingConfigured.Value && (itemConfig.HomingMethod.Value == 0
                    || !config.SupportedHomeModes.Contains(itemConfig.HomingMethod.Value)
                    || !IsPositive(itemConfig.HomingSpeedHigh.Value) || !IsPositive(itemConfig.HomingSpeedLow.Value)
                    || !IsPositive(itemConfig.HomingAcceleration.Value)))
                    throw new InvalidOperationException("固高 GEN 轴 '" + entry.Name + "' 的回零方式或速度参数无效。");
                var runtimeAxis = new AxisHardwareDefinition
                {
                    ControllerId = entry.ControllerId, Name = entry.Name, AxisNumber = entry.AxisNumber,
                    EngineeringUnit = entry.EngineeringUnit, MinimumPosition = entry.MinimumPosition.Value,
                    MaximumPosition = entry.MaximumPosition.Value, SoftLimitEnabled = entry.SoftLimitEnabled,
                    ManualSpeed = entry.ManualSpeed.Value,
                    ManualAcceleration = entry.HomeAcceleration.GetValueOrDefault(),
                    ManualDeceleration = entry.HomeDeceleration.GetValueOrDefault(),
                    PositionTolerance = entry.PositionTolerance ?? AxisHardwareDefinition.DefaultPositionTolerance
                };
                var physicalAxis = new AxisHardwareDefinition
                {
                    ControllerId = runtimeAxis.ControllerId, Name = runtimeAxis.Name, AxisNumber = itemConfig.AxisNumber.Value,
                    EngineeringUnit = runtimeAxis.EngineeringUnit, MinimumPosition = runtimeAxis.MinimumPosition,
                    MaximumPosition = runtimeAxis.MaximumPosition, SoftLimitEnabled = runtimeAxis.SoftLimitEnabled,
                    ManualSpeed = runtimeAxis.ManualSpeed, ManualAcceleration = runtimeAxis.ManualAcceleration,
                    ManualDeceleration = runtimeAxis.ManualDeceleration, PositionTolerance = runtimeAxis.PositionTolerance
                };
                runtimeAxes.Add(runtimeAxis);
                genAxes.Add(new GenAxisConfiguration
                {
                    Axis = physicalAxis, PositionUnitsPerEngineeringUnit = entry.UnitsPerEngineeringUnit.Value,
                    ProfileNumber = itemConfig.ProfileNumber.Value,
                    ProfileUnitsPerEngineeringUnit = itemConfig.ProfileUnitsPerEngineeringUnit.Value,
                    DriveEncoderUnitsPerEngineeringUnit = itemConfig.DriveEncoderUnitsPerEngineeringUnit.Value,
                    HomingConfigured = itemConfig.HomingConfigured.Value,
                    HomingMethod = itemConfig.HomingMethod.GetValueOrDefault(),
                    HomingSpeedHigh = itemConfig.HomingSpeedHigh.GetValueOrDefault(),
                    HomingSpeedLow = itemConfig.HomingSpeedLow.GetValueOrDefault(),
                    HomingAcceleration = itemConfig.HomingAcceleration.GetValueOrDefault(),
                    HomingOffset = itemConfig.HomingOffset.GetValueOrDefault(),
                    HomingProbeFunction = itemConfig.HomingProbeFunction.GetValueOrDefault()
                });
            }
            if (config.Axes.Any(item => item == null || string.IsNullOrWhiteSpace(item.Name)
                || !runtimeAxes.Any(axis => string.Equals(axis.Name, item.Name, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException("固高 GEN 配置包含未映射或无效的轴。");
            IoMappingConfigurationDocument io = store.LoadJson<IoMappingConfigurationDocument>(machineId, "HardwareConfig/IoMapping.json");
            if (io == null || io.SchemaVersion != 1 || io.DigitalInputs == null || io.DigitalOutputs == null)
                throw new InvalidOperationException("固高 GEN 的 IO 映射无效。");
            var genInputs = new List<GenInputConfiguration>();
            foreach (var input in io.DigitalInputs)
            {
                if (input == null || string.IsNullOrWhiteSpace(input.Name)
                    || !string.Equals(input.ControllerId, selection.ControllerId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("固高 GEN 输入名称或所属控制卡无效。");
                GenHostInputConfiguration[] matches = config.Inputs.Where(item => item != null
                    && string.Equals(item.Name, input.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length != 1 || !matches[0].Slave.HasValue || !matches[0].ByteOffset.HasValue || !matches[0].Bit.HasValue)
                    throw new InvalidOperationException("固高 GEN 输入 '" + input.Name + "' 缺少唯一的从站、字节偏移或位号。");
                genInputs.Add(new GenInputConfiguration
                {
                    Name = input.Name, Slave = matches[0].Slave.Value, ByteOffset = matches[0].ByteOffset.Value,
                    Bit = matches[0].Bit.Value, ActiveHigh = input.ActiveHigh
                });
            }
            if (config.Inputs.Any(item => item == null || string.IsNullOrWhiteSpace(item.Name)
                || !io.DigitalInputs.Any(input => string.Equals(input.Name, item.Name, StringComparison.OrdinalIgnoreCase))))
                throw new InvalidOperationException("固高 GEN 配置包含未映射或无效的输入。");
            var nextAxes = runtimeAxes.AsReadOnly();
            var nextInputs = io.DigitalInputs.ToList().AsReadOnly();
            var nextOutputs = io.DigitalOutputs.ToList().AsReadOnly();
            IReadOnlyList<GenOutputConfiguration> genOutputs = LoadOutputMappings(selection.ControllerId, nextOutputs, config.Outputs);
            var candidate = new GenMotionCard(selection.ControllerId, config.Channel.Value, config.Parameter.Value,
                config.Core.Value, genAxes, genInputs, genOutputs);
            if (validateOnly) return;
            checkOperator?.Invoke();
            card = candidate;
            try
            {
                await card.ConnectAsync(cancellationToken).ConfigureAwait(false);
                foreach (IAxis axis in card.Axes)
                {
                    AxisStatus status = await axis.ReadStatusAsync(cancellationToken).ConfigureAwait(false);
                    if (status == null || !status.HasStoppedMotionFeedback())
                        throw new InvalidOperationException("固高 GEN 轴 '" + axis.Name + "' 未确认停稳，不能接管。");
                }
                foreach (GenOutputConfiguration output in genOutputs)
                {
                    await card.ReadOutputAsync(output.Name, cancellationToken).ConfigureAwait(false);
                }
                axes = nextAxes;
                inputs = nextInputs;
                outputs = nextOutputs;
                published = true;
            }
            catch (Exception connectError)
            {
                GenMotionCard failedCard = card;
                try
                {
                    if (failedCard.IsConnected || failedCard.HasPendingCleanup)
                        await failedCard.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
                    if (!failedCard.IsConnected && !failedCard.HasPendingCleanup) card = null;
                }
                catch (Exception cleanupError)
                {
                    throw new AggregateException("固高 GEN 连接失败且安全收尾未完成，已保留原会话。", connectError, cleanupError);
                }
                throw;
            }
        }

        /// <summary>将逻辑输出与专属配置中的 PDO 地址逐项匹配，不根据逻辑通道推算偏移。</summary>
        private static IReadOnlyList<GenOutputConfiguration> LoadOutputMappings(string controllerId,
            IReadOnlyList<DigitalIoHardwareDefinition> definitions, List<GenHostOutputConfiguration> configuredOutputs)
        {
            var mappings = new Dictionary<string, GenHostOutputConfiguration>(StringComparer.OrdinalIgnoreCase);
            foreach (var mapping in configuredOutputs ?? Enumerable.Empty<GenHostOutputConfiguration>())
            {
                if (mapping == null || string.IsNullOrWhiteSpace(mapping.Name) || !mapping.PdoByteOffset.HasValue
                    || !mapping.Bit.HasValue || mapping.Bit.Value > 7 || mappings.ContainsKey(mapping.Name))
                    throw new InvalidOperationException("固高 GEN 输出 PDO 映射缺少名称、字节偏移或有效位号，或名称重复。");
                mappings.Add(mapping.Name, mapping);
            }

            var result = new List<GenOutputConfiguration>();
            foreach (var definition in definitions)
            {
                if (definition == null || string.IsNullOrWhiteSpace(definition.Name)
                    || !string.Equals(definition.ControllerId, controllerId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("固高 GEN 输出名称或所属控制卡无效。");
                if (!mappings.TryGetValue(definition.Name, out GenHostOutputConfiguration mapping))
                    throw new InvalidOperationException("固高 GEN 输出 '" + definition.Name + "' 缺少唯一的 PDO 地址。");
                mappings.Remove(definition.Name);
                result.Add(new GenOutputConfiguration
                {
                    Name = definition.Name,
                    PdoByteOffset = mapping.PdoByteOffset.Value,
                    Bit = mapping.Bit.Value,
                    ActiveHigh = definition.ActiveHigh
                });
            }
            if (mappings.Count != 0)
                throw new InvalidOperationException("固高 GEN 配置包含未在 IO 映射中登记的 PDO 输出。");
            return result.AsReadOnly();
        }

        /// <summary>脱离 SDK 校验工程中的 GEN 连接和映射配置。</summary>
        internal void ValidateConfiguration()
        {
            var settings = store.LoadJson<MotionCardSettingsDocument>(machineId, "HardwareConfig/MotionCards.json");
            ConnectCoreAsync(settings, CancellationToken.None, true).GetAwaiter().GetResult();
        }

        /// <summary>判断设备配置中的参数是否为有限正数。</summary>
        private static bool IsPositive(double value)
        {
            return value > 0 && !double.IsNaN(value) && !double.IsInfinity(value);
        }

        /// <summary>仅从已指定的硬件配置 JSON 读取 GEN 专属参数。</summary>
        private GenHostConfiguration LoadConfiguration(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !path.Replace('\\', '/').StartsWith("HardwareConfig/", StringComparison.Ordinal)
                || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("固高 GEN 连接配置须显式指定 HardwareConfig 下的 JSON 文件。");
            var config = store.LoadJson<GenHostConfiguration>(machineId, path);
            if (config == null || config.SchemaVersion != 1 || !config.Channel.HasValue || !config.Parameter.HasValue
                || !config.Core.HasValue || config.Axes == null || config.Inputs == null || config.SupportedHomeModes == null
                || config.SupportedHomeModes.Any(mode => mode == 0))
                throw new InvalidOperationException("固高 GEN 连接配置缺少版本、通道、参数、内核、轴、输入或回零模式清单。");
            return config;
        }

        /// <summary>安全关闭当前原会话，失败时保留连接器和配置以供处理。</summary>
        public async Task DisconnectAsync(CancellationToken cancellationToken)
        {
            await lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (card == null) return;
                await card.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                card = null;
                published = false;
                axes = Array.Empty<AxisHardwareDefinition>();
                inputs = Array.Empty<DigitalIoHardwareDefinition>();
                outputs = Array.Empty<DigitalIoHardwareDefinition>();
            }
            finally { lifecycleGate.Release(); }
        }

        /// <summary>完成原会话安全收尾后重读配置连接。</summary>
        public async Task ReconnectAsync(MotionCardSettingsDocument settings, CancellationToken cancellationToken)
        {
            await DisconnectAsync(cancellationToken).ConfigureAwait(false);
            await ConnectAsync(settings, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>GEN 整组轴参数回读尚未接入。</summary>
        public Task<AxisMappingCardParameters> ReadAxisParametersAsync(int axisNumber, CancellationToken cancellationToken)
        {
            throw new NotSupportedException("固高 GEN 整组轴参数回读尚未接入。");
        }

        /// <summary>回零方式由设备的驱动器配置决定，当前页面不推断厂商默认值。</summary>
        public IReadOnlyList<AxisHomeModeOption> GetSupportedHomeModes(MotionCardSelectionOption motionCard, int axisNumber)
        {
            return Array.Empty<AxisHomeModeOption>();
        }
    }

    /// <summary>GEN 专属硬件 JSON 内容。</summary>
    internal sealed class GenHostConfiguration
    {
        /// <summary>格式版本，当前为 1。</summary>
        public int SchemaVersion { get; set; }
        /// <summary>GTN_Open 的通道号，必须显式提供。</summary>
        public short? Channel { get; set; }
        /// <summary>GTN_Open 的打开参数，必须显式提供。</summary>
        public short? Parameter { get; set; }
        /// <summary>GEN 内核编号，必须显式提供。</summary>
        public short? Core { get; set; }
        /// <summary>设备工程允许使用的驱动器回零模式。</summary>
        public List<short> SupportedHomeModes { get; set; }
        /// <summary>轴的 GEN 实际编号、规划器和驱动器参数。</summary>
        public List<GenHostAxisConfiguration> Axes { get; set; }
        /// <summary>输入名称到从站、字节和位号的映射。</summary>
        public List<GenHostInputConfiguration> Inputs { get; set; }
        /// <summary>逻辑输出到 PDO 字节与位号的映射，无输出的旧工程可省略。</summary>
        public List<GenHostOutputConfiguration> Outputs { get; set; }
    }

    /// <summary>单个逻辑轴的 GEN 实际轴号和驱动器回零参数。</summary>
    internal sealed class GenHostAxisConfiguration
    {
        /// <summary>轴映射中的逻辑名称。</summary>
        public string Name { get; set; }
        /// <summary>GEN SDK 的实际轴号，显式填写，不由页面通道推导。</summary>
        public int? AxisNumber { get; set; }
        /// <summary>与当前轴对应的全局规划器编号。</summary>
        public short? ProfileNumber { get; set; }
        /// <summary>一个工程单位对应的规划器脉冲数。</summary>
        public double? ProfileUnitsPerEngineeringUnit { get; set; }
        /// <summary>驱动器 6064h 的一个工程单位对应的原始计数。</summary>
        public double? DriveEncoderUnitsPerEngineeringUnit { get; set; }
        /// <summary>是否已明确配置驱动器回零。</summary>
        public bool? HomingConfigured { get; set; }
        /// <summary>驱动器实际支持的回零模式。</summary>
        public short? HomingMethod { get; set; }
        /// <summary>驱动器回零高速，单位由驱动器决定。</summary>
        public double? HomingSpeedHigh { get; set; }
        /// <summary>驱动器回零低速，单位由驱动器决定。</summary>
        public double? HomingSpeedLow { get; set; }
        /// <summary>驱动器回零加速度，单位由驱动器决定。</summary>
        public double? HomingAcceleration { get; set; }
        /// <summary>驱动器回零偏移，单位由驱动器决定。</summary>
        public int? HomingOffset { get; set; }
        /// <summary>驱动器探针功能设置。</summary>
        public ushort? HomingProbeFunction { get; set; }
    }

    /// <summary>单个逻辑输入的 EtherCAT 从站及位映射。</summary>
    internal sealed class GenHostInputConfiguration
    {
        /// <summary>IO 映射中的逻辑名称。</summary>
        public string Name { get; set; }
        /// <summary>EtherCAT 从站编号。</summary>
        public ushort? Slave { get; set; }
        /// <summary>从站输入 PDO 字节偏移。</summary>
        public ushort? ByteOffset { get; set; }
        /// <summary>字节中的位号。</summary>
        public byte? Bit { get; set; }
    }

    /// <summary>逻辑输出在控制器输出 PDO 映像中的地址。</summary>
    internal sealed class GenHostOutputConfiguration
    {
        /// <summary>IO 映射中的逻辑名称。</summary>
        public string Name { get; set; }
        /// <summary>由实际输出 PDO 映射确认的字节偏移。</summary>
        public ushort? PdoByteOffset { get; set; }
        /// <summary>字节中的位号，从 0 到 7。</summary>
        public byte? Bit { get; set; }
    }
}
