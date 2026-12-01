using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Resources;

/// <summary>仅向真实任务执行器提供一根明确输入。没有轴、输出或设备动作能力，不放宽执行策略。</summary>
internal sealed class InputOnlyDevice : ITaskDevice
{
    private readonly object _sync = new object();
    private object _owner;
    private readonly HashSet<string> _runs = new HashSet<string>();
    private int _reads;
    internal int ReadCount => _reads;
    internal int WriteCount;
    public TaskResourceCatalog Catalog { get; }
    public TaskResourceCoordinator Resources { get; }
    internal InputOnlyDevice(TaskResourceCatalog catalog) { Catalog = catalog; Resources = new TaskResourceCoordinator(catalog.Resources); }
    public bool? ReadInput(string name) { if (name != "Clamp") throw new ArgumentException(name); return Interlocked.Increment(ref _reads) == 1; }
    public bool? ReadOutput(string name) => throw Unsupported();
    public void WriteOutput(string name, bool value) { WriteCount++; throw Unsupported(); }
    public void WriteVariable(string name, object value) { WriteCount++; throw Unsupported(); }
    public void WriteBooleanPair(string firstName, bool firstValue, string secondName, bool secondValue) { WriteCount++; throw Unsupported(); }
    public IReadOnlyList<DeviceVariableSnapshot> ReadVariables() => new DeviceVariableSnapshot[0];
    public TaskAxisState ReadAxis(string name) => throw Unsupported();
    public bool CheckInterlock(TaskInterlock interlock, TaskCondition legacyCondition, out string reason)
    { reason = null; if (interlock != null || legacyCondition != null) throw Unsupported(); return true; }
    public IReadOnlyList<TaskResourceSnapshot> ReadResources() => Resources.Read();
    public bool TryRecoverResources(string requestId, string confirmation, out string reason) { reason = "无设备资源恢复能力"; return false; }
    public ITaskAxisMove BeginMove(string name, double target, bool relative, bool home, AxisMotionProfile profile) => throw Unsupported();
    public void AdvanceMove(ITaskAxisMove move, double progress) => throw Unsupported();
    public bool IsMoveComplete(ITaskAxisMove move, double progress) => throw Unsupported();
    public Task EndMoveAsync(ITaskAxisMove move, bool completed, CancellationToken cancellationToken) => throw Unsupported();
    public IReadOnlyList<ITaskAxisGroupMove> BeginGroupMove(IReadOnlyList<TaskAxisGroupTarget> targets) => throw Unsupported();
    public bool AdvanceGroupMove(IReadOnlyList<ITaskAxisGroupMove> moves, double elapsedMilliseconds, out string detail) { detail = null; throw Unsupported(); }
    public Task EndGroupMoveAsync(IReadOnlyList<ITaskAxisGroupMove> moves, CancellationToken cancellationToken) => throw Unsupported();
    public Task ConfirmStoppedAsync(string name, CancellationToken cancellationToken) => throw Unsupported();
    public void ReadHandshake(string requestName, string completedName, out bool? request, out bool? completed) { request = completed = null; throw Unsupported(); }
    public bool TryPublishCompletion(string requestName, string completedName) => throw Unsupported();
    public bool TryClearCompletion(string requestName, string completedName) => throw Unsupported();
    public void ClaimMachine(object owner)
    { lock (_sync) { if (_owner != null || _runs.Count != 0) throw new InvalidOperationException("检查设备已被占用。"); _owner = owner; } }
    public void ReleaseMachine(object owner)
    { lock (_sync) { if (!ReferenceEquals(_owner, owner) || _runs.Count != 0) throw new InvalidOperationException("检查设备未收尾。"); _owner = null; } }
    public void RegisterRun(string runId, object owner)
    { lock (_sync) { if (!ReferenceEquals(_owner, owner)) throw new InvalidOperationException("运行所有者不匹配。"); _runs.Add(runId); } }
    public void UnregisterRun(string runId) { lock (_sync) _runs.Remove(runId); }
    private static NotSupportedException Unsupported() => new NotSupportedException("此检查设备没有轴、输出或变量写入能力。");
}
