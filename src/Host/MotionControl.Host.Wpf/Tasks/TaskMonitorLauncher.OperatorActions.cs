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
            bool active = run?.State == TaskRunState.Running || run?.State == TaskRunState.Paused || run?.State == TaskRunState.Cancelling;
            string status = active ? DescribeOperatorRunState(run) : operation.ReviewRequired ? "待核查" : DescribeOperatorRunState(run);
            string detail = null;
            if (run != null)
            {
                var station = stations.FirstOrDefault(item => item.StationId == operation.StationId);
                var projection = TaskStationOperationProjection.ReadOperatorAction(operation.StationId,
                    station?.Name ?? operation.StationId, run);
                bool showEndReason = run.Error != null || run.State == TaskRunState.Cancelling
                    || run.PauseStatus == TaskPauseStatus.Pending || run.PauseStatus == TaskPauseStatus.Failed;
                string feedback = !showEndReason && (projection.WaitItems.Count > 0 || !projection.HasWaitInformation)
                    ? StationOperatorPresentation.DescribeWaitItems(projection.WaitItems, projection.HasWaitInformation, _monitor.T)
                    : projection.Description;
                detail = string.Join(" · ", new[] { projection.StepName, feedback }.Where(value => !string.IsNullOrWhiteSpace(value)));
            }
            StationOperatorRunDisplay displayedOperation = run == null && !operation.ReviewRequired ? null
                : new StationOperatorRunDisplay(operation.StationId, operation.ActionId,
                    active,
                    operation.ReviewRequired, status, detail);
            string issue = ReadOperatorActionActivityIssue(operation) ?? ReadOperatorActionRuntimeIssue();
            if (string.IsNullOrWhiteSpace(issue) && session.Machine.GetSnapshot().HasStarted)
                issue = "当前生产会话已启动过；请先停止并结束生产会话，再重新读取流程进行独立工位操作。";
            if (string.IsNullOrWhiteSpace(issue) && !_runtime.IsPrepared)
                issue = "请先完成设备准备。";
            if (string.IsNullOrWhiteSpace(issue) && _commandInProgress)
                issue = "任务命令正在处理，请稍候。";
            string message = string.IsNullOrWhiteSpace(issue) ? "选择工位按钮执行一次已应用任务；动作前会再次检查控制器、急停、轴和联锁。"
                : run?.State == TaskRunState.Completed && issue == "请先完成设备准备。" && !active && !operation.ReviewRequired
                    ? "工位操作已完成。下次操作前请重新完成设备准备。" : issue;
            return new StationOperatorActionPageState(stations, displayedOperation, string.IsNullOrWhiteSpace(issue), message,
                stations.Count == 0 ? "当前已应用流程没有工位。" : "当前工位尚未配置操作按钮。", issue);
        }

        /// <summary>已接受的操作先显示真实执行与收尾；准备失效只影响下一次动作，不能覆盖当前进度。</summary>
        private static string ReadOperatorActionActivityIssue(TaskOperatorActionSnapshot operation)
        {
            switch (operation.Run?.State)
            {
                case TaskRunState.Running: return "工位操作正在执行，请等待完成；需要中止时使用停止。";
                case TaskRunState.Cancelling: return "工位操作正在停止收尾，请等待轴停稳和任务退出。";
                case TaskRunState.Paused: return "工位操作已暂停，请先停止并核查现场。";
            }
            return operation.ReviewRequired ? "工位操作待核查。请先停止并核对机构、输出、报警和资源，再结束会话并重新读取流程。" : null;
        }

        /// <summary>展示当前实际状态的处理方向；是否允许执行仍由正式工位动作入口重新核对。</summary>
        private string ReadOperatorActionRuntimeIssue()
        {
            if (_runtime == null || _runtime.State == MachineRunState.Disconnected)
                return "控制器未连接，工位操作状态未确认。";
            switch (_runtime.State)
            {
                case MachineRunState.Running: return "设备正在自动运行，不能同时执行独立工位操作。请先停止并结束当前生产会话。";
                case MachineRunState.Pausing: return "设备正在停止收尾，请等待轴停稳和任务收尾确认。";
                case MachineRunState.Preparing: return "设备正在准备，请等待准备完成。";
                case MachineRunState.Alarmed: return "设备存在报警，请先处理原因并核对现场状态。";
                case MachineRunState.Paused:
                case MachineRunState.Stopped: return "生产工步仍被保留，请先核对并结束当前生产会话，再执行独立工位操作。";
                case MachineRunState.ResetRequired: return "设备等待复位，请先完成准备并核对启动条件。";
                case MachineRunState.Ready: return _runtime.GetPanelDebugModeIssue();
                default: return "设备状态未确认，不能执行工位操作。";
            }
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
