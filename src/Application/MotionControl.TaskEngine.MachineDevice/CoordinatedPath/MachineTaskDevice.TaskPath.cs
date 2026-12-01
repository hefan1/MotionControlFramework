using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;

namespace MotionControl.TaskEngine.MachineDevice
{
    public sealed partial class MachineTaskDevice : ITaskCoordinatedPathMotion
    {
        public bool SupportsCoordinatedPathMotion => SupportsCoordinatedMotion;

        /// <summary>正式任务已取得运行许可和整条路径资源；复用与手动页相同的轴组、DO 和停止核心。</summary>
        public Task ExecuteTaskPathAsync(CoordinatedPathNode path, TaskPathStopRequest stopRequest, CancellationToken cancellationToken)
        {
            if (stopRequest == null) throw new ArgumentNullException(nameof(stopRequest));
            if (path == null || path.Profile == null || path.Segments == null || path.Segments.Any(segment => segment == null))
                throw new ArgumentException("任务轨迹定义不完整或包含空段。");
            var request = new CoordinatedPathRequest(path.ControllerId, path.FirstAxis, path.SecondAxis,
                path.Segments.Select(segment => new CoordinatedPathSegment((CoordinatedPathSegmentKind)segment.Kind, segment.X, segment.Y,
                    segment.Relative, segment.CenterX, segment.CenterY, segment.Clockwise,
                    segment.StartOutput == null ? null : new CoordinatedPathOutput(segment.StartOutput.Name, segment.StartOutput.Value),
                    segment.EndOutput == null ? null : new CoordinatedPathOutput(segment.EndOutput.Name, segment.EndOutput.Value))),
                new AxisMotionProfile(path.Profile.Speed, path.Profile.Acceleration, path.Profile.Deceleration),
                _runtime.SafetyObservationVersion, path.StartX, path.StartY, path.StartTolerance);
            ValidateCoordinatedPathRequest(request);
            if (!_expectedSession.HasValue) throw new InvalidOperationException("任务路径需要正式绑定的设备连接。");
            return ExecuteCoordinatedPathAsync(request, null, cancellationToken, null, stopRequest);
        }
    }
}
