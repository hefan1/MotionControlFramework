using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Adapter.MotionCard.Virtual;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.VirtualAdapter.Checks
{
    internal static partial class Program
    {
        /// <summary>检查插补轨迹、操作凭证及会话隔离。</summary>
        private static async Task CheckCoordinatedAsync(int port)
        {
            var defs = new[] {
                new AxisHardwareDefinition { Name = "X", ControllerId = "Test", AxisNumber = 0, PositionTolerance = 0.01 },
                new AxisHardwareDefinition { Name = "Y", ControllerId = "Test", AxisNumber = 1, PositionTolerance = 0.01 }
            };
            var card = new VirtualMotionCard("Test", defs, new DigitalIoHardwareDefinition[0], new DigitalIoHardwareDefinition[0], port, DiagnosticsRoot);
            await card.ConnectAsync(CancellationToken.None);
            try
            {
                IAxis x = card.Axes.Single(a => a.Name == "X");
                IAxis y = card.Axes.Single(a => a.Name == "Y");
                await x.EnableServoAsync(CancellationToken.None); await y.EnableServoAsync(CancellationToken.None);
                await x.HomeAsync(CancellationToken.None); await y.HomeAsync(CancellationToken.None);
                var targets = new[] { new CoordinatedAxisTarget("X", 2), new CoordinatedAxisTarget("Y", 1) };
                var zero = new[] { new CoordinatedAxisTarget("X", 0), new CoordinatedAxisTarget("Y", 0) };
                var profile = new AxisMotionProfile(3, 10, 10);
                var missingSafety = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), targets, profile);
                await ExpectFailure(missingSafety.DispatchCompletion, "未绑定急停输入却发出插补。");
                await ExpectFailure(missingSafety.Completion, "未绑定急停输入却返回成功。");
                await card.BindCoordinatedEmergencyInputAsync(900, true, CancellationToken.None);
                string safetyFault = SendRaw(port, "{\"command\":\"setCommandFault\",\"targetCommand\":\"readInput\",\"targetIndex\":900,\"mode\":\"reject\",\"delayMs\":0}");
                if (!safetyFault.Contains("\"ok\":true")) throw new Exception("急停输入故障注入失败：" + safetyFault);
                var unknownSafety = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), targets, profile);
                await ExpectFailure(unknownSafety.DispatchCompletion, "急停输入读取未知时发出了插补。");
                await ExpectFailure(unknownSafety.Completion, "急停输入未知时插补返回成功。");
                SendRaw(port, "{\"command\":\"clearCommandFault\",\"targetCommand\":\"readInput\",\"targetIndex\":900}");
                string inputHigh = SendRaw(port, "{\"command\":\"setInput\",\"channel\":900,\"value\":true}");
                if (!inputHigh.Contains("\"ok\":true")) throw new Exception("设置急停输入失败。");
                var activeSafety = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), targets, profile);
                await ExpectFailure(activeSafety.DispatchCompletion, "急停输入有效时发出了插补。");
                await ExpectFailure(activeSafety.Completion, "急停输入有效时插补返回成功。");
                SendRaw(port, "{\"command\":\"setInput\",\"channel\":900,\"value\":false}");
                var liveSafety = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), targets, new AxisMotionProfile(2, 2, 2));
                await liveSafety.DispatchCompletion;
                await Task.Delay(100);
                SendRaw(port, "{\"command\":\"setInput\",\"channel\":900,\"value\":true}");
                await ExpectFailure(liveSafety.Completion, "运行中急停输入有效后错误报告完成。");
                if (!(await x.ReadStatusAsync(CancellationToken.None)).HasStoppedMotionFeedback() || !(await y.ReadStatusAsync(CancellationToken.None)).HasStoppedMotionFeedback()) throw new Exception("急停输入有效后轴组未停稳。");
                SendRaw(port, "{\"command\":\"setInput\",\"channel\":900,\"value\":false}");
                var invalidated = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), targets, profile);
                await invalidated.DispatchCompletion;
                await card.InvalidateCoordinatedEmergencyInputAsync(CancellationToken.None);
                await ExpectFailure(invalidated.Completion, "安全配置失效后插补仍被误报成功。");
                var afterInvalidation = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), targets, profile);
                await ExpectFailure(afterInvalidation.DispatchCompletion, "安全配置失效后仍允许插补。");
                await ExpectFailure(afterInvalidation.Completion, "安全配置失效后插补错误返回成功。");
                SetDelay(port, "bindLinearSafety", "delayBefore", 700);
                Task oldBind = card.BindCoordinatedEmergencyInputAsync(901, true, CancellationToken.None);
                await Task.Delay(100);
                await card.InvalidateCoordinatedEmergencyInputAsync(CancellationToken.None);
                await ExpectFailure(oldBind, "失效后迟到的旧绑定未被拒绝。");
                var afterLateBind = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), targets, profile);
                await ExpectFailure(afterLateBind.DispatchCompletion, "失效后的旧绑定错误启用插补。");
                await ExpectFailure(afterLateBind.Completion, "失效后的旧绑定导致插补成功。");
                await card.BindCoordinatedEmergencyInputAsync(900, true, CancellationToken.None);
                var old = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), targets, new AxisMotionProfile(2, 2, 2));
                await old.DispatchCompletion; await Task.Delay(350);
                AxisStatus xs = await x.ReadStatusAsync(CancellationToken.None); AxisStatus ys = await y.ReadStatusAsync(CancellationToken.None);
                if (xs.Position <= 0 || Math.Abs(xs.Position - 2 * ys.Position) > 0.02 || Math.Abs(xs.Velocity - 2 * ys.Velocity) > 0.03) throw new Exception("插补中间轨迹或速度比例错误。");
                await old.StopAsync(CancellationToken.None);
                bool canceled = false;
                try { await old.Completion; } catch (OperationCanceledException) { canceled = true; }
                if (!canceled) throw new Exception("凭证停止后必须报告取消。");
                string newId = Guid.NewGuid().ToString("N");
                var next = card.BeginLinearAbsolute(newId, targets, profile); await next.DispatchCompletion;
                bool duplicate = false;
                try { card.BeginLinearAbsolute(newId, targets, profile); } catch (InvalidOperationException) { duplicate = true; }
                if (!duplicate) throw new Exception("相同命令重复启动。");
                await old.StopAsync(CancellationToken.None); await next.Completion;
                SetDelay(port, "moveLinear", "delayBefore", 700);
                var delayed = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), zero, profile);
                await Task.Delay(100); await delayed.StopAsync(CancellationToken.None);
                await ExpectFailure(delayed.DispatchCompletion, "迟到启动未被拒绝。"); await ExpectFailure(delayed.Completion, "迟到启动被误报完成。");
                var close = new[] { new CoordinatedAxisTarget("X", 2.005), new CoordinatedAxisTarget("Y", 1.005) };
                var interrupted = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), close, new AxisMotionProfile(0.005, 1, 1));
                await interrupted.DispatchCompletion; await Task.Delay(100); await x.StopAsync(AxisStopMode.Controlled, CancellationToken.None);
                await ExpectFailure(interrupted.Completion, "容差内的中止被误报成功。");
                SetDelay(port, "moveLinear", "delayBefore", 700);
                string reusedId = Guid.NewGuid().ToString("N");
                var staleStart = card.BeginLinearAbsolute(reusedId, zero, profile);
                await Task.Delay(100); await card.DisconnectAsync(CancellationToken.None); await card.ConnectAsync(CancellationToken.None);
                await card.BindCoordinatedEmergencyInputAsync(900, true, CancellationToken.None);
                var fresh = card.BeginLinearAbsolute(reusedId, zero, profile);
                await ExpectFailure(staleStart.DispatchCompletion, "跨重连迟到启动未拒绝。"); await ExpectFailure(staleStart.Completion, "旧会话错误未报告。");
                await fresh.Completion;
                SetDelay(port, "stopLinear", "delayReply", 4000);
                Task staleStop = fresh.StopAsync(CancellationToken.None);
                await Task.Delay(100); await card.DisconnectAsync(CancellationToken.None); await card.ConnectAsync(CancellationToken.None);
                await card.BindCoordinatedEmergencyInputAsync(900, true, CancellationToken.None);
                var afterReconnect = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), targets, profile);
                await ExpectFailure(staleStop, "旧停止响应超时未报告。");
                if (!card.IsConnected) throw new Exception("旧会话通信故障错误地使新会话离线。");
                await afterReconnect.Completion;
                // 旧凭证在控制器已返回 completed 后延迟收到响应，重连后不得成功。
                SetDelay(port, "readLinear", "delayReply", 700);
                var staleFeedback = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), targets, profile);
                await staleFeedback.DispatchCompletion;
                await Task.Delay(150);
                await card.DisconnectAsync(CancellationToken.None); await card.ConnectAsync(CancellationToken.None);
                await card.BindCoordinatedEmergencyInputAsync(900, true, CancellationToken.None);
                await ExpectFailure(staleFeedback.Completion, "旧会话反馈跨重连被误报成功。");
                string configured = SendRaw(port, "{\"command\":\"configureAxisSensors\",\"axis\":0,\"originInputChannel\":101,\"negativeInputChannel\":102,\"positiveInputChannel\":103,\"originPosition\":0,\"originHalfWidth\":0.1,\"negativeLimit\":-10,\"positiveLimit\":10}");
                if (!configured.Contains("\"ok\":true")) throw new Exception("轴传感器配置失败：" + configured);
                var limited = card.BeginLinearAbsolute(Guid.NewGuid().ToString("N"), targets, profile);
                await ExpectFailure(limited.DispatchCompletion, "带限位模型插补应拒绝。"); await ExpectFailure(limited.Completion, "带限位模型插补不应成功。");
                Console.WriteLine("插补轨迹、组停止、命令及跨会话隔离检查通过。");
            }
            finally { await card.DisconnectAsync(CancellationToken.None); }
        }

        /// <summary>断言任务失败。</summary>
        private static async Task ExpectFailure(Task task, string message)
        {
            bool failed = false;
            try { await task; } catch (Exception) { failed = true; }
            if (!failed) throw new Exception(message);
        }

        /// <summary>设置一次协议故障，模拟请求或回复迟到。</summary>
        private static void SetDelay(int port, string command, string mode, int milliseconds)
        {
            string result = SendRaw(port, "{\"command\":\"setCommandFault\",\"targetCommand\":\"" + command + "\",\"targetIndex\":0,\"mode\":\"" + mode + "\",\"delayMs\":" + milliseconds + "}");
            if (!result.Contains("\"ok\":true")) throw new Exception("无法设置故障：" + result);
        }
    }
}
