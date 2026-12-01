using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Adapter.MotionCard.Virtual;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.CoordinatedPath.Checks
{
    /// <summary>仅使路径的首次前置读取同步等待；全部轴运动、反馈和停止仍交给正式 Virtual 适配器。</summary>
    internal sealed class BlockingFeedbackCard : IMotionCard, ICoordinatedMotionCard, ICoordinatedArcMotionCard
    {
        private readonly VirtualMotionCard _card;
        private readonly IReadOnlyCollection<IAxis> _axes;
        private readonly TaskCompletionSource<bool> _entered = NewSignal();
        private readonly TaskCompletionSource<bool> _release = NewSignal();
        private readonly TaskCompletionSource<bool> _stop = NewSignal();
        private int _reads;
        private bool _armed;
        internal BlockingFeedbackCard(VirtualMotionCard card)
        { _card = card; _axes = card.Axes.Select(axis => (IAxis)new Axis(this, axis)).ToList().AsReadOnly(); }
        internal void Arm() { _reads = 0; _armed = true; }
        internal Task Entered => _entered.Task;
        internal Task StopIssued => _stop.Task;
        internal void Release() => _release.TrySetResult(true);
        private static TaskCompletionSource<bool> NewSignal() => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        public string ControllerId => _card.ControllerId;
        public bool IsConnected => _card.IsConnected;
        public IReadOnlyCollection<IAxis> Axes => _axes;
        public Task ConnectAsync(CancellationToken token) => _card.ConnectAsync(token);
        public Task DisconnectAsync(CancellationToken token) => _card.DisconnectAsync(token);
        public ICoordinatedMotionOperation BeginLinearAbsolute(string id, IReadOnlyList<CoordinatedAxisTarget> targets, AxisMotionProfile profile)
            => _card.BeginLinearAbsolute(id, targets, profile);
        public ICoordinatedMotionOperation BeginArcAbsolute(string id, IReadOnlyList<CoordinatedAxisTarget> targets, IReadOnlyList<CoordinatedAxisTarget> centers, bool clockwise, AxisMotionProfile profile)
            => _card.BeginArcAbsolute(id, targets, centers, clockwise, profile);

        private sealed class Axis : IAxis
        {
            private readonly BlockingFeedbackCard _owner;
            private readonly IAxis _axis;
            internal Axis(BlockingFeedbackCard owner, IAxis axis) { _owner = owner; _axis = axis; }
            public string Name => _axis.Name;
            public Task<AxisStatus> ReadStatusAsync(CancellationToken token)
            {
                // Runtime 的准入先读取 X 一次；第二次是路径许可发布后的首次读取。
                if (_owner._armed && Name == "X" && Interlocked.Increment(ref _owner._reads) == 2)
                { _owner._entered.TrySetResult(true); _owner._release.Task.GetAwaiter().GetResult(); }
                return _axis.ReadStatusAsync(token);
            }
            public Task EnableServoAsync(CancellationToken token) => _axis.EnableServoAsync(token);
            public Task DisableServoAsync(CancellationToken token) => _axis.DisableServoAsync(token);
            public Task HomeAsync(CancellationToken token) => _axis.HomeAsync(token);
            public Task MoveAbsoluteAsync(double value, AxisMotionProfile profile, CancellationToken token) => _axis.MoveAbsoluteAsync(value, profile, token);
            public Task MoveRelativeAsync(double value, AxisMotionProfile profile, CancellationToken token) => _axis.MoveRelativeAsync(value, profile, token);
            public Task StartJogAsync(MotionDirection direction, AxisMotionProfile profile, CancellationToken token) => _axis.StartJogAsync(direction, profile, token);
            public Task StopAsync(AxisStopMode mode, CancellationToken token) { _owner._stop.TrySetResult(true); return _axis.StopAsync(mode, token); }
            public Task ResetAlarmAsync(CancellationToken token) => _axis.ResetAlarmAsync(token);
        }
    }
}
