using System;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.Adapter.MotionCard.Googol.Gen
{
    /// <summary>固高 GEN 逻辑轴，当前提供真实反馈，未验证命令明确拒绝。</summary>
    internal sealed class GenAxis : IAxis
    {
        /// <summary>所属 GEN 控制卡。</summary>
        private readonly GenMotionCard _card;
        /// <summary>当前连接会话确认的回零结果，连接断开后由控制卡清除。</summary>
        private volatile bool _homed;
        /// <summary>停止请求版本，防止先收到停止后又发出排队中的运动。</summary>
        private long _stopGeneration;
        /// <summary>点动已请求或尚未确认停止时保持，防止轴命令接管。</summary>
        private volatile bool _jogActive;
        /// <summary>停止结果未确认时保持，阻止后续动作或断开。</summary>
        private volatile bool _stopUnconfirmed;
        /// <summary>伺服切换下发后尚未确认反馈时保留，禁止新的轴动作和断连。</summary>
        private volatile bool _servoUnconfirmed;
        /// <summary>伺服结果未确认时保留上次请求，禁止发送相反命令。</summary>
        private bool _servoRequested;
        /// <summary>串行执行停止请求并跟踪排队中的请求。</summary>
        private readonly SemaphoreSlim _stopGate = new SemaphoreSlim(1, 1);
        /// <summary>正在执行或等待执行的停止请求数。</summary>
        private int _stopPendingCount;
        /// <summary>停止未确认或还有停止请求时阻止其他动作。</summary>
        private bool StopPending { get { return _stopUnconfirmed || Volatile.Read(ref _stopPendingCount) != 0; } }

        /// <summary>核对停止版本，拒绝停止之前排队的启动命令。</summary>
        internal void EnsureNotStoppedSince(long generation)
        {
            if (Interlocked.Read(ref _stopGeneration) != generation)
                throw new OperationCanceledException("固高 GEN 轴 " + Name + " 的启动已被停止请求撤销。");
        }
        /// <summary>防止同一轴并发启动回零。</summary>
        private readonly SemaphoreSlim _homeGate = new SemaphoreSlim(1, 1);

        /// <summary>轴命令仍在执行或收尾时阻止断开。</summary>
        internal bool IsActionInFlight { get { return _homeGate.CurrentCount == 0 || _jogActive || StopPending || _servoUnconfirmed; } }

        /// <summary>断开或重新连接时清除软件会话的回零确认。</summary>
        internal void ClearHomed() { _homed = false; }
        /// <summary>轴号与反馈换算配置。</summary>
        internal GenAxisConfiguration Configuration { get; private set; }

        /// <summary>创建绑定控制卡的逻辑轴。</summary>
        internal GenAxis(GenMotionCard card, GenAxisConfiguration configuration)
        {
            _card = card;
            Configuration = configuration;
        }

        /// <summary>设备逻辑轴名称。</summary>
        public string Name { get { return Configuration.Axis.Name; } }
        /// <summary>读取 GEN 控制器反馈，不将规划器静止单独视为轴已停稳。</summary>
        public async Task<AxisStatus> ReadStatusAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (StopPending || _servoUnconfirmed) throw new InvalidOperationException("固高 GEN 轴 " + Name + " 的停止或伺服状态尚未确认。");
            AxisStatus status = await Task.Run(() => _card.ReadStatus(Configuration, _homed), token).ConfigureAwait(false);
            if (StopPending || _servoUnconfirmed) throw new InvalidOperationException("固高 GEN 轴 " + Name + " 的停止或伺服状态尚未确认。");
            return status;
        }

        /// <summary>请求伺服使能，并等待实际状态字反馈。</summary>
        public Task EnableServoAsync(CancellationToken token) { return SetServoAsync(true, token); }
        /// <summary>轴停稳后请求断使能，并等待实际状态字反馈。</summary>
        public Task DisableServoAsync(CancellationToken token) { return SetServoAsync(false, token); }

        /// <summary>发送伺服切换并在时限内复核状态，不将命令接受视为完成。</summary>
        private async Task SetServoAsync(bool enabled, CancellationToken token)
        {
            long generation = Interlocked.Read(ref _stopGeneration);
            await _homeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                EnsureNotStoppedSince(generation);
                if (_jogActive || StopPending) throw new InvalidOperationException("固高 GEN 轴 " + Name + " 尚未确认停稳。");
                if (_servoUnconfirmed && _servoRequested != enabled)
                    throw new InvalidOperationException("固高 GEN 轴 " + Name + " 前一伺服命令结果未确认，不能发送相反命令。");
                if (!_servoUnconfirmed)
                {
                    if (!enabled) _homed = false;
                    _servoRequested = enabled;
                    _servoUnconfirmed = true;
                    await Task.Run(() => _card.RequestServo(Configuration, enabled, this, generation), token).ConfigureAwait(false);
                }
                var timeout = DateTime.UtcNow.AddSeconds(10);
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    AxisStatus status = await Task.Run(() => _card.ReadStatus(Configuration), token).ConfigureAwait(false);
                    if (status.ServoEnabled == enabled) { _servoUnconfirmed = false; return; }
                    if (DateTime.UtcNow >= timeout)
                        throw new TimeoutException("固高 GEN 轴 " + Name + " 伺服状态未在规定时间内切换。");
                    await Task.Delay(50, token).ConfigureAwait(false);
                }
            }
            finally { _homeGate.Release(); }
        }
        /// <summary>下发回零并等待驱动器结果和实际停稳；取消或反馈错误时尝试安全停止。</summary>
        public async Task HomeAsync(CancellationToken token)
        {
            long generation = Interlocked.Read(ref _stopGeneration);
            await _homeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                EnsureNotStoppedSince(generation);
                if (_jogActive || StopPending || _servoUnconfirmed) throw new InvalidOperationException("固高 GEN 轴 " + Name + " 尚未确认停稳或伺服状态。");
                _homed = false;
                try
                {
                    await Task.Run(() => _card.RequestHome(Configuration, this, generation), token).ConfigureAwait(false);
                    var deadline = DateTime.UtcNow.AddMinutes(2);
                    bool observedHoming = false;
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        ushort result = await Task.Run(() => _card.ReadHomingStatus(Configuration), token).ConfigureAwait(false);
                        AxisStatus state = await Task.Run(() => _card.ReadStatus(Configuration), token).ConfigureAwait(false);
                        if (state.AlarmActive || !state.ServoEnabled)
                            throw new InvalidOperationException("固高 GEN 轴 " + Name + " 回零期间出现报警或伺服失能。");
                        if ((result & 4) != 0)
                            throw new InvalidOperationException("固高 GEN 轴 " + Name + " 驱动器回零失败，状态：" + result);
                        if ((result & 1) == 0 || !state.HasStoppedMotionFeedback()) observedHoming = true;
                        if (observedHoming && (result & 3) == 3 && state.HasStoppedMotionFeedback())
                        {
                            EnsureNotStoppedSince(generation);
                            await Task.Run(() => _card.FinishHome(Configuration), token).ConfigureAwait(false);
                            EnsureNotStoppedSince(generation);
                            _homed = true;
                            return;
                        }
                        if (DateTime.UtcNow >= deadline) throw new TimeoutException("固高 GEN 轴 " + Name + " 回零超时。");
                        await Task.Delay(20, token).ConfigureAwait(false);
                    }
                }
                catch (Exception error)
                {
                    try { await StopAsync(AxisStopMode.Controlled, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception stopError) { throw new AggregateException("固高 GEN 回零失败且停止失败。", error, stopError); }
                    throw;
                }
            }
            finally { _homeGate.Release(); }
        }
        /// <summary>用设备配置的规划器执行绝对定位并等待实际位置与停稳反馈。</summary>
        public async Task MoveAbsoluteAsync(double position, AxisMotionProfile profile, CancellationToken token)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            long generation = Interlocked.Read(ref _stopGeneration);
            await _homeGate.WaitAsync(token).ConfigureAwait(false);
            try { await MoveLockedAsync(position, profile, token, generation).ConfigureAwait(false); }
            finally { _homeGate.Release(); }
        }

        /// <summary>占用轴后读取实际起点，将相对位移转换为当前会话的绝对终点。</summary>
        public async Task MoveRelativeAsync(double distance, AxisMotionProfile profile, CancellationToken token)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (double.IsNaN(distance) || double.IsInfinity(distance)) throw new ArgumentOutOfRangeException(nameof(distance));
            long generation = Interlocked.Read(ref _stopGeneration);
            await _homeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                EnsureNotStoppedSince(generation);
                AxisStatus state = await Task.Run(() => _card.ReadStatus(Configuration, _homed), token).ConfigureAwait(false);
                await MoveLockedAsync(state.Position + distance, profile, token, generation).ConfigureAwait(false);
            }
            finally { _homeGate.Release(); }
        }

        /// <summary>发送绝对目标并等待到位，异常时请求停止且保留原错误。</summary>
        private async Task MoveLockedAsync(double target, AxisMotionProfile profile, CancellationToken token, long generation)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                EnsureNotStoppedSince(generation);
                if (_jogActive || StopPending || _servoUnconfirmed) throw new InvalidOperationException("固高 GEN 轴 " + Name + " 尚未确认停稳或伺服状态。");
                await Task.Run(() => _card.RequestMove(Configuration, _homed, target, profile, this, generation), token).ConfigureAwait(false);
                var deadline = DateTime.UtcNow.AddMinutes(2);
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    AxisStatus state = await Task.Run(() => _card.ReadStatus(Configuration, _homed), token).ConfigureAwait(false);
                    if (state.AlarmActive || !state.ServoEnabled)
                        throw new InvalidOperationException("固高 GEN 轴 " + Name + " 定位期间报警或失能。");
                    EnsureNotStoppedSince(generation);
                    if (state.HasReachedPositionFeedback(target, Configuration.Axis.PositionTolerance)
                        && await Task.Run(() => _card.IsPlannerAtTarget(Configuration, target), token).ConfigureAwait(false))
                    {
                        AxisStatus confirmed = await Task.Run(() => _card.ReadStatus(Configuration, _homed), token).ConfigureAwait(false);
                        EnsureNotStoppedSince(generation);
                        if (confirmed.HasReachedPositionFeedback(target, Configuration.Axis.PositionTolerance)
                            && confirmed.ServoEnabled && !confirmed.AlarmActive) return;
                    }
                    if (DateTime.UtcNow >= deadline) throw new TimeoutException("固高 GEN 轴 " + Name + " 定位超时。");
                    await Task.Delay(20, token).ConfigureAwait(false);
                }
            }
            catch (Exception error)
            {
                try { await StopAsync(AxisStopMode.Controlled, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception stopError) { throw new AggregateException("固高 GEN 定位失败且停止失败。", error, stopError); }
                throw;
            }
        }
        /// <summary>启动点动，显式停止前不得再次下发轴动作。</summary>
        public async Task StartJogAsync(MotionDirection direction, AxisMotionProfile profile, CancellationToken token)
        {
            if (profile == null) throw new ArgumentNullException(nameof(profile));
            if (direction != MotionDirection.Positive && direction != MotionDirection.Negative)
                throw new ArgumentOutOfRangeException(nameof(direction));
            long generation = Interlocked.Read(ref _stopGeneration);
            await _homeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                EnsureNotStoppedSince(generation);
                if (_jogActive || StopPending || _servoUnconfirmed) throw new InvalidOperationException("固高 GEN 轴 " + Name + " 尚未确认停稳或伺服状态。");
                _jogActive = true;
                try { await Task.Run(() => _card.RequestJog(Configuration, _homed, direction, profile, this, generation), token).ConfigureAwait(false); }
                catch (Exception error)
                {
                    try { await StopAsync(AxisStopMode.Controlled, CancellationToken.None).ConfigureAwait(false); }
                    catch (Exception stopError) { throw new AggregateException("固高 GEN 点动失败且停止失败。", error, stopError); }
                    throw;
                }
            }
            finally { _homeGate.Release(); }
        }
        /// <summary>停止不受调用者取消影响；使用独立时限核对实际停稳，失败时锁存未确认。</summary>
        public async Task StopAsync(AxisStopMode mode, CancellationToken token)
        {
            if (mode != AxisStopMode.Controlled)
                throw new NotSupportedException("固高 GEN 轴 " + Name + " 的立即中止方式尚未验证。");
            Interlocked.Increment(ref _stopGeneration);
            Interlocked.Increment(ref _stopPendingCount);
            _stopUnconfirmed = true;
            try
            {
                await _stopGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
                try
                {
                    // 上一个排队停止可能刚确认成功，此次调用必须重新锁存未确认状态。
                    _stopUnconfirmed = true;
                    await Task.Run(() => _card.RequestControlledStop(Configuration), CancellationToken.None).ConfigureAwait(false);
                    using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10)))
                    {
                        try
                        {
                            while (true)
                            {
                                timeout.Token.ThrowIfCancellationRequested();
                                AxisStatus state = await Task.Run(() => _card.ReadStatus(Configuration), timeout.Token).ConfigureAwait(false);
                                ushort homing = await Task.Run(() => _card.ReadHomingStatus(Configuration), timeout.Token).ConfigureAwait(false);
                                if (state.HasStoppedMotionFeedback() && (homing & 1) != 0)
                                {
                                    _jogActive = false;
                                    _stopUnconfirmed = false;
                                    return;
                                }
                                await Task.Delay(50, timeout.Token).ConfigureAwait(false);
                            }
                        }
                        catch (OperationCanceledException error) when (timeout.IsCancellationRequested)
                        {
                            throw new TimeoutException("固高 GEN 轴 " + Name + " 停止后未能确认停稳。", error);
                        }
                    }
                }
                finally { _stopGate.Release(); }
            }
            finally { Interlocked.Decrement(ref _stopPendingCount); }
        }

        /// <summary>轴停稳后复位可清除状态，重新回零前不认可旧坐标。</summary>
        public async Task ResetAlarmAsync(CancellationToken token)
        {
            await _homeGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                if (_jogActive || StopPending || _servoUnconfirmed) throw new InvalidOperationException("固高 GEN 轴 " + Name + " 尚未确认停稳或伺服状态。");
                _homed = false;
                await Task.Run(() => _card.RequestAlarmReset(Configuration), token).ConfigureAwait(false);
            }
            finally { _homeGate.Release(); }
        }
    }
}
