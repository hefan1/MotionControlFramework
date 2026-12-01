using System;

namespace MotionControl.VirtualController
{
    internal sealed partial class VirtualAxis
    {
        /// <summary>插补保持可信坐标和全部硬限位释放；任一限位有效均锁存故障并要求重新回零。</summary>
        public bool ConfirmGroupMotionState()
        {
            if (!_servo || !_homed || _requiresSensorHome || _alarm) return false;
            if (_sensorRule != null && (SensorNegativeLimit() || SensorPositiveLimit()))
            {
                SensorStopWithAlarm("插补硬限位有效，整组停止并要求重新回零。", true);
                return false;
            }
            return true;
        }

        /// <summary>对真实物理坐标逐个校验端点和圆弧解析极值；即使信号卡低也不允许越过模型机械范围。</summary>
        public void ValidateGroupTravel(double position)
        {
            double physical = position + _coordinateOffset;
            if (double.IsNaN(physical) || double.IsInfinity(physical)) throw new ArgumentException("插补物理坐标无效。");
            if (_sensorRule != null && (physical <= _sensorRule.NegativeLimit || physical >= _sensorRule.PositiveLimit))
                throw new InvalidOperationException("插补轨迹触及或越过硬限位模型范围，已拒绝运动。");
        }
    }
}
