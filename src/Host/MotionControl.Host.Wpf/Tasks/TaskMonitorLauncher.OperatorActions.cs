using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Monitoring;

namespace MotionControl.Host.Wpf.Tasks
{
    internal sealed partial class TaskMonitorLauncher : IStationOperatorActions
    {
        private StationOperatorActionsView _operatorActionsView;

        internal StationOperatorActionsView OperatorActionsView => _operatorActionsView
            ?? (_operatorActionsView = new StationOperatorActionsView(this));

        /// <summary>只读取已发布会话的冻结按钮清单，避免磁盘新草稿冒充当前运行配置。</summary>
        internal StationOperatorActionPageState ReadOperatorActionPageState()
        {
            var session = CurrentPublishedTaskSession;
            if (session == null)
                return new StationOperatorActionPageState(Array.Empty<StationOperatorStationDisplay>(), null, false,
                    IsControllerConnected() ? "设备流程尚未读取，或会话来源待确认。" : "控制器未连接，工位操作状态未确认。",
                    "请先连接控制器并读取设备流程。", "设备流程未确认");
            TaskOperatorActionSnapshot operation = session.Machine.GetOperatorActionSnapshot();
            IReadOnlyList<StationOperatorStationDisplay> stations = session.Machine.GetOperatorActionStations()
                .Select(station => new StationOperatorStationDisplay(station.StationId, station.Name, station.Enabled,
                    station.Actions.Select(action => new StationOperatorButtonDisplay(action.ActionId, action.Name)).ToArray()))
                .ToArray();
            TaskRunSnapshot run = operation.Run;
            var step = run?.Nodes.LastOrDefault(node => node.State == TaskNodeState.Waiting
                || node.State == TaskNodeState.Moving || node.State == TaskNodeState.Running);
            string status = operation.ReviewRequired ? "待核查" : DescribeOperatorRunState(run);
            string detail = step == null ? run?.Error?.Message : step.Name + " · " + step.Detail;
            StationOperatorRunDisplay displayedOperation = run == null && !operation.ReviewRequired ? null
                : new StationOperatorRunDisplay(operation.StationId, operation.ActionId,
                    run?.State == TaskRunState.Running || run?.State == TaskRunState.Paused
                        || run?.State == TaskRunState.Cancelling,
                    operation.ReviewRequired, status, detail);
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
            return new StationOperatorActionPageState(stations, displayedOperation, string.IsNullOrWhiteSpace(issue), message,
                stations.Count == 0 ? "当前已应用流程没有工位。" : "当前工位尚未配置操作按钮。", issue);
        }

        private static string DescribeOperatorRunState(TaskRunSnapshot run)
        {
            if (run == null) return null;
            switch (run.State)
            {
                case TaskRunState.Running: return "执行中";
                case TaskRunState.Paused: return "已暂停";
                case TaskRunState.Cancelling: return "正在停止";
                case TaskRunState.Completed: return "已完成";
                case TaskRunState.Cancelled: return "已取消";
                case TaskRunState.Failed: return "执行失败";
                default: return "状态未确认";
            }
        }

        /// <summary>工位按钮沿用本会话唯一操作入口；成功必须由任务和轴停稳反馈确认。</summary>
        internal async Task<TaskRunSnapshot> RunOperatorActionAsync(string stationId, string actionId, Action progress)
        {
            var operations = RequireTaskOperations();
            long identity = _runtime.CaptureOperatorPermission(IdentityPermission.Run, "stationActions");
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

        internal bool CanConfigureOperatorActions => _host.IdentityService?.Can(IdentityPermission.Configure) == true
            && _host.IdentityService.CanPage("taskOperations");

        StationOperatorActionPageState IStationOperatorActions.ReadState() => ReadOperatorActionPageState();
        Task IStationOperatorActions.LoadCurrentFlowAsync() => EnsureTaskSessionAsync();
        async Task IStationOperatorActions.RunAsync(string stationId, string actionId, Action progress)
            => await RunOperatorActionAsync(stationId, actionId, progress);
        Task IStationOperatorActions.StopAsync() => StopOperatorActionAsync();
        void IStationOperatorActions.OpenConfiguration(string stationId) => ShowOperatorActionConfiguration(stationId);
        bool IStationOperatorActions.CanConfigure => CanConfigureOperatorActions;
    }
}
