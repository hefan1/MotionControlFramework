using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace MotionControl.Framework.Contracts.Motion
{
    /// <summary>控制卡提供的同卡多轴直线插补能力；不同于多轴分别定位。</summary>
    public interface ICoordinatedMotionCard
    {
        /// <summary>
        /// 以 mm 为单位登记一次到各轴绝对目标的直线运动，并返回可跟踪的动作凭证。
        /// 返回前绑定当前会话并登记动作；实际下发可异步进行。
        /// 调用方在下发前负责取得全部轴资源并检查设备状态和互锁。
        /// 每次动作的 commandId 必须唯一，供停止与该次动作关联，禁止旧停止影响后续动作。
        /// 若停止请求先于本动作到达控制器，适配器须确保迟到的本动作不能启动。
        /// 当派发结果不确定时，保留在途凭证并阻止冲突动作，直到停止和反馈得到确认。
        /// </summary>
        ICoordinatedMotionOperation BeginLinearAbsolute(string commandId,
            IReadOnlyList<CoordinatedAxisTarget> targets, AxisMotionProfile profile);
    }

    /// <summary>一次已登记的插补动作；将命令派发和运动完成分开追踪。</summary>
    public interface ICoordinatedMotionOperation
    {
        /// <summary>原始运动命令的派发已经结算；失败或未知必须报告错误。</summary>
        Task DispatchCompletion { get; }

        /// <summary>全部轴已停稳且反馈到位后成功完成；停止、故障或未知不能报告成功。</summary>
        Task Completion { get; }

        /// <summary>按该动作身份请求受控组停止并确认；不等待运动完成凭证，失败或未知须报错。</summary>
        Task StopAsync(CancellationToken cancellationToken);
    }

    /// <summary>一根逻辑直线轴的绝对目标，位置单位为 mm。</summary>
    public sealed class CoordinatedAxisTarget
    {
        /// <summary>创建目标；输入的逻辑名称和位置由调用方及适配器校验。</summary>
        public CoordinatedAxisTarget(string axisName, double position)
        {
            AxisName = axisName;
            Position = position;
        }

        /// <summary>逻辑轴名称。</summary>
        public string AxisName { get; }

        /// <summary>绝对目标位置，单位 mm。</summary>
        public double Position { get; }
    }
}
