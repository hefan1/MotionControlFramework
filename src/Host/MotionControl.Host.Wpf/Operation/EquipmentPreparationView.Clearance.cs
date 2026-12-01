using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Clearance;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.Host.Wpf.Operation
{
    /// <summary>设备准备页的受控清料入口；动作、互锁与恢复条件只来自当前工程配置。</summary>
    public partial class EquipmentPreparationView
    {
        private MachineRuntime _clearanceProfilesRuntime;
        private IReadOnlyList<ControlledClearanceProfile> _displayedClearanceProfiles;

        private void UpdateClearancePanel(bool connected, MachineRuntime runtime)
        {
            IReadOnlyList<ControlledClearanceProfile> profiles = connected
                ? runtime.ControlledClearanceProfiles : Array.Empty<ControlledClearanceProfile>();
            bool clearing = runtime?.IsClearing == true;
            bool completedReview = runtime?.IsControlledClearanceCompletionReviewRequired == true;
            bool inspection = completedReview || runtime?.IsControlledClearanceRecoveryRequired == true;
            ClearancePanel.Visibility = profiles.Count != 0 || clearing ? Visibility.Visible : Visibility.Collapsed;
            // Runtime 每次读取都会复制列表；只在方案对象或顺序确实变化时重绑，避免轮询打断选择。
            if (!ReferenceEquals(_clearanceProfilesRuntime, runtime)
                || _displayedClearanceProfiles == null || !_displayedClearanceProfiles.SequenceEqual(profiles))
            {
                string selectedId = (ClearanceProfileBox.SelectedItem as ControlledClearanceProfile)?.Id;
                _clearanceProfilesRuntime = runtime;
                _displayedClearanceProfiles = profiles.ToArray();
                ClearanceProfileBox.ItemsSource = profiles;
                ClearanceProfileBox.SelectedItem = profiles.FirstOrDefault(item =>
                    string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase));
                if (ClearanceProfileBox.SelectedItem == null)
                    ClearanceProfileBox.SelectedIndex = profiles.Count == 0 ? -1 : 0;
            }
            string activeProfileId = runtime?.ActiveControlledClearanceProfileId;
            ControlledClearanceProfile activeProfile = null;
            if (!string.IsNullOrWhiteSpace(activeProfileId))
            {
                activeProfile = profiles.FirstOrDefault(item => string.Equals(item.Id, activeProfileId, StringComparison.OrdinalIgnoreCase));
                if (activeProfile != null && !ReferenceEquals(ClearanceProfileBox.SelectedItem, activeProfile))
                    ClearanceProfileBox.SelectedItem = activeProfile;
            }
            ClearanceHeading.Text = PageText("受控清料", "Controlled clearance");
            StartClearanceButton.Content = PageText("执行清料", "Start clearance");
            StopClearanceButton.Content = PageText("停止清料", "Stop clearance");
            InspectClearanceButton.Content = PageText("现场核查", "Inspect on site");
            StopClearanceButton.Visibility = clearing ? Visibility.Visible : Visibility.Collapsed;
            InspectClearanceButton.Visibility = inspection ? Visibility.Visible : Visibility.Collapsed;
            ClearanceProfileBox.Visibility = profiles.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            ClearanceProfileBox.IsEnabled = !clearing && !completedReview;
            StartClearanceButton.IsEnabled = connected && profiles.Count != 0 && !clearing && !completedReview && !_commandInProgress;
            InspectClearanceButton.IsEnabled = connected && inspection && activeProfile != null && !_commandInProgress;
            ClearanceStateText.Text = inspection && activeProfile == null
                ? PageText("正在隔离的清料方案无法读取，请联系维护人员检查工程配置，不能解除隔离。",
                    "The active clearance profile is unavailable. Inspect the project configuration; isolation cannot be released.")
                : completedReview
                ? PageText("清料动作已完成。请先在任务运行页核查原资源并关闭旧任务会话，再逐项确认现场反馈；之后可重新初始化并显式启动。",
                    "Clearance actions completed. Inspect original resources and close the old task session, then verify field feedback. Initialize and start explicitly afterward.")
                : inspection
                ? PageText("清料未确认安全结束。请确认停止收尾，逐项核查现场反馈后执行现场核查。",
                    "Clearance did not finish safely. Confirm stop settlement and inspect every field condition before recovery.")
                : clearing ? PageText("清料正在执行或收尾；需要中断时可直接停止。",
                    "Clearance is active or settling; use Stop to interrupt it.")
                : profiles.Count == 0 ? PageText("当前工程没有可用的清料方案。", "No clearance profile is configured.")
                : PageText("先核对现场物料和下面的动作及持续条件；清料完成后仍需初始化，再由操作员启动。",
                    "Check material, actions and sustained conditions below. Initialize after clearance, then start explicitly.");
            UpdateClearancePreview();
        }

        private void ClearanceProfile_Changed(object sender, SelectionChangedEventArgs e)
        { if (ClearancePreviewText != null) UpdateClearancePreview(); }

        private void UpdateClearancePreview()
        {
            var profile = ClearanceProfileBox.SelectedItem as ControlledClearanceProfile;
            ClearancePreviewText.Text = profile == null ? string.Empty : BuildClearancePreview(profile);
        }

        private string BuildClearancePreview(ControlledClearanceProfile profile)
        {
            var lines = new StringBuilder();
            lines.Append(PageText("方案：", "Profile: ")).AppendLine(profile.Id);
            int index = 0;
            foreach (ControlledClearanceAction action in profile.Plan.Actions)
            {
                lines.Append(++index).Append(". ").Append(action.Name);
                var move = action as ClearanceAbsoluteMove;
                var output = action as ClearanceSetOutput;
                if (move != null)
                    lines.Append(PageText("；定位 ", "; move ")).Append(move.AxisName).Append(" → ")
                        .Append(Format(move.Target)).Append(" ± ").Append(Format(move.Tolerance));
                else if (output != null)
                    lines.Append(PageText("；输出 ", "; output ")).Append(output.OutputName).Append(" → ")
                        .Append(output.Value ? "ON" : "OFF");
                lines.Append(PageText("；超时 ", "; timeout ")).Append(Format(action.Timeout.TotalSeconds)).AppendLine(" s");
                lines.Append(PageText("   动作前：", "   Before: ")).AppendLine(Conditions(action.Inputs, action.Axes, null));
                lines.Append(PageText("   持续条件：", "   Sustain: ")).AppendLine(Conditions(action.MaintainInputs, action.MaintainAxes, action.MaintainOutputs));
                if (output != null)
                    lines.Append(PageText("   到位反馈：", "   Completion feedback: "))
                        .AppendLine(Conditions(output.CompletionInputs, null, null));
            }
            if (profile.Plan.RequiredResources.Count != 0)
                lines.Append(PageText("共享/占用资源：", "Reserved resources: "))
                    .AppendLine(string.Join("、", profile.RequiredResources));
            return lines.ToString().TrimEnd();
        }

        private string BuildClearanceInspection(ControlledClearanceProfile profile, bool completedReview)
        {
            var recovery = profile.Recovery;
            return (completedReview
                    ? PageText("请确认旧任务资源已核查、任务会话已关闭，再逐项检查以下现场条件。核查完成后仍需初始化和显式启动：\n",
                        "Confirm old task resources and session are closed, then inspect the field conditions. Initialize and start explicitly afterward:\n")
                    : PageText("请现场逐项核查以下恢复条件。核查只解除清料隔离，不会恢复旧工步或自动启动：\n",
                        "Inspect these recovery conditions on the machine. Inspection only releases clearance isolation; it does not resume production:\n"))
                + Conditions(recovery.Inputs, recovery.Axes, recovery.Outputs.Select(item =>
                    new ClearanceOutputCondition(item.Name, item.Value)))
                + PageText("\n确认后系统仍会重新读取设备反馈和停止状态。", "\nThe system will reread live feedback and stop state after confirmation.");
        }

        private static string Format(double value) { return value.ToString("0.###", CultureInfo.InvariantCulture); }

        private static string Conditions(IEnumerable<ClearanceInputCondition> inputs,
            IEnumerable<ClearanceAxisCondition> axes, IEnumerable<ClearanceOutputCondition> outputs)
        {
            var values = new List<string>();
            if (inputs != null) values.AddRange(inputs.Select(item => item.Name + "=" + (item.Expected ? "ON" : "OFF")));
            if (axes != null) values.AddRange(axes.Select(item => item.Name + "∈[" + Format(item.Minimum) + ", " + Format(item.Maximum) + "]"));
            if (outputs != null) values.AddRange(outputs.Select(item => item.Name + "=" + (item.Expected ? "ON" : "OFF")));
            return string.Join("；", values);
        }

        private async void StartClearance_Click(object sender, RoutedEventArgs e)
        {
            var runtime = _runtime;
            var profile = ClearanceProfileBox.SelectedItem as ControlledClearanceProfile;
            if (runtime == null || profile == null || _commandInProgress) return;
            Guid? session = runtime.ConnectionSessionId;
            var owner = runtime.ControlOwner;
            _commandInProgress = true;
            _error = null; _diagnostic = null;
            Refresh();
            try
            {
                long identityVersion = runtime.CaptureOperatorPermission(IdentityPermission.Run, "preparation");
                long stopGeneration = runtime.CaptureProductionStartGeneration();
                if (!runtime.IsConnectionSessionCurrent(session)
                    || !runtime.ControlledClearanceProfiles.Contains(profile))
                    throw new InvalidOperationException(PageText("清料方案或连接已变化，请重新核对。",
                        "The clearance profile or connection changed. Review it again."));
                if (_confirmPreparation == null)
                    throw new InvalidOperationException(PageText("清料确认入口不可用，未执行清料。",
                        "Clearance confirmation is unavailable; no action was started."));
                bool confirmed = await _confirmPreparation(PageText("确认清料", "Confirm clearance"),
                    BuildClearancePreview(profile)
                    + PageText("\n\n请确认现场物料与机构状态，确认后按配置执行清料。",
                        "\n\nCheck material and machine state. Confirmation starts the configured clearance."),
                    PageText("执行清料", "Start clearance"));
                if (!confirmed) return;
                runtime.ExecuteProductionStartIfCurrent(stopGeneration, () => { });
                runtime.EnsureOperatorPermission(identityVersion, IdentityPermission.Run, "preparation");
                if (!ReferenceEquals(runtime, _runtime) || !runtime.IsConnectionSessionCurrent(session)
                    || runtime.ControlOwner != owner || !runtime.ControlledClearanceProfiles.Contains(profile))
                    throw new InvalidOperationException(PageText("设备或清料方案已变化，请重新核对。",
                        "The device or clearance profile changed. Review it again."));
                await runtime.StartControlledClearanceAsync(profile.Id, session, identityVersion, stopGeneration, CancellationToken.None);
            }
            catch (OperationCanceledException) { _error = PageText("清料启动已取消。", "Clearance start was canceled."); }
            catch (Exception error) { SetError(error); }
            finally { _commandInProgress = false; Refresh(); }
        }

        /// <summary>停止无确认弹窗，也不等待其他页面命令完成才受理。</summary>
        private async void StopClearance_Click(object sender, RoutedEventArgs e)
        {
            var runtime = _runtime;
            if (runtime == null) return;
            try { await runtime.StopControlledClearanceAsync(); }
            catch (Exception error) { SetError(error); }
            Refresh();
        }

        private async void InspectClearance_Click(object sender, RoutedEventArgs e)
        {
            var runtime = _runtime;
            string activeProfileId = runtime?.ActiveControlledClearanceProfileId;
            var profile = runtime?.ControlledClearanceProfiles.FirstOrDefault(item =>
                string.Equals(item.Id, activeProfileId, StringComparison.OrdinalIgnoreCase));
            if (runtime == null || profile == null)
            {
                SetError(new InvalidOperationException(PageText("清料方案不可读取，不能核查恢复。",
                    "The active clearance profile cannot be read; recovery is blocked.")));
                Refresh();
                return;
            }
            if (_commandInProgress) return;
            Guid? session = runtime.ConnectionSessionId;
            _commandInProgress = true;
            _error = null; _diagnostic = null;
            Refresh();
            try
            {
                long identityVersion = runtime.CaptureOperatorPermission(IdentityPermission.Run, "preparation");
                long stopGeneration = runtime.CaptureProductionStartGeneration();
                bool completedReview = runtime.IsControlledClearanceCompletionReviewRequired;
                if (!(completedReview || runtime.IsControlledClearanceRecoveryRequired) || !runtime.IsConnectionSessionCurrent(session)
                    || !string.Equals(runtime.ActiveControlledClearanceProfileId, profile.Id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(PageText("当前清料状态不能现场核查，请先确认停止收尾。",
                        "Clearance cannot be inspected yet; confirm stop settlement first."));
                if (_confirmPreparation == null) throw new InvalidOperationException("现场核查确认入口不可用。");
                bool confirmed = await _confirmPreparation(PageText("现场核查", "On-site inspection"),
                    BuildClearanceInspection(profile, completedReview), PageText("已逐项核查", "I have inspected each condition"));
                if (!confirmed) return;
                runtime.ExecuteProductionStartIfCurrent(stopGeneration, () => { });
                runtime.EnsureOperatorPermission(identityVersion, IdentityPermission.Run, "preparation");
                if (!ReferenceEquals(runtime, _runtime) || !runtime.IsConnectionSessionCurrent(session)
                    || (completedReview != runtime.IsControlledClearanceCompletionReviewRequired)
                    || !(completedReview || runtime.IsControlledClearanceRecoveryRequired)
                    || !string.Equals(runtime.ActiveControlledClearanceProfileId, profile.Id, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(PageText("设备或清料状态已变化，请重新核查。",
                        "The device or clearance state changed. Inspect again."));
                string confirmation = PageText("操作员在设备准备页确认已逐项核查现场恢复条件。",
                    "The operator confirmed each on-site recovery condition on the preparation page.");
                if (completedReview)
                    await runtime.ConfirmCompletedControlledClearanceAsync(confirmation, session,
                        identityVersion, stopGeneration, CancellationToken.None);
                else
                    await runtime.ConfirmControlledClearanceRecoveryAsync(confirmation, session,
                        identityVersion, stopGeneration, CancellationToken.None);
            }
            catch (Exception error) { SetError(error); }
            finally { _commandInProgress = false; Refresh(); }
        }
    }
}
