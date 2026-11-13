using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.VendorApi.Googol.Gen;

namespace MotionControl.Adapter.MotionCard.Googol.Gen
{
    /// <summary>固高 GEN EtherCAT SDK 的单进程控制卡连接与轴反馈。</summary>
    public sealed class GenMotionCard : IMotionCard, ILogicalIo
    {
        /// <summary>GEN SDK 的打开和关闭是进程级操作，用锁防止互相关闭。</summary>
        private static readonly object SessionLock = new object();
        /// <summary>当前持有 GEN SDK 会话的卡。</summary>
        private static GenMotionCard _owner;
        /// <summary>SDK 使用的连接通道。</summary>
        private readonly short _channel;
        /// <summary>SDK 打开连接的参数。</summary>
        private readonly short _parameter;
        /// <summary>使用的控制器内核编号。</summary>
        private readonly short _core;
        /// <summary>已绑定的逻辑轴。</summary>
        private readonly ReadOnlyCollection<IAxis> _axes;
        /// <summary>按逻辑名称访问的 EtherCAT 从站输入。</summary>
        private readonly Dictionary<string, GenInputConfiguration> _inputs;
        /// <summary>按逻辑名称访问的输出 PDO 位配置快照。</summary>
        private readonly Dictionary<string, GenOutputConfiguration> _outputs;
        /// <summary>本实例是否持有已建立的连接。</summary>
        private bool _connected;
        /// <summary>连接失败后 SDK 关闭失败时保留未确认会话。</summary>
        private bool _closePending;

        /// <summary>创建不使用数字输出的 GEN 控制卡，保留既有调用入口。</summary>
        public GenMotionCard(string controllerId, short channel, short parameter, short core,
            IEnumerable<GenAxisConfiguration> axes, IEnumerable<GenInputConfiguration> inputs = null)
            : this(controllerId, channel, parameter, core, axes, inputs, null)
        {
        }

        /// <summary>创建固高 GEN 控制卡，轴、反馈比例和输出 PDO 地址来自设备配置。</summary>
        public GenMotionCard(string controllerId, short channel, short parameter, short core,
            IEnumerable<GenAxisConfiguration> axes, IEnumerable<GenInputConfiguration> inputs,
            IEnumerable<GenOutputConfiguration> outputs)
        {
            if (string.IsNullOrWhiteSpace(controllerId)) throw new ArgumentException("控制卡标识不能为空。", nameof(controllerId));
            if (core <= 0) throw new ArgumentOutOfRangeException(nameof(core), "固高 GEN 内核编号必须为正数。");
            if (axes == null) throw new ArgumentNullException(nameof(axes));
            ControllerId = controllerId;
            _channel = channel;
            _parameter = parameter;
            _core = core;
            var definitions = axes.ToList();
            if (definitions.Count == 0) throw new InvalidOperationException("固高 GEN 控制卡没有配置轴，无法确认安全断开。");
            foreach (var axis in definitions)
            {
                if (axis == null) throw new InvalidOperationException("固高 GEN 轴配置包含空项。");
                axis.Validate();
                if ((axis.Axis.AxisNumber - 1) / 32 + 1 != core)
                    throw new InvalidOperationException("固高 GEN 轴 " + axis.Axis.Name + " 的轴号与内核不匹配。");
                if (!string.Equals(axis.Axis.ControllerId, controllerId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("固高 GEN 轴 " + axis.Axis.Name + " 的控制卡标识不匹配。");
            }
            if (definitions.Select(item => item.Axis.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != definitions.Count
                || definitions.Select(item => item.Axis.AxisNumber).Distinct().Count() != definitions.Count)
                throw new InvalidOperationException("固高 GEN 逻辑轴名称或轴号重复。");
            var configuredProfiles = definitions.Where(item => item.ProfileNumber > 0).ToList();
            if (configuredProfiles.Select(item => item.ProfileNumber).Distinct().Count() != configuredProfiles.Count)
                throw new InvalidOperationException("固高 GEN 规划器不能映射到多根轴。");
            foreach (var axis in configuredProfiles)
            {
                if ((axis.ProfileNumber - 1) / 32 + 1 != core)
                    throw new InvalidOperationException("固高 GEN 轴 " + axis.Axis.Name + " 的规划器编号与内核不匹配。");
            }
            _axes = definitions.Select(item => (IAxis)new GenAxis(this, new GenAxisConfiguration
            {
                Axis = new MotionControl.Framework.Contracts.Configuration.AxisHardwareDefinition
                {
                    Name = item.Axis.Name,
                    ControllerId = item.Axis.ControllerId,
                    AxisNumber = item.Axis.AxisNumber,
                    EngineeringUnit = item.Axis.EngineeringUnit,
                    MinimumPosition = item.Axis.MinimumPosition,
                    MaximumPosition = item.Axis.MaximumPosition,
                    SoftLimitEnabled = item.Axis.SoftLimitEnabled,
                    ManualSpeed = item.Axis.ManualSpeed,
                    ManualAcceleration = item.Axis.ManualAcceleration,
                    ManualDeceleration = item.Axis.ManualDeceleration,
                    PositionTolerance = item.Axis.PositionTolerance
                },
                PositionUnitsPerEngineeringUnit = item.PositionUnitsPerEngineeringUnit,
                ProfileNumber = item.ProfileNumber,
                ProfileUnitsPerEngineeringUnit = item.ProfileUnitsPerEngineeringUnit,
                DriveEncoderUnitsPerEngineeringUnit = item.DriveEncoderUnitsPerEngineeringUnit,
                HomingConfigured = item.HomingConfigured,
                HomingMethod = item.HomingMethod,
                HomingSpeedHigh = item.HomingSpeedHigh,
                HomingSpeedLow = item.HomingSpeedLow,
                HomingAcceleration = item.HomingAcceleration,
                HomingOffset = item.HomingOffset,
                HomingProbeFunction = item.HomingProbeFunction
            })).ToList().AsReadOnly();
            _inputs = new Dictionary<string, GenInputConfiguration>(StringComparer.OrdinalIgnoreCase);
            foreach (var input in inputs ?? Enumerable.Empty<GenInputConfiguration>())
            {
                if (input == null || string.IsNullOrWhiteSpace(input.Name) || input.Bit > 7 || _inputs.ContainsKey(input.Name))
                    throw new InvalidOperationException("固高 GEN 输入名称、位号无效或重复。");
                _inputs.Add(input.Name, new GenInputConfiguration
                {
                    Name = input.Name,
                    Slave = input.Slave,
                    ByteOffset = input.ByteOffset,
                    Bit = input.Bit,
                    ActiveHigh = input.ActiveHigh
                });
            }
            _outputs = new Dictionary<string, GenOutputConfiguration>(StringComparer.OrdinalIgnoreCase);
            var outputBits = new HashSet<int>();
            foreach (var output in outputs ?? Enumerable.Empty<GenOutputConfiguration>())
            {
                if (output == null || string.IsNullOrWhiteSpace(output.Name) || output.Bit > 7 || _outputs.ContainsKey(output.Name))
                    throw new InvalidOperationException("固高 GEN 输出名称或 PDO 位号无效或重复。");
                if (!outputBits.Add(output.PdoByteOffset * 8 + output.Bit))
                    throw new InvalidOperationException("固高 GEN 输出 '" + output.Name + "' 的 PDO 位重复。");
                _outputs.Add(output.Name, new GenOutputConfiguration
                {
                    Name = output.Name,
                    PdoByteOffset = output.PdoByteOffset,
                    Bit = output.Bit,
                    ActiveHigh = output.ActiveHigh
                });
            }
        }

        /// <summary>设备配置中的控制卡标识。</summary>
        public string ControllerId { get; private set; }
        /// <summary>本实例是否持有 SDK 会话，状态读取仍需单独检查总线。</summary>
        public bool IsConnected { get { lock (SessionLock) return _connected && !_closePending; } }
        /// <summary>连接失败后 SDK 关闭未完成，必须保留原实例与会话证据。</summary>
        public bool HasPendingCleanup { get { lock (SessionLock) return _closePending; } }
        /// <summary>连接前后可读取的逻辑轴列表。</summary>
        public IReadOnlyCollection<IAxis> Axes { get { return _axes; } }

        /// <summary>打开 SDK 并确认现有 EtherCAT 总线已就绪，不自动重启或初始化总线。</summary>
        public Task ConnectAsync(CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (SessionLock)
                {
                    if (_closePending) throw new InvalidOperationException("固高 GEN SDK 会话关闭状态未知，禁止重新连接。");
                    if (_connected) return;
                    if (_owner != null) throw new InvalidOperationException("固高 GEN SDK 已被其他控制卡实例持有。");
                    EnsureSafeSessionLifecycle();
                    Check(GenNative.GTN_Open(_channel, _parameter), "打开控制器");
                    _owner = this;
                    try
                    {
                        short ready;
                        Check(GenNative.GTN_IsEcatReady(_core, out ready), "读取 EtherCAT 总线状态");
                        if (ready != 1) throw new InvalidOperationException("固高 GEN 卡 " + ControllerId + " 总线未确认就绪，状态：" + ready);
                        cancellationToken.ThrowIfCancellationRequested();
                        _connected = true;
                    }
                    catch (Exception error)
                    {
                        try
                        {
                            Check(GenNative.GTN_Close(), "连接失败后关闭控制器");
                        }
                        catch (Exception closeError)
                        {
                            _closePending = true;
                            throw new AggregateException("固高 GEN 连接失败且 SDK 会话关闭失败，状态待确认。", error, closeError);
                        }
                        _owner = null;
                        throw;
                    }
                }
            }, cancellationToken);
        }

        /// <summary>SDK 全局关闭影响未映射轴，无法核对所有内核与轴的停稳时不得打开会话。</summary>
        private static void EnsureSafeSessionLifecycle()
        {
            throw new NotSupportedException("固高 GEN 尚无法核验 GTN_Close 涉及的所有内核及轴均已停稳，禁止连接。");
        }

        /// <summary>逐轴确认停稳后关闭进程内 SDK 会话；状态读取失败时保留会话。</summary>
        public Task DisconnectAsync(CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                lock (SessionLock)
                {
                    if (_closePending) throw new InvalidOperationException("固高 GEN SDK 关闭失败，控制器会话状态未确认。");
                    if (!_connected) return;
                    foreach (GenAxis axis in _axes)
                    {
                        if (axis.IsActionInFlight)
                            throw new InvalidOperationException("固高 GEN 轴 " + axis.Name + " 的命令仍在执行或收尾，拒绝断开。");
                        if (!ReadStatus(axis.Configuration).HasStoppedMotionFeedback())
                            throw new InvalidOperationException("固高 GEN 轴 " + axis.Name + " 未确认停稳，拒绝断开。");
                    }
                    try { Check(GenNative.GTN_Close(), "关闭控制器"); }
                    catch
                    {
                        _closePending = true;
                        throw;
                    }
                    foreach (GenAxis axis in _axes) axis.ClearHomed();
                    _connected = false;
                    _owner = null;
                }
            }, cancellationToken);
        }

        /// <summary>在 SDK 锁内读取真实状态和位置、速度；错误保留轴名和原始错误码。</summary>
        internal AxisStatus ReadStatus(GenAxisConfiguration configuration, bool homed = false)
        {
            lock (SessionLock)
            {
                if (!_connected || _closePending || !ReferenceEquals(_owner, this)) throw new InvalidOperationException("固高 GEN 卡 " + ControllerId + " 未连接或会话状态未知。");
                short ready;
                Check(GenNative.GTN_IsEcatReady(_core, out ready), "读取总线状态");
                if (ready != 1) throw new InvalidOperationException("固高 GEN 卡 " + ControllerId + " 总线未就绪，状态：" + ready);
                short axis = checked((short)configuration.Axis.AxisNumber);
                int bits;
                uint clock;
                Check(GenNative.GetSingleAxisStatus(_core, axis, out bits, out clock), "读取轴状态 " + configuration.Axis.Name);
                double position;
                Check(GenNative.GetSingleAxisEncoderPosition(_core, axis, out position, out clock), "读取轴位置 " + configuration.Axis.Name);
                double velocity;
                Check(GenNative.GetSingleAxisEncoderVelocity(_core, axis, out velocity, out clock), "读取轴速度 " + configuration.Axis.Name);
                if (double.IsNaN(position) || double.IsInfinity(position) || double.IsNaN(velocity) || double.IsInfinity(velocity))
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 反馈无效。");
                double scale = configuration.PositionUnitsPerEngineeringUnit;
                // GEN 状态位 5/6 合并表示同方向的硬限位或软限位，触发时不能判断具体来源。
                const int alarms = (1 << 1) | (1 << 4) | (1 << 5) | (1 << 6) | (1 << 7) | (1 << 8);
                bool fault = (bits & alarms) != 0;
                bool positiveLimit = (bits & (1 << 5)) != 0;
                bool negativeLimit = (bits & (1 << 6)) != 0;
                return new AxisStatus(position / scale, velocity * 1000 / scale,
                    (bits & (1 << 9)) != 0, (bits & (1 << 10)) != 0, homed,
                    positiveLimit ? (bool?)null : false, negativeLimit ? (bool?)null : false,
                    positiveLimit ? (bool?)null : false, negativeLimit ? (bool?)null : false,
                    fault, fault ? "固高 GEN 轴状态报警或限位，原始状态 0x" + bits.ToString("X8") : null,
                    positiveLimit || negativeLimit, limitStatusSource: "GTN_GetSts：硬限位与软限位合并");
            }
        }

        /// <summary>在同一 SDK 锁内重新核对轴状态并下发已配置的 EtherCAT 回零。</summary>
        internal void RequestHome(GenAxisConfiguration configuration, GenAxis owner, long generation)
        {
            lock (SessionLock)
            {
                EnsureProfileBindingVerified(configuration);
                configuration.ValidateHoming();
                AxisStatus state = ReadStatus(configuration);
                if (!state.HasStoppedMotionFeedback() || !state.ServoEnabled || state.AlarmActive
                    || state.PositiveLimitActive != false || state.NegativeLimitActive != false
                    || state.PositiveSoftLimitActive != false || state.NegativeSoftLimitActive != false)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 未满足回零准入条件。");
                short axis = checked((short)configuration.Axis.AxisNumber);
                Check(GenNative.GTN_SetEcatAxisMode(_core, axis, 6), "设置回零模式 " + configuration.Axis.Name);
                Check(GenNative.GTN_SetEcatHomingPrm(_core, axis, configuration.HomingMethod,
                    configuration.HomingSpeedHigh, configuration.HomingSpeedLow, configuration.HomingAcceleration,
                    configuration.HomingOffset, configuration.HomingProbeFunction), "设置回零参数 " + configuration.Axis.Name);
                owner.EnsureNotStoppedSince(generation);
                Check(GenNative.GTN_StartEcatHoming(_core, axis), "启动回零 " + configuration.Axis.Name);
            }
        }

        /// <summary>读取驱动器原始回零状态，返回码异常时拒绝判断成功。</summary>
        internal ushort ReadHomingStatus(GenAxisConfiguration configuration)
        {
            lock (SessionLock)
            {
                if (!_connected || _closePending || !ReferenceEquals(_owner, this))
                    throw new InvalidOperationException("固高 GEN 卡 " + ControllerId + " 未连接。");
                ushort value;
                Check(GenNative.GTN_GetEcatHomingStatus(_core, checked((short)configuration.Axis.AxisNumber), out value),
                    "读取回零状态 " + configuration.Axis.Name);
                return value;
            }
        }
        /// <summary>驱动器回零停稳后对齐规划坐标，再切换 CSP 并核对模式和位置。</summary>
        internal void FinishHome(GenAxisConfiguration configuration)
        {
            lock (SessionLock)
            {
                EnsureProfileBindingVerified(configuration);
                configuration.ValidateProfile();
                AxisStatus before = ReadStatus(configuration);
                if (!before.HasStoppedMotionFeedback() || !before.ServoEnabled || before.AlarmActive)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 回零完成后未确认停稳或伺服状态。");
                int drivePosition;
                short axis = checked((short)configuration.Axis.AxisNumber);
                Check(GenNative.GTN_GetEcatEncPos(_core, axis, out drivePosition), "读取驱动器 6064h 位置 " + configuration.Axis.Name);
                double driveEngineeringPosition = drivePosition / configuration.DriveEncoderUnitsPerEngineeringUnit;
                if (Math.Abs(driveEngineeringPosition - before.Position) > configuration.Axis.PositionTolerance)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 控制器与驱动器实际坐标不一致，拒绝切换模式。");
                double pulse = before.Position * configuration.ProfileUnitsPerEngineeringUnit;
                if (double.IsNaN(pulse) || double.IsInfinity(pulse) || pulse < -1073741824 || pulse > 1073741823)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 回零后的规划位置超出范围。");
                Check(GenNative.GTN_SetPrfPos(_core, configuration.ProfileNumber, checked((int)Math.Round(pulse))),
                    "回零后同步规划坐标 " + configuration.Axis.Name);
                double plannerPosition;
                uint plannerClock;
                Check(GenNative.GetSinglePrfPos(_core, configuration.ProfileNumber, out plannerPosition, out plannerClock),
                    "复核规划坐标 " + configuration.Axis.Name);
                if (double.IsNaN(plannerPosition) || double.IsInfinity(plannerPosition)
                    || Math.Abs(plannerPosition - Math.Round(pulse)) > 0.5)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 回零后的规划坐标未确认。");
                Check(GenNative.GTN_SetEcatAxisMode(_core, axis, 8), "回零后切换 CSP 模式 " + configuration.Axis.Name);
                short mode;
                Check(GenNative.GTN_GetEcatAxisMode(_core, axis, out mode), "复核 CSP 模式 " + configuration.Axis.Name);
                if (mode != 8) throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 的 CSP 模式未确认，实际模式：" + mode);
                AxisStatus after = ReadStatus(configuration);
                if (!after.HasReachedPositionFeedback(before.Position, configuration.Axis.PositionTolerance)
                    || !after.ServoEnabled || after.AlarmActive)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 切换模式后位置或停止状态未确认。");
            }
        }
        /// <summary>检查轴状态和目标范围，设置对应规划器并下发绝对位置。</summary>
        internal void RequestMove(GenAxisConfiguration configuration, bool homed, double target, AxisMotionProfile profile, GenAxis owner, long generation)
        {
            lock (SessionLock)
            {
                EnsureProfileBindingVerified(configuration);
                configuration.ValidateProfile();
                if (!homed) throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 尚未确认回零。");
                AxisStatus state = ReadStatus(configuration);
                if (!state.HasStoppedMotionFeedback() || !state.ServoEnabled || state.AlarmActive
                    || state.PositiveLimitActive != false || state.NegativeLimitActive != false
                    || state.PositiveSoftLimitActive != false || state.NegativeSoftLimitActive != false)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 未满足定位准入条件。");
                if (double.IsNaN(target) || double.IsInfinity(target))
                    throw new ArgumentOutOfRangeException(nameof(target));
                if (!configuration.Axis.SoftLimitEnabled.HasValue)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 的软件限位配置未知。");
                if (configuration.Axis.SoftLimitEnabled.Value
                    && (target < configuration.Axis.MinimumPosition || target > configuration.Axis.MaximumPosition))
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 的目标超出软件限位。");
                double pulse = target * configuration.ProfileUnitsPerEngineeringUnit;
                if (double.IsNaN(pulse) || double.IsInfinity(pulse) || pulse < -1073741824 || pulse > 1073741823)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 的目标超出规划器范围。");
                short driveMode;
                Check(GenNative.GTN_GetEcatAxisMode(_core, checked((short)configuration.Axis.AxisNumber), out driveMode),
                    "读取驱动器模式 " + configuration.Axis.Name);
                if (driveMode != 8)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 未处于 CSP 模式，当前模式：" + driveMode);
                short planner = configuration.ProfileNumber;
                var parameters = new GenNative.TrapParameters
                {
                    Acceleration = profile.Acceleration * configuration.ProfileUnitsPerEngineeringUnit / 1000000,
                    Deceleration = profile.Deceleration * configuration.ProfileUnitsPerEngineeringUnit / 1000000,
                    StartVelocity = 0,
                    SmoothTime = 0
                };
                double velocity = profile.Speed * configuration.ProfileUnitsPerEngineeringUnit / 1000;
                if (double.IsNaN(velocity) || double.IsInfinity(velocity) || velocity <= 0
                    || double.IsNaN(parameters.Acceleration) || double.IsInfinity(parameters.Acceleration) || parameters.Acceleration <= 0
                    || double.IsNaN(parameters.Deceleration) || double.IsInfinity(parameters.Deceleration) || parameters.Deceleration <= 0)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 换算后的运动参数无效。");
                Check(GenNative.GTN_PrfTrap(_core, planner), "设置点位模式 " + configuration.Axis.Name);
                Check(GenNative.GTN_SetTrapPrm(_core, planner, ref parameters), "设置点位曲线 " + configuration.Axis.Name);
                Check(GenNative.GTN_SetVel(_core, planner, velocity),
                    "设置点位速度 " + configuration.Axis.Name);
                Check(GenNative.GTN_SetPos(_core, planner, checked((int)Math.Round(pulse))), "设置目标位置 " + configuration.Axis.Name);
                state = ReadStatus(configuration, homed);
                if (!state.HasStoppedMotionFeedback() || !state.ServoEnabled || state.AlarmActive
                    || state.PositiveLimitActive != false || state.NegativeLimitActive != false
                    || state.PositiveSoftLimitActive != false || state.NegativeSoftLimitActive != false)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 下发前状态已变化，拒绝定位。");
                int mask = unchecked((int)(1u << ((configuration.Axis.AxisNumber - 1) % 32)));
                owner.EnsureNotStoppedSince(generation);
                Check(GenNative.GTN_Update(_core, mask), "启动定位 " + configuration.Axis.Name);
            }
        }
        /// <summary>按规划器点动并在启动前复核轴状态；软件限位尚未验证时拒绝点动。</summary>
        internal void RequestJog(GenAxisConfiguration configuration, bool homed, MotionDirection direction,
            AxisMotionProfile profile, GenAxis owner, long generation)
        {
            lock (SessionLock)
            {
                EnsureProfileBindingVerified(configuration);
                configuration.ValidateProfile();
                if (!homed) throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 尚未确认回零。");
                if (configuration.Axis.SoftLimitEnabled != false)
                    throw new NotSupportedException("固高 GEN 轴 " + configuration.Axis.Name + " 软件限位点动保护尚未验证。");
                AxisStatus state = ReadStatus(configuration, homed);
                if (!state.HasStoppedMotionFeedback() || !state.ServoEnabled || state.AlarmActive
                    || state.PositiveLimitActive != false || state.NegativeLimitActive != false
                    || state.PositiveSoftLimitActive != false || state.NegativeSoftLimitActive != false)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 未满足点动准入条件。");
                short mode;
                Check(GenNative.GTN_GetEcatAxisMode(_core, checked((short)configuration.Axis.AxisNumber), out mode),
                    "读取驱动器模式 " + configuration.Axis.Name);
                if (mode != 8) throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 未处于 CSP 模式。");
                var parameters = new GenNative.JogParameters
                {
                    Acceleration = profile.Acceleration * configuration.ProfileUnitsPerEngineeringUnit / 1000000,
                    Deceleration = profile.Deceleration * configuration.ProfileUnitsPerEngineeringUnit / 1000000,
                    Smooth = 0
                };
                short planner = configuration.ProfileNumber;
                double velocity = profile.Speed * configuration.ProfileUnitsPerEngineeringUnit / 1000;
                if (double.IsNaN(velocity) || double.IsInfinity(velocity) || velocity <= 0
                    || double.IsNaN(parameters.Acceleration) || double.IsInfinity(parameters.Acceleration) || parameters.Acceleration <= 0
                    || double.IsNaN(parameters.Deceleration) || double.IsInfinity(parameters.Deceleration) || parameters.Deceleration <= 0)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 换算后的点动参数无效。");
                Check(GenNative.GTN_PrfJog(_core, planner), "设置点动模式 " + configuration.Axis.Name);
                Check(GenNative.GTN_SetJogPrm(_core, planner, ref parameters), "设置点动曲线 " + configuration.Axis.Name);
                if (direction == MotionDirection.Negative) velocity = -velocity;
                Check(GenNative.GTN_SetVel(_core, planner, velocity), "设置点动速度 " + configuration.Axis.Name);
                state = ReadStatus(configuration, homed);
                if (!state.HasStoppedMotionFeedback() || !state.ServoEnabled || state.AlarmActive
                    || state.PositiveLimitActive != false || state.NegativeLimitActive != false
                    || state.PositiveSoftLimitActive != false || state.NegativeSoftLimitActive != false)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 点动前状态已变化。");
                owner.EnsureNotStoppedSince(generation);
                int mask = unchecked((int)(1u << ((configuration.Axis.AxisNumber - 1) % 32)));
                Check(GenNative.GTN_Update(_core, mask), "启动点动 " + configuration.Axis.Name);
            }
        }
        /// <summary>未找到可确认控制轴和规划器绑定的 SDK 接口前，拒绝可能作用于错误轴的运动。</summary>
        private static void EnsureProfileBindingVerified(GenAxisConfiguration configuration)
        {
            throw new NotSupportedException("固高 GEN 轴 " + configuration.Axis.Name + " 的控制轴与规划器绑定尚无法核验，禁止回零、定位和点动。");
        }

        /// <summary>核对当前轴状态后请求伺服切换，调用后由轴继续读取反馈确认。</summary>
        internal void RequestServo(GenAxisConfiguration configuration, bool enabled, GenAxis owner, long generation)
        {
            lock (SessionLock)
            {
                AxisStatus state = ReadStatus(configuration);
                if (!state.HasStoppedMotionFeedback())
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 尚未确认停稳，拒绝切换伺服。");
                if (enabled && (state.AlarmActive || state.PositiveLimitActive != false || state.NegativeLimitActive != false
                    || state.PositiveSoftLimitActive != false || state.NegativeSoftLimitActive != false))
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 存在报警或限位，拒绝使能。");
                short axis = checked((short)configuration.Axis.AxisNumber);
                owner.EnsureNotStoppedSince(generation);
                Check(enabled ? GenNative.GTN_AxisOn(_core, axis) : GenNative.GTN_AxisOff(_core, axis),
                    (enabled ? "使能轴 " : "关闭轴伺服 ") + configuration.Axis.Name);
            }
        }

        /// <summary>读取规划器当前脉冲位置，确认到达本次命令实际下发的量化目标。</summary>
        internal bool IsPlannerAtTarget(GenAxisConfiguration configuration, double target)
        {
            lock (SessionLock)
            {
                if (!_connected || !ReferenceEquals(_owner, this))
                    throw new InvalidOperationException("固高 GEN 卡 " + ControllerId + " 未连接。");
                double position;
                uint clock;
                Check(GenNative.GetSinglePrfPos(_core, configuration.ProfileNumber, out position, out clock),
                    "读取规划器位置 " + configuration.Axis.Name);
                double targetPulse = Math.Round(target * configuration.ProfileUnitsPerEngineeringUnit);
                if (double.IsNaN(position) || double.IsInfinity(position)
                    || double.IsNaN(targetPulse) || double.IsInfinity(targetPulse))
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 规划器反馈无效。");
                return Math.Abs(position - targetPulse) <= 0.5;
            }
        }
        /// <summary>停稳后清除控制器允许清除的轴状态，再读取反馈确认报警标志已解除。</summary>
        internal void RequestAlarmReset(GenAxisConfiguration configuration)
        {
            lock (SessionLock)
            {
                AxisStatus before = ReadStatus(configuration);
                if (!before.HasStoppedMotionFeedback())
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 未确认停稳，拒绝复位。");
                if (before.PositiveLimitActive != false || before.NegativeLimitActive != false
                    || before.PositiveSoftLimitActive != false || before.NegativeSoftLimitActive != false)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 的限位标志仍有效，需先按设备方案解除并核验。");
                short axis = checked((short)configuration.Axis.AxisNumber);
                Check(GenNative.GTN_ClrSts(_core, axis, 1), "清除轴状态 " + configuration.Axis.Name);
                AxisStatus after = ReadStatus(configuration);
                if (after.AlarmActive || after.PositiveLimitActive != false || after.NegativeLimitActive != false
                    || after.PositiveSoftLimitActive != false || after.NegativeSoftLimitActive != false)
                    throw new InvalidOperationException("固高 GEN 轴 " + configuration.Axis.Name + " 复位后仍有报警或限位。");
            }
        }
        /// <summary>发送受控停止，不以轴使能或总线就绪作为停止命令前置条件。</summary>
        internal void RequestControlledStop(GenAxisConfiguration configuration)
        {
            lock (SessionLock)
            {
                if (!_connected || !ReferenceEquals(_owner, this))
                    throw new InvalidOperationException("固高 GEN 卡 " + ControllerId + " 未连接，无法发送停止。");
                int mask = unchecked((int)(1u << ((configuration.Axis.AxisNumber - 1) % 32)));
                short axisNumber = checked((short)configuration.Axis.AxisNumber);
                AttemptBothStops(
                    () => Check(GenNative.GTN_Stop(_core, mask, 0), "停止轴 " + configuration.Axis.Name),
                    () =>
                    {
                        ushort homingStatus = 0;
                        Exception statusError = null;
                        try { Check(GenNative.GTN_GetEcatHomingStatus(_core, axisNumber, out homingStatus), "读取轴回零状态 " + configuration.Axis.Name); }
                        catch (Exception error) { statusError = error; }
                        Exception stopError = null;
                        if (statusError != null || (homingStatus & 1) == 0)
                        {
                            try { Check(GenNative.GTN_StopEcatHoming(_core, axisNumber), "停止轴回零 " + configuration.Axis.Name); }
                            catch (Exception error) { stopError = error; }
                        }
                        if (statusError != null && stopError != null) throw new AggregateException(statusError, stopError);
                        if (statusError != null) throw statusError;
                        if (stopError != null) throw stopError;
                    });
            }
        }
        /// <summary>分别尝试规划停止和回零停止，两侧失败均保留原始异常。</summary>
        private static void AttemptBothStops(Action stopPlanner, Action stopHome)
        {
            Exception plannerError = null;
            Exception homeError = null;
            try { stopPlanner(); } catch (Exception error) { plannerError = error; }
            try { stopHome(); } catch (Exception error) { homeError = error; }
            if (plannerError != null && homeError != null) throw new AggregateException("固高 GEN 规划停止及回零停止均未确认。", plannerError, homeError);
            if (plannerError != null) throw plannerError;
            if (homeError != null) throw homeError;
        }
        /// <summary>将非零厂商返回码转换成含控制卡和操作的异常。</summary>
        private void Check(short error, string operation)
        {
            if (error != 0) throw new InvalidOperationException("固高 GEN 卡 " + ControllerId + " " + operation + "失败，厂商错误码：" + error);
        }

        /// <summary>读取从站输入字节并按映射的位号、有效电平转换逻辑值。</summary>
        public Task<bool> ReadInputAsync(string name, CancellationToken token)
        {
            return Task.Run(() =>
            {
                token.ThrowIfCancellationRequested();
                lock (SessionLock)
                {
                    GenInputConfiguration input;
                    if (string.IsNullOrWhiteSpace(name) || !_inputs.TryGetValue(name, out input))
                        throw new InvalidOperationException("固高 GEN 输入不存在：" + name);
                    if (!_connected || _closePending || !ReferenceEquals(_owner, this))
                        throw new InvalidOperationException("固高 GEN 卡 " + ControllerId + " 未连接。");
                    short ready;
                    Check(GenNative.GTN_IsEcatReady(_core, out ready), "读取总线状态");
                    if (ready != 1) throw new InvalidOperationException("固高 GEN 卡 " + ControllerId + " 总线未确认就绪。");
                    byte value;
                    Check(GenNative.ReadSingleEcatInputByte(_core, input.Slave, input.ByteOffset, out value),
                        "读取输入 " + input.Name + " 从站 " + input.Slave + " 字节偏移 " + input.ByteOffset);
                    bool physicalHigh = (value & (1 << input.Bit)) != 0;
                    return physicalHigh == input.ActiveHigh;
                }
            }, token);
        }

        /// <summary>从控制器输出 PDO 映像读取逻辑值。</summary>
        public Task<bool> ReadOutputAsync(string name, CancellationToken token)
        {
            return Task.Run(() =>
            {
                lock (SessionLock)
                {
                    token.ThrowIfCancellationRequested();
                    GenOutputConfiguration output = GetReadyOutput(name);
                    byte current = ReadOutputByte(output);
                    return ((current & (1 << output.Bit)) != 0) == output.ActiveHigh;
                }
            }, token);
        }

        /// <summary>在 SDK 会话锁内修改单个输出位并读回确认，保留同字节其他输出。</summary>
        public Task WriteOutputAsync(string name, bool value, CancellationToken token)
        {
            return Task.Run(() =>
            {
                lock (SessionLock)
                {
                    token.ThrowIfCancellationRequested();
                    GenOutputConfiguration output = GetReadyOutput(name);
                    byte current = ReadOutputByte(output);
                    int mask = 1 << output.Bit;
                    bool physicalHigh = value == output.ActiveHigh;
                    byte desired = (byte)(physicalHigh ? current | mask : current & ~mask);
                    if (current == desired) return;

                    token.ThrowIfCancellationRequested();
                    Check(GenNative.WriteSinglePdoByte(_core, output.PdoByteOffset, desired),
                        "写入输出 " + output.Name + " PDO 偏移 " + output.PdoByteOffset + "（结果未确认）");
                    if (ReadOutputByte(output) != desired)
                        throw new InvalidOperationException("固高 GEN 输出 '" + output.Name
                            + "' PDO 偏移 " + output.PdoByteOffset + " 写入后回读不一致。");
                }
            }, token);
        }

        /// <summary>在会话锁内查找输出并核对连接与总线状态。</summary>
        private GenOutputConfiguration GetReadyOutput(string name)
        {
            if (!_connected || _closePending || !ReferenceEquals(_owner, this))
                throw new InvalidOperationException("固高 GEN 卡 " + ControllerId + " 未连接或会话状态未知。");
            if (string.IsNullOrWhiteSpace(name) || !_outputs.TryGetValue(name, out GenOutputConfiguration output))
                throw new InvalidOperationException("固高 GEN 输出不存在：" + name);
            Check(GenNative.GTN_IsEcatReady(_core, out short ready), "读取总线状态");
            if (ready != 1) throw new InvalidOperationException("固高 GEN 卡 " + ControllerId + " 总线未确认就绪。");
            return output;
        }

        /// <summary>读取映射输出所在字节，读取失败时由调用方停止处理。</summary>
        private byte ReadOutputByte(GenOutputConfiguration output)
        {
            Check(GenNative.ReadSinglePdoByte(_core, output.PdoByteOffset, out byte value),
                "读取输出 " + output.Name + " PDO 偏移 " + output.PdoByteOffset);
            return value;
        }
    }
}
