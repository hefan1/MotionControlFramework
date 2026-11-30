using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Machine;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.Identity;

namespace MotionControl.Host.Wpf.Tasks
{
    /// <summary>流程调试使用已发布会话；导航与申请执行许可分开。</summary>
    internal sealed partial class TaskMonitorLauncher
    {
        /// <summary>当前是否从流程调试导航进入共用工位视图。</summary>
        private bool _showStepDebug;

        /// <summary>显式启动或恢复单步模式的工程入口。</summary>
        private readonly Button _stepDebugEntry;

        /// <summary>结束本次调试的入口，复用任务终止和会话关闭。</summary>
        private readonly Button _stepDebugExit;

        /// <summary>切换查看用途；运行中的单步模式随任务会话保留。</summary>
        internal void SetStepDebugPage(bool show)
        {
            if (_showStepDebug == show) return;
            _showStepDebug = show;
            _monitor?.SetStepDebugPage(show, ExecuteDebugStepAsync);
            RefreshStepDebugEntry(_session?.Machine.GetSnapshot());
            RefreshConnectionDisplay();
        }

        /// <summary>显示已确认的模式和进入条件，点击仍由命令入口复核。</summary>
        private void RefreshStepDebugEntry(TaskMachineSnapshot snapshot)
        {
            _stepDebugEntry.Visibility = _showStepDebug && snapshot != null && IsControllerConnected()
                && !(snapshot.IsStepDebug && snapshot.State == TaskMachineState.Running)
                ? Visibility.Visible : Visibility.Collapsed;
            _stepDebugEntry.Content = GetText(snapshot?.IsStepDebug == true ? "继续流程调试" : "进入流程调试");
            _stepDebugEntry.ToolTip = GetText("流程调试启动说明");
            _stepDebugExit.Content = GetText("结束流程调试");
            _stepDebugExit.Visibility = _showStepDebug && snapshot?.IsStepDebug == true
                ? Visibility.Visible : Visibility.Collapsed;
            _stepDebugExit.IsEnabled = !_commandInProgress && _runtime?.IsPreparing != true;
            _stepDebugExit.ToolTip = GetText("流程调试结束说明");
        }

        /// <summary>复用整机正式启动许可，选择页面本身不会改变会话模式。</summary>
        private async void StartStepDebug_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var blocked = GetHostStartBlockReason(stepDebug: true);
                if (_runtime?.State != MachineRunState.Ready && string.IsNullOrWhiteSpace(blocked))
                    blocked = GetText("流程调试启动说明");
                if (!string.IsNullOrWhiteSpace(blocked)) throw new InvalidOperationException(blocked);
            }
            catch (Exception error)
            {
                ShowError(error, "流程调试启动失败", "任务运行复位建议");
                return;
            }

            await RunCommandAsync(async () =>
            {
                var operations = RequireTaskOperations();
                long identityVersion = _runtime.CaptureOperatorPermission(IdentityPermission.FlowDebug, "flowDebug");
                await operations.StartStepDebugAsync(identityVersion).ConfigureAwait(true);
                operations.EnsureCurrent();
            }, "流程调试启动失败", "任务运行复位建议").ConfigureAwait(true);
        }

        /// <summary>把可见工位的当前许可交给原绑定设备核对；不接受查看树的所选节点。</summary>
        private Task ExecuteDebugStepAsync(string stationId, string stepId)
        {
            if (_commandInProgress)
                throw new InvalidOperationException(GetText("流程调试指令处理中"));
            return RunCommandAsync(async () =>
            {
                if (!_showStepDebug || CurrentPublishedTaskSession == null)
                    throw new InvalidOperationException(GetText("流程调试会话不可用"));
                // 新启动的恢复检查不能用于运行中的会话：此时本会话按设计持有运行标记。
                long identityVersion = _runtime.CaptureOperatorPermission(IdentityPermission.FlowDebug, "flowDebug");
                await RequireTaskOperations().ReleaseDebugStepAsync(stationId, stepId, identityVersion).ConfigureAwait(true);
            }, "执行一步失败", "任务运行复位建议");
        }
    }
}
