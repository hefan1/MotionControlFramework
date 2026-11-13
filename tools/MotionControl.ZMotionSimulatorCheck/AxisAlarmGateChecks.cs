using System;
using System.Reflection;
using MotionControl.Adapter.MotionCard.ZMotion;

namespace MotionControl.ZMotionSimulatorCheck
{
    /// <summary>离线验证正运动轴状态位准入，不连接 SDK 或控制器。</summary>
    internal static class AxisAlarmGateChecks
    {
        /// <summary>确认每种已知报警均拒绝，限位状态交给具体操作处理。</summary>
        internal static int Run()
        {
            try
            {
                var method = typeof(ZMotionCard).GetMethod("EnsureNoActiveAxisAlarm",
                    BindingFlags.NonPublic | BindingFlags.Static);
                if (method == null) throw new InvalidOperationException("找不到轴报警准入检查。");
                method.Invoke(null, new object[] { "X", 0, "定位" });
                method.Invoke(null, new object[] { "X", 1 << 4, "定位" });
                foreach (int bit in new[] { 2, 3, 8, 18, 20, 21, 22 })
                {
                    try
                    {
                        method.Invoke(null, new object[] { "X", 1 << bit, "定位" });
                        throw new InvalidOperationException("报警位 " + bit + " 未被拒绝。");
                    }
                    catch (TargetInvocationException error)
                    {
                        if (!(error.InnerException is InvalidOperationException)
                            || !error.InnerException.Message.Contains("X"))
                            throw;
                    }
                }
                Console.WriteLine("正运动轴报警位准入离线检查通过，未连接 SDK。");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }
    }
}
