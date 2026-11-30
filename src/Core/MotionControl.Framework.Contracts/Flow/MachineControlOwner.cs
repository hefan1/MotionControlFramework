namespace MotionControl.Framework.Contracts.Flow
{
    /// <summary>
    /// 当前独占设备命令权的自动执行入口；手动操作另由整机状态与命令门禁控制。
    /// </summary>
    public enum MachineControlOwner
    {
        /// <summary>没有任务会话接管设备，可按手动操作门禁调试。</summary>
        None = 0,

        /// <summary>任务定义执行入口，由 TaskEngine 按任务文件驱动设备。</summary>
        TaskEngine = 2
    }
}
