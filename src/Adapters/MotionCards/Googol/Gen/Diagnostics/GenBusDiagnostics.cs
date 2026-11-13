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