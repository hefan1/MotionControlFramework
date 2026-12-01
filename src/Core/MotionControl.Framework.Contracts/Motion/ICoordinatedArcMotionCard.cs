using System.Collections.Generic;

namespace MotionControl.Framework.Contracts.Motion
{
    /// <summary>可选的同卡两轴平面圆弧能力；不表示支持连续缓冲、整圆、螺旋线或轴间速度衔接。</summary>
    public interface ICoordinatedArcMotionCard
    {
        /// <summary>
        /// 轴列表顺序定义平面 X/Y，终点及圆心均为 mm 绝对坐标。
        /// clockwise 按该有序平面定义，适配器负责转换厂商方向值。
        /// 速度为沿弧长的合成速度，起点与终点必须不同；到位后全组停稳。
        /// 会话、命令身份、在途派发及停止语义与 ICoordinatedMotionCard 完全相同。
        /// </summary>
        ICoordinatedMotionOperation BeginArcAbsolute(string commandId,
            IReadOnlyList<CoordinatedAxisTarget> targets, IReadOnlyList<CoordinatedAxisTarget> centers,
            bool clockwise, AxisMotionProfile profile);
    }
}
