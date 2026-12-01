using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Alarms;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Execution;

namespace MotionControl.TaskEngine.Machine
{
    /// <summary>一台设备的多工位任务入口；统一运行许可，各工位按任务定义独立执行。</summary>
    public sealed partial class TaskMachineController : IAutomaticProductionPause
    {
        /// <summary>设备初始化执行工位的保留键；用于关联同一会话的初始化快照。</summary>
        internal const string InitializationStationId = "__initialization";
        /// <summary>保护整机状态和工位记录，锁内不等待任务完成。</summary>
        private readonly object _sync = new object();
        /// <summary>本会话独占的任务设备，可连接内存设备或已接入的运动控制卡。</summary>
        private readonly ITaskDevice _device;
        private readonly DeviceActionRegistry _actions;
        /// <summary>是否必须在复位时检查定位轴的真实使能及回零反馈；未声明策略的设备默认必须检查。</summary>
        private readonly bool _requiresAxisReadinessOnReset;
        /// <summary>是否允许同步修改暂停与停机报警；未声明策略的设备默认禁止跳过异步停稳收尾。</summary>
        private readonly bool _allowsSynchronousStateChangeWithoutStopSettlement;
        /// <summary>当前设备报警服务；可由 Host 注入正式 Runtime 共用的实例。</summary>
        public IMachineAlarmService AlarmService { get; }
        /// <summary>冻结的设备清单。</summary>
        private readonly TaskMachineConfiguration _configuration;
        /// <summary>冻结的执行任务库，不引用编辑中的定义。</summary>
        private readonly Dictionary<string, TaskDefinition> _library;
        /// <summary>全部工位的具体运行记录。</summary>
        private readonly List<StationExecutionControl> _stations;
        /// <summary>可选初始化运行记录。</summary>
        private readonly StationExecutionControl _initialization;
        /// <summary>只在显式终止时取消任务；普通暂停单独受控停止当前运动并保留步骤。</summary>
        private readonly CancellationTokenSource _lifetime = new CancellationTokenSource();
        /// <summary>启动时创建的工位后台任务。</summary>
        private readonly List<Task> _workers = new List<Task>();
        /// <summary>整机当前状态。</summary>
        private TaskMachineState _state = TaskMachineState.NeedsReset;
        /// <summary>暂停时未完成，启动后异步放行。</summary>
        private TaskCompletionSource<bool> _runningPermit = NewSignal();
        /// <summary>初始化通过后放行工位，普通暂停不重置。</summary>
        private readonly TaskCompletionSource<bool> _initializationPermit = NewSignal();
        /// <summary>是否已完成本次初始化。</summary>
        private bool _initialized;
        /// <summary>后台工位只创建一次，防止重复启动。</summary>
        private bool _workersStarted;
        /// <summary>等待复位的故障，最多保留最近 100 条。</summary>
        private readonly List<TaskMachineFault> _faults = new List<TaskMachineFault>();
        /// <summary>外部仍有效的停机条件；条件恢复也不自动清除锁存。</summary>
        private readonly Dictionary<string, string> _activeStopAlarms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>终止的唯一收尾任务。</summary>
        private Task _abortTask;
        /// <summary>关闭和归还所有权的唯一任务。</summary>
        private Task _closeTask;
        /// <summary>保留已隔离资源的退出交接任务；防止和普通关闭并发。</summary>
        private Task _shutdownCloseTask;
        /// <summary>已冻结任务但尚未完成停轴、异常分类或资源落盘的暂停与报警处理数量。</summary>
        private int _activePauseSettlements;
        /// <summary>有收尾在途时等待全部收尾退出；为空表示当前没有待等待的批次。</summary>
        private TaskCompletionSource<bool> _pauseSettlementsIdle;
        /// <summary>任一暂停收尾超时或失败后锁存，不能以短暂空闲状态证明设备安全。</summary>
        private bool _pauseSettlementUnconfirmed;

        /// <summary>故障记录代次；每次记录都会递增，复位不重用旧代次。</summary>
        private long _faultVersion;
        /// <summary>全部在途停止及资源记录收尾后发布的故障代次。</summary>
        private long _settledFaultVersion;

        /// <summary>工位故障完成受控停止后通知绑定的运行入口；订阅者不得在回调中等待设备命令。</summary>
        public event Action<long, Exception> ExecutionFaultSettled;

        /// <summary>锁外发布故障；订阅者故障不能阻断任务自身的停止结算。</summary>
        private void NotifyExecutionFaultSettled(long version, Exception error)
        {
            var handlers = ExecutionFaultSettled;
            if (handlers == null) return;
            foreach (Action<long, Exception> handler in handlers.GetInvocationList())
            {
                try { handler(version, error); }
                catch (Exception notificationError)
                {
                    System.Diagnostics.Trace.TraceError("任务故障状态通知失败：" + notificationError);
                }
            }
        }

        /// <summary>供正式运行入口在复位前补领已完成收尾的故障，防止事件调度晚于复位。</summary>
        public bool TryGetSettledExecutionFault(out long version, out Exception error)
        {
            lock (_sync)
            {
                version = _settledFaultVersion;
                error = (Exception)_faults.LastOrDefault()?.Error
                    ?? new InvalidOperationException(_faults.LastOrDefault()?.Message ?? "任务执行故障。");
                return _state == TaskMachineState.Faulted && _activePauseSettlements == 0
                    && version > 0 && version == _faultVersion;
            }
        }

        /// <summary>当前会话暂停处理是否已确认收尾；这不是现场安全态或跨进程恢复凭据。</summary>
        public bool IsPauseSettlementConfirmed
        {
            get
            {
                lock (_sync)
                {
                    if (_state != TaskMachineState.Paused && _state != TaskMachineState.Faulted && _state != TaskMachineState.Ready)
                        return false;
                    return !HasUnsettledPauseWork();
                }
            }
        }

        /// <summary>仅任务处于暂停状态且全部动作收尾时，允许整机确认生产停止。</summary>
        public bool IsAutomaticPauseConfirmed
        {
            get { lock (_sync) return _state == TaskMachineState.Paused && !HasUnsettledPauseWork(); }
        }

        /// <summary>先校验并冻结清单和任务库，再取得设备控制权；构造不会运行任务或修改场景值。</summary>
        public TaskMachineController(TaskMachineConfiguration configuration, IEnumerable<TaskDefinition> definitions,
            ITaskDevice device, IMachineAlarmService alarmService = null, DeviceActionRegistry actions = null)
        {
            _device = device ?? throw new ArgumentNullException(nameof(device));
            _actions = actions;
            // 严格模式是默认值；仅框架内部已知、没有物理轴和输出的内存设备声明例外。
            var executionPolicy = device as ITaskDeviceExecutionPolicy;
            _requiresAxisReadinessOnReset = executionPolicy == null || executionPolicy.RequiresAxisReadinessOnReset;
            _allowsSynchronousStateChangeWithoutStopSettlement =
                executionPolicy != null && executionPolicy.AllowsSynchronousStateChangeWithoutStopSettlement;
            AlarmService = alarmService ?? new MachineAlarmService();
            var original = new List<TaskDefinition>();
            foreach (TaskDefinition task in definitions ?? new TaskDefinition[0])
            {
                if (original.Count >= 128) throw new ArgumentException("设备任务库最多 128 份定义。");
                original.Add(task);
            }
            var errors = TaskMachineConfigurationValidator.Validate(configuration, original, device.Catalog, _actions);
            if (errors.Count != 0) throw new ArgumentException(string.Join(Environment.NewLine, errors));
            _configuration = TaskMachineConfigurationStore.Copy(configuration);
            _library = original.Select(task => TaskDefinitionJson.Deserialize(TaskDefinitionJson.Serialize(task)))
                .ToDictionary(task => task.TaskId, StringComparer.OrdinalIgnoreCase);
            // 传入的是本次执行库；未实现能力在任何工位启动前明确拒绝。
            foreach (TaskDefinition task in _library.Values) TaskExecutionEngine.RequireSupported(task.TaskId, task.Root, device);
            _stations = _configuration.Stations.Select(station => new StationExecutionControl(this, station)).ToList();
            if (_configuration.InitializationTaskId != null)
                _initialization = new StationExecutionControl(this, new StationTaskConfiguration {
                    StationId = InitializationStationId, Name = "设备初始化", TaskId = _configuration.InitializationTaskId, Mode = StationTaskMode.Once });
            else { _initialized = true; _initializationPermit.TrySetResult(true); }
            _device.ClaimMachine(this);
            AlarmService.StopAlarmRaised += AlarmService_StopAlarmRaised;
        }

        /// <summary>整机、工位及资源快照；不把可变运行句柄交给 UI。</summary>
        public TaskMachineSnapshot GetSnapshot()
        {
            lock (_sync) return new TaskMachineSnapshot(_configuration.MachineId, _state, _initialized,
                _initialization == null ? null : new StationTaskSnapshot(_initialization),
                _stations.Select(station => new StationTaskSnapshot(station)).ToList(),
                new List<TaskMachineFault>(_faults), _device.ReadResources(), _workersStarted, _isStepDebug);
        }

        /// <summary>生成异步信号，避免在控制锁内执行等待方回调。</summary>
        private static TaskCompletionSource<bool> NewSignal()
        {
            return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>包含初始化的所有运行记录，调用方已持有整机锁或尚未发布控制器。</summary>
        private IEnumerable<StationExecutionControl> AllStations()
        {
            if (_initialization != null) yield return _initialization;
            foreach (StationExecutionControl station in _stations) yield return station;
        }

        /// <summary>停止/关闭是会话终态，旧会话不能重新执行生产周期。</summary>
        private void RequireOpen()
        {
            if (_state == TaskMachineState.Stopped || _state == TaskMachineState.Closed)
                throw new InvalidOperationException("生产会话已终止或关闭；不能恢复旧任务。");
        }
    }
}
