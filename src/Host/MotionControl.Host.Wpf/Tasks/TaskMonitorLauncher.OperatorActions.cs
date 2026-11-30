using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.Host.Wpf.Tasks
{
    internal sealed partial class TaskMonitorLauncher
    {
        private StationOperatorActionsView _operatorActionsView;

        internal StationOperatorActionsView OperatorActionsView => _operatorActionsView
            ?? (_operatorActionsView = new StationOperatorActionsView(this));

        /// <summary>只读取已发布会话的冻结按钮清单，避免磁盘新草稿冒充当前运行配置。</summary>
        internal OperatorActionPageState ReadOperatorActionPageState()
        {
            var session = CurrentPublishedTaskSession;
            if (session == null)
                return new OperatorActionPageState(Array.Empty<TaskOperatorStation>(), null, false,
                    IsControllerConnected() ? "设备流程尚未读取，或会话来源待确认。" : "控制器未连接，工位操作状态未确认。",
                    "请先连接控制器并读取设备流程。", "设备流程未确认");
            TaskOperatorActionSnapshot operation = session.Machine.GetOperatorActionSnapshot();
            IReadOnlyList<TaskOperatorStation> stations = session.Machine.GetOperatorActionStations();
            string issue = _runtime == null || _runtime.State != MachineRunState.Ready
                ? "整机尚未就绪，不能执行工位操作。" : _runtime.GetPanelDebugModeIssue();
            if (string.IsNullOrWhiteSpace(issue) && !_runtime.IsPrepared)
                issue = "请先完成设备准备。";
            if (string.IsNullOrWhiteSpace(issue) && operation.ReviewRequired)
                issue = "上次工位操作需现场核查；结束会话并确认设备后重新读取流程。";
            if (string.IsNullOrWhiteSpace(issue) && _commandInProgress)
                issue = "任务命令正在处理，请稍候。";
            string message = operation.ReviewRequired ? "工位操作待核查。检查机构、输出和报警，处理后再准备设备。"
                : string.IsNullOrWhiteSpace(issue) ? "选择工位按钮执行一次已应用任务；动作前会再次检查控制器、急停、轴和联锁。" : issue;
            return new OperatorActionPageState(stations, operation, string.IsNullOrWhiteSpace(issue), message,
                stations.Count == 0 ? "当前已应用流程没有工位。" : "当前工位尚未配置操作按钮。", issue);
        }

        /// <summary>工位按钮沿用本会话唯一操作入口；成功必须由任务和轴停稳反馈确认。</summary>
        internal async Task<TaskRunSnapshot> RunOperatorActionAsync(string stationId, string actionId, Action progress)
        {
            var operations = RequireTaskOperations();
            long identity = _runtime.CaptureOperatorPermission(IdentityPermission.Run);
            TaskRunSnapshot result = await operations.RunOperatorActionAsync(stationId, actionId, identity,
                snapshot => progress?.Invoke(), CancellationToken.None).ConfigureAwait(true);
            operations.EnsureCurrent();
            _host.RefreshMachineStateDisplay();
            return result;
        }

        /// <summary>停止不经过启动许可，复用整机顶部停轴和任务收尾路径。</summary>
        internal async Task StopOperatorActionAsync()
        {
            if (_runtime == null) throw new InvalidOperationException("当前没有可停止的设备连接。");
            await _runtime.StopPanelAsync(CancellationToken.None).ConfigureAwait(true);
            _host.RefreshMachineStateDisplay();
        }

        internal void ShowOperatorActionConfiguration(string stationId = null)
        { _host.ShowStationOperatorActionConfiguration(stationId); }

        internal bool CanConfigureOperatorActions => _host.IdentityService?.Can(IdentityPermission.Configure) == true;
    }

    internal sealed class OperatorActionPageState
    {
        internal OperatorActionPageState(IReadOnlyList<TaskOperatorStation> stations, TaskOperatorActionSnapshot operation,
            bool canStart, string message, string emptyMessage, string blockReason)
        {
            Stations = stations; Operation = operation; CanStart = canStart; Message = message;
            EmptyMessage = emptyMessage; BlockReason = blockReason;
        }
        internal IReadOnlyList<TaskOperatorStation> Stations { get; }
        internal TaskOperatorActionSnapshot Operation { get; }
        internal bool CanStart { get; }
        internal string Message { get; }
        internal string EmptyMessage { get; }
        internal string BlockReason { get; }
    }
}
