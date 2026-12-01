using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Safety;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>独立检查当前报警页，不运行过时的设备示例，也不连接硬件。</summary>
    internal static class Program
    {
        [STAThread]
        private static int Main()
        {
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            try
            {
                DiagnosticEventsPageChecks.Run();
                AlarmRestartRecoveryChecks.Run();
                Console.WriteLine("PASS: 当前报警页面、恢复阻断与读取异常。");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
            finally { app.Shutdown(); }
        }
    }

    /// <summary>只读页面不得连接或断开控制器。</summary>
    internal sealed class GuardCard : IMotionCard
    {
        public int Calls { get; private set; }
        public string ControllerId => "ReadOnlyCheck";
        public bool IsConnected => false;
        public IReadOnlyCollection<IAxis> Axes => Array.Empty<IAxis>();
        public Task ConnectAsync(CancellationToken token) { Calls++; throw new InvalidOperationException("页面禁止连接检查卡。"); }
        public Task DisconnectAsync(CancellationToken token) { Calls++; throw new InvalidOperationException("页面禁止断开检查卡。"); }
    }

    /// <summary>只读页面不得读取安全硬件。</summary>
    internal sealed class GuardSafety : IMachineSafetyStatus
    {
        public Task<bool> ReadEmergencyStopActiveAsync(CancellationToken token)
        { throw new InvalidOperationException("只读页面不应读取安全硬件。"); }
    }
}
