using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.TaskEngine.MachineDevice
{
    /// <summary>空移沿同一轴组直线运行，仍使用显式合成速度，不隐含关闭任何夹具或工艺输出。</summary>
    public enum CoordinatedPathSegmentKind { Linear, Arc, Rapid }

    /// <summary>段边界逻辑输出事件；确认写入并读回后才能继续下一动作。</summary>
    public sealed class CoordinatedPathOutput
    {
        public CoordinatedPathOutput(string name, bool value) { Name = name; Value = value; }
        public string Name { get; }
        public bool Value { get; }
    }

    /// <summary>一段两轴路径的不可变输入；相对终点与圆心均相对该段起点。</summary>
    public sealed class CoordinatedPathSegment
    {
        public CoordinatedPathSegment(CoordinatedPathSegmentKind kind, double x, double y,
            bool relative = false, double centerX = 0, double centerY = 0, bool clockwise = false,
            CoordinatedPathOutput startOutput = null, CoordinatedPathOutput endOutput = null)
        {
            Kind = kind; X = x; Y = y; Relative = relative; CenterX = centerX; CenterY = centerY;
            Clockwise = clockwise; StartOutput = startOutput; EndOutput = endOutput;
        }
        public CoordinatedPathSegmentKind Kind { get; }
        public double X { get; }
        public double Y { get; }
        public bool Relative { get; }
        public double CenterX { get; }
        public double CenterY { get; }
        public bool Clockwise { get; }
        public CoordinatedPathOutput StartOutput { get; }
        public CoordinatedPathOutput EndOutput { get; }
    }

    /// <summary>逐段到位停稳的两轴路径；不代表控制器连续缓冲或段间速度平滑。</summary>
    public sealed class CoordinatedPathRequest
    {
        public CoordinatedPathRequest(string controllerId, string firstAxis, string secondAxis,
            IEnumerable<CoordinatedPathSegment> segments, AxisMotionProfile profile, long safetyVersion,
            double? expectedStartX = null, double? expectedStartY = null, double startTolerance = 0)
        {
            ControllerId = controllerId; FirstAxis = firstAxis; SecondAxis = secondAxis;
            Segments = (segments ?? throw new ArgumentNullException(nameof(segments))).ToList().AsReadOnly();
            Profile = profile ?? throw new ArgumentNullException(nameof(profile)); SafetyVersion = safetyVersion;
            ExpectedStartX = expectedStartX; ExpectedStartY = expectedStartY; StartTolerance = startTolerance;
        }
        public string ControllerId { get; }
        public string FirstAxis { get; }
        public string SecondAxis { get; }
        public IReadOnlyList<CoordinatedPathSegment> Segments { get; }
        public AxisMotionProfile Profile { get; }
        /// <summary>提交草稿对应的硬件与安全配置版本，变化后必须重新读取。</summary>
        public long SafetyVersion { get; }
        public double? ExpectedStartX { get; }
        public double? ExpectedStartY { get; }
        public double StartTolerance { get; }
    }

    /// <summary>来自真实命令及输出回读的进度，不用于替代动作成功凭证。</summary>
    public sealed class CoordinatedPathProgress
    {
        public CoordinatedPathProgress(int segment, int total, string message)
        { Segment = segment; Total = total; Message = message; }
        public int Segment { get; }
        public int Total { get; }
        public string Message { get; }
    }
}
