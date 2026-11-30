using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace MotionControl.TaskEngine.Wpf.Monitoring
{
    /// <summary>
    /// 工位操作页与当前设备会话之间的边界。页面只展示可显示的状态并提交意图；
    /// 连接、权限、互锁、任务执行和停轴均由实现方调用正式功能模块处理。
    /// </summary>
    public interface IStationOperatorActions
    {
        StationOperatorActionPageState ReadState();
        Task LoadCurrentFlowAsync();
        Task RunAsync(string stationId, string actionId, Action progress);
        Task StopAsync();
        void OpenConfiguration(string stationId = null);
        bool CanConfigure { get; }
    }

    /// <summary>当前已发布任务会话的只读显示状态，草稿不能冒充已应用按钮。</summary>
    public sealed class StationOperatorActionPageState
    {
        public StationOperatorActionPageState(IReadOnlyList<StationOperatorStationDisplay> stations,
            StationOperatorRunDisplay operation, bool canStart, string message,
            string emptyMessage, string blockReason)
        {
            Stations = stations ?? Array.Empty<StationOperatorStationDisplay>();
            Operation = operation;
            CanStart = canStart;
            Message = message;
            EmptyMessage = emptyMessage;
            BlockReason = blockReason;
        }

        public IReadOnlyList<StationOperatorStationDisplay> Stations { get; }
        public StationOperatorRunDisplay Operation { get; }
        public bool CanStart { get; }
        public string Message { get; }
        public string EmptyMessage { get; }
        public string BlockReason { get; }
    }

    /// <summary>页面显示的工位及其已应用操作按钮。</summary>
    public sealed class StationOperatorStationDisplay
    {
        public StationOperatorStationDisplay(string stationId, string name, bool enabled,
            IReadOnlyList<StationOperatorButtonDisplay> actions)
        {
            StationId = stationId;
            Name = name;
            Enabled = enabled;
            Actions = actions ?? Array.Empty<StationOperatorButtonDisplay>();
        }

        public string StationId { get; }
        public string Name { get; }
        public bool Enabled { get; }
        public IReadOnlyList<StationOperatorButtonDisplay> Actions { get; }
    }

    public sealed class StationOperatorButtonDisplay
    {
        public StationOperatorButtonDisplay(string actionId, string name)
        { ActionId = actionId; Name = name; }

        public string ActionId { get; }
        public string Name { get; }
    }

    /// <summary>任务运行状态经 Host 映射后供页面显示，不暴露执行器节点对象。</summary>
    public sealed class StationOperatorRunDisplay
    {
        public StationOperatorRunDisplay(string stationId, string actionId, bool isActive,
            bool reviewRequired, string status, string detail)
        {
            StationId = stationId;
            ActionId = actionId;
            IsActive = isActive;
            ReviewRequired = reviewRequired;
            Status = status;
            Detail = detail;
        }

        public string StationId { get; }
        public string ActionId { get; }
        public bool IsActive { get; }
        public bool ReviewRequired { get; }
        public string Status { get; }
        public string Detail { get; }
    }
}
