using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.Host.Wpf
{
    public partial class MainWindow
    {
        /// <summary>供顶栏显示具体启动来源或模式原因，实际发令仍由运行时复核。</summary>
        private string GetPanelStartModeIssue()
        {
            return _machineRuntime == null ? "控制器未连接。" : _machineRuntime.GetPanelStartModeIssue(true);
        }

        private void RefreshPanelMode()
        {
            var runtime = _machineRuntime;
            var mode = runtime == null ? PanelMode.Unknown : runtime.PanelMode;
            MachineModeStatus.Text = GetLocalizedText(runtime == null ? "模式未确认" : mode == PanelMode.Manual ? "手动" : mode == PanelMode.Auto ? "自动" : mode == PanelMode.Unconfigured ? "模式未配置" : "模式未确认");
            string hint = runtime == null ? "控制器未连接。" : runtime.PanelModeSource == "selector" ? "实体旋钮反馈及切换保护未接入。" : runtime.PanelModeSource == "none" ? "未配置手自动来源。" : "停稳后选择模式。";
            bool selectable = runtime?.PanelModeSource == "screen" && runtime.IsConnectionSessionCurrent(runtime.ConnectionSessionId);
            MachineManualModeButton.Tag = mode == PanelMode.Manual ? "Selected" : selectable ? null : "Unavailable";
            MachineAutoModeButton.Tag = mode == PanelMode.Auto ? "Selected" : selectable ? null : "Unavailable";
            MachineManualModeButton.ToolTip = MachineAutoModeButton.ToolTip = hint;
        }

        private async void MachineManualMode_Click(object sender, RoutedEventArgs e) { await SelectPanelModeAsync(PanelMode.Manual); }
        private async void MachineAutoMode_Click(object sender, RoutedEventArgs e) { await SelectPanelModeAsync(PanelMode.Auto); }

        private async Task SelectPanelModeAsync(PanelMode mode)
        {
            var runtime = _machineRuntime;
            if (runtime == null) { ShowPanelNotice("控制器未连接。"); return; }
            try
            {
                long identity = runtime.CaptureOperatorPermission(IdentityPermission.Run);
                var session = runtime.ConnectionSessionId;
                if (runtime.PanelModeSource != "screen") throw new InvalidOperationException(runtime.PanelModeSource == "selector" ? "设备由实体旋钮决定模式，屏幕不能切换。" : "未配置屏幕手自动切换。");
                if (runtime.PanelMode == mode) return;
                if (runtime.State == MachineRunState.Paused)
                {
                    var previous = runtime.PanelMode;
                    if (!await ConfirmPanelActionAsync("确认切换模式", "切换模式将结束当前可继续工序，需核查并复位后重新准备。", "切换模式")) return;
                    if (!ReferenceEquals(runtime, _machineRuntime) || !runtime.IsConnectionSessionCurrent(session) || runtime.State != MachineRunState.Paused || runtime.PanelMode != previous)
                        throw new InvalidOperationException("设备状态或会话已变化，请重新操作。");
                    runtime.EnsureOperatorPermission(identity, IdentityPermission.Run);
                    await runtime.StopAutomaticProductionAsync(CancellationToken.None);
                }
                if (!ReferenceEquals(runtime, _machineRuntime) || !runtime.IsConnectionSessionCurrent(session))
                    throw new InvalidOperationException("设备连接已变化，请重新操作。");
                await runtime.SelectPanelModeAsync(mode, identity, CancellationToken.None);
                ShowPanelNotice(mode == PanelMode.Auto ? "已切到自动，等待启动。" : "已切到手动。");
            }
            catch (Exception error) { ShowPanelNotice(error.Message); }
            finally { await RefreshAutomaticStartReadinessAsync(); }
        }
    }
}
