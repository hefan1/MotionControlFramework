namespace MotionControl.Adapter.MotionCard.Googol.Gen
{
    /// <summary>逻辑输出在控制器输出 PDO 映像中的地址。</summary>
    public sealed class GenOutputConfiguration
    {
        /// <summary>IO 映射中的逻辑名称。</summary>
        public string Name { get; set; }

        /// <summary>以字节计的输出 PDO 绝对偏移，由现场总线映射确认。</summary>
        public ushort PdoByteOffset { get; set; }

        /// <summary>字节中的位号，从 0 到 7。</summary>
        public byte Bit { get; set; }

        /// <summary>高电平是否表示逻辑有效。</summary>
        public bool ActiveHigh { get; set; }
    }
}
