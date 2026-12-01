using System.Threading;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Definitions;

namespace MotionControl.TaskEngine.Device
{
    /// <summary>任务路径的可选设备端口；调用方须持有整条路径的轴和输出资源。</summary>
    public interface ITaskCoordinatedPathMotion
    {
        bool SupportsCoordinatedPathMotion { get; }
        /// <summary>执行并核实全部段及边界输出；取消返回前受控收尾，未知收尾必须报错。</summary>
        Task ExecuteTaskPathAsync(CoordinatedPathNode path, TaskPathStopRequest stopRequest, CancellationToken cancellationToken);
    }
}
