using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.TaskEngine.Device
{
    /// <summary>设备经验证后才可提供的插补中断恢复能力；没有此接口时禁止续行。</summary>
    public interface ITaskCoordinatedRecovery
    {
        /// <summary>确认组已停稳并读取所有轴有效停止反馈；未确认时必须抛出异常。</summary>
        Task<IReadOnlyList<CoordinatedAxisTarget>> CaptureStoppedAsync(IReadOnlyList<string> axisNames, CancellationToken token);

        /// <summary>
        /// 恢复前核查实时反馈与记录停位一致、停止位置处于原始线段、轴状态与工艺互锁有效，且控制器允许从此处继续。
        /// 必须使用设备明确配置并经过验证的工程容差；无法确认任一条件时必须抛出异常。
        /// 随后的发令入口还须重新检查实时状态，避免核验之后的状态变化。
        /// </summary>
        Task VerifyResumeAsync(IReadOnlyList<CoordinatedAxisTarget> start,
            IReadOnlyList<CoordinatedAxisTarget> stopped, IReadOnlyList<CoordinatedAxisTarget> targets,
            CancellationToken token);
    }
}
