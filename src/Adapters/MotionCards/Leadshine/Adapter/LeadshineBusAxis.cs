using System;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.Adapter.MotionCard.Leadshine
{
    /// <summary>雷赛总线轴，将轴命令转交所属卡会话；实际硬件能力须按 SDK 和卡型验证。</summary>
    internal sealed class LeadshineBusAxis : IAxis
    {
        /// <summary>所属总线卡会话。</summary>
        private readonly LeadshineBusMotionCard card;
        /// <summary>构造映射轴并保存期望脉冲当量。</summary>
        internal LeadshineBusAxis(LeadshineBusMotionCard card, string name, ushort channel, double pulsesPerUnit, MotionControl.Framework.Contracts.Configuration.AxisHardwareDefinition definition, LeadshineHomeProfile homeProfile, LeadshineAxisNodeAddress nodeAddress)
        {
            this.card = card;
            Name = name;
            Channel = channel;
            PulsesPerUnit = pulsesPerUnit;
            Definition = definition;
            HomeProfile = homeProfile;
            NodeAddress = nodeAddress;
        }
        /// <summary>设备逻辑轴名称。</summary>
        public string Name { get; private set; }
        /// <summary>SDK 中的物理轴号。</summary>
        internal ushort Channel { get; private set; }
        /// <summary>设备配置中的每工程单位脉冲数。</summary>
        internal double PulsesPerUnit { get; private set; }
        /// <summary>设备配置中期望的控制器回零参数。</summary>
        internal LeadshineHomeProfile HomeProfile { get; private set; }
        /// <summary>设备配置要求的 EtherCAT 从站及子地址。</summary>
        internal LeadshineAxisNodeAddress NodeAddress { get; private set; }
        /// <summary>本次连接成功确认回零后为真，断连时清除。</summary>
        internal bool Homed { get; set; }
        /// <summary>停止请求的版本，防止旧动作在停止后报告成功。</summary>
        internal int StopVersion { get; set; }
        /// <summary>已经发出或可能发出的命令尚未确认收尾。</summary>
        internal bool Unsettled { get; set; }
        /// <summary>尚未完成的停车请求数量，避免较早请求清除较新的停车门禁。</summary>
        internal int StopsInProgress { get; set; }
        /// <summary>伺服切换已发出但尚未获得所要求的状态反馈；只可通过显式重试消除。</summary>
        internal bool ServoTransitionPending { get; set; }
        /// <summary>伺服切换正在等待状态反馈，防止并发切换。</summary>
        internal bool ServoTransitionActive { get; set; }
        /// <summary>保存软限位和到位容差配置。</summary>
        internal MotionControl.Framework.Contracts.Configuration.AxisHardwareDefinition Definition { get; private set; }
        /// <summary>同一轴的回零与定位请求互斥，停止请求不受此门禁阻塞。</summary>
        internal readonly SemaphoreSlim MotionGate = new SemaphoreSlim(1, 1);
        /// <summary>硬限位触发后必须重新回零。</summary>
        internal bool RequiresHomingAfterLimit { get; set; }
        /// <summary>从已连接控制器读取状态，未知限位保持未知。</summary>
        public Task<AxisStatus> ReadStatusAsync(CancellationToken cancellationToken)
        {
            return Task.Run(() => card.ReadStatus(this), cancellationToken);
        }
        /// <summary>检查报警及总线状态后使能并确认状态机。</summary>
        public Task EnableServoAsync(CancellationToken cancellationToken) { return card.SetServoAsync(this, true, cancellationToken); }
        /// <summary>先确认停稳，再断使能并确认状态机。</summary>
        public Task DisableServoAsync(CancellationToken cancellationToken) { return card.SetServoAsync(this, false, cancellationToken); }
        /// <summary>使用控制器已配置的参数启动回零并确认完成。</summary>
        public async Task HomeAsync(CancellationToken cancellationToken) { int version = card.GetStopVersion(this); await MotionGate.WaitAsync(cancellationToken).ConfigureAwait(false); try { await card.HomeAsync(this, version, cancellationToken).ConfigureAwait(false); } finally { MotionGate.Release(); } }
        /// <summary>执行绝对定位并等待位置和停稳反馈。</summary>
        public async Task MoveAbsoluteAsync(double position, AxisMotionProfile profile, CancellationToken cancellationToken) { int version = card.GetStopVersion(this); await MotionGate.WaitAsync(cancellationToken).ConfigureAwait(false); try { await card.MoveAsync(this, position, profile, false, version, cancellationToken).ConfigureAwait(false); } finally { MotionGate.Release(); } }
        /// <summary>按当前反馈位置计算并执行相对定位。</summary>
        public async Task MoveRelativeAsync(double distance, AxisMotionProfile profile, CancellationToken cancellationToken) { int version = card.GetStopVersion(this); await MotionGate.WaitAsync(cancellationToken).ConfigureAwait(false); try { await card.MoveAsync(this, distance, profile, true, version, cancellationToken).ConfigureAwait(false); } finally { MotionGate.Release(); } }
        /// <summary>核对运动状态、方向和限位后启动点动。</summary>
        public async Task StartJogAsync(MotionDirection direction, AxisMotionProfile profile, CancellationToken cancellationToken) { int version = card.GetStopVersion(this); await MotionGate.WaitAsync(cancellationToken).ConfigureAwait(false); try { await card.StartJogAsync(this, direction, profile, version, cancellationToken).ConfigureAwait(false); } finally { MotionGate.Release(); } }
        /// <summary>下发受控停止或中止并等待读回停稳。</summary>
        public Task StopAsync(AxisStopMode stopMode, CancellationToken cancellationToken) { return card.StopAsync(this, stopMode, cancellationToken); }
        /// <summary>确认报警条件解除后清除轴错误与停止原因。</summary>
        public Task ResetAlarmAsync(CancellationToken cancellationToken) { return card.ResetAlarmAsync(this, cancellationToken); }
        /// <summary>生成包含逻辑轴和操作的未支持信息。</summary>
        private NotSupportedException Unsupported(string operation)
        {
            return new NotSupportedException("雷赛总线轴 '" + Name + "' 尚未实现并验证" + operation + "，未发送命令。");
        }
    }
}
