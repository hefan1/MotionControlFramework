using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.Host.Wpf
{
    public partial class MainWindow
    {
        private TaskCompletionSource<bool> _panelConfirmation;
        private IInputElement _panelReturnFocus;
        private DateTime _panelNoticeUntil;

        /// <summary>确认只占用工作区，停止始终可用。并发请求不能复用上一次确认。</summary>
        internal Task<bool> ConfirmPanelActionAsync(string title, string message, string confirmText)
        {
            if (_panelConfirmation != null || _equipmentProjectRestartRequired) return Task.FromResult(false);
            _panelConfirmation = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _panelReturnFocus = Keyboard.FocusedElement;
            PanelConfirmTitle.Text = title;
            PanelConfirmMessage.Text = message;
            PanelConfirmButton.Content = confirmText;
            PanelConfirmation.Visibility = Visibility.Visible;
            SetPanelConfirmationFocus(true);
            PanelCancelButton.Focus();
            return _panelConfirmation.Task;
        }

        private void SetPanelConfirmationFocus(bool asking)
        {
            PanelWorkArea.IsEnabled = !asking;
            PrimaryNavigation.IsEnabled = !asking && !_equipmentProjectRestartRequired;
            foreach (Button button in new[] { MachineManualModeButton, MachineAutoModeButton, MachineStartButton,
                MachineResetButton, MachineInitializeButton, MachineClearAlarmsButton })
                button.IsEnabled = !asking && !_equipmentProjectRestartRequired;
        }

        private void FinishPanelConfirmation(bool accepted, bool restoreFocus = true)
        {
            var pending = _panelConfirmation;
            if (pending == null) return;
            _panelConfirmation = null;
            PanelConfirmation.Visibility = Visibility.Collapsed;
            SetPanelConfirmationFocus(false);
            if (restoreFocus && _panelReturnFocus is UIElement source && source.IsVisible && source.IsEnabled) source.Focus();
            _panelReturnFocus = null;
            pending.TrySetResult(accepted);
        }

        private void PanelConfirm_Click(object sender, RoutedEventArgs e) => FinishPanelConfirmation(true);
        private void PanelCancel_Click(object sender, RoutedEventArgs e) => FinishPanelConfirmation(false);
        private void PanelConfirmation_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            FinishPanelConfirmation(false);
        }

        /// <summary>在设备状态旁显示本次结果。设备状态仍取自运行时。</summary>
        private void ShowPanelNotice(string message)
        {
            PanelNotice.Text = message;
            _panelNoticeUntil = DateTime.UtcNow.AddSeconds(12);
            PanelNotice.Visibility = Visibility.Visible;
        }

        private static void SetPanelButtonReason(Button button, string reason)
        {
            button.Tag = string.IsNullOrWhiteSpace(reason) ? null : "Unavailable";
            button.ToolTip = reason;
            AutomationProperties.SetHelpText(button, reason ?? string.Empty);
        }

        private string PanelRunIssue()
        {
            if (_equipmentProjectRestartRequired) return "工程已更新，请重新打开设备。";
            if (_machineRuntime == null || !_machineRuntime.IsConnectionSessionCurrent(_machineRuntime.ConnectionSessionId))
                return "控制器未连接。";
            if (_machineRuntime.OperatorIdentity?.Can(IdentityPermission.Run) != true) return "请先登录有运行权限的账号。";
            if (_isMachineCommandRunning || _isMachineStopRunning || _isResetting) return "设备命令正在处理。";
            return null;
        }

        private string PanelStartIssue()
        {
            string issue = PanelRunIssue();
            if (issue != null) return issue;
            if (_machineRuntime.State == MachineRunState.Ready && !_automaticStartReadinessKnown)
                return "正在检查启动条件。";
            return ReadAutomaticStartBlockReason();
        }

        /// <summary>顶栏与准备页共用当前启动原因；只读运行时、任务入口和模式，不执行设备命令。</summary>
        private string ReadAutomaticStartBlockReason()
        {
            if (_machineRuntime == null) return "控制器未连接。";
            // 报警、停止和待复位等实际状态优先，不能被“切到自动”遮盖。
            if (_machineRuntime.State != MachineRunState.Ready)
                return _machineRuntime.StateReason ?? "设备未就绪，请查看当前状态。";
            string recoveryReason = _recoveryStartBlockReason?.Invoke();
            if (!string.IsNullOrWhiteSpace(recoveryReason)) return recoveryReason;
            var launcher = _taskMonitorPage as Tasks.TaskMonitorLauncher;
            string taskReason = launcher == null ? "任务运行入口尚未就绪。" : launcher.GetHostStartBlockReason();
            return !string.IsNullOrWhiteSpace(taskReason) ? taskReason : GetPanelStartModeIssue();
        }

        private string PanelResetIssue()
        {
            string issue = PanelRunIssue();
            if (issue != null) return issue;
            var state = _machineRuntime.State;
            if (state == MachineRunState.ResetRequired || state == MachineRunState.Paused ||
                state == MachineRunState.Stopped || state == MachineRunState.Alarmed) return null;
            if (state == MachineRunState.Ready && _machineRuntime.IsTaskEngineControlClaimed &&
                (_taskMonitorPage as Tasks.TaskMonitorLauncher)?.NeedsResetFromHost == true) return null;
            return state == MachineRunState.Ready ? "设备已就绪。" : "请先停止并确认停稳。";
        }

        private void RefreshOperatorPanel()
        {
            if (PanelNotice.Visibility == Visibility.Visible && DateTime.UtcNow >= _panelNoticeUntil)
                PanelNotice.Visibility = Visibility.Collapsed;
            RefreshPanelMode();
            string issue = PanelStartIssue();
            var task = _taskMonitorPage as Tasks.TaskMonitorLauncher;
            // 原型语义：同一会话已发生过生产启动时，顶部“启动”原位显示“继续”。
            // 实际继续仍需满足 Runtime 的启动准入：暂停后先复位回 Ready，再次启动会保留工步而不要求回到开机位置。
            bool resume = string.IsNullOrWhiteSpace(issue) && _machineRuntime?.HasProductionStarted == true &&
                (_machineRuntime.IsTaskEngineControlClaimed ? task?.IsResumingFromHost == true : true);
            MachineStartButton.SetResourceReference(ContentControl.ContentProperty, resume ? "继续" : "面板启动");
            SetPanelButtonReason(MachineStartButton, issue);
            SetPanelButtonReason(MachineResetButton, PanelResetIssue());
            SetPanelButtonReason(MachineInitializeButton, PanelInitializationIssue());
            SetPanelButtonReason(MachineClearAlarmsButton, PanelClearAlarmIssue());
        }
    }
}
