using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.TaskEngine.Device;

namespace MotionControl.TaskEngine.MachineDevice
{
    /// <summary>正式设备的插补命令与会话收尾。</summary>
    public sealed partial class MachineTaskDevice
    {
        /// <summary>正式能力未验证，公共入口保守拒绝；不能仅因适配器声明接口而放行。</summary>
        public Task MoveLinearAbsoluteAsync(IReadOnlyList<CoordinatedAxisTarget> targets, AxisMotionProfile profile, CancellationToken cancellationToken)
        {
            if (!SupportsCoordinatedMotion)
                throw new InvalidOperationException("正式任务设备的直线插补派发与停止尚未验证，已拒绝下发。");
            return ExecuteCoordinatedAsync(targets, profile, cancellationToken);
        }

        /// <summary>预留全部轴，绑定动作身份并在受控命令门内派发；异常时保留未确认的轴占用。</summary>
        private async Task ExecuteCoordinatedAsync(IReadOnlyList<CoordinatedAxisTarget> targets, AxisMotionProfile profile, CancellationToken token)
        {
            if (targets == null || targets.Count < 2 || profile == null) throw new ArgumentException("插补必须提供至少两根轴及运动参数。");
            var names = new List<string>();
            var unique = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var target in targets)
            {
                if (target == null || string.IsNullOrWhiteSpace(target.AxisName) || !unique.Add(target.AxisName)
                    || double.IsNaN(target.Position) || double.IsInfinity(target.Position))
                    throw new ArgumentException("插补轴或目标无效。");
                MotionControl.TaskEngine.Catalog.TaskAxisInfo info;
                if (!Catalog.Axes.TryGetValue(target.AxisName, out info) || !info.PositionTolerance.HasValue
                    || double.IsNaN(info.PositionTolerance.Value) || double.IsInfinity(info.PositionTolerance.Value)
                    || info.PositionTolerance.Value <= 0)
                    throw new InvalidOperationException("插补轴缺少有效到位容差：" + target.AxisName);
                if (!string.Equals(info.EngineeringUnit, "mm", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("直线插补仅支持毫米单位的轴：" + target.AxisName);
                names.Add(target.AxisName);
            }
            IMotionCard owner = _motionCards.Cards.SingleOrDefault(card => names.All(name => card.Axes.Any(axis => string.Equals(axis.Name, name, StringComparison.OrdinalIgnoreCase))));
            var coordinated = owner as ICoordinatedMotionCard;
            if (owner == null || coordinated == null || !owner.IsConnected)
                throw new InvalidOperationException("插补轴未归属于同一张已连接、支持插补的控制卡。");
            foreach (string name in names)
                if (!string.Equals(Catalog.Axes[name].ControllerId, owner.ControllerId, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("插补轴的配置卡归属与实际控制卡不一致：" + name);
            lock (_sync)
            {
                if (_expectedSession.HasValue && (_changingOwner || _closing || _machineOwner == null))
                    throw new InvalidOperationException("任务设备未持有稳定控制权。");
                RemoveSettledMoves();
                if (names.Any(name => _beginningAxes.Contains(name) || _unsettledMoves.Any(move => string.Equals(move.AxisName, name, StringComparison.OrdinalIgnoreCase))))
                    throw new InvalidOperationException("插补轴已有动作尚未完成收尾。");
                foreach (string name in names) _beginningAxes.Add(name);
            }
            bool release = true;
            bool issued = false;
            ICoordinatedMotionOperation operation = null;
            string commandId = Guid.NewGuid().ToString("N");
            try
            {
                _runtime.EnsureTaskDeviceBinding(_expectedSession, this);
                token.ThrowIfCancellationRequested();
                foreach (var target in targets)
                {
                    AxisStatus status = await _motionCards.GetAxis(target.AxisName).ReadStatusAsync(token).ConfigureAwait(false);
                    if (status == null || status.Moving || double.IsNaN(status.Position) || double.IsInfinity(status.Position)
                        || double.IsNaN(status.Velocity) || double.IsInfinity(status.Velocity) || Math.Abs(status.Velocity) > 0.001
                        || !status.ServoEnabled || !status.Homed || status.AlarmActive || status.RequiresHomingAfterLimitAlarm
                        || status.PositiveLimitActive != false || status.NegativeLimitActive != false
                        || status.PositiveSoftLimitActive != false || status.NegativeSoftLimitActive != false)
                        throw new InvalidOperationException("插补轴未停稳、反馈或限位状态无效、未使能、未回零或存在报警：" + target.AxisName);
                    CheckTravel(target.AxisName, target.Position);
                }
                long safetyVersion = await _runtime.SampleTaskMotionSafetyAsync(_expectedSession, this, token).ConfigureAwait(false);
                operation = _runtime.BeginTaskDeviceCommand(() =>
                {
                    token.ThrowIfCancellationRequested();
                    lock (_sync) if (_closing || _changingOwner) throw new InvalidOperationException("任务设备正在关闭或切换控制权。");
                    if (_runtime.SafetyObservationVersion != safetyVersion || _runtime.AlarmService.HasLatchedStopAlarm)
                        throw new InvalidOperationException("安全配置变化或设备存在未复位的停机报警，拒绝插补命令。");
                    issued = true;
                    ICoordinatedMotionOperation accepted = coordinated.BeginLinearAbsolute(commandId, targets, profile);
                    if (accepted == null) throw new InvalidOperationException("插补适配器没有返回动作凭证。");
                    return accepted;
                }, _expectedSession, this);
                if (operation.DispatchCompletion == null || operation.Completion == null)
                    throw new InvalidOperationException("插补适配器的派发或完成凭证无效。");
                await AwaitWithCancellation(operation.DispatchCompletion, token).ConfigureAwait(false);
                await AwaitWithCancellation(operation.Completion, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                foreach (var target in targets)
                {
                    AxisStatus status = await _motionCards.GetAxis(target.AxisName).ReadStatusAsync(token).ConfigureAwait(false);
                    if (status == null || !status.HasReachedPositionFeedback(target.Position, Catalog.Axes[target.AxisName].PositionTolerance.Value)
                        || !status.ServoEnabled || !status.Homed || status.AlarmActive || status.RequiresHomingAfterLimitAlarm
                        || status.PositiveLimitActive != false || status.NegativeLimitActive != false
                        || status.PositiveSoftLimitActive != false || status.NegativeSoftLimitActive != false)
                        throw new InvalidOperationException("插补结束后轴未到位、反馈或限位状态无效、未使能、未回零或存在报警：" + target.AxisName);
                }
                _runtime.EnsureTaskDeviceBinding(_expectedSession, this);
            }
            catch (Exception error)
            {
                if (issued)
                {
                    if (operation == null || operation.DispatchCompletion == null || operation.Completion == null)
                    {
                        release = false;
                        throw new InvalidOperationException("插补动作凭证不完整，轴资源保持占用。", error);
                    }
                    try
                    {
                        // 首次停止不能证明在途派发不会迟到：等待派发结算后再停止。
                        Exception firstStopError = null;
                        try { await operation.StopAsync(CancellationToken.None).ConfigureAwait(false); }
                        catch (Exception stopError) { firstStopError = stopError; }
                        try { await operation.DispatchCompletion.ConfigureAwait(false); }
                        catch { /* 派发故障已记录；仍必须执行二次停止和反馈核查。 */ }
                        await operation.StopAsync(CancellationToken.None).ConfigureAwait(false);
                        try { await operation.Completion.ConfigureAwait(false); }
                        catch { /* 已结算的失败不等于成功；下面仍须核查停稳。 */ }
                        foreach (string name in names)
                        {
                            AxisStatus status = await _motionCards.GetAxis(name).ReadStatusAsync(CancellationToken.None).ConfigureAwait(false);
                            if (status == null || status.Moving || double.IsNaN(status.Velocity) || double.IsInfinity(status.Velocity) || Math.Abs(status.Velocity) > 0.001)
                                throw new InvalidOperationException("插补停止后无法确认轴已停稳：" + name);
                        }
                        if (firstStopError != null)
                            throw new InvalidOperationException("插补首次停止失败，已再次停止并核查反馈。", firstStopError);
                    }
                    catch (Exception stopError)
                    {
                        release = false;
                        throw new AggregateException("插补失败且组停止未确认，轴资源保持占用。", error, stopError);
                    }
                }
                throw;
            }
            finally
            {
                if (release) lock (_sync) foreach (string name in names) _beginningAxes.Remove(name);
            }
        }

        /// <summary>等待派发或运动完成；取消及时进入组停止，不能放弃原有动作凭证。</summary>
        private static async Task AwaitWithCancellation(Task operation, CancellationToken token)
        {
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelled.TrySetResult(true)))
            {
                if (await Task.WhenAny(operation, cancelled.Task).ConfigureAwait(false) != operation)
                    token.ThrowIfCancellationRequested();
                await operation.ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
            }
        }
    }
}
