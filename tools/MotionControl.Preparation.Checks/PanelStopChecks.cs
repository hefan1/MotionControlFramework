using System;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.Preparation.Checks
{
    internal static partial class Program
    {
        private static async Task PanelStopChecksAsync()
        {
            var fixture = new Fixture();
            await fixture.ConnectAsync();
            fixture.Axis.Moving = true;
            await fixture.Runtime.StopPanelAsync(CancellationToken.None);
            Ensure(!fixture.Axis.Moving && fixture.Axis.StopCount > 0, "手动运动必须收到停止并确认停稳");

            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Task<ManualOperationBlockReason> delayed = fixture.Runtime.RunManualOperationAsync(async () => { entered.TrySetResult(true); await release.Task; fixture.Axis.Moving = true; }, CancellationToken.None);
            await entered.Task;
            int oldStops = fixture.Axis.StopCount;
            Task pendingStop = fixture.Runtime.StopPanelAsync(CancellationToken.None);
            for (int n = 0; n < 100 && fixture.Axis.StopCount == oldStops; n++) await Task.Delay(10);
            Ensure(fixture.Axis.StopCount > oldStops, "手动动作尚未返回时应立即发出停止");
            Ensure(!pendingStop.IsCompleted, "迟到的手动动作未退出前不能确认停止");
            Ensure(await fixture.Runtime.RunManualOperationAsync(() => Task.CompletedTask, CancellationToken.None) != ManualOperationBlockReason.None, "停止收尾期间不得接收新手动动作");
            release.TrySetResult(true);await delayed;await pendingStop;
            Ensure(!fixture.Axis.Moving && fixture.Axis.StopCount >= oldStops + 2, "迟到动作退出后必须再次停止并确认");

            fixture.Axis.StopFails = true;
            try { await fixture.Runtime.StopPanelAsync(CancellationToken.None); throw new Exception("停止失败未报告"); }
            catch (AggregateException) { }
            Ensure(await fixture.Runtime.RunManualOperationAsync(() => Task.CompletedTask, CancellationToken.None) != ManualOperationBlockReason.None, "停止失败后必须阻止手动动作");
            try { await fixture.Runtime.ResetAsync(CancellationToken.None); throw new Exception("停止反馈未知时复位未被拒绝"); }
            catch (InvalidOperationException) { }
            fixture.Axis.StopFails = false;await fixture.Runtime.StopPanelAsync(CancellationToken.None);
            Ensure(await fixture.Runtime.RunManualOperationAsync(() => Task.CompletedTask, CancellationToken.None) == ManualOperationBlockReason.None, "重新停止并确认后应解除停止反馈闭锁");

            var resetFixture = new Fixture();await resetFixture.ConnectAsync();
            var inReset = new ManualResetEventSlim();var releaseReset = new ManualResetEventSlim();
            resetFixture.Axis.OnReset = () => { inReset.Set(); releaseReset.Wait(); };
            Task reset = Task.Run(() => resetFixture.Runtime.ResetAsync(CancellationToken.None));
            Ensure(inReset.Wait(TimeSpan.FromSeconds(2)), "测试未进入复位轴步骤");
            Task stopDuringReset = resetFixture.Runtime.StopPanelAsync(CancellationToken.None);
            for (int n = 0; n < 100 && resetFixture.Axis.StopCount == 0; n++) await Task.Delay(10);
            Ensure(resetFixture.Axis.StopCount > 0, "复位持锁期间停止仍须先发给轴");
            Ensure(!stopDuringReset.IsCompleted, "复位尚未退出前不得宣称停止收尾完成");
            releaseReset.Set();
            try { await reset; throw new Exception("停止后旧复位仍完成"); } catch (InvalidOperationException) { }
            await stopDuringReset;
            Ensure(resetFixture.Runtime.State != MachineRunState.Ready, "并发停止后旧复位不能发布就绪");
        }
    }
}
