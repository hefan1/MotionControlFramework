using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Device;

namespace MotionControl.TaskEngine.Device.Actions
{
    /// <summary>handler 必须通过 ITaskDevice 下发命令，取消时等待设备收尾，并用实际反馈返回结果。</summary>
    public delegate Task<DeviceActionResult> DeviceActionHandler(DeviceActionContext context, CancellationToken cancellationToken);

    /// <summary>Host 编译期逐项登记的设备动作；不扫描 DLL 或按类名动态发现。</summary>
    public sealed class DeviceActionRegistry
    {
        private readonly object _sync = new object();
        private readonly Dictionary<string, DeviceActionRegistration> _actions =
            new Dictionary<string, DeviceActionRegistration>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _capabilities;

        /// <summary>Host 确认当前装配设备实际具备的动作能力名称。</summary>
        public DeviceActionRegistry(IEnumerable<string> availableCapabilities = null)
        {
            _capabilities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string capability in availableCapabilities ?? new string[0])
                if (!DeviceActionDescriptor.ValidId(capability) || !_capabilities.Add(capability))
                    throw new ArgumentException("设备动作能力名称无效或重复。", nameof(availableCapabilities));
        }

        public IReadOnlyList<DeviceActionDescriptor> Descriptors
        {
            get { lock (_sync) return _actions.Values.Select(item => item.Descriptor).ToList().AsReadOnly(); }
        }

        /// <summary>重复 ID（不区分大小写）或缺少 handler 当场拒绝。</summary>
        public void Register(DeviceActionDescriptor descriptor, DeviceActionHandler handler)
        {
            if (descriptor == null) throw new ArgumentNullException(nameof(descriptor));
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            lock (_sync)
            {
                if (_actions.ContainsKey(descriptor.Id)) throw new ArgumentException("设备动作 ID 重复登记：" + descriptor.Id);
                _actions.Add(descriptor.Id, new DeviceActionRegistration(descriptor, handler));
            }
        }

        public bool TryGet(string actionId, out DeviceActionRegistration registration)
        {
            lock (_sync)
            {
                if (actionId == null) { registration = null; return false; }
                return _actions.TryGetValue(actionId, out registration);
            }
        }

        public bool HasCapability(string name) { return name != null && _capabilities.Contains(name); }
    }

    /// <summary>成对冻结的描述符和运行实现，避免已知 ID 缺少 handler。</summary>
    public sealed class DeviceActionRegistration
    {
        public DeviceActionDescriptor Descriptor { get; }
        public DeviceActionHandler Handler { get; }
        internal DeviceActionRegistration(DeviceActionDescriptor descriptor, DeviceActionHandler handler)
        { Descriptor = descriptor; Handler = handler; }
    }

    /// <summary>单次设备动作的只读参数和受控设备端口。</summary>
    public sealed class DeviceActionContext
    {
        public ITaskDevice Device { get; }
        public string TaskId { get; }
        public string NodeId { get; }
        public IReadOnlyDictionary<string, string> Parameters { get; }
        internal DeviceActionContext(ITaskDevice device, string taskId, string nodeId, IReadOnlyDictionary<string, string> parameters)
        { Device = device; TaskId = taskId; NodeId = nodeId; Parameters = parameters; }
    }

    public enum DeviceActionOutcome { Confirmed, Stopped, Unconfirmed }

    /// <summary>只有 Confirmed 表示动作已完成且所需反馈已确认；Stopped 只表示中断收尾已确认。</summary>
    public sealed class DeviceActionResult
    {
        public DeviceActionOutcome Outcome { get; }
        public string Detail { get; }
        private DeviceActionResult(DeviceActionOutcome outcome, string detail) { Outcome = outcome; Detail = detail; }
        public static DeviceActionResult Confirmed { get; } = new DeviceActionResult(DeviceActionOutcome.Confirmed, null);
        public static DeviceActionResult Stopped { get; } = new DeviceActionResult(DeviceActionOutcome.Stopped, null);
        public static DeviceActionResult Unconfirmed(string detail) { return new DeviceActionResult(DeviceActionOutcome.Unconfirmed, detail); }
    }
}
