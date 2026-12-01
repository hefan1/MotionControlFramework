using System.ComponentModel;
using System.Collections.Generic;
using System.Linq;
using System;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.TaskEngine.Wpf.Monitoring
{
    /// <summary>上方工位表的稳定行，同时表达多条活动分支。</summary>
    public sealed class TaskStationRow : INotifyPropertyChanged
    {
        /// <summary>通知文字变化，不改变集合选择。</summary>
        public event PropertyChangedEventHandler PropertyChanged;
        /// <summary>工位稳定编号。</summary>
        public string Id { get; }
        /// <summary>最新工位快照。</summary>
        public StationTaskSnapshot Snapshot { get; private set; }
        /// <summary>工位中文名。</summary>
        public string Name => Snapshot.Name;
        /// <summary>已加载任务的可读名称；缺少名称时显示任务标识。</summary>
        public string TaskName { get; set; }
        /// <summary>单次、循环或信号触发。</summary>
        public string Mode { get; private set; }
        /// <summary>工位状态按工位阶段显示；复位后保留故障步骤但提示等待启动。</summary>
        public string State { get; private set; }
        /// <summary>全部正在执行的末端步骤名称。</summary>
        public string Action { get; private set; }
        /// <summary>当前等待和故障原因。</summary>
        public string Detail { get; private set; }
        /// <summary>完整的原始等待或故障诊断，供维护人员悬停查看。</summary>
        public string EngineeringDetail { get; private set; }
        /// <summary>成功周期数。</summary>
        public long Cycles => Snapshot.CompletedCycles;
        /// <summary>有对应文字的状态色。</summary>
        public string Color { get; private set; }
        /// <summary>工位具有正在推进的末端动作，包括与其他等待分支并行的动作。</summary>
        internal bool HasActiveAction { get; private set; }
        /// <summary>工位当前正在等请求或末端节点条件。</summary>
        internal bool HasActiveWait { get; private set; }
        /// <summary>当前工位的超时、未知或异常反馈，需要操作人员查看。</summary>
        internal bool NeedsAttention { get; private set; }

        /// <summary>创建工位行，运行数据通过 Update 设置。</summary>
        public TaskStationRow(string id) { Id = id; }

        /// <summary>只刷新行内容；并行组中多个末端动作同时显示。</summary>
        public void Update(StationTaskSnapshot snapshot, TaskMachineState machineState, Func<string, string> text)
        {
            Snapshot = snapshot;
            Mode = text(snapshot.Mode == StationTaskMode.Once ? "单次" : snapshot.Mode == StationTaskMode.Cyclic ? "循环" : "信号触发");
            var active = snapshot.Run?.Nodes.Where(node => node.State == TaskNodeState.Running || node.State == TaskNodeState.Waiting || node.State == TaskNodeState.Moving).ToList();
            var leaves = active?.Where(node => !active.Any(child => child.ParentExecutionId == node.ExecutionId)).ToList();
            bool moving = leaves?.Any(node => node.State == TaskNodeState.Moving) == true;
            bool executing = leaves?.Any(node => node.State == TaskNodeState.Running) == true;
            HasActiveAction = snapshot.State == StationTaskState.Executing && (moving || executing);
            HasActiveWait = snapshot.State == StationTaskState.WaitingRequest
                || snapshot.State == StationTaskState.Executing && !HasActiveAction
                    && leaves?.Any(node => node.State == TaskNodeState.Waiting) == true;
            NeedsAttention = snapshot.State == StationTaskState.WaitingReset
                || machineState == TaskMachineState.Running
                    && (FeedbackNeedsAttention(snapshot.Diagnostics)
                        || snapshot.State == StationTaskState.Executing && leaves?.Any(node => FeedbackNeedsAttention(node.Diagnostics)) == true);
            var failed = snapshot.State == StationTaskState.WaitingReset
                ? snapshot.Run?.Nodes.Where(node => node.State == TaskNodeState.Failed).ToList() : null;
            if (failed != null)
                failed = failed.Where(node => !failed.Any(child => child.ParentExecutionId == node.ExecutionId)).ToList();
            // 已完成或终止的节点仅是最后的步骤记录，供核查而不表示正在执行或可续跑。
            List<TaskNodeSnapshot> retained = null;
            if ((snapshot.State == StationTaskState.Stopped || snapshot.State == StationTaskState.Completed)
                && snapshot.Run != null)
            {
                var parentIds = new HashSet<string>(
                    snapshot.Run.Nodes.Select(node => node.ParentExecutionId).Where(id => id != null), StringComparer.Ordinal);
                retained = snapshot.Run.Nodes.Where(node => !parentIds.Contains(node.ExecutionId)).ToList();
                var cancelled = snapshot.State == StationTaskState.Stopped
                    ? retained.Where(node => node.State == TaskNodeState.Cancelled || node.State == TaskNodeState.Failed).ToList()
                    : new List<TaskNodeSnapshot>();
                if (cancelled.Count > 0) retained = cancelled;
                else
                {
                    var lastCompleted = retained.LastOrDefault(node => node.State == TaskNodeState.Completed);
                    retained = lastCompleted == null ? null : new List<TaskNodeSnapshot> { lastCompleted };
                }
            }
            Action = failed != null && failed.Count > 0 ? string.Join(" / ", failed.Select(node => node.Name))
                : leaves != null && leaves.Count > 0 ? string.Join(" / ", leaves.Select(node => node.Name))
                : retained != null && retained.Count > 0 ? string.Join(" / ", retained.Select(node => node.Name)) : "—";
            EngineeringDetail = failed != null && failed.Count > 0
                ? string.Join("；", failed.Select(node => node.Detail)) : snapshot.Detail;
            Detail = failed != null && failed.Count > 0
                ? string.Join("；", failed.Select(node => TaskOperatorText.Detail(node, text))) : TaskOperatorText.StationDetail(snapshot, text);
            if ((failed == null || failed.Count == 0) && leaves != null && leaves.Count > 0)
            {
                EngineeringDetail = string.Join("；", leaves.Select(node => node.Detail));
                Detail = string.Join("；", leaves.Select(node => TaskOperatorText.Detail(node, text)));
            }
            bool waitingForDebug = machineState == TaskMachineState.Running && snapshot.PendingDebugStepId != null;
            if (waitingForDebug)
            {
                HasActiveAction = false;
                HasActiveWait = true;
                Action = snapshot.PendingDebugNodeName;
                Detail = text("等待单步许可");
            }
            var pause = snapshot.Run != null
                ? snapshot.Run.PauseStatus : TaskPauseStatus.NotPaused;
            if (snapshot.State == StationTaskState.Executing && snapshot.Run?.State == TaskRunState.Paused && pause == TaskPauseStatus.NotPaused)
                pause = TaskPauseStatus.Pending;
            if (machineState == TaskMachineState.Faulted && pause == TaskPauseStatus.Pending)
                NeedsAttention = true;
            if (pause == TaskPauseStatus.Failed)
            {
                NeedsAttention = true;
                Detail = text("暂停失败，停止状态未确认") + (string.IsNullOrWhiteSpace(snapshot.Run.PauseFailure) ? "" : "：" + snapshot.Run.PauseFailure);
                EngineeringDetail = Detail;
            }
            else if (pause == TaskPauseStatus.Pending)
                Detail = text("暂停中，等待动作停止确认");
            else if (snapshot.State == StationTaskState.Executing && snapshot.Run?.State == TaskRunState.Cancelling)
                Detail = text("停止中，等待动作收尾");
            string state = "等待"; Color = "#596B7D";
            if (pause == TaskPauseStatus.Failed) { state = "暂停失败，停止状态未确认"; Color = "#B42318"; }
            else if (pause == TaskPauseStatus.Pending) { state = "暂停中，等待动作停止确认"; Color = "#946200"; }
            else if (snapshot.State == StationTaskState.Disabled) state = "未启用";
            else if (snapshot.State == StationTaskState.WaitingReset && machineState == TaskMachineState.Ready) state = "待启动";
            else if (snapshot.State == StationTaskState.WaitingReset) { state = "故障"; Color = "#B42318"; }
            else if (snapshot.State == StationTaskState.Completed) { state = "已完成"; Color = "#16824B"; }
            else if (snapshot.State == StationTaskState.Stopped) state = "已终止";
            else if (snapshot.State == StationTaskState.Executing && snapshot.Run?.State == TaskRunState.Cancelling) { state = "停止中，等待动作收尾"; Color = "#946200"; }
            else if (machineState == TaskMachineState.Faulted)
            {
                // 整机故障由具体故障工位或设备级报警承担，不能把其他工位也标成自身故障。
                // 在途动作只有确认停稳后才称为随整机停机；原步骤和等待诊断仍保留供核查。
                bool stopUnconfirmed = snapshot.State == StationTaskState.Executing && pause != TaskPauseStatus.Confirmed;
                state = stopUnconfirmed ? "停稳待确认" : "随整机停机";
                Color = stopUnconfirmed ? "#946200" : "#596B7D";
                NeedsAttention |= stopUnconfirmed;
                if (!stopUnconfirmed)
                    Detail = text("等待整机恢复") + (snapshot.State == StationTaskState.Executing || string.IsNullOrWhiteSpace(Detail)
                        ? string.Empty : " · " + Detail);
            }
            else if (machineState == TaskMachineState.NeedsReset)
            {
                state = machineState.ToString();
                Color = "#946200";
            }
            else if (machineState != TaskMachineState.Running) state = machineState.ToString();
            else if (waitingForDebug) state = "等待单步许可";
            else if (snapshot.State == StationTaskState.Executing)
            {
                state = moving ? "运动中"
                    : executing ? "运行"
                    : WaitingState(leaves, text);
                Color = "#176BD0";
            }
            if (machineState != TaskMachineState.Running && machineState != TaskMachineState.Faulted
                && pause == TaskPauseStatus.Confirmed
                && snapshot.State == StationTaskState.Executing && !string.IsNullOrWhiteSpace(Detail))
                Detail = text("暂停前记录") + "：" + Detail;
            State = text(state);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        }

        /// <summary>只将已有的异常证据计入需处理，不从设备或任务名称推断。</summary>
        private static bool FeedbackNeedsAttention(TaskStepDiagnostics diagnostics)
        {
            return diagnostics != null && (diagnostics.IsTimeout || diagnostics.WaitItems.Any(item =>
                item.Quality == StationValueQuality.Unknown || item.Quality == StationValueQuality.Unstable
                    || item.Quality == StationValueQuality.ReadFailed));
        }

        /// <summary>多个并行步骤同时等待时保留多项含义，不把某类等待冒充唯一原因。</summary>
        private static string WaitingState(System.Collections.Generic.IEnumerable<TaskNodeSnapshot> leaves,
            Func<string, string> text)
        {
            var keys = leaves?.Where(node => node.State == TaskNodeState.Waiting)
                .Select(TaskOperatorText.WaitingStateKey).Distinct().ToList();
            if (keys == null || keys.Count == 0) return text("等待");

            return text(keys.Count > 1 ? "等待多项" : keys[0]);
        }
    }
}
