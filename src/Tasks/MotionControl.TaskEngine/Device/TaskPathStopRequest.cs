using System.Threading;

namespace MotionControl.TaskEngine.Device
{
    /// <summary>
    /// 整条路径的一次停止意图；同步冻结时只写内存，不调用设备或取消回调。
    /// 设备须在各段边界及派发前检查；执行器另行取消当前段并等待真实停止结算。
    /// 请求不可撤销，恢复运行必须核查现场并创建新的任务会话。
    /// </summary>
    public sealed class TaskPathStopRequest
    {
        private int _requested;
        public bool IsRequested => Volatile.Read(ref _requested) != 0;
        public void RequestStop() { Interlocked.Exchange(ref _requested, 1); }
    }
}
