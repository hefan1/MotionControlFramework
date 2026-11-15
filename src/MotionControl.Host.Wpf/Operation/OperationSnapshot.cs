using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Framework.Runtime.FlowScheduling;

namespace MotionControl.Host.Wpf.Operation
{
    /// <summary>总览与报警只读展示的数据，不包含任何运动或输出入口。</summary>
    public sealed class OperationSnapshot
    {
        /// <summary>是否为明确标记的离线页面示例。</summary>
        public bool IsPreview { get; set; }
        /// <summary>是否有运行时来源；没有来源不能显示正常或零报警。</summary>
        public bool HasRuntime { get; set; }
        /// <summary>整机软件状态，未知时为空。</summary>
        public MachineRunState? State { get; set; }
        /// <summary>当前设备控制入口，用于避免展示其他入口的工位步骤。</summary>
        public MachineControlOwner? ControlOwner { get; set; }
        /// <summary>软件状态采样时间，不代表轴或 IO 的硬件采集时间。</summary>
        public DateTime SampledAt { get; set; }
        /// <summary>按设备配置顺序排列的工位。</summary>
        public List<StationOverviewData> Stations { get; set; } = new List<StationOverviewData>();
        /// <summary>当前报警快照；停机报警条件解除后仍可保留。</summary>
        public List<MachineAlarmRecord> Alarms { get; set; } = new List<MachineAlarmRecord>();
        /// <summary>最近整机异常的完整诊断，不能当作每条报警的根因。</summary>
        public string LastError { get; set; }
        /// <summary>读取工位状态来源失败时保留原异常；不能将失败显示为空机或正常。</summary>
        public Exception StationReadError { get; set; }
        /// <summary>单工位时的完整循环数；多工位不将不同工位计数相加。</summary>
        public long? CompletedCount { get; set; }
        /// <summary>单工位时最近一个完整循环的周期秒数。</summary>
        public double? CycleSeconds { get; set; }
        /// <summary>只读采样当前 Runtime，保留当前步骤原文，不从文字推断等待条件或独立工位状态。</summary>
        public static OperationSnapshot Read(MachineRuntime runtime, Func<IReadOnlyList<StationOverviewData>> taskStationProvider = null)
        {
            var result = new OperationSnapshot { SampledAt = DateTime.Now, HasRuntime = runtime != null };
            if (runtime == null) return result;
            result.State = runtime.State;
            result.ControlOwner = runtime.ControlOwner;
            result.Alarms = runtime.AlarmService.Alarms.ToList();
            result.LastError = runtime.LastError?.ToString();
            // 两种执行入口各自提供真实工位；任务模式不能借用未运行的 C# 工位。
            if (result.ControlOwner == MachineControlOwner.TaskEngine)
            {
                try
                {
                    IReadOnlyList<StationOverviewData> stations = taskStationProvider?.Invoke();
                    if (stations != null) result.Stations.AddRange(stations);
                }
                catch (Exception error) { result.StationReadError = error; }
                return result;
            }
            if (result.ControlOwner != MachineControlOwner.StationFlows) return result;
            foreach (var flow in runtime.StationFlows)
                result.Stations.Add(ReadStation(flow, runtime.ReadStationExecutionStatus(flow)));

            if (result.Stations.Count == 1)
            {
                result.CompletedCount = result.Stations[0].CompletedCycles;
                result.CycleSeconds = result.Stations[0].LastCycleSeconds;
            }

            return result;
        }
        /// <summary>只读取一个 C# 工位主动保存的状态；不反射代码，也不借用整机状态填充工位状态。</summary>
        public static StationOverviewData ReadStation(IStationFlow flow, StationFlowExecutionStatus execution = null)
        {
            if (flow == null) throw new ArgumentNullException(nameof(flow));
            var result = new StationOverviewData { Id = flow.StationName, Name = flow.StationName };
            try
            {
                result.CurrentStep = flow.CurrentStepName;
                var statistics = flow as IStationCycleStatistics;
                result.CompletedCycles = statistics?.CompletedCycles;
                result.LastCycleSeconds = statistics?.LastCycleDuration?.TotalSeconds;
                var provider = flow as IStationOperationStatusProvider;
                StationOperationStatus status = provider?.ReadOperationStatus();
                if (status != null)
                {
                    if (!string.IsNullOrWhiteSpace(status.StationId))
                    {
                        result.Id = status.StationId;
                        result.HasStableId = true;
                    }
                    if (!string.IsNullOrWhiteSpace(status.StationName)) result.Name = status.StationName;
                    result.CurrentStepId = status.StepId;
                    result.CurrentStep = status.StepName;
                    result.IndependentState = status.State;
                    result.WaitItems = status.WaitItems;
                    result.HasWaitInformation = status.HasWaitInformation;
                    result.Detail = status.Description;
                    result.NextAction = status.NextAction;
                    result.CompletionCondition = status.CompletionCondition;
                    result.StatusCapturedAtUtc = status.CapturedAtUtc;
                }
                else
                {
                    // 旧接口只证明正在等哪个 DI；它不提供期望、实际、质量或独立工位状态。
                    var inputWait = flow as IStationInputWaitState;
                    string inputName = inputWait?.WaitingInputName;
                    if (!string.IsNullOrWhiteSpace(inputName))
                    {
                        result.WaitItems = new[] { new StationWaitItem(StationWaitKind.Input,
                            "legacy.input_wait", StationObjectKind.Input, inputName, inputName,
                            null, null, StationValueQuality.NotProvided) };
                        result.HasWaitInformation = true;
                    }
                }
                result.WaitingInputName = FindSingleWaitingInput(result.WaitItems, result.HasWaitInformation);
                if (execution != null && (result.IndependentState == StationOperationState.NotProvided
                    || execution.State == StationOperationState.Paused || execution.State == StationOperationState.WaitingReset))
                {
                    result.IndependentState = execution.State;
                    result.Detail = execution.Reason;
                    result.StatusCapturedAtUtc = execution.TimeUtc;
                }
            }
            catch (Exception error)
            {
                // 读取失败保留证据，不能用上次的正常状态掩盖失败。
                result.StatusReadError = error;
                result.IndependentState = StationOperationState.NotProvided;
                result.WaitItems = new StationWaitItem[0];
                result.HasWaitInformation = false;
                result.WaitingInputName = null;
            }
            return result;
        }

        /// <summary>只有完整集合恰好包含一个未满足的输入等待时，才允许直接定位该输入。</summary>
        public static string FindSingleWaitingInput(IReadOnlyList<StationWaitItem> items, bool provided)
        {
            if (!provided || items == null || items.Count != 1) return null;
            StationWaitItem item = items[0];
            if (item == null || item.ObjectKind != StationObjectKind.Input || item.Satisfied == true) return null;
            return string.IsNullOrWhiteSpace(item.ObjectId) ? null : item.ObjectId;
        }

    }

    /// <summary>一个工位卡片的数据；不把整机状态冒充独立工位状态。</summary>
    public sealed class StationOverviewData
    {
        /// <summary>执行入口提供的稳定工位标识；未提供时按明确的工位名称定位。</summary>
        public string Id { get; set; }
        /// <summary>区分提供器主动给出的标识和兼容旧流程的名称。</summary>
        internal bool HasStableId { get; set; }
        /// <summary>设备定义的工位名称。</summary>
        public string Name { get; set; }
        /// <summary>工位来源明确报告的状态枚举，默认未提供；不能取整机状态代替。</summary>
        public StationOperationState IndependentState { get; set; }
        /// <summary>当前真实步骤标识；没有明确来源时为空。</summary>
        public string CurrentStepId { get; set; }
        /// <summary>工位报告的全部等待项，包含对象引用、期望、实际、质量和活动时限。</summary>
        public IReadOnlyList<StationWaitItem> WaitItems { get; set; } = new StationWaitItem[0];
        /// <summary>等待集合是否完整提供；false 时仍保留已经取得的部分项。</summary>
        public bool HasWaitInformation { get; set; }
        /// <summary>设备来源提供的下一步建议；未提供时为空，不授予动作许可。</summary>
        public string NextAction { get; set; }
        /// <summary>设备来源提供的完成判据；未提供时为空。</summary>
        public string CompletionCondition { get; set; }
        /// <summary>工位状态记录的 UTC 时间；不等同于硬件采集时间。</summary>
        public DateTime? StatusCapturedAtUtc { get; set; }
        /// <summary>该工位读取状态失败的原始异常。</summary>
        public Exception StatusReadError { get; set; }
        /// <summary>执行入口明确报告并本地化的独立工位状态；为空时不能猜测。</summary>
        public string StateText { get; set; }
        /// <summary>独立工位状态使用的颜色，格式为六位 RGB 十六进制值。</summary>
        public string StateColor { get; set; }
        /// <summary>执行入口明确报告的等待条件或异常说明，不从步骤名称推断。</summary>
        public string Detail { get; set; }
        /// <summary>工位提供的当前动作或保留步骤原文。</summary>
        public string CurrentStep { get; set; }
        /// <summary>流程明确报告的当前等待逻辑 DI；未等待输入时为空。</summary>
        public string WaitingInputName { get; set; }
        /// <summary>工位提供的完整循环数；为空表示该工位没有此统计能力。</summary>
        public long? CompletedCycles { get; set; }
        /// <summary>工位最近完整循环时长；为空表示尚无可测量的完整循环。</summary>
        public double? LastCycleSeconds { get; set; }
        /// <summary>仅离线示例使用的结构化等待说明；传统工位没有该数据。</summary>
        public string PreviewReason { get; set; }
    }

    /// <summary>新页只读导航的明确目标，不携带轴动作或 IO 写入命令。</summary>
    public sealed class OperatorNavigationEventArgs : EventArgs
    {
        /// <summary>已有页面的中文资源键。</summary>
        public string Page { get; private set; }
        /// <summary>执行入口明确提供的稳定工位标识或名称；没有来源时只打开页面。</summary>
        public string StationName { get; private set; }
        /// <summary>可以在 IO 监控中定位的逻辑 IO 名称；为空时不切换具体通道。</summary>
        public string IoPointName { get; private set; }
        /// <summary>创建只读导航请求。</summary>
        public OperatorNavigationEventArgs(string page, string stationName = null, string ioPointName = null)
        { Page = page; StationName = stationName; IoPointName = ioPointName; }
    }
}
