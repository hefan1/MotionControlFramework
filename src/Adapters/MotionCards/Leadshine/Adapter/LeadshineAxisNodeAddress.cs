namespace MotionControl.Adapter.MotionCard.Leadshine
{
    /// <summary>设备项目明确指定的 EtherCAT 从站地址及子地址。</summary>
    public sealed class LeadshineAxisNodeAddress
    {
        /// <summary>创建需要与控制器实际轴节点地址核对的配置。</summary>
        public LeadshineAxisNodeAddress(ushort slaveAddress, ushort subAddress)
        {
            SlaveAddress = slaveAddress;
            SubAddress = subAddress;
        }
        /// <summary>从站地址，含义和编号遵循所用雷赛 SDK。</summary>
        public ushort SlaveAddress { get; private set; }
        /// <summary>轴子地址，含义和编号遵循所用雷赛 SDK。</summary>
        public ushort SubAddress { get; private set; }
    }
}
