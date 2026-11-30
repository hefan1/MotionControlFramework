namespace MotionControl.EquipmentProjects
{
    /// <summary>从空白创建设备工程的规模；数量仅生成待配置条目，不代表硬件或工艺已就绪。</summary>
    public sealed class MachineProjectCreationSettings
    {
        /// <summary>当前软件控制器允许的最大物理轴容量。</summary>
        public const int MaximumPhysicalAxisCount = 64;
        /// <summary>当前软件控制器每个方向允许的最大数字 IO 数量。</summary>
        public const int MaximumDigitalIoCount = 4096;
        /// <summary>空白工程一次创建的最大工位数量。</summary>
        public const int MaximumStationCount = 128;
        /// <summary>设备工程标识，1 至 32 个英文字母、数字、横线或下划线且以字母开头；null 兼容旧调用，使用 Machine01。它不改变运行目录或任务实例。</summary>
        public string EquipmentId { get; set; }
        /// <summary>显示名称，去除首尾空白后须为 1 至 80 个字符。</summary>
        public string MachineName { get; set; } = "新设备";
        /// <summary>控制器物理轴容量，1 至 64；不自动生成相同数量的逻辑轴。</summary>
        public int PhysicalAxisCount { get; set; } = 16;
        /// <summary>待配置的逻辑轴数量，0 至物理轴容量；未使用通道不生成逻辑轴。</summary>
        public int UsedAxisCount { get; set; }
        /// <summary>待命名并确认极性的数字输入数量，0 至 4096；不自动指定急停输入。</summary>
        public int DigitalInputCount { get; set; }
        /// <summary>待命名并确认极性的数字输出数量，0 至 4096。</summary>
        public int DigitalOutputCount { get; set; }
        /// <summary>初始禁用且未绑定任务的工位数量，0 至 128。</summary>
        public int StationCount { get; set; } = 1;
        /// <summary>软件控制器本机端口，1 至 65535；创建时不启动或连接控制器。</summary>
        public int SoftwarePort { get; set; } = 18520;
    }
}
