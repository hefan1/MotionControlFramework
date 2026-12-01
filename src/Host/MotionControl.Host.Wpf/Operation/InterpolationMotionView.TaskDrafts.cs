using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Editing;

namespace MotionControl.Host.Wpf.Operation
{
    public partial class InterpolationMotionView
    {
        private CoordinatedPathDraftSnapshot _taskDraft;
        private CoordinatedPathTaskDraftStore _taskDraftStore;
        private bool _savingTask;

        private void ResetTaskDraftLink()
        {
            _taskDraft = null; _taskDraftStore = null;
            var group = GroupSelector.SelectedItem as InterpolationCard;
            if (PathTaskName != null && group?.TaskId != null && _publishedSession?.Library.TryGetValue(group.TaskId, out var task) == true)
                PathTaskName.Text = task.Name;
            if (PathTaskDraftStatus != null) PathTaskDraftStatus.Text = group?.StepId == null
                ? "只保存任务库草稿，不修改正在执行的任务。" : "可读取所选任务轨迹，或将本页已添加段更新到所选工步草稿；其他工步保留。";
            UpdateTaskDraftButtons();
        }

        private void UpdateTaskDraftButtons()
        {
            if (SavePathTaskButton == null) return;
            GroupSelector.IsEnabled = !_savingTask && !_isCommandRunning;
            PathTaskName.IsReadOnly = PathStartTolerance.IsReadOnly = _savingTask || _isCommandRunning;
            bool linked = _taskDraft?.TaskId != null || (GroupSelector.SelectedItem as InterpolationCard)?.StepId != null;
            SavePathTaskButton.Content = linked ? "更新任务中的轨迹" : "保存到任务库草稿";
            bool ready = !_savingTask && !_isCommandRunning && _segments.Count > 0 && _getTaskDraftStore != null;
            SavePathTaskButton.IsEnabled = SaveNewPathTaskButton.IsEnabled = ready;
            SaveNewPathTaskButton.Visibility = linked ? Visibility.Visible : Visibility.Collapsed;
            LoadLinkedPathButton.IsEnabled = !_savingTask && !_isCommandRunning
                && (GroupSelector.SelectedItem as InterpolationCard)?.StepId != null && _getTaskDraftStore != null;
        }

        private async void SavePathTask_Click(object sender, RoutedEventArgs e) { await SavePathTaskAsync(false); }
        private async void SaveNewPathTask_Click(object sender, RoutedEventArgs e) { await SavePathTaskAsync(true); }
        private async Task SavePathTaskAsync(bool forceNew)
        {
            if (_savingTask || _isCommandRunning) return;
            _savingTask = true; UpdateTaskDraftButtons();
            try
            {
                AxesGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Cell, true);
                AxesGrid.CommitEdit(System.Windows.Controls.DataGridEditingUnit.Row, true);
                var path = CaptureTaskPath();
                string name = PathTaskName.Text;
                var runtime = _getRuntime(); var connection = _connection;
                long identity = runtime.CaptureOperatorPermission(IdentityPermission.Configure, "taskLibrary");
                var store = _getTaskDraftStore?.Invoke() ?? throw new InvalidOperationException("当前工程未提供任务草稿保存服务。");
                var group = GroupSelector.SelectedItem as InterpolationCard;
                var expected = group?.TaskId == null ? null : _publishedSession?.Library[group.TaskId];
                Action ensure = () =>
                {
                    runtime.EnsureOperatorPermission(identity, IdentityPermission.Configure, "taskLibrary");
                    if (!ReferenceEquals(_getRuntime(), runtime) || !runtime.IsConnectionSessionCurrent(connection)
                        || !ReferenceEquals(_getTaskDraftStore?.Invoke(), store)) throw new InvalidOperationException("设备工程或保存上下文已变化，已拒绝旧页面写入。");
                };
                var existing = _taskDraftStore == store ? _taskDraft : null;
                var saved = await Task.Run(() =>
                {
                    ensure();
                    bool update = !forceNew && (existing?.TaskId != null || expected != null);
                    var source = update ? existing ?? store.ReadLinked(expected, group.StepId) : store.ReadNew();
                    return update ? store.SaveUpdate(source, name, path, ensure) : store.SaveNew(source, name, path, ensure);
                });
                _taskDraft = saved; _taskDraftStore = store;
                PathTaskDraftStatus.Text = "已保存任务库草稿：" + saved.TaskName + "。运行任务未改变，请在任务配置检查并应用后重新读取任务。";
            }
            catch (Exception error) { PathTaskDraftStatus.Text = "草稿未保存：" + error.GetBaseException().Message; }
            finally { _savingTask = false; UpdateTaskDraftButtons(); }
        }

        private async void LoadLinkedPath_Click(object sender, RoutedEventArgs e)
        {
            if (_savingTask || _isCommandRunning) return;
            _savingTask = true; UpdateTaskDraftButtons();
            try
            {
                var group = GroupSelector.SelectedItem as InterpolationCard;
                if (group?.TaskId == null || _publishedSession?.Library.TryGetValue(group.TaskId, out var expected) != true)
                    throw new InvalidOperationException("请选择当前已读取任务中的轨迹工步。");
                var store = _getTaskDraftStore?.Invoke() ?? throw new InvalidOperationException("任务草稿服务未接入。");
                var snapshot = await Task.Run(() => store.ReadLinked(expected, group.StepId));
                if (!ReferenceEquals(GroupSelector.SelectedItem, group)) throw new InvalidOperationException("所选任务已变化，请重新读取。");
                if (snapshot.Path == null) throw new InvalidOperationException("所选工步是旧单段直线。可在本页添加轨迹后更新该工步，或另存为新任务。");
                LoadTaskPath(snapshot.Path);
                _taskDraft = snapshot; _taskDraftStore = store; PathTaskName.Text = snapshot.TaskName;
                PathTaskDraftStatus.Text = "已读取任务 " + snapshot.TaskName + " R" + snapshot.Revision + " 的轨迹；本页修改尚未保存。";
            }
            catch (Exception error) { PathTaskDraftStatus.Text = "未读取轨迹：" + error.GetBaseException().Message; }
            finally { _savingTask = false; UpdateTaskDraftButtons(); }
        }

        private CoordinatedPathNode CaptureTaskPath()
        {
            if (_segments.Count == 0) throw new InvalidOperationException("请先将轨迹段添加到列表。");
            if (SegmentsGrid.SelectedItem is PathSegment saved)
            {
                var current = CaptureSegment();
                if (current == null || current.Kind != saved.Kind || current.Relative != saved.Relative || current.Clockwise != saved.Clockwise
                    || !current.Targets.SequenceEqual(saved.Targets) || !current.Centers.SequenceEqual(saved.Centers)
                    || current.StartOutput?.Name != saved.StartOutput?.Name || current.EndOutput?.Name != saved.EndOutput?.Name
                    || current.StartValue != saved.StartValue || current.EndValue != saved.EndValue)
                    throw new InvalidOperationException("选中段有尚未更新的输入，请先更新该段再保存。");
            }
            var request = CaptureExecutionRequest();
            var selected = _rows.Where(row => row.Selected).ToArray();
            var start = _configuredTaskStart ?? _lastExecutionPlans?.FirstOrDefault()?.Start
                ?? new Point(selected[0].Observed.Value, selected[1].Observed.Value);
            return new CoordinatedPathNode { Id = "draft-path", Name = "轨迹", TimeoutMs = 300000,
                ControllerId = request.ControllerId, FirstAxis = request.FirstAxis, SecondAxis = request.SecondAxis,
                StartX = start.X, StartY = start.Y, StartTolerance = ReadStartTolerance(),
                Profile = new TaskMotionProfile { Speed = request.Profile.Speed, Acceleration = request.Profile.Acceleration, Deceleration = request.Profile.Deceleration },
                Segments = request.Segments.Select(item => new TaskPathSegment { Kind = (TaskPathSegmentKind)item.Kind, X = item.X, Y = item.Y,
                    Relative = item.Relative, CenterX = item.CenterX, CenterY = item.CenterY, Clockwise = item.Clockwise,
                    StartOutput = item.StartOutput == null ? null : new TaskPathOutput { Name = item.StartOutput.Name, Value = item.StartOutput.Value },
                    EndOutput = item.EndOutput == null ? null : new TaskPathOutput { Name = item.EndOutput.Name, Value = item.EndOutput.Value } }).ToList() };
        }

        private void LoadTaskPath(CoordinatedPathNode path)
        {
            _availableOutputs = ReadCurrentOutputs();
            var selected = _rows.Where(row => row.Selected).ToArray();
            if (selected.Length != 2 || selected[0].Name != path.FirstAxis || selected[1].Name != path.SecondAxis)
                throw new InvalidOperationException("当前轴序与保存轨迹不一致。");
            OutputReference Output(TaskPathOutput value)
            {
                if (value == null) return null;
                var output = _availableOutputs.SingleOrDefault(item => string.Equals(item.Name, value.Name, StringComparison.OrdinalIgnoreCase));
                return output ?? throw new InvalidOperationException("保存轨迹输出已失效：" + value.Name);
            }
            var loaded = new List<PathSegment>();
            foreach (var item in path.Segments)
                loaded.Add(new PathSegment { Controller = path.ControllerId, Axes = new[] { path.FirstAxis, path.SecondAxis },
                    Targets = new[] { Number(item.X), Number(item.Y) }, Centers = new[] { Number(item.CenterX), Number(item.CenterY) },
                    Kind = (int)item.Kind, Relative = item.Relative, Clockwise = item.Clockwise,
                    StartOutput = Output(item.StartOutput), EndOutput = Output(item.EndOutput), StartValue = item.StartOutput?.Value ?? false,
                    EndValue = item.EndOutput?.Value ?? false, OutputRuntime = _runtime, OutputConnection = _connection,
                    OutputSession = _publishedSession, OutputVersion = _groupSafetyVersion, OutputCatalog = CurrentCatalog() });
            StopTrial("已读取保存轨迹，预演停止。"); _segments.Clear();
            foreach (var item in loaded) _segments.Add(item);
            _configuredTaskStart = new Point(path.StartX, path.StartY); _lastExecutionPlans = null; _trialResult = null;
            PathSpeed.Text = Number(path.Profile.Speed); PathAcceleration.Text = Number(path.Profile.Acceleration);
            PathDeceleration.Text = Number(path.Profile.Deceleration); PathStartTolerance.Text = Number(path.StartTolerance);
            SegmentsGrid.SelectedIndex = -1; DrawPreview(); UpdateCommandAvailability();
        }
        private static string Number(double value) => value.ToString("G17", CultureInfo.InvariantCulture);
        private double ReadStartTolerance()
        {
            if (PathStartTolerance == null) return 0;
            if (!double.TryParse(PathStartTolerance.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !Finite(value) || value < 0)
                throw new InvalidOperationException("起点允许误差须为有限的非负数。");
            return value;
        }
        private List<GeometryPlan> CaptureDisplayedPlans()
        {
            if (_segments.Count > 0) return ReadPath(_segments, out string reason);
            var plan = ReadGeometry(out string singleReason); return plan == null ? null : new List<GeometryPlan> { plan };
        }
    }
}
