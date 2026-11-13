using System;
using MotionControl.Framework.Contracts.Configuration;

namespace MotionControl.Adapter.MotionCard.Googol.Gen
{
    /// <summary>固高 GEN 轴映射与位置反馈换算配置。</summary>
    public sealed class GenAxisConfiguration
    {
        /// <summary>设备配置的逻辑轴与通道，轴号须为 1 至 64。</summary>
        public AxisHardwareDefinition Axis { get; set; }
        /// <summary>控制器反馈位置单位与一个设备工程单位的比例，须为有限正数。</summary>
        public double PositionUnitsPerEngineeringUnit { get; set; }

        /// <summary>经设备配置确认对应当前轴的规划器编号，使用控制器全局规划轴编号。</summary>
        public short ProfileNumber { get; set; }
        /// <summary>规划器一个设备工程单位对应的脉冲数，必须显式配置为有限正数。</summary>
        public double ProfileUnitsPerEngineeringUnit { get; set; }

        /// <summary>在定位前检查规划器编号与位置、速度的单位换算。</summary>
        internal void ValidateProfile()
        {
            if (ProfileNumber < 1 || ProfileNumber > 64 || !IsPositive(ProfileUnitsPerEngineeringUnit)
                || !IsPositive(DriveEncoderUnitsPerEngineeringUnit))
                throw new InvalidOperationException("固高 GEN 轴 " + Axis.Name + " 的规划器编号或规划单位当量未配置。");
        }
        /// <summary>驱动器 6064h 实际位置一个工程单位对应的原始计数，必须显式配置为有限正数。</summary>
        public double DriveEncoderUnitsPerEngineeringUnit { get; set; }
        /// <summary>是否已经为此轴显式配置并核对驱动器回零参数。</summary>
        public bool HomingConfigured { get; set; }
        /// <summary>驱动器支持的 EtherCAT 回零方式。</summary>
        public short HomingMethod { get; set; }
        /// <summary>驱动器回零高速，单位由驱动器定义。</summary>
        public double HomingSpeedHigh { get; set; }
        /// <summary>驱动器回零低速，单位由驱动器定义。</summary>
        public double HomingSpeedLow { get; set; }
        /// <summary>驱动器回零加速度，单位由驱动器定义。</summary>
        public double HomingAcceleration { get; set; }
        /// <summary>驱动器回零偏移，单位由驱动器定义。</summary>
        public int HomingOffset { get; set; }
        /// <summary>驱动器探针捕获配置，0 表示不使用。</summary>
        public ushort HomingProbeFunction { get; set; }

        /// <summary>在驱动器回零前确认参数已配置且数值有效。</summary>
        internal void ValidateHoming()
        {
            if (!HomingConfigured || HomingMethod == 0 || !IsPositive(HomingSpeedHigh)
                || !IsPositive(HomingSpeedLow) || !IsPositive(HomingAcceleration))
                throw new InvalidOperationException("固高 GEN 轴 " + Axis.Name + " 回零模式、速度或加速度未完成有效配置。");
        }

        /// <summary>判断回零配置是否为有限正数。</summary>
        private static bool IsPositive(double value)
        {
            return value > 0 && !double.IsNaN(value) && !double.IsInfinity(value);
        }
        /// <summary>检查轴标识、通道和反馈换算配置。</summary>
        internal void Validate()
        {
            if (Axis == null || string.IsNullOrWhiteSpace(Axis.Name))
                throw new InvalidOperationException("固高 GEN 轴配置缺少逻辑名称。");
            if (Axis.AxisNumber < 1 || Axis.AxisNumber > 64)
                throw new InvalidOperationException("固高 GEN 轴 " + Axis.Name + " 的轴号必须为 1 至 64。");
            if (double.IsNaN(PositionUnitsPerEngineeringUnit) || double.IsInfinity(PositionUnitsPerEngineeringUnit)
                || PositionUnitsPerEngineeringUnit <= 0)
                throw new InvalidOperationException("固高 GEN 轴 " + Axis.Name + " 的反馈单位换算必须为有限正数。");
        }
    }
}
