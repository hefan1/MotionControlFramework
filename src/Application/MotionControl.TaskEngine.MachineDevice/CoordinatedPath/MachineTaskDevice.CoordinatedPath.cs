using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Identity;
using MotionControl.TaskEngine.Device;

namespace MotionControl.TaskEngine.MachineDevice
{
    public sealed partial class MachineTaskDevice
    {
        /// <summary>运行时整段保留轴；任何停止未确认均不得释放给下一动作。</summary>
        private sealed class CoordinatedPathReservation
        {
            public bool RetainAxes;
            public long? IdentityVersion;
            public long SafetyVersion;
            public TaskPathStopRequest StopRequest;
        }

        /// <summary>从可信起点一次性换算后的绝对段，保留原段用于边界事件和方向。</summary>
        private sealed class ResolvedCoordinatedPathSegment
        {
            public CoordinatedPathSegment Source;
            public CoordinatedAxisTarget[] Starts;
            public CoordinatedAxisTarget[] Targets;
            public CoordinatedAxisTarget[] Centers;
        }

        /// <summary>
        /// 经正式手动任务准入执行页面路径，顶栏停止与急停可取消当前段并阻止后续段。
        /// 每段为控制器真实轴组插补，到位停稳后执行终点输出，再进入下一段；不做连续缓冲。
        /// </summary>
        public async Task RunCoordinatedPathAsync(CoordinatedPathRequest request, long identityVersion,
            CancellationToken cancellationToken, IProgress<CoordinatedPathProgress> progress = null)
        {
            ValidateCoordinatedPathRequest(request);
            if (!_expectedSession.HasValue) throw new InvalidOperationException("路径必须使用正式连接绑定的任务设备。");
            using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                Task execution = null;
                await _runtime.RunTaskOperatorActionAsync(_expectedSession.Value, this,
                    async (publish, token) =>
                    {
                        // 许可锁内只登记后台任务；同步返回 Task 的厂商读取也不能阻塞停止登记。
                        publish(() => execution = Task.Run(() => ExecuteCoordinatedPathAsync(request, identityVersion, cancel.Token, progress)));
                        await execution.ConfigureAwait(false);
                        return true;
                    }, async () =>
                    {
                        cancel.Cancel();
                        Task current = Volatile.Read(ref execution);
                        if (current != null)
                        {
                            try { await current.ConfigureAwait(false); }
                            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
                        }
                    }, identityVersion, cancellationToken).ConfigureAwait(false);
            }
        }

        /// <summary>验证编辑能力及静态输入；不访问设备、不发出 IO 或运动。</summary>
        public void ValidateCoordinatedPathRequest(CoordinatedPathRequest request)
        {
            if (request == null) throw new ArgumentNullException(nameof(request));
            if (!SupportsCoordinatedMotion) throw new NotSupportedException("当前设备未启用经验证的插补与组停止能力。");
            string[] names = { request.FirstAxis, request.SecondAxis };
            if (names.Any(string.IsNullOrWhiteSpace) || string.Equals(names[0], names[1], StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("路径必须选择两根不同的逻辑轴。");
            if (request.Segments.Count == 0 || request.Segments.Count > 10000)
                throw new ArgumentException("路径段数必须在 1 到 10000 之间。");
            if (request.ExpectedStartX.HasValue != request.ExpectedStartY.HasValue || !FinitePathNumber(request.StartTolerance) || request.StartTolerance < 0
                || request.ExpectedStartX.HasValue && (!FinitePathNumber(request.ExpectedStartX.Value) || !FinitePathNumber(request.ExpectedStartY.Value)))
                throw new ArgumentException("保存起点及允许误差无效。");
            IMotionCard owner = FindCoordinatedCard(names);
            if (!string.Equals(owner.ControllerId, request.ControllerId, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("路径控制器与所选轴的实际归属不一致。");
            foreach (var segment in request.Segments)
            {
                if (segment == null || !Enum.IsDefined(typeof(CoordinatedPathSegmentKind), segment.Kind)
                    || !FinitePathNumber(segment.X) || !FinitePathNumber(segment.Y))
                    throw new ArgumentException("路径段类型或终点无效。");
                if (segment.Kind == CoordinatedPathSegmentKind.Arc)
                {
                    if (!(owner is ICoordinatedArcMotionCard))
                        throw new NotSupportedException("控制器未接入圆弧插补与组停止；请选择直线或更换已验证的控制器。");
                    if (!FinitePathNumber(segment.CenterX) || !FinitePathNumber(segment.CenterY)) throw new ArgumentException("圆心坐标无效。");
                }
                foreach (var output in new[] { segment.StartOutput, segment.EndOutput })
                    if (output != null && (string.IsNullOrWhiteSpace(output.Name) || !Catalog.Outputs.Contains(output.Name, StringComparer.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("段输出未配置，请重新选择逻辑输出：" + output.Name);
            }
        }

        private async Task ExecuteCoordinatedPathAsync(CoordinatedPathRequest request, long? identityVersion,
            CancellationToken token, IProgress<CoordinatedPathProgress> progress, TaskPathStopRequest stopRequest = null)
        {
            string[] names = { request.FirstAxis, request.SecondAxis };
            var reservation = new CoordinatedPathReservation { IdentityVersion = identityVersion, SafetyVersion = request.SafetyVersion, StopRequest = stopRequest };
            lock (_sync)
            {
                EnsureBoundDeviceAvailable();
                RemoveSettledMoves();
                if (names.Any(name => _beginningAxes.Contains(name) || _unsettledMoves.Any(move => string.Equals(move.AxisName, name, StringComparison.OrdinalIgnoreCase))))
                    throw new InvalidOperationException("路径轴已有动作或停止尚未完成收尾。");
                foreach (string name in names) _beginningAxes.Add(name);
            }
            try
            {
                EnsurePathCurrent(reservation, token);
                var start = new double[2];
                for (int i = 0; i < 2; i++)
                {
                    AxisStatus status = await _motionCards.GetAxis(names[i]).ReadStatusAsync(token).ConfigureAwait(false);
                    RequireCoordinatedAxisReady(names[i], status);
                    start[i] = status.Position;
                }
                if (request.ExpectedStartX.HasValue && (Math.Abs(start[0] - request.ExpectedStartX.Value) > request.StartTolerance
                    || Math.Abs(start[1] - request.ExpectedStartY.Value) > request.StartTolerance))
                    throw new InvalidOperationException("当前位置不在保存轨迹的起点允许误差内，未发出运动或输出；请手动核对起点。");
                // 全部几何、途中行程和输出引用先校验；后段错误不得在前段运动或起点输出后才被发现。
                var resolved = new List<ResolvedCoordinatedPathSegment>();
                foreach (var segment in request.Segments)
                {
                    double x = segment.Relative ? start[0] + segment.X : segment.X;
                    double y = segment.Relative ? start[1] + segment.Y : segment.Y;
                    var targets = new[] { new CoordinatedAxisTarget(names[0], x), new CoordinatedAxisTarget(names[1], y) };
                    foreach (var target in targets) CheckTravel(target.AxisName, target.Position);
                    CoordinatedAxisTarget[] centers = null;
                    if (segment.Kind == CoordinatedPathSegmentKind.Arc)
                    {
                        double cx = segment.Relative ? start[0] + segment.CenterX : segment.CenterX;
                        double cy = segment.Relative ? start[1] + segment.CenterY : segment.CenterY;
                        var geometry = new CoordinatedArcGeometry(start[0], start[1], x, y, cx, cy, segment.Clockwise);
                        foreach (var point in geometry.CriticalPoints()) { CheckTravel(names[0], point.X); CheckTravel(names[1], point.Y); }
                        centers = new[] { new CoordinatedAxisTarget(names[0], cx), new CoordinatedAxisTarget(names[1], cy) };
                    }
                    resolved.Add(new ResolvedCoordinatedPathSegment { Source = segment, Targets = targets, Centers = centers,
                        Starts = new[] { new CoordinatedAxisTarget(names[0], start[0]), new CoordinatedAxisTarget(names[1], start[1]) } });
                    start[0] = x; start[1] = y;
                }
                for (int i = 0; i < resolved.Count; i++)
                {
                    var item = resolved[i];
                    EnsurePathCurrent(reservation, token);
                    await ApplyPathOutputAsync(item.Source.StartOutput, item.Starts, i + 1, request.Segments.Count, "起点", reservation, token, progress).ConfigureAwait(false);
                    progress?.Report(new CoordinatedPathProgress(i + 1, resolved.Count, "轴组插补中；等待本段到位停稳。"));
                    await ExecuteCoordinatedSegmentAsync(item.Targets, request.Profile, token, item.Centers, item.Source.Clockwise, reservation).ConfigureAwait(false);
                    EnsurePathCurrent(reservation, token);
                    await ApplyPathOutputAsync(item.Source.EndOutput, item.Targets, i + 1, resolved.Count, "终点", reservation, token, progress).ConfigureAwait(false);
                    progress?.Report(new CoordinatedPathProgress(i + 1, resolved.Count, "本段到位停稳已确认。"));
                }
            }
            finally
            {
                if (!reservation.RetainAxes) lock (_sync) foreach (string name in names) _beginningAxes.Remove(name);
            }
        }

        private void EnsurePathCurrent(CoordinatedPathReservation reservation, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (reservation.StopRequest?.IsRequested == true)
                throw new OperationCanceledException("路径停止请求已受理，拒绝后续段和边界输出。");
            _runtime.EnsureTaskDeviceBinding(_expectedSession, this);
            if (reservation.IdentityVersion.HasValue) _runtime.EnsureOperatorPermission(reservation.IdentityVersion.Value, IdentityPermission.Run);
            if (reservation.SafetyVersion < 0 || _runtime.SafetyObservationVersion != reservation.SafetyVersion)
                throw new InvalidOperationException("路径对应的硬件或安全配置已变化，请重新读取并核对路径。");
        }

        private async Task ApplyPathOutputAsync(CoordinatedPathOutput output, IReadOnlyList<CoordinatedAxisTarget> boundaryPositions,
            int segment, int total, string boundary,
            CoordinatedPathReservation reservation, CancellationToken token, IProgress<CoordinatedPathProgress> progress)
        {
            if (output == null) return;
            EnsurePathCurrent(reservation, token);
            long safety = await _runtime.SampleTaskMotionSafetyAsync(_expectedSession, this, token).ConfigureAwait(false);
            // 边界输出属于路径动作：上一段的历史到位结论不能替代本次输出前的轴组反馈。
            foreach (var target in boundaryPositions)
            {
                AxisStatus status = await _motionCards.GetAxis(target.AxisName).ReadStatusAsync(token).ConfigureAwait(false);
                RequireCoordinatedAxisReady(target.AxisName, status);
                if (!status.HasReachedPositionFeedback(target.Position, Catalog.Axes[target.AxisName].PositionTolerance.Value))
                    throw new InvalidOperationException("第 " + segment + " 段" + boundary + "轴未在路径边界到位，已拒绝输出：" + target.AxisName);
            }
            Task write = null;
            bool issued = false;
            try
            {
                write = _runtime.BeginTaskDeviceCommand(() =>
                {
                    EnsurePathCurrent(reservation, token);
                    if (_runtime.SafetyObservationVersion != safety || _runtime.AlarmService.HasLatchedStopAlarm)
                        throw new InvalidOperationException("段输出前安全许可变化，已拒绝写入。");
                    issued = true;
                    Task command = _logicalIo.WriteOutputAsync(output.Name, output.Value, CancellationToken.None);
                    if (command == null) throw new InvalidOperationException("段输出没有返回实际写入凭证：" + output.Name);
                    lock (_sync) _pendingOutputWrites.Add(command);
                    return command;
                }, _expectedSession, this);
                // 输出一经下发必须等待原始写入结算，取消不能让在途输出跨入下一动作。
                await write.ConfigureAwait(false);
                EnsurePathCurrent(reservation, token);
                bool? value = await _logicalIo.ReadOutputAsync(output.Name, token).ConfigureAwait(false);
                EnsurePathCurrent(reservation, token);
                if (!value.HasValue || value.Value != output.Value)
                    throw new InvalidOperationException("段输出写入后回读未确认：" + output.Name + "；请核查实际输出，未自动改变其他输出。");
                progress?.Report(new CoordinatedPathProgress(segment, total, boundary + "输出已写入并回读：" + output.Name + " " + (output.Value ? "ON" : "OFF")));
            }
            catch
            {
                if (issued) lock (_sync) _unconfirmedOutputs.Add(output.Name);
                throw;
            }
            finally { if (write != null && write.IsCompleted) lock (_sync) _pendingOutputWrites.Remove(write); }
        }

        private static bool FinitePathNumber(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
