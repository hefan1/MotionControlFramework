using System;
using System.Collections.Generic;

namespace MotionControl.EquipmentProjects
{
    /// <summary>已经预检的工程包快照；应用只能使用原始快照并再次检查现场配置未变化。</summary>
    public sealed class MachineProjectPreview
    {
        /// <summary>创建只能由工程包服务填充的只读预览。</summary>
        internal MachineProjectPreview() { }
        /// <summary>v2 根入口的设备名称。</summary>
        public string EquipmentName { get; internal set; }
        /// <summary>v2 工程固定由任务列表执行；保留供现有调用方过渡。</summary>
        public string ExecutionOwner { get; internal set; }
        /// <summary>根入口的设备标识；与内部运行实例编号分开。</summary>
        public string EquipmentId { get { return ProjectIdentity?.EquipmentId; } }
        /// <summary>控制器后端名称。</summary>
        public string ControllerBackend { get; internal set; }
        /// <summary>当前工程生成的控制器变更候选；只写入实际变化的配置文件。</summary>
        public bool IsControllerChange { get; internal set; }
        /// <summary>只向仍保持原始内容的新建设备载入；应用时再次复核，并事务式替换初始空草稿。</summary>
        public bool IsInitialLoad { get; internal set; }
        /// <summary>导出设备标识；导入时任务清单可绑定当前设备标识。</summary>
        public string SourceMachineId { get; internal set; }
        /// <summary>实际将接收导入的本机设备标识，与包的导出来源分别展示。</summary>
        public string TargetMachineId { get; internal set; }
        /// <summary>待导入的配置文件。</summary>
        public IReadOnlyList<string> Files { get; internal set; }
        /// <summary>包内文件与已读取现有配置的并集；仅用于预览，不表示这些文件都来自工程包。</summary>
        public IReadOnlyList<string> MergedFiles { get; internal set; }
        /// <summary>包中未包含、应用后继续保留的已读取现有配置文件。</summary>
        public IReadOnlyList<string> RetainedFiles { get; internal set; }
        /// <summary>相对当前设备的新增、修改及保留说明；导入不会删除包外文件。</summary>
        public IReadOnlyList<string> Changes { get; internal set; }
        /// <summary>供工程师核查的不可自动判定事项。</summary>
        public IReadOnlyList<string> Warnings { get; internal set; }
        /// <summary>绑定创建该预览的服务对象，防止跨设备复用。</summary>
        internal object Owner { get; set; }
        internal EquipmentProjectIdentity ProjectIdentity { get; set; }
        internal string TargetProjectHash { get; set; }
        /// <summary>经过校验且不对外暴露的文件快照。</summary>
        internal Dictionary<string, string> Contents { get; set; }
        /// <summary>预览时目标设备的配置快照，不含运行或恢复记录。</summary>
        internal Dictionary<string, string> CurrentContents { get; set; }
        /// <summary>预览时原始配置字节，用于在事务备份中保留 BOM 和原始编码字节。</summary>
        internal Dictionary<string, byte[]> CurrentBytes { get; set; }
        /// <summary>预览时设备配置签名，用于拒绝覆盖期间的外部更改。</summary>
        internal string TargetSignature { get; set; }
        /// <summary>首次载入时原始草稿的冻结字节，供同一事务备份与回滚。</summary>
        internal byte[] InitialDraftBytes { get; set; }
        /// <summary>从候选正式文件建立的新工作区，避免旧空草稿遮住载入任务。</summary>
        internal string InitialDraftContent { get; set; }

        /// <summary>读取预览时包内配置原文；不读取其他路径或设备运行记录。</summary>
        public string GetFileContent(string relativePath)
        {
            if (relativePath == null || Contents == null || !Contents.TryGetValue(relativePath, out string value))
                throw new ArgumentException("工程包不包含此配置文件。", nameof(relativePath));
            return value;
        }

        /// <summary>读取预览时当前设备对应配置；文件不存在时返回 null。</summary>
        public string GetCurrentFileContent(string relativePath)
        {
            if (relativePath == null || CurrentContents == null) throw new ArgumentNullException(nameof(relativePath));
            return CurrentContents.TryGetValue(relativePath, out string value) ? value : null;
        }
    }
}
