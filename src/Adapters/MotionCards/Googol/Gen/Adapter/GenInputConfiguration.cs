namespace MotionControl.Adapter.MotionCard.Googol.Gen
{
    /// <summary>固高 EtherCAT 从站输入的逻辑映射，位置使用从站号、字节偏移和位号。</summary>
    public sealed class GenInputConfiguration
    {
        /// <summary>设备流程使用的逻辑输入名称。</summary>
        public string Name { get; set; }
        /// <summary>EtherCAT 总线从站号，包括总线伺服从站。</summary>
        public ushort Slave { get; set; }
        /// <summary>从站输入区域的字节偏移。</summary>
        public ushort ByteOffset { get; set; }
        /// <summary>字节内的位号，范围 0 到 7。</summary>
        public byte Bit { get; set; }
        /// <summary>物理高电平表示逻辑输入有效时为真。</summary>
        public bool ActiveHigh { get; set; }
    }
}
