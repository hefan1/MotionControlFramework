using System;
using System.Collections.Generic;

namespace MotionControl.Host.Wpf.Recovery
{
    /// <summary>保存本机变量快照与待核查原因，不承载跨进程工步续跑。</summary>
    public sealed class MachineRecoveryDocument
    {
        /// <summary>恢复文件格式版本，变更字段含义时需要升级。</summary>
        public int SchemaVersion { get; set; }

        /// <summary>该恢复文件所属的稳定设备编号。</summary>
        public string MachineId { get; set; }

        /// <summary>保存时设备配置文件集合的校验值。</summary>
        public string ConfigurationSignature { get; set; }

        /// <summary>加载时发现签名不匹配；仅用于本次会话保护原恢复记录，不写入文件。</summary>
        [Newtonsoft.Json.JsonIgnore]
        internal bool ConfigurationSignatureMismatch { get; set; }

        /// <summary>最近一次保存恢复文件的本机时间。</summary>
        public DateTime SavedAt { get; set; }

        /// <summary>v2 固定为 false；同会话续跑由任务执行器内存状态处理。</summary>
        public bool CanResume { get; set; }

        /// <summary>不能续跑时显示给维护人员的具体原因。</summary>
        public string ResumeBlockedReason { get; set; }

        /// <summary>设备变量关闭前的有效值、类型和最后更新时间。</summary>
        public List<DeviceVariableCheckpoint> DeviceVariables { get; set; }

        /// <summary>创建带有当前文件格式版本和空集合的恢复文档。</summary>
        public MachineRecoveryDocument()
        {
            SchemaVersion = 2;
            DeviceVariables = new List<DeviceVariableCheckpoint>();
            CanResume = false;
            ResumeBlockedReason = "尚无受控暂停时保存的流程断点。";
        }
    }

    /// <summary>保存单个设备变量在本次关闭前的运行值。</summary>
    public sealed class DeviceVariableCheckpoint
    {
        /// <summary>设备流程引用变量时使用的稳定名称。</summary>
        public string Name { get; set; }

        /// <summary>保存时的显示名称，只用于追溯，不作为恢复匹配键。</summary>
        public string DisplayName { get; set; }

        /// <summary>设备变量的 .NET 数据类型名称。</summary>
        public string DataType { get; set; }

        /// <summary>按不受系统区域影响的文本格式保存的运行值。</summary>
        public string CurrentValue { get; set; }

        /// <summary>关闭前运行值是否有效。</summary>
        public bool HasValue { get; set; }

        /// <summary>运行值最后一次更新的本机时间。</summary>
        public DateTime LastUpdated { get; set; }

        /// <summary>保存时的工程单位；旧恢复文件缺失时保留未知。</summary>
        public string EngineeringUnit { get; set; }

        /// <summary>保存时的数值量纲，恢复时与当前定义核对。</summary>
        public string Dimension { get; set; }

        /// <summary>保存时声明的数值下限，仅用于追溯；恢复仍按当前定义检查。</summary>
        public double? MinimumValue { get; set; }

        /// <summary>保存时声明的数值上限。</summary>
        public double? MaximumValue { get; set; }

        /// <summary>保存时的显示精度，原始数值文本不会被舍入。</summary>
        public int? DecimalPlaces { get; set; }

        /// <summary>保存时的稳定采集来源标识，来源改变不能恢复旧值。</summary>
        public string SourceId { get; set; }

        /// <summary>保存时的来源说明，不用于推断控制器或实时采样质量。</summary>
        public string SourceDescription { get; set; }
    }

}
