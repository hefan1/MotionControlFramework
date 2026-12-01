namespace MotionControl.Framework.Runtime.Machine
{
    public sealed partial class MachineRuntime
    {
        /// <summary>与启动和手动任务入口同源的准备资格提示；真正下发前仍须实时复核现场。</summary>
        public string PreparationStartBlockReason => GetPreparationStartBlockReason();
    }
}
