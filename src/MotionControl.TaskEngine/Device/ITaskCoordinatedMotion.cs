using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.TaskEngine.Device
{
    /// <summary>提供真正的同卡多轴直线插补；取消返回前必须受控停稳，不能确认停稳时必须报错。</summary>
    public interface ITaskCoordinatedMotion
    {
        /// <summary>设备是否已接入完整的插补执行与停止能力。</summary>
        bool SupportsCoordinatedMotion { get; }
        /// <summary>执行绝对直线插补；成功返回表示已确认全组到位并停稳。</summary>
        Task MoveLinearAbsoluteAsync(IReadOnlyList<CoordinatedAxisTarget> targets, AxisMotionProfile profile, CancellationToken cancellationToken);
    }
}
