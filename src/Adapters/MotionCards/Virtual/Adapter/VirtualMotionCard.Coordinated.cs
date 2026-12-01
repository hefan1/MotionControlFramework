using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.Adapter.MotionCard.Virtual
{
    public sealed partial class VirtualMotionCard : ICoordinatedArcMotionCard
    {
        /// <summary>串行登记安全配置代次；网络响应允许乱序。</summary>
        private readonly object _linearSafetySync = new object();
        /// <summary>代次所属租约。</summary>
        private string _linearSafetyLease;
        /// <summary>当前租约已登记的最新安全配置代次。</summary>
        private int _linearSafetyNextGeneration;

        /// <summary>在本机登记下一代安全配置；超限时必须重新连接。</summary>
        private int NextLinearSafetyGeneration(out string lease)
        {
            lock (_linearSafetySync)
            {
                lease = _leaseId;
                if (!_connected || string.IsNullOrEmpty(lease)) throw new InvalidOperationException("控制器未连接，无法更新插补急停配置。");
                if (!string.Equals(_linearSafetyLease, lease, StringComparison.Ordinal))
                {
                    _linearSafetyLease = lease;
                    _linearSafetyNextGeneration = 0;
                }
                if (_linearSafetyNextGeneration == int.MaxValue) throw new InvalidOperationException("安全配置代次已满，请重新连接。");
                return ++_linearSafetyNextGeneration;
            }
        }

        /// <summary>为当前连接绑定急停 DI，通道和有效电平须来自 Host 已核实的设备工程；绑定不可在线更改。</summary>
        public async Task BindCoordinatedEmergencyInputAsync(int channel, bool activeHigh, CancellationToken cancellationToken)
        {
            if (channel < 0 || channel >= 4096) throw new ArgumentOutOfRangeException(nameof(channel));
            string lease;
            int generation = NextLinearSafetyGeneration(out lease);
            await SendAsync(new Dictionary<string, object> { ["command"] = "bindLinearSafety", ["leaseId"] = lease,
                ["generation"] = generation, ["channel"] = channel, ["activeHigh"] = activeHigh }, cancellationToken).ConfigureAwait(false);
            if (!_connected || !string.Equals(_leaseId, lease, StringComparison.Ordinal))
                throw new InvalidOperationException("绑定急停输入时控制器会话已变化。");
        }

        /// <summary>使当前连接的插补急停配置失效；重新读取可信设备配置并重新绑定前禁止插补。</summary>
        public async Task InvalidateCoordinatedEmergencyInputAsync(CancellationToken cancellationToken)
        {
            string lease;
            int generation = NextLinearSafetyGeneration(out lease);
            await SendAsync(new Dictionary<string, object> { ["command"] = "invalidateLinearSafety", ["leaseId"] = lease, ["generation"] = generation }, cancellationToken).ConfigureAwait(false);
            if (!_connected || !string.Equals(_leaseId, lease, StringComparison.Ordinal))
                throw new InvalidOperationException("使插补急停配置失效时控制器会话已变化。");
        }

        /// <summary>当前租约内已使用的命令，重连后可安全清理；旧凭证自行保存租约。</summary>
        private readonly HashSet<string> _coordinatedCommandIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>命令记录对应的租约。</summary>
        private string _coordinatedIdsLease;

        /// <summary>同步绑定当前租约并登记命令，异步发送和等待实际到位。</summary>
        public ICoordinatedMotionOperation BeginLinearAbsolute(string commandId, IReadOnlyList<CoordinatedAxisTarget> targets, AxisMotionProfile profile)
        { return BeginCoordinated(commandId, targets, profile, null, false); }

        /// <summary>登记真实两轴圆弧；沿用直线的命令身份、停止墓碑及连接隔离。</summary>
        public ICoordinatedMotionOperation BeginArcAbsolute(string commandId, IReadOnlyList<CoordinatedAxisTarget> targets,
            IReadOnlyList<CoordinatedAxisTarget> centers, bool clockwise, AxisMotionProfile profile)
        {
            if (targets == null || targets.Count != 2 || centers == null || centers.Count != 2)
                throw new ArgumentException("平面圆弧必须提供两根轴的终点与圆心。");
            for (int i = 0; i < 2; i++)
                if (targets[i] == null || centers[i] == null || !string.Equals(targets[i].AxisName, centers[i].AxisName, StringComparison.OrdinalIgnoreCase)
                    || double.IsNaN(centers[i].Position) || double.IsInfinity(centers[i].Position))
                    throw new ArgumentException("圆心与终点的轴顺序必须一致且坐标有效。");
            return BeginCoordinated(commandId, targets, profile, centers, clockwise);
        }

        private ICoordinatedMotionOperation BeginCoordinated(string commandId, IReadOnlyList<CoordinatedAxisTarget> targets,
            AxisMotionProfile profile, IReadOnlyList<CoordinatedAxisTarget> centers, bool clockwise)
        {
            Guid parsed;
            if (commandId == null || !Guid.TryParseExact(commandId, "N", out parsed)) throw new ArgumentException("插补命令标识必须是 32 位 UUID。", nameof(commandId));
            commandId = parsed.ToString("N");
            if (targets == null || targets.Count < 2) throw new ArgumentException("插补需要至少两根轴。", nameof(targets));
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            var selected = new List<VirtualAxis>();
            var values = new List<object>();
            var targetPositions = new List<double>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (CoordinatedAxisTarget target in targets)
            {
                if (target == null || string.IsNullOrWhiteSpace(target.AxisName) || !names.Add(target.AxisName)) throw new ArgumentException("插补轴不能为空或重复。");
                var axis = _axes.OfType<VirtualAxis>().SingleOrDefault(a => string.Equals(a.Name, target.AxisName, StringComparison.OrdinalIgnoreCase));
                if (axis == null) throw new InvalidOperationException("控制卡未映射插补轴：" + target.AxisName);
                axis.ValidateTarget(target.Position);
                selected.Add(axis);
                targetPositions.Add(target.Position);
                values.Add(new Dictionary<string, object> { ["axis"] = axis.AxisNumber, ["position"] = target.Position });
            }
            string lease;
            lock (_coordinatedCommandIds)
            {
                lock (_failureSync)
                {
                    lease = _leaseId;
                    if (!_connected || string.IsNullOrEmpty(lease)) throw new InvalidOperationException("软件控制器未连接，不能登记插补命令。");
                }
                if (!string.Equals(_coordinatedIdsLease, lease, StringComparison.Ordinal))
                {
                    _coordinatedCommandIds.Clear();
                    _coordinatedIdsLease = lease;
                }
                if (_coordinatedCommandIds.Count >= 100000 || !_coordinatedCommandIds.Add(commandId)) throw new InvalidOperationException("插补命令标识已使用或记录已满。");
            }
            return new VirtualCoordinatedOperation(this, commandId, lease, selected, targetPositions, values, profile,
                centers == null ? null : centers.Select(center => center.Position).ToArray(), clockwise);
        }

        /// <summary>携带固定租约和命令标识的一次插补。</summary>
        private sealed class VirtualCoordinatedOperation : ICoordinatedMotionOperation
        {
            /// <summary>发送命令的适配器。</summary>
            private readonly VirtualMotionCard _card;
            /// <summary>本动作唯一标识。</summary>
            private readonly string _id;
            /// <summary>登记时固定的控制器租约。</summary>
            private readonly string _lease;
            /// <summary>参与的逻辑轴。</summary>
            private readonly List<VirtualAxis> _axes;
            /// <summary>对应的最终绝对坐标。</summary>
            private readonly List<double> _positions;
            /// <summary>控制器协议中的轴及目标值。</summary>
            private readonly List<object> _values;
            /// <summary>插补合成速度及加减速度。</summary>
            private readonly AxisMotionProfile _profile;
            private readonly double[] _centers;
            private readonly bool _clockwise;
            /// <summary>原始命令的派发结果。</summary>
            private readonly TaskCompletionSource<bool> _dispatch = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            /// <summary>首个外部停止请求的确认结果。</summary>
            private readonly TaskCompletionSource<bool> _userStop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            /// <summary>标记外部停止已开始，区别故障收尾。</summary>
            private int _userStopRequested;
            /// <summary>登记后立即启动派发；凭证固定连接会话。</summary>
            public VirtualCoordinatedOperation(VirtualMotionCard card, string id, string lease, List<VirtualAxis> axes, List<double> positions, List<object> values, AxisMotionProfile profile,
                double[] centers, bool clockwise)
            {
                _card = card; _id = id; _lease = lease; _axes = axes; _positions = positions; _values = values; _profile = profile;
                _centers = centers; _clockwise = clockwise;
                Completion = ExecuteAsync();
            }
            /// <summary>命令派发完成或失败。</summary>
            public Task DispatchCompletion { get { return _dispatch.Task; } }
            /// <summary>真实轴组到位或故障。</summary>
            public Task Completion { get; private set; }
            /// <summary>按固定命令及租约停止；已结束或尚未派发的命令也有确定记录。</summary>
            public async Task StopAsync(CancellationToken cancellationToken)
            {
                bool first = Interlocked.CompareExchange(ref _userStopRequested, 1, 0) == 0;
                try
                {
                    bool stopped = await StopCoreAsync(cancellationToken).ConfigureAwait(false);
                    if (first) _userStop.TrySetResult(stopped);
                }
                catch (Exception error)
                {
                    if (first) _userStop.TrySetException(error);
                    throw;
                }
            }
            /// <summary>发送固定租约停止，并区分本次真正停止和此前已停止。</summary>
            private async Task<bool> StopCoreAsync(CancellationToken cancellationToken)
            {
                var response = await _card.SendAsync(new Dictionary<string, object> { ["command"] = "stopLinear", ["leaseId"] = _lease, ["commandId"] = _id }, cancellationToken).ConfigureAwait(false);
                var result = await _card.SendAsync(new Dictionary<string, object> { ["command"] = "readLinear", ["leaseId"] = _lease, ["commandId"] = _id }, cancellationToken).ConfigureAwait(false);
                string state = Convert.ToString(result["state"]);
                if (state != "stopped" && state != "completed") throw new InvalidOperationException("无法确认插补命令正常停止：" + state);
                return state == "stopped" && Convert.ToBoolean(response["stoppedByRequest"]);
            }
            /// <summary>检查凭证所属连接仍为当前有效会话。</summary>
            private void EnsureSession()
            {
                lock (_card._failureSync)
                    if (!_card._connected || !string.Equals(_card._leaseId, _lease, StringComparison.Ordinal)) throw new InvalidOperationException("插补所属连接已失效或已切换。");
            }
            /// <summary>派发、监控全部轴，异常时尝试停止原命令并报告。</summary>
            private async Task ExecuteAsync()
            {
                try
                {
                    var request = new Dictionary<string, object> { ["command"] = _centers == null ? "moveLinear" : "moveArc", ["leaseId"] = _lease, ["commandId"] = _id,
                        ["targets"] = _values, ["speed"] = _profile.Speed, ["acceleration"] = _profile.Acceleration, ["deceleration"] = _profile.Deceleration };
                    if (_centers != null)
                    {
                        var first = await _axes[0].ReadStatusForLeaseAsync(_lease).ConfigureAwait(false);
                        var second = await _axes[1].ReadStatusForLeaseAsync(_lease).ConfigureAwait(false);
                        EnsureSession();
                        if (first == null || second == null || !first.HasStoppedMotionFeedback() || !second.HasStoppedMotionFeedback())
                            throw new InvalidOperationException("圆弧起点未确认停稳。");
                        var geometry = new CoordinatedArcGeometry(first.Position, second.Position, _positions[0], _positions[1], _centers[0], _centers[1], _clockwise);
                        foreach (var point in geometry.CriticalPoints()) { _axes[0].ValidateTarget(point.X); _axes[1].ValidateTarget(point.Y); }
                        ((Dictionary<string, object>)_values[0])["startPosition"] = first.Position;
                        ((Dictionary<string, object>)_values[1])["startPosition"] = second.Position;
                        request["centerX"] = _centers[0]; request["centerY"] = _centers[1]; request["clockwise"] = _clockwise;
                    }
                    await _card.SendAsync(request, CancellationToken.None).ConfigureAwait(false);
                    EnsureSession();
                    _dispatch.TrySetResult(true);
                    while (true)
                    {
                        EnsureSession();
                        bool allStopped = true;
                        var statuses = new List<AxisStatus>();
                        foreach (VirtualAxis axis in _axes)
                        {
                            AxisStatus status = await axis.ReadStatusForLeaseAsync(_lease).ConfigureAwait(false);
                            EnsureSession();
                            if (status.AlarmActive || !status.ServoEnabled || !status.Homed || status.RequiresHomingAfterLimitAlarm
                                || status.PositiveLimitActive != false || status.NegativeLimitActive != false
                                || status.PositiveSoftLimitActive != false || status.NegativeSoftLimitActive != false)
                                throw new InvalidOperationException("插补轴伺服、回零、报警或限位状态异常：" + axis.Name);
                            if (double.IsNaN(status.Position) || double.IsInfinity(status.Position) || double.IsNaN(status.Velocity) || double.IsInfinity(status.Velocity)) throw new InvalidOperationException("插补轴反馈无效：" + axis.Name);
                            if (!status.HasStoppedMotionFeedback()) allStopped = false;
                            statuses.Add(status);
                        }
                        var groupState = await _card.SendAsync(new Dictionary<string, object> { ["command"] = "readLinear", ["leaseId"] = _lease, ["commandId"] = _id }, CancellationToken.None).ConfigureAwait(false);
                        EnsureSession();
                        string state = Convert.ToString(groupState["state"]);
                        if (state == "stopped")
                        {
                            if (Volatile.Read(ref _userStopRequested) != 0 && await _userStop.Task.ConfigureAwait(false)) throw new OperationCanceledException("插补已受控停止。");
                            throw new InvalidOperationException("插补命令被外部中止。");
                        }
                        if (state == "fault") throw new InvalidOperationException("插补命令发生故障。");
                        if (state != "running" && state != "completed") throw new InvalidOperationException("插补命令状态未知：" + state);
                        if (allStopped && state == "completed")
                        {
                            for (int i = 0; i < _axes.Count; i++)
                                if (!statuses[i].HasReachedPositionFeedback(_positions[i], _axes[i].PositionTolerance)) throw new InvalidOperationException("插补已停止但未到位：" + _axes[i].Name);
                            await _card._connectionGate.WaitAsync().ConfigureAwait(false);
                            try
                            {
                                lock (_card._failureSync)
                                {
                                    if (!_card._connected || !string.Equals(_card._leaseId, _lease, StringComparison.Ordinal)) throw new InvalidOperationException("插补所属连接已失效或已切换。");
                                    return;
                                }
                            }
                            finally { _card._connectionGate.Release(); }
                        }
                        await Task.Delay(30).ConfigureAwait(false);
                    }
                }
                catch (Exception error)
                {
                    _dispatch.TrySetException(error);
                    try { await StopCoreAsync(CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception stopError) { throw new AggregateException("插补失败且无法确认整组停止。", error, stopError); }
                    throw;
                }
            }
        }
    }
}
