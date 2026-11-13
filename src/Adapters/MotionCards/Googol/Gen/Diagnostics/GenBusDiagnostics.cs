using System;
using MotionControl.VendorApi.Googol.Gen;

namespace MotionControl.Googol.Gen.Diagnostics
{
    /// <summary>GEN 总线诊断读取，调用方必须已在本进程中建立控制器会话。</summary>
    public static class GenBusDiagnostics
    {
        /// <summary>读取已建立会话的总线通讯状态，返回值 1 表示通讯完全建立。</summary>
        public static short ReadBusReady(short core)
        {
            short status;
            short error = GenNative.GTN_IsEcatReady(core, out status);
            if (error != 0)
            {
                throw new InvalidOperationException("固高 GEN 读取总线状态失败，内核 " + core + "，厂商错误码 " + error + "。");
            }

            if (status != 0 && status != 1)
            {
                throw new InvalidOperationException("固高 GEN 总线状态值无法识别，内核 " + core + "，状态 " + status + "。");
            }

            return status;
        }

        /// <summary>
        /// 读取一根轴的实际位置和速度。结果使用控制器当前的轴位置单位和每毫秒速度，
        /// 不默认控制器当量等于设备工程单位，不据此声明轴已停稳。
        /// </summary>
        public static void ReadAxisEncoderFeedback(short core, short axis, out double position, out double velocityPerMillisecond)
        {
            uint positionClock;
            short positionError = GenNative.GetSingleAxisEncoderPosition(core, axis, out position, out positionClock);
            if (positionError != 0)
            {
                throw new InvalidOperationException("固高 GEN 读取轴位置失败，内核 " + core + "，轴 " + axis + "，厂商错误码 " + positionError + "。");
            }

            uint velocityClock;
            short velocityError = GenNative.GetSingleAxisEncoderVelocity(core, axis, out velocityPerMillisecond, out velocityClock);
            if (velocityError != 0)
            {
                throw new InvalidOperationException("固高 GEN 读取轴速度失败，内核 " + core + "，轴 " + axis + "，厂商错误码 " + velocityError + "。");
            }

            if (double.IsNaN(position) || double.IsInfinity(position)
                || double.IsNaN(velocityPerMillisecond) || double.IsInfinity(velocityPerMillisecond))
            {
                throw new InvalidOperationException("固高 GEN 轴反馈包含无效位置或速度，内核 " + core + "，轴 " + axis + "。");
            }
        }
        /// <summary>读取一个轴的原始状态位和控制器时钟，不修改设备状态。</summary>
        public static int ReadAxisStatus(short core, short axis, out uint clock)
        {
            int status;
            short error = GenNative.GetSingleAxisStatus(core, axis, out status, out clock);
            if (error != 0)
            {
                throw new InvalidOperationException("固高 GEN 读取轴状态失败，内核 " + core + "，轴 " + axis + "，厂商错误码 " + error + "。");
            }

            return status;
        }
    }
}