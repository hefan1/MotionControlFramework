using System;
using System.Collections.Generic;
using Newtonsoft.Json.Linq;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.VirtualController
{
    internal sealed partial class ControllerState
    {
        /// <summary>全部活动插补组，组内各轴由同一个单调时钟推进。</summary>
        private readonly List<CoordinatedMove> _coordinatedMoves = new List<CoordinatedMove>();
        /// <summary>当前租约中命令终态及停止墓碑，禁止相同命令重新启动。</summary>
        private readonly Dictionary<string, string> _coordinatedStates = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>当前租约绑定的急停输入；-1 表示尚未绑定。</summary>
        private int _linearEmergencyChannel = -1;
        /// <summary>当前绑定的急停有效电平。</summary>
        private bool _linearEmergencyActiveHigh;
        /// <summary>当前租约最近提交的配置代次；失效也递增并作为旧绑定墓碑。</summary>
        private int _linearSafetyGeneration;

        /// <summary>每个租约只能绑定一次安全 DI；配置变化必须先停止并重新连接。</summary>
        private void BindLinearSafety(JObject request)
        {
            int generation = RequireInt(request, "generation");
            if (generation <= _linearSafetyGeneration) throw new InvalidOperationException("插补安全配置代次已失效。");
            int channel = IoIndex(request, "channel");
            bool activeHigh = RequireBool(request, "activeHigh");
            if (_linearEmergencyChannel >= 0) throw new InvalidOperationException("当前会话已绑定急停输入，变更须重新连接。");
            if (_coordinatedMoves.Count != 0) throw new InvalidOperationException("插补运行时不能绑定急停输入。");
            _linearEmergencyChannel = channel;
            _linearEmergencyActiveHigh = activeHigh;
            _linearSafetyGeneration = generation;
        }

        /// <summary>提交失效代次并停止插补；更旧的在途绑定不得重新启用。</summary>
        private void InvalidateLinearSafety(JObject request)
        {
            int generation = RequireInt(request, "generation");
            if (generation <= _linearSafetyGeneration) throw new InvalidOperationException("插补安全失效代次已过期。");
            _linearSafetyGeneration = generation;
            _linearEmergencyChannel = -1;
            EnforceLinearSafety();
        }

        /// <summary>未绑定、输入读取故障或急停有效均不能发出插补。</summary>
        private bool LinearSafetyUnavailable()
        {
            return _linearEmergencyChannel < 0
                || _commandFaults.ContainsKey(FaultKey("readInput", _linearEmergencyChannel))
                || _inputs[_linearEmergencyChannel] == _linearEmergencyActiveHigh;
        }

        /// <summary>急停有效或输入不可读时，停止所有插补组并保留故障状态。</summary>
        private void EnforceLinearSafety()
        {
            if (!LinearSafetyUnavailable()) return;
            while (_coordinatedMoves.Count > 0) EndCoordinatedMove(_coordinatedMoves[0], "fault");
        }

        /// <summary>共享直线轨迹及参与轴。</summary>
        private sealed class CoordinatedMove
        {
            public string CommandId;
            public int[] Axes;
            public double[] Starts;
            public double[] Targets;
            public double StartSeconds;
            public double Duration;
            public double Distance;
            public double Acceleration;
            public double Deceleration;
            public double PeakSpeed;
            public double AccelerationTime;
            public double CruiseTime;
            public CoordinatedArcGeometry Arc;
        }

        /// <summary>原子检查参与轴后，建立共享时钟直线；速度为合成工程单位每秒。</summary>
        private void StartCoordinatedMove(JObject request, bool arc = false)
        {
            if (LinearSafetyUnavailable()) throw new InvalidOperationException("急停输入未绑定、有效或不可读取，拒绝插补。");
            string commandId = RequireCommandId(request);
            if (_coordinatedStates.ContainsKey(commandId)) throw new InvalidOperationException("插补命令已使用或已取消，不能重新启动。");
            if (_coordinatedStates.Count >= 100000) throw new InvalidOperationException("插补命令记录已满，请安全关闭并重新连接。");
            var items = request["targets"] as JArray;
            if (items == null || items.Count < 2 || items.Count > AxisCount) throw new ArgumentException("插补需要至少两根轴。");
            if (arc && items.Count != 2) throw new ArgumentException("平面圆弧必须恰好使用两轴。");
            double speed = RequireNumber(request, "speed");
            if (speed <= 0) throw new ArgumentOutOfRangeException("speed");
            double acceleration = RequireNumber(request, "acceleration");
            double deceleration = RequireNumber(request, "deceleration");
            if (acceleration <= 0 || deceleration <= 0) throw new ArgumentOutOfRangeException("acceleration");
            var group = new CoordinatedMove { CommandId = commandId, Axes = new int[items.Count], Starts = new double[items.Count], Targets = new double[items.Count] };
            var seen = new HashSet<int>();
            double distanceSquared = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i] as JObject;
                if (item == null) throw new ArgumentException("插补目标格式无效。");
                int axis = RequireInt(item, "axis");
                if (axis < 0 || axis >= AxisCount || !seen.Add(axis) || GroupForAxis(axis) != null) throw new InvalidOperationException("插补轴无效、重复或已被占用。");
                double target = RequireNumber(item, "position");
                double start = _axes[axis].PrepareGroup(target);
                if (arc && Math.Abs(RequireNumber(item, "startPosition") - start) > 1e-8)
                    throw new InvalidOperationException("圆弧起点已变化，拒绝使用过期几何参数。");
                group.Axes[i] = axis; group.Starts[i] = start; group.Targets[i] = target;
                double delta = target - start;
                distanceSquared += delta * delta;
            }
            if (double.IsInfinity(distanceSquared)) throw new ArgumentOutOfRangeException("targets");
            group.StartSeconds = _leaseClock.Elapsed.TotalSeconds;
            group.Distance = Math.Sqrt(distanceSquared);
            if (arc)
            {
                group.Arc = new CoordinatedArcGeometry(group.Starts[0], group.Starts[1], group.Targets[0], group.Targets[1],
                    RequireNumber(request, "centerX"), RequireNumber(request, "centerY"), RequireBool(request, "clockwise"));
                group.Distance = group.Arc.Length;
                foreach (var point in group.Arc.CriticalPoints())
                {
                    _axes[group.Axes[0]].ValidateGroupTravel(point.X);
                    _axes[group.Axes[1]].ValidateGroupTravel(point.Y);
                }
            }
            group.Acceleration = acceleration;
            group.Deceleration = deceleration;
            group.PeakSpeed = Math.Min(speed, Math.Sqrt(2 * group.Distance / (1 / acceleration + 1 / deceleration)));
            group.AccelerationTime = group.PeakSpeed / acceleration;
            double accelerationDistance = group.PeakSpeed * group.AccelerationTime / 2;
            double decelerationTime = group.PeakSpeed / deceleration;
            double decelerationDistance = group.PeakSpeed * decelerationTime / 2;
            group.CruiseTime = group.PeakSpeed == 0 ? 0 : Math.Max(0, group.Distance - accelerationDistance - decelerationDistance) / group.PeakSpeed;
            group.Duration = group.AccelerationTime + group.CruiseTime + decelerationTime;
            double rampDistance = accelerationDistance + decelerationDistance;
            // 有限输入也可能使派生时序溢出、下溢或超过弧长；必须在登记组和修改轴状态之前拒绝。
            if (!FiniteCoordinatedValue(group.PeakSpeed) || !FiniteCoordinatedValue(group.AccelerationTime)
                || !FiniteCoordinatedValue(decelerationTime) || !FiniteCoordinatedValue(group.CruiseTime)
                || !FiniteCoordinatedValue(group.Duration) || !FiniteCoordinatedValue(rampDistance)
                || group.Distance > 0 && (group.PeakSpeed <= 0 || group.Duration <= 0)
                || rampDistance > group.Distance && rampDistance - group.Distance > Math.Max(1e-12, group.Distance * 1e-10))
                throw new ArgumentOutOfRangeException("profile", "速度或加减速度范围过大/过小，无法建立有限且有效的插补时序。");
            ValidateRotaryProductionGroup();
            if (group.Duration == 0) { _coordinatedStates.Add(commandId, "completed"); return; }
            _coordinatedStates.Add(commandId, "running");
            _coordinatedMoves.Add(group);
            RefreshCoordinatedMoves();
        }

        private static bool FiniteCoordinatedValue(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        /// <summary>在每次请求及看门狗时按同一时刻更新全部轴。</summary>
        private void RefreshCoordinatedMoves()
        {
            double now = _leaseClock.Elapsed.TotalSeconds;
            for (int index = _coordinatedMoves.Count - 1; index >= 0; index--)
            {
                CoordinatedMove group = _coordinatedMoves[index];
                bool stateValid = true;
                foreach (int axis in group.Axes) if (!_axes[axis].ConfirmGroupMotionState()) stateValid = false;
                if (!stateValid) { EndCoordinatedMove(group, "fault"); continue; }
                double elapsed = Math.Min(group.Duration, Math.Max(0, now - group.StartSeconds));
                double path, velocity;
                if (elapsed < group.AccelerationTime)
                {
                    velocity = group.Acceleration * elapsed;
                    path = velocity * elapsed / 2;
                }
                else if (elapsed < group.AccelerationTime + group.CruiseTime)
                {
                    velocity = group.PeakSpeed;
                    path = group.PeakSpeed * group.AccelerationTime / 2 + group.PeakSpeed * (elapsed - group.AccelerationTime);
                }
                else
                {
                    double remaining = group.Duration - elapsed;
                    velocity = group.Deceleration * remaining;
                    path = group.Distance - velocity * remaining / 2;
                }
                double progress = Math.Min(1, Math.Max(0, path / group.Distance));
                bool valid = true;
                for (int i = 0; i < group.Axes.Length; i++)
                {
                    double delta = group.Targets[i] - group.Starts[i];
                    double position = group.Starts[i] + delta * progress;
                    double axisVelocity = delta / group.Distance * velocity;
                    if (group.Arc != null)
                    {
                        var point = group.Arc.At(progress);
                        position = i == 0 ? point.X : point.Y;
                        double angle = group.Arc.StartAngle + group.Arc.SignedSweep * progress;
                        double sign = Math.Sign(group.Arc.SignedSweep);
                        axisVelocity = (i == 0 ? -Math.Sin(angle) : Math.Cos(angle)) * sign * velocity;
                    }
                    if (!_axes[group.Axes[i]].SetGroupPosition(position, group.Targets[i], axisVelocity, elapsed >= group.Duration)) valid = false;
                }
                if (!valid) EndCoordinatedMove(group, "fault");
                else if (elapsed >= group.Duration) EndCoordinatedMove(group, "completed");
            }
        }

        /// <summary>查询任一轴是否仍属于运行中的插补组。</summary>
        private JObject ReadCoordinatedMove(JObject request)
        {
            string state;
            if (!_coordinatedStates.TryGetValue(RequireCommandId(request), out state)) throw new InvalidOperationException("未知插补命令。");
            return new JObject { ["ok"] = true, ["state"] = state };
        }

        /// <summary>停止包含请求轴的整组，不允许仅停止其中一轴。</summary>
        private bool StopCoordinatedMove(JObject request)
        {
            string id = RequireCommandId(request);
            foreach (CoordinatedMove group in _coordinatedMoves.ToArray())
                if (string.Equals(group.CommandId, id, StringComparison.Ordinal)) { EndCoordinatedMove(group, "stopped"); return true; }
            if (!_coordinatedStates.ContainsKey(id))
            {
                if (_coordinatedStates.Count >= 100000) throw new InvalidOperationException("插补命令记录已满，不能建立停止记录。");
                _coordinatedStates.Add(id, "stopped");
                return true;
            }
            return false;
        }

        /// <summary>只接受客户端生成的固定格式 UUID，避免异常或无限长标识。</summary>
        private static string RequireCommandId(JObject request)
        {
            string value = RequireString(request, "commandId");
            Guid id;
            if (value.Length != 32 || !Guid.TryParseExact(value, "N", out id)) throw new ArgumentException("插补命令标识必须是 32 位 UUID。");
            return id.ToString("N");
        }

        /// <summary>查找占用轴的活动插补组。</summary>
        private CoordinatedMove GroupForAxis(int axis)
        {
            foreach (CoordinatedMove group in _coordinatedMoves)
                if (Array.IndexOf(group.Axes, axis) >= 0) return group;
            return null;
        }

        /// <summary>禁止单轴动作与插补组同时占用同一轴。</summary>
        private void EnsureAxisNotInGroup(JObject request)
        {
            if (GroupForAxis(RequireInt(request, "axis")) != null) throw new InvalidOperationException("轴正被插补组占用。");
        }

        /// <summary>停止轴所属的插补组。</summary>
        private void StopGroupForAxis(int axis)
        {
            CoordinatedMove group = GroupForAxis(axis);
            if (group != null) EndCoordinatedMove(group, "stopped");
        }

        /// <summary>释放整个组，所有轴保持当前反馈位置。</summary>
        private void EndCoordinatedMove(CoordinatedMove group, string state)
        {
            foreach (int axis in group.Axes) _axes[axis].EndGroup();
            _coordinatedMoves.Remove(group);
            _coordinatedStates[group.CommandId] = state;
        }

        /// <summary>租约失效时停止所有组。</summary>
        private void StopAllCoordinatedMoves()
        {
            while (_coordinatedMoves.Count > 0) EndCoordinatedMove(_coordinatedMoves[0], "stopped");
        }
    }
}
