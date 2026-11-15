namespace MotionControl.EquipmentProjects
{
    /// <summary>已经落盘的独立空白设备工程路径，不代表已切换当前运行会话。</summary>
    public sealed class MachineProjectCreationResult
    {
        /// <summary>由创建服务提供经过校验的最终路径。</summary>
        internal MachineProjectCreationResult(string root, string machineDirectory, string projectFilePath, string machineId, string machineName)
        {
            ConfigurationRootDirectory = root;
            MachineDirectory = machineDirectory;
            ProjectFilePath = projectFilePath;
            MachineId = machineId;
            MachineName = machineName;
        }
        /// <summary>传给 Host 配置存储的绝对根目录。</summary>
        public string ConfigurationRootDirectory { get; }
        /// <summary>设备配置所在的绝对目录，位于工程根目录下。</summary>
        public string MachineDirectory { get; }
        /// <summary>“打开设备工程”入口标记文件的绝对路径。</summary>
        public string ProjectFilePath { get; }
        /// <summary>与当前 Host 约定一致的设备实例标识。</summary>
        public string MachineId { get; }
        /// <summary>规范化后的设备显示名称。</summary>
        public string MachineName { get; }
    }
}
