namespace MotionControl.TaskEngine.Preparation
{
    /// <summary>仅保存在内存中的准备编辑内容及来源；不包含任务草稿，也不代表运行会话已更新。</summary>
    public sealed class TaskStationPreparationEditDocument
    {
        /// <summary>创建本次编辑的存储实例，阻止同编号同内容的另一工程接收旧页面内容。</summary>
        internal TaskStationPreparationStore Owner { get; }
        /// <summary>准备配置所属的设备标识。</summary>
        public string MachineId { get; }
        /// <summary>可编辑的准备定义；新增和删除均只修改本对象，直到明确更新文件。</summary>
        public TaskStationPreparationConfiguration Configuration { get; }
        /// <summary>读取时正式任务、工位、准备及资源配置的字节签名。</summary>
        public string BaseSignature { get; internal set; }
        /// <summary>读取时准备文件的字节签名，文件不存在时为 null。</summary>
        internal string PreparationSignature { get; }
        /// <summary>写入后来源无法确认时禁止使用该文档继续编辑保存。</summary>
        internal bool RequiresReload { get; set; }
        /// <summary>最近一次检查通过的冻结内容；调用方不能自行授予检查通过状态。</summary>
        internal string CheckedContent { get; set; }
        /// <summary>准备已更新但任务草稿未自动同步时的原因，空值表示未发生同步故障。</summary>
        public string TaskDraftSyncWarning { get; internal set; }

        /// <summary>存储入口在来源一致时建立编辑内容，不写文件。</summary>
        internal TaskStationPreparationEditDocument(TaskStationPreparationStore owner, string machineId,
            TaskStationPreparationConfiguration configuration, string signature, string preparationSignature)
        {
            Owner = owner;
            MachineId = machineId;
            Configuration = configuration;
            BaseSignature = signature;
            PreparationSignature = preparationSignature;
        }
    }
}
