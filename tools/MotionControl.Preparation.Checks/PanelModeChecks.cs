using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Preparation.Checks
{
    internal static partial class Program
    {
        private static async Task PanelModeChecksAsync()
        {
            var fixture = new Fixture(buttons: new MemoryButtons());
            await fixture.ConnectAsync();
            var property = typeof(MachineRuntime).GetProperty("PanelMode");
            Ensure(property != null, "运行时必须公开实际手自动模式，未配置时不能冒充已选择");
            Ensure(property.GetValue(fixture.Runtime).ToString() == "Unconfigured", "旧工程必须明确为未配置");
            Ensure(fixture.Runtime.GetPanelStartModeIssue(true) == null, "旧工程继续使用原有自动准入");
            Ensure(fixture.Runtime.GetPanelPreparationModeIssue() == null, "旧工程继续使用原有准备准入");
            Ensure(await fixture.Runtime.GetManualOperationBlockReasonAsync(CancellationToken.None) != ManualOperationBlockReason.ManualModeNotConfirmed, "旧工程继续使用原有手动准入");
            string root = Path.Combine(Path.GetTempPath(), "motion-panel-mode-" + Guid.NewGuid().ToString("N"));
            var identity = new LocalIdentityService(root);
            identity.Setup("mode-admin", "test-password", "test-recovery");
            identity.Login("mode-admin", "test-password");
            fixture.Runtime.OperatorIdentity = identity;
            long version = identity.CurrentSession.Version;
            fixture.Runtime.ConfigurePanelMode("screen", "both");
            Ensure(fixture.Runtime.PanelMode == PanelMode.Unknown, "刚配置时模式必须未知");
            Ensure(fixture.Runtime.GetPanelPreparationModeIssue() != null, "模式未知时禁止准备动作");
            Ensure(await fixture.Runtime.GetManualOperationBlockReasonAsync(CancellationToken.None) == ManualOperationBlockReason.ManualModeNotConfirmed, "模式未知时禁止手动动作");
            fixture.Axis.Moving = true;
            try { await fixture.Runtime.SelectPanelModeAsync(PanelMode.Auto, version, CancellationToken.None); throw new Exception("运动中切换未拒绝"); }
            catch (InvalidOperationException) { }
            Ensure(fixture.Runtime.PanelMode == PanelMode.Unknown, "运动中不得修改模式");
            fixture.Axis.Moving = false;
            await fixture.Runtime.SelectPanelModeAsync(PanelMode.Manual, version, CancellationToken.None);
            Ensure(fixture.Runtime.PanelMode == PanelMode.Manual && fixture.Runtime.State != MachineRunState.Running, "选择手动不得启动流程");
            Ensure(fixture.Runtime.GetPanelStartModeIssue(true) != null, "手动模式禁止屏幕启动");
            Ensure(fixture.Runtime.GetPanelDebugModeIssue() == null, "手动模式允许继续核对调试条件");
            Ensure(fixture.Runtime.GetPanelPreparationModeIssue() == null, "手动模式允许继续核对准备条件");
            await fixture.Runtime.ResetAsync(CancellationToken.None);
            var taskOwner = new PauseOwner();
            await fixture.Runtime.AcquireTaskEngineControlAsync(taskOwner, CancellationToken.None);
            try { await fixture.Runtime.BeginTaskEngineRunAsync(CancellationToken.None); throw new Exception("手动模式启动未拒绝"); }
            catch (InvalidOperationException) { }
            Ensure(fixture.Runtime.State != MachineRunState.Running, "被拒绝启动不得运行流程");
            await fixture.Runtime.SelectPanelModeAsync(PanelMode.Auto, version, CancellationToken.None);
            Ensure(fixture.Runtime.GetPanelStartModeIssue(true) == null, "自动模式可进行后续启动准入");
            Ensure(fixture.Runtime.GetPanelPreparationModeIssue() == null, "自动模式允许继续核对准备条件");
            Ensure(fixture.Runtime.GetPanelDebugModeIssue() != null, "自动模式不得启用手动调试任务");
            Ensure(await fixture.Runtime.GetManualOperationBlockReasonAsync(CancellationToken.None) == ManualOperationBlockReason.ManualModeNotConfirmed, "自动模式禁止手动动作");
            fixture.Runtime.ConfigurePanelMode("screen", "field");
            await fixture.Runtime.SelectPanelModeAsync(PanelMode.Auto, version, CancellationToken.None);
            fixture.Runtime.UpdateControlInputNames(null, null, null);
            Ensure(fixture.Runtime.GetPanelStartModeIssue(false).Contains("配置"), "仅机台启动必须绑定输入");
            fixture.Runtime.UpdateControlInputNames("Start", null, null);
            fixture.Runtime.SetTaskStartHandler(_ => Task.CompletedTask);
            Ensure(fixture.Runtime.GetPanelStartModeIssue(true).Contains("机台"), "仅机台启动时屏幕须解释来源");
            Ensure(fixture.Runtime.GetPanelStartModeIssue(false) == null, "机台来源按其余条件准入");
            var pendingRead = new TaskCompletionSource<bool>();
            fixture.Safety.NextRead = pendingRead;
            var pendingMode = fixture.Runtime.SelectPanelModeAsync(PanelMode.Manual, version, CancellationToken.None);
            await Task.Delay(20);
            var pendingStop = fixture.Runtime.StopAutomaticProductionAsync(CancellationToken.None);
            pendingRead.SetResult(false);
            try { await pendingMode; throw new Exception("停止后旧模式选择未拒绝"); }
            catch (InvalidOperationException) { }
            try { await pendingStop; } catch (InvalidOperationException) { }
            Ensure(fixture.Runtime.PanelMode == PanelMode.Auto, "停止登记必须使旧模式选择失效");
            fixture.Runtime.ConfigurePanelMode("selector", "both");
            Ensure(fixture.Runtime.PanelMode == PanelMode.Unknown && fixture.Runtime.GetPanelStartModeIssue(false) != null, "旋钮保护未接入时必须阻断而不是模拟反馈");
            try { await fixture.Runtime.SelectPanelModeAsync(PanelMode.Manual, version, CancellationToken.None); throw new Exception("实体来源软切未拒绝"); }
            catch (InvalidOperationException) { }
            fixture.Runtime.ConfigurePanelMode("screen", "both");
            await fixture.Runtime.SelectPanelModeAsync(PanelMode.Manual, version, CancellationToken.None);
            fixture.Runtime.ReleaseTaskEngineControl(taskOwner);
            await fixture.Runtime.DisconnectAsync(CancellationToken.None);
            Ensure(fixture.Runtime.PanelMode == PanelMode.Unknown, "断开后不得显示旧模式为实时反馈");
            await fixture.ConnectAsync();
            Ensure(fixture.Runtime.PanelMode == PanelMode.Unknown, "重连后必须重新选择屏幕模式");
            identity.Logout(version);
            try { await fixture.Runtime.SelectPanelModeAsync(PanelMode.Auto, version, CancellationToken.None); throw new Exception("身份变化未拒绝"); }
            catch (InvalidOperationException) { }
        }
    }
}
