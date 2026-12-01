using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Preparation;

namespace MotionControl.TaskEngine.MachineDevice.Preparation
{
    /// <summary>把一次任务准备适配为框架通用工位准备；只使用现有会话设备，不创建第二控制器。</summary>
    public sealed class TaskStationPreparation : IStationPreparation, IPreparationActionPreview,
        IPreparationDefinitionPreview, IPreparationStepFeedback
    {
        /// <summary>已冻结的工位准备定义。</summary>
        private readonly TaskStationPreparationDefinition _definition;
        /// <summary>拥有本设备命令权的原任务会话。</summary>
        private readonly TaskMachineController _machine;
        /// <summary>原任务会话共用的轴、IO 和变量端口。</summary>
        private readonly ITaskDevice _device;
        private readonly PreparationDefinitionSummary _definitionSummary;

        /// <summary>保存配置并登记生产前必须完成的准备，不发运动或写变量。</summary>
        internal TaskStationPreparation(TaskStationPreparationDefinition definition, TaskMachineController machine,
            ITaskDevice device, string taskName, IReadOnlyDictionary<string, string> stationNames)
        {
            _definition = definition; _machine = machine; _device = device;
            var related = definition.StationIds.Select(id => stationNames.TryGetValue(id, out string name)
                ? name + " [" + id + "]" : id).ToArray();
            var acceptance = new List<string>();
            foreach (TaskPreparationAxis axis in definition.Axes)
            {
                string unit = device.Catalog.Axes.TryGetValue(axis.Name, out var known)
                    ? known.EngineeringUnit : string.Empty;
                acceptance.Add("轴 " + axis.Name + "：已使能、回零、停稳且无报警；待机位置 "
                    + Format(axis.Position) + " ± " + Format(axis.Tolerance)
                    + (string.IsNullOrWhiteSpace(unit) ? string.Empty : " " + unit));
            }
            acceptance.AddRange(definition.Inputs.Select(item => "输入 " + item.Name + "：完成后"
                + Expected(item.Expected)));
            acceptance.AddRange(definition.Outputs.Select(item => "输出 " + item.Name + "：执行前后保持"
                + Expected(item.Expected)));
            acceptance.AddRange(definition.EmptyVariables.Select(name => "占料 " + name + "：执行前后明确无料"));
            _definitionSummary = new PreparationDefinitionSummary(
                (string.IsNullOrWhiteSpace(taskName) ? definition.TaskId : taskName)
                    + " [" + definition.TaskId + "]", related, acceptance);
            _machine.RegisterPreparationTask(definition.TaskId, ValidateReady);
        }

        private static string Format(double? value) => value.HasValue
            ? value.Value.ToString("G", CultureInfo.InvariantCulture) : "未配置";

        private static string Expected(bool? value) => !value.HasValue ? "未确认"
            : value.Value ? "有效 (ON)" : "无效 (OFF)";

        /// <summary>稳定工位标识，用于依赖和状态显示。</summary>
        public string StationId => _definition.Id;
        /// <summary>向操作员显示的工位名称。</summary>
        public string StationName => _definition.Name;
        /// <summary>当前工位之前必须准备好的工位标识。</summary>
        public IReadOnlyCollection<string> Dependencies => _definition.Dependencies.AsReadOnly();
        /// <summary>显示当前任务会话中冻结的实际准备步骤。</summary>
        public IReadOnlyList<string> PreparationActions => _machine.ReadPreparationTaskActions(_definition.TaskId);

        /// <summary>与当前任务会话一起安装的静态定义；不代表当前轴和 IO 已通过验收。</summary>
        public PreparationDefinitionSummary DefinitionSummary => _definitionSummary;

        /// <summary>只读转发本任务会话的真实执行节点；尚未执行与无反馈分开表示。</summary>
        public PreparationStepReport ReadPreparationStepReport()
        {
            TaskRunSnapshot run = _machine.ReadPreparationTaskSnapshot(_definition.TaskId);
            if (run == null) return PreparationStepReport.Status(PreparationStepAvailability.NotStarted);
            return new PreparationStepReport(PreparationStepAvailability.Available,
                _definitionSummary.TaskName, run.RunId, MapRunState(run.State), run.Error?.Message,
                run.Nodes.Select(node => new PreparationStepEntry(node.ExecutionId,
                    node.ParentExecutionId, node.TaskId, node.NodeId, node.Name,
                    MapStepState(node.State), node.Detail, node.UpdatedAtUtc)));
        }

        private static PreparationStepRunState MapRunState(TaskRunState state)
        {
            switch (state)
            {
                case TaskRunState.Running: return PreparationStepRunState.Running;
                case TaskRunState.Paused: return PreparationStepRunState.Paused;
                case TaskRunState.Cancelling: return PreparationStepRunState.Cancelling;
                case TaskRunState.Completed: return PreparationStepRunState.Completed;
                case TaskRunState.Cancelled: return PreparationStepRunState.Cancelled;
                case TaskRunState.Failed: return PreparationStepRunState.Failed;
                default: throw new InvalidOperationException("未知准备任务运行状态：" + state);
            }
        }

        private static PreparationStepState MapStepState(TaskNodeState state)
        {
            switch (state)
            {
                case TaskNodeState.Running: return PreparationStepState.Running;
                case TaskNodeState.Waiting: return PreparationStepState.Waiting;
                case TaskNodeState.Moving: return PreparationStepState.Moving;
                case TaskNodeState.Completed: return PreparationStepState.Completed;
                case TaskNodeState.Cancelled: return PreparationStepState.Cancelled;
                case TaskNodeState.Failed: return PreparationStepState.Failed;
                default: throw new InvalidOperationException("未知准备任务步骤状态：" + state);
            }
        }

        /// <summary>开始前核对会话未生产、无在制品且关联轴停稳；不把未知信号当作安全。</summary>
        public Task ValidateStartAsync(CancellationToken cancellationToken)
        {
            return Task.Run(() =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                _machine.ValidatePreparationAllowed();
                ValidateEmpty();
                foreach (TaskPreparationAxis axis in _definition.Axes) ValidateAxis(axis, false);
                ValidateSignals(_definition.Outputs, false);
            }, cancellationToken);
        }

        /// <summary>执行已校验准备任务并转发实际活动节点；只完成准备，不进入生产。</summary>
        public async Task ExecuteAsync(IProgress<StationPreparationProgress> progress, CancellationToken cancellationToken)
        {
            _machine.ClearPreparationTaskSnapshot(_definition.TaskId);
            await ValidateStartAsync(cancellationToken).ConfigureAwait(false);
            await _machine.ExecutePreparationTaskAsync(_definition.TaskId, snapshot =>
            {
                var active = snapshot.Nodes.Where(item => item.State == TaskNodeState.Running
                    || item.State == TaskNodeState.Waiting || item.State == TaskNodeState.Moving
                    || item.State == TaskNodeState.Failed).ToArray();
                var leaves = active.Where(item => !active.Any(child => child.ParentExecutionId == item.ExecutionId)).ToArray();
                if (leaves.Length > 0)
                    progress?.Report(new StationPreparationProgress(string.Join(" / ", leaves.Select(item => item.Name)),
                        string.Join("；", leaves.Select(item => item.Detail).Where(detail => !string.IsNullOrWhiteSpace(detail)))));
                else if (snapshot.State == TaskRunState.Completed)
                    progress?.Report(new StationPreparationProgress("准备任务完成", "正在核对工位待机状态。"));
            }, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>读取轴坐标、待机位、输入输出及占料条件；任务执行完成不直接等同准备通过。</summary>
        public Task ValidateReadyAsync(CancellationToken cancellationToken)
        {
            return Task.Run(() => { cancellationToken.ThrowIfCancellationRequested(); ValidateReady(); }, cancellationToken);
        }

        /// <summary>生产开始前也使用同一套验收条件，防止绕过准备页面直接启动。</summary>
        private void ValidateReady()
        {
            ValidateEmpty();
            foreach (TaskPreparationAxis axis in _definition.Axes) ValidateAxis(axis, true);
            ValidateSignals(_definition.Inputs, true);
            ValidateSignals(_definition.Outputs, false);
        }

        /// <summary>核对停稳与驱动状态；完成检查还要求有效坐标与配置待机位。</summary>
        private void ValidateAxis(TaskPreparationAxis definition, bool requireReady)
        {
            TaskAxisState axis = _device.ReadAxis(definition.Name);
            if (!axis.Enabled)
                throw new InvalidOperationException(StationName + "：轴 " + definition.Name + " 尚未使能。请先结束任务会话，在轴手动页面使能后重新读取任务。");
            if (axis.IsBusy || !string.IsNullOrEmpty(axis.Alarm))
                throw new InvalidOperationException(StationName + "：轴 " + definition.Name + " 必须已使能、停稳且无报警。" + axis.Alarm);
            if (requireReady && (!axis.Homed || double.IsNaN(axis.Position) || double.IsInfinity(axis.Position)
                || Math.Abs(axis.Position - definition.Position.Value) > definition.Tolerance.Value))
                throw new InvalidOperationException(StationName + "：轴 " + definition.Name + " 尚未回零或未到待机位置。");
        }

        /// <summary>关联输入输出必须有有效采样且符合配置，错误中包含可定位逻辑名称。</summary>
        private void ValidateSignals(IEnumerable<TaskPreparationSignal> signals, bool input)
        {
            foreach (TaskPreparationSignal signal in signals)
            {
                bool? current = input ? _device.ReadInput(signal.Name) : _device.ReadOutput(signal.Name);
                if (!current.HasValue || current.Value != signal.Expected.Value)
                    throw new InvalidOperationException(StationName + "：" + signal.Name + " 应为" + (signal.Expected.Value ? "有效" : "无效")
                        + "，当前" + (!current.HasValue ? "未知" : current.Value ? "有效" : "无效") + "。");
            }
        }

        /// <summary>只读取占料记录，要求明确无料；禁止回零流程清除生产载具或产品记录。</summary>
        private void ValidateEmpty()
        {
            var variables = _device.ReadVariables();
            foreach (string name in _definition.EmptyVariables)
            {
                var value = variables.SingleOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
                bool occupied;
                if (value == null || !value.HasValue || !bool.TryParse(value.CurrentValue, out occupied) || occupied)
                    throw new InvalidOperationException(StationName + "：占料状态 " + name + " 未确认无料，请按设备工艺处理在制品后再准备。");
            }
        }
    }
}
