using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Monitoring;

namespace MotionControl.TaskEngine.Wpf.Views
{
    /// <summary>步骤详情按动作类型直接分派，状态记录与定义参数分开显示。</summary>
    public partial class TaskMonitorView
    {
        /// <summary>会话引用不可变，只缓存当前选择与语言对应的有界显示字段。</summary>
        private readonly TaskProjectionDetailCache _projectionDetailCache = new TaskProjectionDetailCache();
        /// <summary>保留同一投影字段的诊断列表，刷新时不打断展开和滚动。</summary>
        private IReadOnlyList<TaskDetailField> _projectionDiagnosticsSource;

        /// <summary>只有选择变化时重建关联按钮；刷新数值不会打断键盘焦点。</summary>
        private TaskStepRow _referenceRow;
        /// <summary>上次构建关联入口时的界面语言标记。</summary>
        private string _referenceLanguage;
        /// <summary>关联按钮对应的会话有效状态，变化时重建按钮。</summary>
        private bool _referenceSessionCurrent = true;

        /// <summary>刷新采样表和类型专属内容；非运行状态下不把暂停轴显示成仍在运动。</summary>
        private void ShowDetails(TaskStepRow row)
        {
            UpdateNodeSummary(row);
            if (row == null)
            {
                DetailTitle.Text = T("请选择步骤");
                DetailKind.Text = string.Empty;
                DetailSummary.Text = string.Empty;
                RecordNote.Text = string.Empty;
                ObservationTable.ItemsSource = null;
                ObservationTable.Visibility = Visibility.Collapsed;
                FlowDetails.ItemsSource = null;
                GlobalProjectionDiagnostics.ItemsSource = null;
                GlobalProjectionDiagnosticsExpander.Visibility = Visibility.Collapsed;
                _projectionDiagnosticsSource = null;
                ParametersList.ItemsSource = null;
                DetailNotice.Text = T("请选择步骤");
                ReferencesPanel.Children.Clear();
                _referenceRow = null;
                return;
            }
            TaskNode node = row.Node;
            var diagnostic = row.Snapshot?.Diagnostics;
            DetailTitle.Text = row.Number + " · " + row.Name;
            DetailKind.Text = KindName(node);
            string detail = (row.Snapshot?.State == TaskNodeState.Failed
                || (node is WaitConditionNode && row.Snapshot?.State == TaskNodeState.Waiting)
                ? row.Detail : diagnostic?.Summary ?? row.Detail) ?? string.Empty;
            DetailSummary.Text = row.StateText == T("已暂停") ? T("已暂停") + " · " + detail : detail;
            RecordNote.Text = diagnostic == null ? T("尚无执行采样") : T("最后执行采样") + " "
                + diagnostic.CapturedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                + ((row.Snapshot.State == TaskNodeState.Completed || row.Snapshot.State == TaskNodeState.Cancelled) ? " · " + T("历史记录") : string.Empty);
            bool motion = node is MoveAxisNode || node is MoveAxisGroupNode || node is CoordinatedMoveNode || node is CoordinatedPathNode;
            ItemColumn.Header = T(motion ? "轴" : "项目");
            ExpectedColumn.Header = T(motion ? "接受的终点" : "目标或期望");
            ActualColumn.Header = T(motion ? "采样位置" : "采样值");
            var values = new List<ObservationRow>();
            if (diagnostic != null)
                foreach (var value in diagnostic.Values) values.Add(CreateObservationRow(node, value));
            ObservationTable.ItemsSource = values;
            ObservationTable.Visibility = values.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            var fields = new List<TaskDetailField>();
            var parameters = new List<TaskDetailField> { Field("步骤编号", node.Id), Field("超时时限", node.TimeoutMs + " ms") };
            var references = new List<TaskReferenceEventArgs>();
            AddMotionDetails(node, fields, parameters, references);
            AddSignalDetails(node, diagnostic, fields, parameters, references);
            AddFlowDetails(row, fields, parameters, references);
            AddWaitDiagnostics(row.Snapshot, fields, references);
            var selectedStation = _viewedStation;
            _projectionDetailCache.SetSessionMetadata(_sessionIdentityCurrent ? _session.PublishedMetadata : null);
            _projectionDetailCache.SetSessionValidity(_sessionIdentityCurrent);
            var projectionFields = _projectionDetailCache.Read(_session.Projection, _session.ProjectionError,
                selectedStation?.Id, row.TaskId, node.Id, _guidanceEnglish);
            string diagnosticName = _guidanceEnglish ? "Diagnostic" : "诊断";
            fields.AddRange(projectionFields.Where(item => item.Name != diagnosticName));
            FlowDetails.ItemsSource = fields;
            if (!ReferenceEquals(_projectionDiagnosticsSource, projectionFields))
            {
                var projectDiagnostics = projectionFields.Where(item => item.Name == diagnosticName).ToList();
                GlobalProjectionDiagnostics.ItemsSource = projectDiagnostics;
                GlobalProjectionDiagnosticsExpander.Visibility = projectDiagnostics.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
                _projectionDiagnosticsSource = projectionFields;
            }
            ParametersList.ItemsSource = parameters;
            DetailNotice.Text = row.Snapshot?.State == TaskNodeState.Failed ? T("故障恢复提示")
                : T("监控只读说明");
            if (_referenceRow != row || _referenceLanguage != T("关联配置") || _referenceSessionCurrent != _sessionIdentityCurrent)
            {
                _referenceRow = row; _referenceLanguage = T("关联配置"); _referenceSessionCurrent = _sessionIdentityCurrent;
                ReferencesPanel.Children.Clear();
                foreach (var reference in references.GroupBy(item => item.Page + "\n" + item.Name + "\n" + item.Direction).Select(group => group.First()))
                {
                    string suffix = string.IsNullOrEmpty(reference.Direction) ? string.Empty : " (" + reference.Direction + ")";
                    var button = new Button { Content = T(reference.Page) + " · " + reference.Name + suffix, Tag = reference,
                        ToolTip = reference.Name, IsEnabled = _sessionIdentityCurrent };
                    button.Click += Reference_Click;
                    ReferencesPanel.Children.Add(button);
                }
            }
        }

        /// <summary>运行状态取所选工位的快照，查看位置仅取当前步骤树选择。</summary>
        private void UpdateNodeSummary(TaskStepRow viewed)
        {
            var row = _viewedStation;
            var station = row?.Snapshot;
            UpdateHandshake(station);
            UpdateStationDetails(row);
            ExecutingNodesText.ToolTip = null;
            var run = station?.Run;
            bool betweenCycles = _snapshot?.State == TaskMachineState.Running
                && station?.State == StationTaskState.Executing && run?.State == TaskRunState.Completed;
            // 尚未启动的工位没有可保留的运行位置，不能把空快照称为“保留步骤”。
            bool retained = run != null && !betweenCycles && (_snapshot?.State != TaskMachineState.Running
                || station?.State != StationTaskState.Executing || run.State != TaskRunState.Running);
            StationStepPositionLabel.Text = T(retained ? "保留步骤"
                : station?.PendingDebugStepId != null ? "待执行步骤" : "当前步骤");
            if (_refreshFailed)
            {
                ExecutingNodesText.Text = ViewedNodeText.Text = T("节点摘要读取失败");
                return;
            }
            if (!_sessionIdentityCurrent)
                ExecutingNodesText.Text = T("未知");
            else if (run == null)
                ExecutingNodesText.Text = T("没有节点运行快照");
            else if (betweenCycles)
                ExecutingNodesText.Text = string.IsNullOrWhiteSpace(row.Detail)
                    ? (_guidanceEnglish ? "Cycle completed." : "本周期已完成。") : row.Detail;
            else if (retained || station.PendingDebugStepId != null)
                ExecutingNodesText.Text = row.Action == "—" || string.IsNullOrWhiteSpace(row.Action)
                    ? T("没有可确认的步骤记录") : row.Action;
            else
            {
                var active = run.Nodes.Where(n => n.State == TaskNodeState.Running || n.State == TaskNodeState.Moving
                    || n.State == TaskNodeState.Waiting).ToList();
                var parents = new HashSet<string>(active.Select(n => n.ParentExecutionId), StringComparer.Ordinal);
                var leaves = active.Where(n => !parents.Contains(n.ExecutionId)).ToList();
                string text = string.Join(Environment.NewLine, leaves.Select(node => node.Name));
                ExecutingNodesText.Text = text.Length == 0 ? T("无活动节点记录") : text;
                ExecutingNodesText.ToolTip = leaves.Count == 0 ? null : string.Join(Environment.NewLine,
                    leaves.Select(node => node.Name + " · " + node.TaskId + " / " + node.NodeId + " · " + node.ExecutionId));
            }
            ViewedNodeText.Text = viewed == null ? T("未选择查看节点")
                : viewed.Node.Name + " · " + viewed.TaskId + " / " + viewed.Node.Id + " · "
                    + (viewed.Snapshot?.ExecutionId ?? T("定义无执行记录"));
        }

        /// <summary>工位详情直接取快照。只有展开来源时才需要查看任务定义标识。</summary>
        private void UpdateStationDetails(TaskStationRow row)
        {
            StationDetailsTitle.Text = row?.Name ?? T("工位详情");
            bool confirmed = !_refreshFailed && _sessionIdentityCurrent && row != null;
            StationDetailsState.Text = confirmed ? row.State : T("未知");
            StationDetailsState.DataContext = confirmed ? row : null;
            StationSourceExpander.Visibility = row == null ? Visibility.Collapsed : Visibility.Visible;
            StationWaitCard.Visibility = Visibility.Collapsed;
            UpdateStationOperatorActions(confirmed ? row : null);
            if (row == null) return;

            string taskId = DisplayedTaskId(row.Snapshot);
            string taskName = taskId != null && _session.Library.TryGetValue(taskId, out var task)
                ? task.Name + " [" + taskId + "]" : T("未提供");
            string sessionSummary = confirmed ? _session.PublishedMetadata?.FormatSummary(_guidanceEnglish) : null;
            string primaryTask = !string.Equals(taskId, row.Snapshot.TaskId, StringComparison.OrdinalIgnoreCase)
                ? "\n" + (_guidanceEnglish ? "Primary task: " : "工位主任务：") + row.Snapshot.TaskId : string.Empty;
            StationSourceText.Text = taskName + primaryTask + "\n" + row.Id + " · " + row.Mode
                + (sessionSummary == null ? string.Empty : "\n" + sessionSummary);

            if (HandshakeCard.Visibility == Visibility.Visible || !confirmed) return;
            var observation = TaskStationOperationProjection.Read(row.Snapshot);
            bool waiting = observation.State == StationOperationState.Waiting || observation.State == StationOperationState.WaitingReset;
            if (!waiting && observation.WaitItems.Count == 0) return;
            StationWaitTitle.Text = T(_snapshot?.State == TaskMachineState.Running ? "等待条件" : "保留的等待记录");
            StationWaitItems.ItemsSource = observation.WaitItems.Select(item => new ObservationRow(
                item.ObjectName ?? item.ObjectId ?? T("未提供"),
                StationOperatorPresentation.DescribeValue(item, item.Expected, false, T),
                StationOperatorPresentation.DescribeValue(item, item.Actual, true, T),
                T(StationOperatorPresentation.QualityKey(item.Quality))
                    + (item.TimeoutMilliseconds.HasValue ? " · " + string.Format(T("等待项时限格式"), item.TimeoutMilliseconds.Value) : ""))).ToList();
            StationWaitText.Text = observation.WaitItems.Count == 0 ? row.Detail ?? T("等待诊断未提供")
                : !observation.HasWaitInformation ? T("部分等待诊断未提供") : string.Empty;
            StationWaitText.Visibility = string.IsNullOrWhiteSpace(StationWaitText.Text) ? Visibility.Collapsed : Visibility.Visible;
            StationWaitCard.Visibility = Visibility.Visible;
        }

        /// <summary>在步骤详情前显示独立于节点的工位交接阶段和两路采样。</summary>
        private void UpdateHandshake(StationTaskSnapshot station)
        {
            var diagnostic = station?.Diagnostics;
            bool available = diagnostic?.WaitKind == StationWaitKind.Handshake && diagnostic.WaitItems.Count == 2;
            HandshakeCard.Visibility = available ? Visibility.Visible : Visibility.Collapsed;
            if (!available) return;

            bool current = !_refreshFailed && _sessionIdentityCurrent
                && _snapshot?.State == TaskMachineState.Running && station.State == StationTaskState.WaitingRequest;
            HandshakeTitle.Text = T(current ? "工位请求交接" : "保留的请求交接记录");
            HandshakeStageText.Text = TaskOperatorText.HandshakeStage(diagnostic, T) ?? T("等待诊断未提供");
            HandshakeStageText.ToolTip = diagnostic.FailureMessage ?? diagnostic.Summary;
            RequestFeedbackText.Text = FormatHandshakeSignal("请求", diagnostic.WaitItems[0], current);
            CompletedFeedbackText.Text = FormatHandshakeSignal("完成", diagnostic.WaitItems[1], current);
        }

        /// <summary>只把有效布尔采样显示为 ON/OFF，会话失效时明确显示未知。</summary>
        private string FormatHandshakeSignal(string label, StationWaitItem signal, bool current)
        {
            string value = !current ? T("未知")
                : signal.Quality == StationValueQuality.Good && bool.TryParse(signal.Actual, out bool active)
                    ? (active ? "ON" : "OFF")
                    : T(signal.Quality == StationValueQuality.Unknown ? "未知" : StationOperatorPresentation.QualityKey(signal.Quality));
            return T(label) + " · " + signal.ObjectName + " · " + value;
        }

        /// <summary>跳转前重新核对会话，失效时不把旧定义定位到当前配置。</summary>
        private void Reference_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (_sessionValidityProvider != null && !_sessionValidityProvider()) { Refresh(); return; }
            }
            catch { Refresh(); return; }
            ReferenceRequested?.Invoke(this, (TaskReferenceEventArgs)((Button)sender).Tag);
        }

        /// <summary>把布尔值和比较操作转换为可读文字，保留用户自己的名称。</summary>
        private string TranslateValue(string value)
        {
            if (value == "True" || value == "true") return T("有效");
            if (value == "False" || value == "false") return T("无效");
            foreach (TaskComparison comparison in Enum.GetValues(typeof(TaskComparison)))
                if (value.StartsWith(comparison + " ", StringComparison.Ordinal))
                    return ComparisonText(comparison) + " " + TranslateValue(value.Substring(comparison.ToString().Length + 1));
            return value;
        }

        /// <summary>创建统一的参数名称与值。</summary>
        private TaskDetailField Field(string name, string value) { return new TaskDetailField(T(name), value); }

        /// <summary>给每种明确的节点类型提供现场动作名称。</summary>
        private string KindName(TaskNode node)
        {
            switch (node.Kind)
            {
                case "Sequence": return T("顺序步骤"); case "ParallelGroup": return T("并行组");
                case "ConditionBranch": return T("条件分支"); case "ResourceScope": return T("共享资源");
                case "CallTask": return T("调用子任务"); case "Delay": return T("工艺延时");
                case "WaitInput": return T("等待输入"); case "WaitOutput": return T("等待读回输出"); case "ReadInput": return T("读取输入到变量"); case "ReadInputWord": return T("读取锁存编码"); case "WaitAxisPosition": return T("等待轴到位"); case "WaitExclusiveInputs": return T("等待互斥输入"); case "WaitCondition": return T("等待条件");
                case "WriteRecord": return T("保存记录"); case "SetOutput": return T("设置输出"); case "SetVariable": return T("变量赋值");
                case "MoveAxis": return T("单轴定位"); case "MoveAxisGroup": return T("多轴分别定位");
                case "AxisCommand": return T("轴命令"); case "CoordinatedMove": return T("多轴直线插补");
                case "CoordinatedPath": return T("多段轨迹");
                default: return node.Kind;
            }
        }
    }

    /// <summary>已经本地化的采样表行，不包含设备控制能力。</summary>
    public sealed class ObservationRow
    {
        /// <summary>采样对象。</summary>
        public string Name { get; }
        /// <summary>期望值。</summary>
        public string Expected { get; }
        /// <summary>采样时实际值。</summary>
        public string Actual { get; }
        /// <summary>满足、不满足或未知。</summary>
        public string Result { get; }
        /// <summary>创建只读显示行。</summary>
        public ObservationRow(string name, string expected, string actual, string result)
        { Name = name; Expected = expected; Actual = actual; Result = result; }
    }
}
