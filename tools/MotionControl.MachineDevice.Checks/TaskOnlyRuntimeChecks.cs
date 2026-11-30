using System;
using System.Threading;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.MachineDevice.Checks
{
    internal static partial class Program
    {
        /// <summary>任务已实际持权时，启动提示要读取轴反馈，未知速度不能被报成可启动。</summary>
        private static void TaskStartReadinessUsesTaskOwner()
        {
            var axis = new FakeAxis("X");
            var device = CreateDevice(axis, new FakeLogicalIo(), out _, out MachineRuntime runtime);
            runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            runtime.ResetAsync(CancellationToken.None).GetAwaiter().GetResult();
            device.ClaimMachine(null);

            string readyReason = runtime.GetAutomaticStartBlockReasonAsync(CancellationToken.None)
                .GetAwaiter().GetResult();
            Ensure(readyReason == null, "任务已持权且反馈正常，仍被其他自动入口拦截：" + readyReason);

            axis.ReportedVelocity = double.NaN;
            string unknownReason = runtime.GetAutomaticStartBlockReasonAsync(CancellationToken.None)
                .GetAwaiter().GetResult();
            Ensure(unknownReason != null && unknownReason.Contains("速度状态未知"),
                "任务轴速度未知时未给出具体拒绝原因：" + unknownReason);
            axis.ReportedVelocity = 0;
            device.ReleaseMachine(null);
            runtime.DisconnectAsync(CancellationToken.None).GetAwaiter().GetResult();
        }
    }
}
