using System;

namespace MotionControl.Adapter.MotionCard.Leadshine
{
    /// <summary>可信设备配置中的 DMC-E 总线轴回零参数，速度与偏移使用该轴工程单位。</summary>
    public sealed class LeadshineHomeProfile
    {
        /// <summary>创建待与控制器现有配置比对的回零参数；加减速采用秒。</summary>
        public LeadshineHomeProfile(ushort mode, double lowSpeed, double highSpeed,
            double accelerationSeconds, double decelerationSeconds, double offset)
        {
            if (!IsPositive(lowSpeed) || !IsPositive(highSpeed)
                || !IsPositive(accelerationSeconds) || !IsPositive(decelerationSeconds)
                || double.IsNaN(offset) || double.IsInfinity(offset))
                throw new ArgumentOutOfRangeException(nameof(lowSpeed), "雷赛回零速度、时间或偏移参数无效。");
            Mode = mode;
            LowSpeed = lowSpeed;
            HighSpeed = highSpeed;
            AccelerationSeconds = accelerationSeconds;
            DecelerationSeconds = decelerationSeconds;
            Offset = offset;
        }

        /// <summary>控制器和驱动器协商后的总线回零模式。</summary>
        public ushort Mode { get; private set; }
        /// <summary>回零低速，工程单位每秒。</summary>
        public double LowSpeed { get; private set; }
        /// <summary>回零高速，工程单位每秒。</summary>
        public double HighSpeed { get; private set; }
        /// <summary>回零加速时间，单位秒。</summary>
        public double AccelerationSeconds { get; private set; }
        /// <summary>回零减速时间，单位秒。</summary>
        public double DecelerationSeconds { get; private set; }
        /// <summary>控制器回零偏移，单位为轴的工程单位。</summary>
        public double Offset { get; private set; }
        /// <summary>检查参数为有限正数。</summary>
        private static bool IsPositive(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value) && value > 0;
        }
    }
}
