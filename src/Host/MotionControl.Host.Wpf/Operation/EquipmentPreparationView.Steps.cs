using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Runtime.Machine;

namespace MotionControl.Host.Wpf.Operation
{
    /// <summary>准备页只展示执行器实际报告的节点；没有步骤反馈时明确展示配置动作。</summary>
    public partial class EquipmentPreparationView
    {
        private string _stepStationId;
        private string _stepRunId;
        private string _currentStepKey;
        private bool _followCurrentStep = true;
        private bool _updatingPreparationSteps;

        private static readonly Brush StepInfoText = new SolidColorBrush(Color.FromRgb(40, 103, 166));
        private static readonly Brush StepInfoFill = new SolidColorBrush(Color.FromRgb(230, 240, 251));
        private static readonly Brush StepDoneText = new SolidColorBrush(Color.FromRgb(39, 116, 79));
        private static readonly Brush StepDoneFill = new SolidColorBrush(Color.FromRgb(228, 244, 233));
        private static readonly Brush StepWarnText = new SolidColorBrush(Color.FromRgb(150, 104, 35));
        private static readonly Brush StepWarnFill = new SolidColorBrush(Color.FromRgb(255, 240, 199));
        private static readonly Brush StepErrorText = new SolidColorBrush(Color.FromRgb(170, 62, 62));
        private static readonly Brush StepErrorFill = new SolidColorBrush(Color.FromRgb(251, 232, 230));
        private static readonly Brush StepMutedText = new SolidColorBrush(Color.FromRgb(98, 116, 137));
        private static readonly Brush StepMutedFill = new SolidColorBrush(Color.FromRgb(237, 241, 245));

        private void ResetPreparationStepSelection()
        {
            _stepStationId = null;
            _stepRunId = null;
            _currentStepKey = null;
            _followCurrentStep = true;
            ReturnToCurrentStepButton.Visibility = Visibility.Collapsed;
            PreparationStepDetailPanel.Visibility = Visibility.Collapsed;
        }

        private void UpdatePreparationStepFeedback(MachineRuntime runtime, Guid? session,
            MachineControlOwner owner, long version, PreparationRow selected)
        {
            bool contextChanged = false;
            if (!string.Equals(_stepStationId, selected.Id, StringComparison.Ordinal))
            {
                _stepStationId = selected.Id;
                _stepRunId = null;
                _followCurrentStep = true;
                contextChanged = true;
            }

            PreparationStepReport report;
            string feedbackError = null;
            try
            {
                report = runtime.ReadPreparationStepReport(selected.Id, session, version);
                if (!ReferenceEquals(runtime, _runtime) || !runtime.IsConnectionSessionCurrent(session)
                    || runtime.ControlOwner != owner || runtime.PreparationConfigurationVersion != version)
                    report = PreparationStepReport.Status(PreparationStepAvailability.Unavailable);
            }
            catch (Exception error)
            {
                report = PreparationStepReport.Status(PreparationStepAvailability.Unavailable);
                feedbackError = PageText("实际步骤反馈读取失败：", "Unable to read actual step feedback: ")
                    + error.GetBaseException().Message;
            }

            if (!string.Equals(_stepRunId, report.RunId, StringComparison.Ordinal))
            {
                _stepRunId = report.RunId;
                _followCurrentStep = true;
                contextChanged = true;
            }
            IReadOnlyList<PreparationActionDisplayRow> rows = report.Availability == PreparationStepAvailability.Available
                && report.Steps.Count != 0 ? BuildObservedStepRows(report.Steps) : _actionRows;
            PreparationStepActionHeader.Text = report.Availability == PreparationStepAvailability.Available
                && report.Steps.Count != 0 ? PageText("执行节点", "Executed node")
                : PageText("配置动作", "Configured action");
            if (report.Availability == PreparationStepAvailability.Available)
            {
                PreparationStepsHint.Text = report.Steps.Count == 0
                    ? PageText("任务已执行，但没有可显示的节点反馈；准备结果见右侧。",
                        "The task ran without displayable node feedback; see the preparation result on the right.")
                    : PageText("实际执行步骤 · 选择节点查看等待或失败说明。",
                        "Actual execution steps · select a node to see waits or failures.");
                if (!string.IsNullOrWhiteSpace(report.Failure))
                    PreparationStepsHint.Text += " " + SimplifyError(report.Failure);
            }
            else if (report.Availability == PreparationStepAvailability.NotStarted)
                PreparationStepsHint.Text = PageText("尚未执行。下面仅列出配置动作。",
                    "Not started. Only configured actions are listed below.");
            else if (report.Availability == PreparationStepAvailability.NotProvided)
                PreparationStepsHint.Text = PageText("当前设备准备实现未提供逐步反馈；下面仅列出配置动作。",
                    "This preparation implementation has no step feedback; only configured actions are listed.");
            else
                PreparationStepsHint.Text = feedbackError ?? PageText("连接或准备配置已变化；逐步反馈未确认。",
                    "The connection or preparation configuration changed; step feedback is unconfirmed.");

            var current = rows?.LastOrDefault(row => row.IsActive);
            if (current == null && report.RunState == PreparationStepRunState.Failed)
                current = rows?.LastOrDefault(row => row.StateText == PageText("失败", "Failed"));
            bool scrollToCurrent = _followCurrentStep && current != null
                && (contextChanged || _currentStepKey != current.Key);
            _currentStepKey = current?.Key;
            string previousKey = (PreparationActionsList.SelectedItem as PreparationActionDisplayRow)?.Key;
            var displayedRows = PreparationActionsList.ItemsSource as IReadOnlyList<PreparationActionDisplayRow>;
            if (!SameStepRows(displayedRows, rows))
            {
                _updatingPreparationSteps = true;
                try
                {
                    PreparationActionsList.ItemsSource = rows;
                    string selectedKey = _followCurrentStep && current != null ? current.Key : previousKey;
                    PreparationActionsList.SelectedItem = rows?.FirstOrDefault(row => row.Key == selectedKey);
                }
                finally { _updatingPreparationSteps = false; }
            }
            else if (_followCurrentStep && current != null)
            {
                var displayedCurrent = displayedRows.FirstOrDefault(row => row.Key == current.Key);
                _updatingPreparationSteps = true;
                try { PreparationActionsList.SelectedItem = displayedCurrent; }
                finally { _updatingPreparationSteps = false; }
            }
            if (scrollToCurrent)
                PreparationActionsList.ScrollIntoView(PreparationActionsList.SelectedItem);
            UpdatePreparationStepDetail();
        }

        private IReadOnlyList<PreparationActionDisplayRow> BuildObservedStepRows(
            IReadOnlyList<PreparationStepEntry> steps)
        {
            var depthById = new Dictionary<string, int>(StringComparer.Ordinal);
            var rows = new List<PreparationActionDisplayRow>(steps.Count);
            for (int index = 0; index < steps.Count; index++)
            {
                PreparationStepEntry step = steps[index];
                int parentDepth = !string.IsNullOrEmpty(step.ParentExecutionId)
                    && depthById.TryGetValue(step.ParentExecutionId, out int value) ? value + 1 : 0;
                depthById[step.ExecutionId] = parentDepth;
                string label;
                Brush foreground, background;
                bool active = false;
                switch (step.State)
                {
                    case PreparationStepState.Running: label = PageText("执行中", "Running"); foreground = StepInfoText; background = StepInfoFill; active = true; break;
                    case PreparationStepState.Moving: label = PageText("运动中", "Moving"); foreground = StepInfoText; background = StepInfoFill; active = true; break;
                    case PreparationStepState.Waiting: label = PageText("等待条件", "Waiting"); foreground = StepWarnText; background = StepWarnFill; active = true; break;
                    case PreparationStepState.Completed: label = PageText("已完成", "Completed"); foreground = StepDoneText; background = StepDoneFill; break;
                    case PreparationStepState.Failed: label = PageText("失败", "Failed"); foreground = StepErrorText; background = StepErrorFill; break;
                    default: label = PageText("已停止", "Stopped"); foreground = StepMutedText; background = StepMutedFill; break;
                }
                rows.Add(new PreparationActionDisplayRow(index + 1, step.ExecutionId,
                    string.IsNullOrWhiteSpace(step.Name) ? step.NodeId : step.Name, label, step.Detail,
                    step.UpdatedAtUtc, parentDepth, foreground, background, active));
            }
            return rows;
        }

        private static bool SameStepRows(IReadOnlyList<PreparationActionDisplayRow> current,
            IReadOnlyList<PreparationActionDisplayRow> next)
        {
            if (ReferenceEquals(current, next)) return true;
            if (current == null || next == null || current.Count != next.Count) return false;
            for (int index = 0; index < current.Count; index++)
            {
                var left = current[index]; var right = next[index];
                if (left.Key != right.Key || left.Description != right.Description || left.StateText != right.StateText
                    || left.Detail != right.Detail || left.UpdatedAtUtc != right.UpdatedAtUtc) return false;
            }
            return true;
        }

        private void PreparationStepSelection_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_updatingPreparationSteps) return;
            _followCurrentStep = false;
            UpdatePreparationStepDetail();
        }

        private void ReturnToCurrentStep_Click(object sender, RoutedEventArgs e)
        {
            _followCurrentStep = true;
            var current = (PreparationActionsList.ItemsSource as IReadOnlyList<PreparationActionDisplayRow>)?
                .FirstOrDefault(row => row.Key == _currentStepKey);
            if (current != null)
            {
                _updatingPreparationSteps = true;
                try { PreparationActionsList.SelectedItem = current; }
                finally { _updatingPreparationSteps = false; }
                PreparationActionsList.ScrollIntoView(current);
            }
            UpdatePreparationStepDetail();
        }

        private void UpdatePreparationStepDetail()
        {
            var selected = PreparationActionsList.SelectedItem as PreparationActionDisplayRow;
            ReturnToCurrentStepButton.Content = PageText("回到当前", "Back to current");
            ReturnToCurrentStepButton.Visibility = _currentStepKey != null && selected?.Key != _currentStepKey
                ? Visibility.Visible : Visibility.Collapsed;
            PreparationStepDetailPanel.Visibility = selected?.StateVisibility == Visibility.Visible
                ? Visibility.Visible : Visibility.Collapsed;
            if (selected == null || selected.StateVisibility != Visibility.Visible) return;
            PreparationSelectedStepHeading.Text = (selected.Key == _currentStepKey
                ? PageText("当前步骤：", "Current step: ") : PageText("步骤记录：", "Step record: ")) + selected.Description;
            PreparationSelectedStepState.Text = selected.StateText + (selected.UpdatedAtUtc.HasValue
                ? PageText(" · 更新于 ", " · updated ") + selected.UpdatedAtUtc.Value.ToLocalTime().ToString("HH:mm:ss") : string.Empty);
            PreparationSelectedStepDetail.Text = string.IsNullOrWhiteSpace(selected.Detail)
                ? PageText("该节点没有补充反馈。", "No additional feedback for this node.") : selected.Detail;
        }
    }
}
