using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.IO;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.VendorApi.Leadshine.Native;

namespace MotionControl.Adapter.MotionCard.Leadshine
{
    /// <summary>雷赛 LTDMC 总线卡会话，提供轴状态、运动、停车及数字 IO 操作；实际硬件能力须按 SDK 和卡型验证。</summary>
    public sealed class LeadshineBusMotionCard : IMotionCard, ILogicalIo, IPhysicalDigitalIoMonitor
    {
        /// <summary>保护本进程 LTDMC 全局初始化与关闭。</summary>
        private static readonly object NativeLock = new object();
        /// <summary>记录本进程已占用全局 SDK 的卡实例。</summary>
        private static LeadshineBusMotionCard activeCard;
        /// <summary>雷赛 SDK 物理卡号。</summary>
        private readonly ushort cardNumber;
        /// <summary>EtherCAT 总线端口号。</summary>
        private readonly ushort busPort;
        /// <summary>逻辑输入映射快照。</summary>
        private readonly Dictionary<string, DigitalIoHardwareDefinition> inputs;
        /// <summary>逻辑输出映射快照。</summary>
        private readonly Dictionary<string, DigitalIoHardwareDefinition> outputs;
        /// <summary>按设备逻辑名称建立的轴。</summary>
        private readonly ReadOnlyCollection<IAxis> axes;
        /// <summary>连接建立状态，读写受全局锁保护。</summary>
        private bool connected;
        /// <summary>SDK 已初始化但尚未成功关闭，失败时保留以便安全重试。</summary>
        private bool sdkOpen;
        /// <summary>关闭失败或尚未完成安全收尾时为真。</summary>
        private bool cleanupPending;
        /// <summary>SDK 初始化发现的卡数，用于关闭前核对所有轴。</summary>
        private int initializedCardCount;

        /// <summary>创建卡会话，脉冲当量由可信设备配置提供并与控制器现有值比较。</summary>
        public LeadshineBusMotionCard(string controllerId, ushort cardNumber, ushort busPort,
            IEnumerable<AxisHardwareDefinition> axisDefinitions, IReadOnlyDictionary<string, double> pulsesPerUnit,
            IReadOnlyDictionary<string, LeadshineHomeProfile> homeProfiles,
            IEnumerable<DigitalIoHardwareDefinition> digitalInputs, IEnumerable<DigitalIoHardwareDefinition> digitalOutputs,
            IReadOnlyDictionary<string, LeadshineAxisNodeAddress> axisNodes = null)
        {
            if (string.IsNullOrWhiteSpace(controllerId)) throw new ArgumentException("控制器编号不能为空。", nameof(controllerId));
            if (axisDefinitions == null) throw new ArgumentNullException(nameof(axisDefinitions));
            if (pulsesPerUnit == null) throw new ArgumentNullException(nameof(pulsesPerUnit));
            if (homeProfiles == null) throw new ArgumentNullException(nameof(homeProfiles));
            ControllerId = controllerId;
            this.cardNumber = cardNumber;
            this.busPort = busPort;
            inputs = CopyIo(digitalInputs, controllerId);
            outputs = CopyIo(digitalOutputs, controllerId);
            var created = new List<IAxis>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var channels = new HashSet<int>();
            foreach (AxisHardwareDefinition definition in axisDefinitions)
            {
                if (definition == null || string.IsNullOrWhiteSpace(definition.Name)
                    || !string.Equals(definition.ControllerId, controllerId, StringComparison.OrdinalIgnoreCase)
                    || definition.AxisNumber < 0 || definition.AxisNumber > ushort.MaxValue
                    || !names.Add(definition.Name) || !channels.Add(definition.AxisNumber))
                    throw new ArgumentException("雷赛轴映射包含空名称、错误控制器、无效轴号或重复轴。", nameof(axisDefinitions));
                double equivalent;
                if (!pulsesPerUnit.TryGetValue(definition.Name, out equivalent)
                    || double.IsNaN(equivalent) || double.IsInfinity(equivalent) || equivalent <= 0)
                    throw new ArgumentException("雷赛轴 '" + definition.Name + "' 缺少有效脉冲当量。", nameof(pulsesPerUnit));
                if (double.IsNaN(definition.PositionTolerance) || double.IsInfinity(definition.PositionTolerance)
                    || definition.PositionTolerance <= 0
                    || double.IsNaN(definition.MinimumPosition) || double.IsInfinity(definition.MinimumPosition)
                    || double.IsNaN(definition.MaximumPosition) || double.IsInfinity(definition.MaximumPosition)
                    || definition.MinimumPosition >= definition.MaximumPosition)
                    throw new ArgumentException("雷赛轴 '" + definition.Name + "' 的限位或到位容差无效。", nameof(axisDefinitions));
                LeadshineHomeProfile homeProfile;
                if (!homeProfiles.TryGetValue(definition.Name, out homeProfile) || homeProfile == null)
                    throw new ArgumentException("雷赛轴 '" + definition.Name + "' 缺少回零参数。", nameof(homeProfiles));
                LeadshineAxisNodeAddress node;
                if (axisNodes == null || !axisNodes.TryGetValue(definition.Name, out node) || node == null)
                    throw new ArgumentException("雷赛轴 '" + definition.Name + "' 缺少明确的 EtherCAT 节点和子地址。", nameof(axisNodes));
                var immutable = new AxisHardwareDefinition
                {
                    Name = definition.Name,
                    ControllerId = definition.ControllerId,
                    AxisNumber = definition.AxisNumber,
                    MinimumPosition = definition.MinimumPosition,
                    MaximumPosition = definition.MaximumPosition,
                    PositionTolerance = definition.PositionTolerance,
                    SoftLimitEnabled = definition.SoftLimitEnabled
                };
                created.Add(new LeadshineBusAxis(this, definition.Name, (ushort)definition.AxisNumber, equivalent, immutable, homeProfile, node));
            }
            axes = created.AsReadOnly();
        }

        /// <summary>校验并复制逻辑 IO 映射，避免调用方运行中修改物理通道。</summary>
        private static Dictionary<string, DigitalIoHardwareDefinition> CopyIo(IEnumerable<DigitalIoHardwareDefinition> items, string controllerId)
        {
            if (items == null) throw new ArgumentNullException(nameof(items));
            var result = new Dictionary<string, DigitalIoHardwareDefinition>(StringComparer.OrdinalIgnoreCase);
            var channels = new HashSet<int>();
            foreach (DigitalIoHardwareDefinition item in items)
            {
                if (item == null || string.IsNullOrWhiteSpace(item.Name)
                    || !string.Equals(item.ControllerId, controllerId, StringComparison.OrdinalIgnoreCase)
                    || item.Channel < 0 || item.Channel > ushort.MaxValue || !channels.Add(item.Channel)
                    || result.ContainsKey(item.Name))
                    throw new ArgumentException("雷赛 IO 映射包含空名称、错误控制器、重复通道或无效通道。", nameof(items));
                result.Add(item.Name, new DigitalIoHardwareDefinition
                {
                    Name = item.Name, ControllerId = item.ControllerId, Channel = item.Channel, ActiveHigh = item.ActiveHigh
                });
            }
            return result;
        }

        /// <summary>读取逻辑输入，电平由独立错误码接口校验。</summary>
        public Task<bool> ReadInputAsync(string name, CancellationToken cancellationToken)
        {
            return Task.Run(() => ReadIo(inputs, name, true), cancellationToken);
        }

        /// <summary>读取逻辑输出的当前电平。</summary>
        public Task<bool> ReadOutputAsync(string name, CancellationToken cancellationToken)
        {
            return Task.Run(() => ReadIo(outputs, name, false), cancellationToken);
        }

        /// <summary>读取当前总线与输出后写入，并确认输出电平已读回。</summary>
        public Task WriteOutputAsync(string name, bool value, CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                lock (NativeLock)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    RequireActionSession();
                    DigitalIoHardwareDefinition io;
                    if (!outputs.TryGetValue(name ?? string.Empty, out io))
                        throw new InvalidOperationException("未配置雷赛逻辑输出：" + name);
                    ReadIo(outputs, name, false);
                    ushort busError = 0;
                    Check(LTDMC.nmc_get_errcode(cardNumber, busPort, ref busError), "读取输出前总线错误");
                    if (busError != 0) throw new InvalidOperationException("雷赛总线报警，拒绝写入输出 " + name + "，错误码：" + busError);
                    bool physicalHigh = value == io.ActiveHigh;
                    try { Check(LTDMC.dmc_write_outbit(cardNumber, (ushort)io.Channel, physicalHigh ? (ushort)1 : (ushort)0), "写入输出 " + name); }
                    catch (Exception error) { throw new InvalidOperationException("雷赛输出 " + name + " 写入失败，实际电平未知，请重新读取并核查。", error); }
                    bool actual;
                    try { actual = ReadIo(outputs, name, false); }
                    catch (Exception error) { throw new InvalidOperationException("雷赛输出 " + name + " 写入后读回失败，实际电平未知，请重新读取并核查。", error); }
                    if (actual != value)
                        throw new InvalidOperationException("雷赛输出 " + name + " 已写入但读回值不一致。");
                }
            }, cancellationToken);
        }

        /// <summary>读取指定物理 DI 通道的原始电平。</summary>
        public Task<bool> ReadDigitalInputChannelAsync(int channel, CancellationToken cancellationToken)
        {
            return Task.Run(() => ReadPhysicalIo(channel, true), cancellationToken);
        }

        /// <summary>读取指定物理 DO 通道的原始电平。</summary>
        public Task<bool> ReadDigitalOutputChannelAsync(int channel, CancellationToken cancellationToken)
        {
            return Task.Run(() => ReadPhysicalIo(channel, false), cancellationToken);
        }

        /// <summary>核对总线与当前电平，写入物理 DO 后确认读回。</summary>
        public Task WriteDigitalOutputChannelAsync(int channel, bool physicalHigh, CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                lock (NativeLock)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    RequireActionSession();
                    ReadPhysicalIo(channel, false);
                    ushort busError = 0;
                    Check(LTDMC.nmc_get_errcode(cardNumber, busPort, ref busError), "读取物理输出前总线错误");
                    if (busError != 0) throw new InvalidOperationException("雷赛总线报警，拒绝写入物理输出 " + channel + "，错误码：" + busError);
                    try { Check(LTDMC.dmc_write_outbit(cardNumber, (ushort)channel, physicalHigh ? (ushort)1 : (ushort)0), "写入物理输出 " + channel); }
                    catch (Exception error) { throw new InvalidOperationException("雷赛物理输出 " + channel + " 写入失败，实际电平未知，请重新读取并核查。", error); }
                    bool actual;
                    try { actual = ReadPhysicalIo(channel, false); }
                    catch (Exception error) { throw new InvalidOperationException("雷赛物理输出 " + channel + " 写入后读回失败，实际电平未知，请重新读取并核查。", error); }
                    if (actual != physicalHigh)
                        throw new InvalidOperationException("雷赛物理输出 " + channel + " 已写入但读回值不一致。");
                }
            }, cancellationToken);
        }

        /// <summary>通过带错误码的 SDK 接口读取物理电平。</summary>
        private bool ReadPhysicalIo(int channel, bool input)
        {
            lock (NativeLock)
            {
                if (channel < 0 || channel > ushort.MaxValue) throw new ArgumentOutOfRangeException(nameof(channel));
                if (!connected) throw new InvalidOperationException("雷赛控制卡 " + ControllerId + " 未连接。");
                ushort ioBusError = 0;
                Check(LTDMC.nmc_get_errcode(cardNumber, busPort, ref ioBusError), "读取 IO 前总线状态");
                if (ioBusError != 0) throw new InvalidOperationException("雷赛卡 " + cardNumber + " 总线报警，IO 状态未知，错误码：" + ioBusError);
                ushort level = 0;
                short result = input
                    ? LTDMC.dmc_read_inbit_ex(cardNumber, (ushort)channel, ref level)
                    : LTDMC.dmc_read_outbit_ex(cardNumber, (ushort)channel, ref level);
                Check(result, "读取物理 " + (input ? "DI " : "DO ") + channel);
                if (level > 1) throw new InvalidOperationException("雷赛物理 IO " + channel + " 电平无效：" + level);
                return level == 1;
            }
        }
        /// <summary>读取 SDK 物理电平并按设备映射极性转换。</summary>
        private bool ReadIo(Dictionary<string, DigitalIoHardwareDefinition> mapping, string name, bool input)
        {
            lock (NativeLock)
            {
                if (!connected) throw new InvalidOperationException("雷赛控制卡 " + ControllerId + " 未连接。");
                DigitalIoHardwareDefinition io;
                if (!mapping.TryGetValue(name ?? string.Empty, out io))
                    throw new InvalidOperationException("未配置雷赛逻辑 IO：" + name);
                ushort ioBusError = 0;
                Check(LTDMC.nmc_get_errcode(cardNumber, busPort, ref ioBusError), "读取 IO 前总线状态");
                if (ioBusError != 0) throw new InvalidOperationException("雷赛卡 " + cardNumber + " 总线报警，IO 状态未知，错误码：" + ioBusError);
                ushort level = 0;
                short result = input
                    ? LTDMC.dmc_read_inbit_ex(cardNumber, (ushort)io.Channel, ref level)
                    : LTDMC.dmc_read_outbit_ex(cardNumber, (ushort)io.Channel, ref level);
                Check(result, "读取 IO " + name);
                if (level > 1) throw new InvalidOperationException("雷赛 IO " + name + " 电平无效：" + level);
                return (level == 1) == io.ActiveHigh;
            }
        }
        /// <summary>设备配置中的稳定卡标识。</summary>
        public string ControllerId { get; private set; }
        /// <summary>本会话是否已完成 SDK 初始化和总线检查。</summary>
        public bool IsConnected { get { lock (NativeLock) return connected; } }
        /// <summary>SDK 仍有未完成关闭的会话，失败时调用方必须保留对象并重试。</summary>
        public bool HasPendingCleanup { get { lock (NativeLock) return sdkOpen && (!connected || cleanupPending); } }
        /// <summary>根据设备配置生成的逻辑轴列表。</summary>
        public IReadOnlyCollection<IAxis> Axes { get { return axes; } }

        /// <summary>初始化 SDK 并校验总线、轴数量和控制器现有脉冲当量。</summary>
        public Task ConnectAsync(CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                lock (NativeLock)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (connected)
                    {
                        RequireActionSession();
                        return;
                    }
                    if (sdkOpen) throw new InvalidOperationException("雷赛 SDK 上次会话尚未完成关闭，请先重试安全收尾。");
                    if (activeCard != null) throw new InvalidOperationException("LTDMC 已由本进程其他卡会话占用。");
                    short count = LTDMC.dmc_board_init();
                    if (count <= 0) throw new InvalidOperationException("雷赛卡初始化失败，卡数量或错误码：" + count);
                    activeCard = this;
                    sdkOpen = true;
                    cleanupPending = true;
                    initializedCardCount = count;
                    try
                    {
                        if (count > 8)
                            throw new InvalidOperationException("雷赛 SDK 返回的卡数量超出安全枚举范围：" + count);
                        ushort foundCount = 0;
                        var cardTypes = new uint[8];
                        var cardIds = new ushort[8];
                        Check(LTDMC.dmc_get_CardInfList(ref foundCount, cardTypes, cardIds), "读取控制卡列表");
                        if (foundCount != count || foundCount > cardIds.Length || !cardIds.Take(foundCount).Contains(cardNumber))
                            throw new InvalidOperationException("雷赛卡 " + cardNumber + " 未在 SDK 卡列表中确认。");
                        uint total = 0;
                        Check(LTDMC.nmc_get_total_axes(cardNumber, ref total), "读取总线轴数量");
                        ushort error = 0;
                        Check(LTDMC.nmc_get_errcode(cardNumber, busPort, ref error), "读取总线错误码");
                        if (error != 0) throw new InvalidOperationException("雷赛卡 " + cardNumber + " 总线报警：" + error);
                        foreach (LeadshineBusAxis axis in axes.Cast<LeadshineBusAxis>())
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            if (axis.Channel >= total) throw new InvalidOperationException("雷赛逻辑轴 " + axis.Name + " 的通道超出总线轴数量。");
                            ushort axisType = 0, slave = 0, sub = 0;
                            Check(LTDMC.nmc_get_axis_type(cardNumber, axis.Channel, ref axisType), "读取轴 " + axis.Name + " 类型");
                            if (axisType != 1) throw new InvalidOperationException("雷赛轴 " + axis.Name + " 不是已确认的 EtherCAT 轴，类型：" + axisType);
                            Check(LTDMC.nmc_get_axis_node_address(cardNumber, axis.Channel, ref slave, ref sub), "读取轴 " + axis.Name + " 节点地址");
                            if (slave != axis.NodeAddress.SlaveAddress || sub != axis.NodeAddress.SubAddress)
                                throw new InvalidOperationException("雷赛轴 " + axis.Name + " 的从站地址或子地址与设备配置不一致。");
                            double actual = 0;
                            Check(LTDMC.dmc_get_equiv(cardNumber, axis.Channel, ref actual), "读取轴 " + axis.Name + " 脉冲当量");
                            if (double.IsNaN(actual) || double.IsInfinity(actual)
                                || Math.Abs(actual - axis.PulsesPerUnit) > Math.Max(0.000001, axis.PulsesPerUnit * 0.000000001))
                                throw new InvalidOperationException("雷赛逻辑轴 " + axis.Name + " 的控制器脉冲当量与设备配置不一致。");
                        }
                        connected = true;
                        cleanupPending = false;
                    }
                    catch (Exception connectError)
                    {
                        try
                        {
                            VerifyAllAxesStopped();
                            short close = LTDMC.dmc_board_close();
                            if (close != 0) throw new InvalidOperationException("雷赛关闭 SDK 错误码：" + close);
                            sdkOpen = false;
                            cleanupPending = false;
                            initializedCardCount = 0;
                            activeCard = null;
                        }
                        catch (Exception closeError)
                        {
                            throw new AggregateException("雷赛初始化失败且关闭 SDK 失败，保留原会话占用。", connectError, closeError);
                        }
                        throw;
                    }
                }
            }, cancellationToken);
        }

        /// <summary>确认全部已映射轴停稳后关闭 SDK；反馈不可用时保留会话。</summary>
        public Task DisconnectAsync(CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                lock (NativeLock)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!sdkOpen) return;
                    cleanupPending = true;
                    foreach (LeadshineBusAxis axis in axes.Cast<LeadshineBusAxis>())
                    {
                        if (axis.Unsettled || axis.ServoTransitionPending || (connected && !ReadStatus(axis).HasStoppedMotionFeedback()))
                            throw new InvalidOperationException("雷赛逻辑轴 " + axis.Name + " 未确认停稳，不能断开。");
                    }
                    VerifyAllAxesStopped();
                    Check(LTDMC.dmc_board_close(), "关闭 SDK");
                    connected = false;
                    sdkOpen = false;
                    cleanupPending = false;
                    initializedCardCount = 0;
                    foreach (LeadshineBusAxis axis in axes.Cast<LeadshineBusAxis>()) axis.Homed = false;
                    activeCard = null;
                }
            }, cancellationToken);
        }

        /// <summary>关闭全局 SDK 前核对本次发现的所有卡和全部总线轴均已停稳。</summary>
        private void VerifyAllAxesStopped()
        {
            if (initializedCardCount < 1 || initializedCardCount > 8)
                throw new InvalidOperationException("雷赛 SDK 卡数量无法安全核对：" + initializedCardCount);
            ushort foundCount = 0;
            var cardTypes = new uint[8];
            var cardIds = new ushort[8];
            Check(LTDMC.dmc_get_CardInfList(ref foundCount, cardTypes, cardIds), "读取收尾卡列表");
            if (foundCount != initializedCardCount || foundCount > cardIds.Length)
                throw new InvalidOperationException("雷赛 SDK 卡列表发生变化，不能确认安全收尾。");
            foreach (ushort id in cardIds.Take(foundCount))
            {
                uint total = 0;
                Check(LTDMC.nmc_get_total_axes(id, ref total), "读取卡 " + id + " 的收尾轴数");
                if (total > ushort.MaxValue) throw new InvalidOperationException("雷赛卡 " + id + " 轴数量无效：" + total);
                for (uint channel = 0; channel < total; channel++)
                {
                    short done = LTDMC.dmc_check_done(id, (ushort)channel);
                    if (done != 1) throw new InvalidOperationException("雷赛卡 " + id + " 轴 " + channel + " 未确认停止：" + done);
                    double speed = 0;
                    Check(LTDMC.dmc_read_current_speed_unit(id, (ushort)channel, ref speed), "读取卡 " + id + " 轴 " + channel + " 收尾速度");
                    if (double.IsNaN(speed) || double.IsInfinity(speed) || Math.Abs(speed) > AxisStatus.StoppedVelocityTolerance)
                        throw new InvalidOperationException("雷赛卡 " + id + " 轴 " + channel + " 未确认停稳：" + speed);
                }
            }
        }
        /// <summary>读取一次轴位置、速度、状态机和总线错误，任何读取失败均报错。</summary>
        internal AxisStatus ReadStatus(LeadshineBusAxis axis)
        {
            lock (NativeLock)
            {
                if (!connected) throw new InvalidOperationException("雷赛控制卡 " + ControllerId + " 未连接。");
                ushort busError = 0;
                Check(LTDMC.nmc_get_errcode(cardNumber, busPort, ref busError), "读取总线错误码");
                if (busError != 0) throw new InvalidOperationException("雷赛卡 " + cardNumber + " 总线报警，轴反馈不可确认，错误码：" + busError);
                ushort state = 0, axisError = 0;
                Check(LTDMC.nmc_get_axis_state_machine(cardNumber, axis.Channel, ref state), "读取轴 " + axis.Name + " 状态机");
                Check(LTDMC.nmc_get_axis_errcode(cardNumber, axis.Channel, ref axisError), "读取轴 " + axis.Name + " 错误码");
                if (state > 7) throw new InvalidOperationException("雷赛逻辑轴 " + axis.Name + " 状态机值无效：" + state);
                double position = 0, speed = 0;
                Check(LTDMC.dmc_get_encoder_unit(cardNumber, axis.Channel, ref position), "读取轴 " + axis.Name + " 反馈位置");
                Check(LTDMC.dmc_read_current_speed_unit(cardNumber, axis.Channel, ref speed), "读取轴 " + axis.Name + " 速度");
                if (double.IsNaN(position) || double.IsInfinity(position) || double.IsNaN(speed) || double.IsInfinity(speed))
                    throw new InvalidOperationException("雷赛逻辑轴 " + axis.Name + " 位置或速度无效。");
                short done = LTDMC.dmc_check_done(cardNumber, axis.Channel);
                if (done != 0 && done != 1) throw new InvalidOperationException("雷赛逻辑轴 " + axis.Name + " 运动状态读取失败：" + done);
                uint signals = LTDMC.dmc_axis_io_status(cardNumber, axis.Channel);
                // DMC-E 手册返回状态位而非错误码；保留位有值时不能认定状态有效。
                if ((signals & ~0xDFu) != 0)
                    throw new InvalidOperationException("雷赛逻辑轴 " + axis.Name + " 运动信号包含无法识别的状态位：0x" + signals.ToString("X8"));
                bool positiveLimit = (signals & 0x02u) != 0;
                bool negativeLimit = (signals & 0x04u) != 0;
                if (positiveLimit || negativeLimit)
                {
                    axis.RequiresHomingAfterLimit = true;
                    axis.Homed = false;
                }
                int stopReason = 0;
                Check(LTDMC.dmc_get_stop_reason(cardNumber, axis.Channel, ref stopReason), "读取轴 " + axis.Name + " 停止原因");
                bool abnormalStop = stopReason != 0 && stopReason != 13 && stopReason != 14;
                bool alarm = busError != 0 || axisError != 0 || state == 6 || state == 7 || (signals & 0x09u) != 0 || abnormalStop;
                string message = alarm ? "总线错误码 " + busError + "，轴错误码 " + axisError + " ，轴状态 " + state + "，停止原因 " + stopReason + "，运动信号 0x" + signals.ToString("X8") : null;
                return new AxisStatus(position, speed, state == 4, done == 0, axis.Homed,
                    positiveLimit, negativeLimit, (signals & 0x40u) != 0, (signals & 0x80u) != 0,
                    alarm, message, axis.RequiresHomingAfterLimit, originInputActive: (signals & 0x10u) != 0,
                    limitStatusSource: "雷赛 DMC-E 轴状态");
            }
        }

        /// <summary>核对轴状态及软件限位后定位，读取实际反馈确认到位。</summary>
        internal async Task MoveAsync(LeadshineBusAxis axis, double value, AxisMotionProfile profile, bool relative,
            int expectedStopVersion, CancellationToken cancellationToken)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (double.IsNaN(value) || double.IsInfinity(value)) throw new ArgumentOutOfRangeException(nameof(value));
            cancellationToken.ThrowIfCancellationRequested();
            double target;
            Exception startError = null;
            int stopVersion;
            lock (NativeLock)
            {
                RequireActionSession();
                if (axis.StopVersion != expectedStopVersion) throw new OperationCanceledException("雷赛轴 " + axis.Name + " 的待执行命令已被停止撤销。");
                cancellationToken.ThrowIfCancellationRequested();
                AxisStatus state = ReadStatus(axis);
                if (axis.Unsettled || axis.ServoTransitionPending || !state.ServoEnabled || state.AlarmActive || !state.Homed || !state.HasStoppedMotionFeedback()
                    || state.PositiveLimitActive != false || state.NegativeLimitActive != false
                    || state.PositiveSoftLimitActive != false || state.NegativeSoftLimitActive != false)
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 未就绪、未回零、限位有效或未停稳，拒绝定位。");
                RequirePositionAgreement(axis, state.Position);
                target = relative ? state.Position + value : value;
                if (double.IsNaN(target) || double.IsInfinity(target))
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 目标位置无效。");
                if (!axis.Definition.SoftLimitEnabled.HasValue
                    || (axis.Definition.SoftLimitEnabled.Value && (target < axis.Definition.MinimumPosition || target > axis.Definition.MaximumPosition)))
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 软件限位配置未知或目标位置超限。");
                if (state.HasReachedPositionFeedback(target, axis.Definition.PositionTolerance)) return;
                double accelerationTime = profile.Speed / profile.Acceleration;
                double decelerationTime = profile.Speed / profile.Deceleration;
                if (double.IsNaN(accelerationTime) || double.IsInfinity(accelerationTime) || accelerationTime <= 0
                    || double.IsNaN(decelerationTime) || double.IsInfinity(decelerationTime) || decelerationTime <= 0)
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 的加减速时间无效。");
                Check(LTDMC.dmc_set_profile_unit(cardNumber, axis.Channel, 0, profile.Speed, accelerationTime, decelerationTime, 0),
                    "设置轴 " + axis.Name + " 运动参数");
                Check(LTDMC.dmc_set_dec_stop_time(cardNumber, axis.Channel, decelerationTime),
                    "设置轴 " + axis.Name + " 停车时间");
                stopVersion = axis.StopVersion;
                axis.Unsettled = true;
                try { Check(LTDMC.dmc_pmove_unit(cardNumber, axis.Channel, target, 1), "启动轴 " + axis.Name + " 绝对定位"); }
                catch (Exception error) { startError = error; }
            }
            try
            {
                if (startError != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(startError).Throw();
                DateTime startDeadline = DateTime.UtcNow.AddSeconds(5);
                DateTime deadline = DateTime.UtcNow.AddMinutes(2);
                bool observedMotion = false;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    AxisStatus status;
                    lock (NativeLock)
                    {
                        RequireActionSession();
                        if (axis.StopVersion != stopVersion) throw new OperationCanceledException("雷赛轴 " + axis.Name + " 已收到停止命令。");
                        status = ReadStatus(axis);
                    }
                    if (status.AlarmActive || !status.ServoEnabled || !status.Homed)
                        throw new InvalidOperationException("雷赛轴 " + axis.Name + " 定位期间报警、失能或位置参考失效。");
                    if (status.Moving) observedMotion = true;
                    if (status.HasReachedPositionFeedback(target, axis.Definition.PositionTolerance))
                    {
                        lock (NativeLock)
                        {
                            RequireActionSession();
                            if (axis.StopVersion != stopVersion) throw new OperationCanceledException("雷赛轴 " + axis.Name + " 已收到停止命令。");
                            AxisStatus confirmed = ReadStatus(axis);
                            if (confirmed.AlarmActive || !confirmed.ServoEnabled || !confirmed.Homed
                                || !confirmed.HasReachedPositionFeedback(target, axis.Definition.PositionTolerance))
                                throw new InvalidOperationException("雷赛轴 " + axis.Name + " 定位完成复核失败。");
                            int reason = 0;
                            Check(LTDMC.dmc_get_stop_reason(cardNumber, axis.Channel, ref reason), "读取轴 " + axis.Name + " 停止原因");
                            if (reason != 0) throw new InvalidOperationException("雷赛轴 " + axis.Name + " 定位停止原因：" + reason);
                            axis.Unsettled = false;
                            return;
                        }
                    }
                    if (observedMotion && status.HasStoppedMotionFeedback())
                        throw new InvalidOperationException("雷赛轴 " + axis.Name + " 已停稳但未到目标位置。");
                    if ((!observedMotion && DateTime.UtcNow >= startDeadline) || DateTime.UtcNow >= deadline)
                        throw new TimeoutException("雷赛轴 " + axis.Name + " 定位未确认启动或完成。");
                    await Task.Delay(30, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                try { await StopAsync(axis, AxisStopMode.Controlled, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception stopError) { throw new AggregateException("雷赛定位失败且停车失败。", error, stopError); }
                throw;
            }
        }
        /// <summary>确认当前状态并设置点动曲线，失败时尝试受控停车。</summary>
        internal async Task StartJogAsync(LeadshineBusAxis axis, MotionDirection direction, AxisMotionProfile profile,
            int expectedStopVersion, CancellationToken cancellationToken)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (direction != MotionDirection.Positive && direction != MotionDirection.Negative)
                throw new ArgumentOutOfRangeException(nameof(direction));
            cancellationToken.ThrowIfCancellationRequested();
            Exception startError = null;
            lock (NativeLock)
            {
                RequireActionSession();
                if (axis.StopVersion != expectedStopVersion) throw new OperationCanceledException("雷赛轴 " + axis.Name + " 的待执行命令已被停止撤销。");
                cancellationToken.ThrowIfCancellationRequested();
                AxisStatus state = ReadStatus(axis);
                if (axis.Unsettled || axis.ServoTransitionPending || !state.ServoEnabled || state.AlarmActive || !state.HasStoppedMotionFeedback())
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 未就绪或未停稳，拒绝点动。");
                RequirePositionAgreement(axis, state.Position);
                if (axis.RequiresHomingAfterLimit || state.PositiveLimitActive == true || state.NegativeLimitActive == true)
                    throw new NotSupportedException("雷赛轴 " + axis.Name + " 曾触发硬限位，当前适配器尚未提供已核定低速退出限位方式。");
                if (!axis.Definition.SoftLimitEnabled.HasValue || axis.Definition.SoftLimitEnabled.Value)
                    throw new NotSupportedException("雷赛点动尚未确认动态软件限位，拒绝该轴点动。");
                if (direction == MotionDirection.Positive && (state.PositiveLimitActive != false || state.PositiveSoftLimitActive != false))
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 正向限位有效或未知，拒绝正向点动。");
                if (direction == MotionDirection.Negative && (state.NegativeLimitActive != false || state.NegativeSoftLimitActive != false))
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 负向限位有效或未知，拒绝负向点动。");
                double accelerationTime = profile.Speed / profile.Acceleration;
                double decelerationTime = profile.Speed / profile.Deceleration;
                if (double.IsNaN(accelerationTime) || double.IsInfinity(accelerationTime) || accelerationTime <= 0
                    || double.IsNaN(decelerationTime) || double.IsInfinity(decelerationTime) || decelerationTime <= 0)
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 点动加减速时间无效。");
                Check(LTDMC.dmc_set_profile_unit(cardNumber, axis.Channel, 0, profile.Speed, accelerationTime, decelerationTime, 0),
                    "设置轴 " + axis.Name + " 点动参数");
                Check(LTDMC.dmc_set_dec_stop_time(cardNumber, axis.Channel, decelerationTime), "设置轴 " + axis.Name + " 停车时间");
                axis.Unsettled = true;
                try { Check(LTDMC.dmc_vmove(cardNumber, axis.Channel, direction == MotionDirection.Positive ? (ushort)1 : (ushort)0), "启动轴 " + axis.Name + " 点动"); }
                catch (Exception error) { startError = error; }
            }
            if (startError != null)
            {
                try { await StopAsync(axis, AxisStopMode.Controlled, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception stopError) { throw new AggregateException("雷赛点动启动失败且停车失败。", startError, stopError); }
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(startError).Throw();
            }
        }
        /// <summary>按控制器已配置的总线回零参数执行回零并核对实际完成反馈。</summary>
        internal async Task HomeAsync(LeadshineBusAxis axis, int expectedStopVersion, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Exception startError = null;
            int stopVersion;
            lock (NativeLock)
            {
                RequireActionSession();
                if (axis.StopVersion != expectedStopVersion) throw new OperationCanceledException("雷赛轴 " + axis.Name + " 的待执行命令已被停止撤销。");
                cancellationToken.ThrowIfCancellationRequested();
                AxisStatus state = ReadStatus(axis);
                if (axis.Unsettled || axis.ServoTransitionPending || !state.ServoEnabled || state.AlarmActive || !state.HasStoppedMotionFeedback()
                    || state.PositiveLimitActive != false || state.NegativeLimitActive != false)
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 未使能、有报警或未停稳，不能回零。");
                ushort homeMode = 0;
                double lowSpeed = 0, highSpeed = 0, accelerationTime = 0, decelerationTime = 0, offset = 0;
                Check(LTDMC.nmc_get_home_profile(cardNumber, axis.Channel, ref homeMode,
                    ref lowSpeed, ref highSpeed, ref accelerationTime, ref decelerationTime, ref offset),
                    "读取轴 " + axis.Name + " 回零参数");
                if (double.IsNaN(lowSpeed) || double.IsInfinity(lowSpeed) || lowSpeed <= 0
                    || double.IsNaN(highSpeed) || double.IsInfinity(highSpeed) || highSpeed <= 0
                    || double.IsNaN(accelerationTime) || double.IsInfinity(accelerationTime) || accelerationTime <= 0
                    || double.IsNaN(decelerationTime) || double.IsInfinity(decelerationTime) || decelerationTime <= 0
                    || double.IsNaN(offset) || double.IsInfinity(offset))
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 的控制器回零参数无效。");
                LeadshineHomeProfile expected = axis.HomeProfile;
                if (homeMode != expected.Mode
                    || Math.Abs(lowSpeed - expected.LowSpeed) > Math.Max(0.000001, Math.Abs(expected.LowSpeed) * 0.000000001)
                    || Math.Abs(highSpeed - expected.HighSpeed) > Math.Max(0.000001, Math.Abs(expected.HighSpeed) * 0.000000001)
                    || Math.Abs(accelerationTime - expected.AccelerationSeconds) > Math.Max(0.000001, Math.Abs(expected.AccelerationSeconds) * 0.000000001)
                    || Math.Abs(decelerationTime - expected.DecelerationSeconds) > Math.Max(0.000001, Math.Abs(expected.DecelerationSeconds) * 0.000000001)
                    || Math.Abs(offset - expected.Offset) > Math.Max(0.000001, Math.Abs(expected.Offset) * 0.000000001))
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 的控制器回零模式、速度、时间或偏移与设备配置不一致。");
                axis.Homed = false;
                stopVersion = axis.StopVersion;
                axis.Unsettled = true;
                try { Check(LTDMC.nmc_home_move(cardNumber, axis.Channel), "启动轴 " + axis.Name + " 回零"); }
                catch (Exception error) { startError = error; }
            }
            try
            {
                if (startError != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(startError).Throw();
                DateTime startDeadline = DateTime.UtcNow.AddSeconds(5);
                DateTime finishDeadline = DateTime.UtcNow.AddMinutes(2);
                bool observedStart = false;
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ushort result = 0;
                    AxisStatus state;
                    lock (NativeLock)
                    {
                        RequireActionSession();
                        if (axis.StopVersion != stopVersion) throw new OperationCanceledException("雷赛轴 " + axis.Name + " 已收到停止命令。");
                        state = ReadStatus(axis);
                        Check(LTDMC.dmc_get_home_result(cardNumber, axis.Channel, ref result),
                            "读取轴 " + axis.Name + " 回零结果");
                    }
                    if (state.AlarmActive || !state.ServoEnabled)
                        throw new InvalidOperationException("雷赛轴 " + axis.Name + " 回零期间有报警或伺服关闭。");
                    if (result > 1) throw new InvalidOperationException("雷赛轴 " + axis.Name + " 回零结果无效：" + result);
                    if (state.Moving || result == 0) observedStart = true;
                    if (observedStart && result == 1 && state.HasStoppedMotionFeedback())
                    {
                        lock (NativeLock)
                        {
                            RequireActionSession();
                            if (axis.StopVersion != stopVersion) throw new OperationCanceledException("雷赛轴 " + axis.Name + " 已收到停止命令。");
                            AxisStatus confirmed = ReadStatus(axis);
                            ushort latest = 0;
                            Check(LTDMC.dmc_get_home_result(cardNumber, axis.Channel, ref latest), "复核轴 " + axis.Name + " 回零结果");
                            int reason = 0;
                            Check(LTDMC.dmc_get_stop_reason(cardNumber, axis.Channel, ref reason), "读取轴 " + axis.Name + " 回零停止原因");
                            if (confirmed.AlarmActive || !confirmed.ServoEnabled || !confirmed.HasStoppedMotionFeedback()
                                || confirmed.PositiveLimitActive != false || confirmed.NegativeLimitActive != false
                                || latest != 1 || reason != 0)
                                throw new InvalidOperationException("雷赛轴 " + axis.Name + " 回零结果复核失败，停止原因：" + reason);
                            RequirePositionAgreement(axis, confirmed.Position);
                            axis.Homed = true;
                            axis.RequiresHomingAfterLimit = false;
                            axis.Unsettled = false;
                        }
                        return;
                    }
                    if ((!observedStart && DateTime.UtcNow >= startDeadline) || DateTime.UtcNow >= finishDeadline)
                        throw new TimeoutException("雷赛轴 " + axis.Name + " 回零未确认启动或完成。");
                    await Task.Delay(30, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                try { await StopAsync(axis, AxisStopMode.Controlled, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception stopError) { throw new AggregateException("雷赛回零失败且停车失败。", error, stopError); }
                throw;
            }
        }
        /// <summary>核对状态后切换伺服，并等待总线轴状态机确认。</summary>
        internal async Task SetServoAsync(LeadshineBusAxis axis, bool enabled, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int servoStopVersion;
            lock (NativeLock)
            {
                if (axis.ServoTransitionActive)
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 的伺服切换尚在确认，拒绝并发切换。");
                if (cleanupPending && !axis.ServoTransitionPending) RequireActionSession();
                AxisStatus before = ReadStatus(axis);
                if (enabled && before.AlarmActive)
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 存在报警，不能使能：" + before.AlarmMessage);
                if (axis.Unsettled || !before.HasStoppedMotionFeedback())
                    throw new InvalidOperationException("雷赛轴 " + axis.Name + " 未确认停稳，不能切换伺服。");
                if (IsServoTransitionConfirmed(axis, enabled) && !before.AlarmActive)
                {
                    // 显式重试时，只有重新读到所请求的状态才解除先前未确认门禁。
                    axis.ServoTransitionPending = false;
                    return;
                }
                RequireActionSession();
                axis.ServoTransitionPending = true;
                axis.ServoTransitionActive = true;
                servoStopVersion = axis.StopVersion;
            }
            try
            {
                lock (NativeLock)
                {
                    RequireActionSession();
                    if (axis.StopVersion != servoStopVersion)
                        throw new OperationCanceledException("雷赛轴 " + axis.Name + " 伺服切换前收到停止请求，请核查后重试。");
                    short result = enabled
                        ? LTDMC.nmc_set_axis_enable(cardNumber, axis.Channel)
                        : LTDMC.nmc_set_axis_disable(cardNumber, axis.Channel);
                    Check(result, (enabled ? "使能轴 " : "断使能轴 ") + axis.Name);
                }
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (true)
                {
                    lock (NativeLock)
                    {
                        if (axis.StopVersion != servoStopVersion)
                            throw new OperationCanceledException("雷赛轴 " + axis.Name + " 伺服切换期间收到停止请求，请核查后重试。");
                        AxisStatus status = ReadStatus(axis);
                        if (status.AlarmActive)
                            throw new InvalidOperationException("雷赛轴 " + axis.Name + " 切换伺服时报警：" + status.AlarmMessage);
                        if (IsServoTransitionConfirmed(axis, enabled) && status.HasStoppedMotionFeedback())
                        {
                            axis.ServoTransitionPending = false;
                            break;
                        }
                    }
                    if (DateTime.UtcNow >= deadline)
                        throw new TimeoutException("雷赛轴 " + axis.Name + " 切换伺服后状态未确认，请检查并重试。");
                    await Task.Delay(30).ConfigureAwait(false);
                }
            }
            finally { lock (NativeLock) axis.ServoTransitionActive = false; }
            cancellationToken.ThrowIfCancellationRequested();
        }
        /// <summary>仅将状态机 OP_ENABLE 或 SWITCH_ON_DISABLE 视为对应切换已确认。</summary>
        private bool IsServoTransitionConfirmed(LeadshineBusAxis axis, bool enabled)
        {
            ushort state = 0;
            Check(LTDMC.nmc_get_axis_state_machine(cardNumber, axis.Channel, ref state), "复核轴 " + axis.Name + " 伺服状态机");
            if (state > 7) throw new InvalidOperationException("雷赛轴 " + axis.Name + " 伺服状态机值无效：" + state);
            return enabled ? state == 4 : state == 1;
        }
        /// <summary>发出停车命令后轮询停稳；取消也不能跳过已经发出的停车确认。</summary>
        internal async Task StopAsync(LeadshineBusAxis axis, AxisStopMode mode, CancellationToken cancellationToken)
        {
            ushort sdkMode;
            if (mode == AxisStopMode.Controlled) sdkMode = 0;
            else if (mode == AxisStopMode.Abort) sdkMode = 1;
            else throw new ArgumentOutOfRangeException(nameof(mode));
            int stopVersion = BeginStop(axis);
            bool confirmed = false;
            try
            {
                lock (NativeLock)
                {
                    Check(LTDMC.dmc_stop(cardNumber, axis.Channel, sdkMode), "停止轴 " + axis.Name);
                }
                DateTime deadline = DateTime.UtcNow.AddSeconds(10);
                while (true)
                {
                    lock (NativeLock)
                    {
                        if (!connected) throw new InvalidOperationException("雷赛轴 " + axis.Name + " 停车期间连接已断开。");
                        short done = LTDMC.dmc_check_done(cardNumber, axis.Channel);
                        if (done != 0 && done != 1)
                            throw new InvalidOperationException("雷赛轴 " + axis.Name + " 停车状态读取失败：" + done);
                        double speed = 0;
                        Check(LTDMC.dmc_read_current_speed_unit(cardNumber, axis.Channel, ref speed), "读取轴 " + axis.Name + " 停车速度");
                        if (double.IsNaN(speed) || double.IsInfinity(speed))
                            throw new InvalidOperationException("雷赛轴 " + axis.Name + " 停车速度无效。");
                        if (done == 1 && Math.Abs(speed) <= AxisStatus.StoppedVelocityTolerance)
                        {
                            confirmed = true;
                            return;
                        }
                    }
                    if (DateTime.UtcNow >= deadline)
                        throw new TimeoutException("雷赛轴 " + axis.Name + " 停车后未能确认停稳。");
                    await Task.Delay(30).ConfigureAwait(false);
                }
            }
            finally
            {
                FinishStop(axis, stopVersion, confirmed);
            }
        }
        /// <summary>锁存停车请求；即使调用方取消，也必须保留停车与失败收尾。</summary>
        private int BeginStop(LeadshineBusAxis axis)
        {
            lock (NativeLock)
            {
                if (!connected) throw new InvalidOperationException("雷赛控制卡 " + ControllerId + " 未连接。");
                axis.StopVersion++;
                axis.StopsInProgress++;
                axis.Unsettled = true;
                return axis.StopVersion;
            }
        }
        /// <summary>仅最后一个仍属最新版本且确认停稳的请求可解除门禁；其余情况要求重试。</summary>
        private void FinishStop(LeadshineBusAxis axis, int stopVersion, bool confirmed)
        {
            lock (NativeLock)
            {
                axis.StopsInProgress--;
                if (confirmed && axis.StopsInProgress == 0 && axis.StopVersion == stopVersion)
                    axis.Unsettled = false;
            }
        }
        /// <summary>报警条件与限位均解除、轴已停稳时清除轴错误及停止原因并复核。</summary>
        internal Task ResetAlarmAsync(LeadshineBusAxis axis, CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                lock (NativeLock)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    RequireActionSession();
                    AxisStatus before = ReadStatus(axis);
                    if (axis.Unsettled || !before.HasStoppedMotionFeedback())
                        throw new InvalidOperationException("雷赛轴 " + axis.Name + " 尚未确认停稳，拒绝复位。");
                    uint inputs = LTDMC.dmc_axis_io_status(cardNumber, axis.Channel);
                    if ((inputs & ~0xDFu) != 0 || (inputs & 0x0Fu) != 0
                        || before.PositiveLimitActive != false || before.NegativeLimitActive != false)
                        throw new InvalidOperationException("雷赛轴 " + axis.Name + " 的急停、报警或硬限位输入有效或未知，拒绝复位。");
                    Check(LTDMC.nmc_clear_axis_errcode(cardNumber, axis.Channel), "清除轴 " + axis.Name + " 错误");
                    Check(LTDMC.dmc_clear_stop_reason(cardNumber, axis.Channel), "清除轴 " + axis.Name + " 停止原因");
                    int reason = 0;
                    Check(LTDMC.dmc_get_stop_reason(cardNumber, axis.Channel, ref reason), "复核轴 " + axis.Name + " 停止原因");
                    AxisStatus after = ReadStatus(axis);
                    if (reason != 0 || after.AlarmActive)
                        throw new InvalidOperationException("雷赛轴 " + axis.Name + " 复位后仍有报警或停止原因：" + reason);
                }
            }, cancellationToken);
        }
        /// <summary>读取轴停止命令版本，供排队的运动操作确认未被撤销。</summary>
        internal int GetStopVersion(LeadshineBusAxis axis)
        {
            lock (NativeLock) return axis.StopVersion;
        }
        /// <summary>待清理会话仅允许读取、停车和安全断开，旧引用不得继续发令。</summary>
        private void RequireActionSession()
        {
            if (!connected || cleanupPending)
                throw new InvalidOperationException("雷赛控制卡 " + ControllerId + " 未连接或正在安全清理，拒绝下发动作。");
        }
        /// <summary>确认规划指令位置与编码器反馈均有效且偏差不超过轴到位容差。</summary>
        private void RequirePositionAgreement(LeadshineBusAxis axis, double encoderPosition)
        {
            double commandPosition = 0;
            Check(LTDMC.dmc_get_position_unit(cardNumber, axis.Channel, ref commandPosition), "读取轴 " + axis.Name + " 指令位置");
            if (!PositionsAgree(commandPosition, encoderPosition, axis.Definition.PositionTolerance))
                throw new InvalidOperationException("雷赛轴 " + axis.Name + " 指令位置与反馈位置无效或偏差超过到位容差。");
        }
        /// <summary>比较有限的指令和反馈坐标，容差使用工程单位。</summary>
        private static bool PositionsAgree(double command, double feedback, double tolerance)
        {
            return !double.IsNaN(command) && !double.IsInfinity(command)
                && !double.IsNaN(feedback) && !double.IsInfinity(feedback)
                && !double.IsNaN(tolerance) && !double.IsInfinity(tolerance) && tolerance > 0
                && Math.Abs(command - feedback) <= tolerance;
        }
        /// <summary>将 SDK 原始错误码与卡号、操作一起报告。</summary>
        private void Check(short result, string operation)
        {
            if (result != 0) throw new InvalidOperationException("雷赛卡 " + cardNumber + " 执行" + operation + "失败，SDK 错误码：" + result);
        }
    }
}
