using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Monitoring;

namespace MotionControl.TaskEngine.Wpf.Views
{
    public partial class TaskMonitorView
    {
        /// <summary>定位当前发布任务中唯一节点调用；只选择查看对象，不复位、不执行步骤。</summary>
        public bool FocusExecutedStep(TaskStepNavigationRequest request)
        {
            if (!CanFocusExecutedStep(request)) return false;
            Refresh();
            if (_refreshFailed || !_sessionIdentityCurrent
                || !TryBuildAlarmNavigation(request, out var station, out var steps, out var snapshot)) return false;
            var stationRows = _stations.Where(row => string.Equals(row.Id, station.StationId, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (stationRows.Length != 1) return false;
            TaskStationRow selectedStation = stationRows[0];
            TaskStepRow selectedStep = TaskStepTree.Flatten(steps).Single(row =>
                string.Equals(row.Snapshot?.ExecutionId, request.ExecutionId, StringComparison.Ordinal));
            selectedStation.Update(station, snapshot.State, T);
            ShowStationForNavigation(selectedStation);
            SetFollowExecution(false);
            _followAfterFaultRecovery = false;
            _unlocatedFault = null;
            _snapshot = snapshot;
            _viewedStation = selectedStation;
            _viewedTaskId = DisplayedTaskId(station);
            _steps = steps;
            StepsTree.ItemsSource = _steps;
            RefreshStepTypes();
            UpdateStepsTitle(selectedStation);
            StationsGrid.SelectedItem = selectedStation;
            StationsGrid.ScrollIntoView(selectedStation);
            SelectFollowing(selectedStep);
            BringFocusedStepIntoView(selectedStep);
            return true;
        }

        /// <summary>进入目标页面前只复核来源，不改变工位或步骤选择。</summary>
        public bool CanFocusExecutedStep(TaskStepNavigationRequest request)
            => TryBuildAlarmNavigation(request, out _, out _, out _);

        private bool TryBuildAlarmNavigation(TaskStepNavigationRequest request, out StationTaskSnapshot station,
            out IReadOnlyList<TaskStepRow> steps, out TaskMachineSnapshot snapshot)
        {
            station = null; steps = null; snapshot = null;
            try
            {
                if (request == null || _session.IsExample || _session.PublishedMetadata?.SessionId != request.PublishedSessionId
                    || _sessionValidityProvider == null || !_sessionValidityProvider() || !HasCurrentExecutionLibrary()) return false;
                snapshot = _session.Machine.GetSnapshot();
                var stations = snapshot.Stations.ToList();
                if (snapshot.Initialization != null) stations.Add(snapshot.Initialization);
                var matches = stations.SelectMany(item => (item.Run?.Nodes ?? new TaskNodeSnapshot[0])
                    .Where(node => string.Equals(node.ExecutionId, request.ExecutionId, StringComparison.Ordinal))
                    .Select(node => new { Station = item, Node = node })).ToArray();
                if (matches.Length != 1
                    || !string.Equals(matches[0].Station.StationId, request.StationId, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(matches[0].Node.TaskId, request.TaskId, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(matches[0].Node.NodeId, request.NodeId, StringComparison.OrdinalIgnoreCase)) return false;
                station = matches[0].Station;
                steps = TaskStepTree.Build(DisplayedTaskId(station), _session.Library);
                TaskStepTree.Update(steps, station.Run, snapshot.State, T);
                return TaskStepTree.Flatten(steps).Count(row =>
                    string.Equals(row.Snapshot?.ExecutionId, request.ExecutionId, StringComparison.Ordinal)
                    && string.Equals(row.TaskId, request.TaskId, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(row.Node.Id, request.NodeId, StringComparison.OrdinalIgnoreCase)) == 1
                    && _sessionValidityProvider();
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceWarning("复核报警步骤导航来源失败：" + error);
                DetailNotice.Text = (_guidanceEnglish ? "Cannot verify the alarm step: " : "无法核对报警步骤来源：") + error.Message;
                return false;
            }
        }

        private bool HasCurrentExecutionLibrary()
        {
            var actual = _session.Machine.ReadTaskLibrarySnapshot();
            return actual.Count == _session.Library.Count && actual.All(item =>
                _session.Library.TryGetValue(item.Key, out var shown)
                && TaskDefinitionJson.Serialize(item.Value) == TaskDefinitionJson.Serialize(shown));
        }
    }
}
