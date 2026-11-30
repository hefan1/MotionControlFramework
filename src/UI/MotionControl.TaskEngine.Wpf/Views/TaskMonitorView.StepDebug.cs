using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.TaskEngine.Wpf.Views
{
    /// <summary>从只读工位快照呈现单步入口；浏览定义不会改变执行位置。</summary>
    public partial class TaskMonitorView
    {
        /// <summary>仅流程调试页面显示执行许可和浏览按钮。</summary>
        private bool _showStepDebug;

        /// <summary>当前 Host 的已绑定单步命令，示例工作台不提供。</summary>
        private Func<string, string, Task> _executeDebugStep;

        /// <summary>阻止同一按钮在尚未返回时重复提交。</summary>
        private bool _submittingDebugStep;

        /// <summary>复用同一工位列表和流程树，切换仅影响查看用途。</summary>
        public void SetStepDebugPage(bool show, Func<string, string, Task> execute)
        {
            if (_showStepDebug != show)
            {
                TaskFlowExpander.IsExpanded = show;
                // 只移动现有只读详情控件，不复制数据或改变执行位置。
                if (show)
                {
                    TaskFlowWorkspace.Children.Remove(TaskStepDetailsExpander);
                    StationStatusFields.Children.Add(TaskStepDetailsExpander);
                }
                else
                {
                    StationStatusFields.Children.Remove(TaskStepDetailsExpander);
                    TaskFlowWorkspace.Children.Add(TaskStepDetailsExpander);
                }
                TaskStepDetailsExpander.IsExpanded = !show;
            }
            _showStepDebug = show;
            _executeDebugStep = execute;
            StationsGrid.Tag = show;
            StepsTree.Tag = show;
            // 调试视图在工位名称下显示当前动作；查看中由选中行表达，避免挤压步骤名称。
            StationStepColumn.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            StationReasonColumn.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            StepViewedHeader.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            StepPositionHeader.SetResourceReference(TextBlock.TextProperty, show ? "任务监控.状态" : "任务监控.执行位置列");
            ViewCurrentNodeButton.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
            StepDebugCard.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            DebugPanelTitle.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            UpdateWorkspaceLayout(TaskRunWorkspace.ActualWidth);
            Refresh();
            UpdateStepDebugControls();
        }

        /// <summary>待执行的工步来自引擎许可；在查看其他步骤时仍明确显示真正执行目标。</summary>
        private void UpdateStepDebugControls()
        {
            if (!_showStepDebug) return;
            PreviousDebugViewButton.Content = DebugText("上一步", "Previous step");
            CurrentDebugViewButton.Content = DebugText("回到当前", "View current");
            NextDebugViewButton.Content = DebugText("下一步", "Next step");
            PreviousDebugViewButton.ToolTip = NextDebugViewButton.ToolTip = DebugText("只切换查看位置", "Browse only");
            CurrentDebugViewButton.ToolTip = DebugText("只查看当前节点，不执行工步", "View the current node without executing a step");
            ExecuteDebugStepButton.Content = DebugText("执行一步", "Execute one step");
            string hint = GetDebugStepHint();
            bool canExecute = CanExecuteDebugStep();
            ExecuteDebugStepButton.ToolTip = canExecute
                ? DebugText("执行待授权的顶层工步。复合步骤按其完整结构执行。",
                    "Execute the pending top-level step. A compound step runs its full structure.")
                : hint;
            ExecuteDebugStepButton.IsEnabled = canExecute;
            StepDebugHint.Text = hint;
            StepDebugBrowsePosition.Text = _selected == null
                ? DebugText("正在查看 · 未选择步骤", "Viewing · No step selected")
                : DebugText("正在查看 · ", "Viewing · ") + _selected.Name;
        }

        private bool CanExecuteDebugStep()
        {
            var station = _viewedStation?.Snapshot;
            return !_submittingDebugStep && !_refreshFailed && _sessionIdentityCurrent
                && _snapshot?.State == TaskMachineState.Running && _snapshot.IsStepDebug
                && station?.PendingDebugStepId != null && _executeDebugStep != null
                && ReferenceEquals(StationsGrid.SelectedItem, _viewedStation);
        }

        /// <summary>根据最新快照说明等待许可、等待请求、执行中或整机阻塞。</summary>
        private string GetDebugStepHint()
        {
            if (_refreshFailed || !_sessionIdentityCurrent || _snapshot == null)
                return DebugText("任务会话未确认，请先检查连接。", "Task session is unconfirmed. Check the connection.");
            if (!_snapshot.IsStepDebug)
                return DebugText("请先进入流程调试。", "Enter flow debugging first.");
            if (_snapshot.State != TaskMachineState.Running)
                return DebugText("调试已中断，请根据整机状态处理后恢复。", "Debugging is interrupted. Check the machine state before resuming.");
            var station = _viewedStation?.Snapshot;
            if (station == null) return DebugText("请选择工位。", "Select a station.");
            if (!ReferenceEquals(StationsGrid.SelectedItem, _viewedStation))
                return DebugText("当前工位已被筛除，请在列表中选择执行目标。", "The station is filtered out. Select the target station in the list.");
            if (_executeDebugStep == null)
                return DebugText("当前会话未绑定单步执行入口，只能查看步骤。", "No step command is bound to this session. Steps are view only.");
            if (station.PendingDebugStepId != null)
                return DebugText("待执行 · ", "Next to execute · ") + station.PendingDebugNodeName;
            if (station.State == StationTaskState.Executing)
                return DebugText("正在执行已授权的工步，完成后更新许可。", "The authorized step is in progress. The next permit appears when it finishes.");
            return DebugText("此工位暂无可执行步骤，请查看工位状态或交接条件。", "No step is ready. Check the station status or handshake.");
        }

        /// <summary>申请执行当前快照中的许可；状态变更后旧许可会被命令入口拒绝。</summary>
        private async void ExecuteDebugStep_Click(object sender, RoutedEventArgs e)
        {
            if (!_showStepDebug || _submittingDebugStep) return;
            var station = _viewedStation?.Snapshot;
            if (_refreshFailed || !_sessionIdentityCurrent || _snapshot?.State != TaskMachineState.Running
                || !_snapshot.IsStepDebug || station?.PendingDebugStepId == null || _executeDebugStep == null
                || !ReferenceEquals(StationsGrid.SelectedItem, _viewedStation))
            {
                StepDebugHint.Text = GetDebugStepHint();
                return;
            }

            _submittingDebugStep = true;
            UpdateStepDebugControls();
            try { await _executeDebugStep(station.StationId, station.PendingDebugStepId); }
            catch (InvalidOperationException error)
            {
                StepDebugHint.Text = error.Message;
                return;
            }
            finally
            {
                _submittingDebugStep = false;
                ExecuteDebugStepButton.IsEnabled = CanExecuteDebugStep();
            }
            Refresh();
        }

        /// <summary>按同级定义顺序浏览，选择目标与实际执行许可无关。</summary>
        private void BrowseDebugStep_Click(object sender, RoutedEventArgs e)
        {
            if (!_showStepDebug || _steps.Count == 0) return;
            var siblings = _selected?.Parent == null ? _steps.ToList() : _selected.Parent.Children.ToList();
            int current = siblings.IndexOf(_selected);
            int offset = ((Button)sender).Tag as string == "-1" ? -1 : 1;
            int next = current < 0 ? 0 : current + offset;
            if (next < 0 || next >= siblings.Count) return;
            SetFollowExecution(false);
            SelectFollowing(siblings[next]);
            UpdateStepDebugControls();
        }

        /// <summary>仅在所查看工位仍被列表选中时定位当前节点；浏览不发执行许可。</summary>
        private void ViewDebugCurrentNode_Click(object sender, RoutedEventArgs e)
        {
            if (!_showStepDebug) return;
            if (_viewedStation == null || !ReferenceEquals(StationsGrid.SelectedItem, _viewedStation))
            {
                StepDebugHint.Text = GetDebugStepHint();
                return;
            }
            ViewCurrentNode_Click(sender, e);
        }

        /// <summary>调试区少量专用文字随监控页语言切换。</summary>
        private string DebugText(string chinese, string english) => _guidanceEnglish ? english : chinese;
    }
}
