using System;
using System.Collections.Generic;

namespace MotionControl.Framework.Contracts.Motion
{
    /// <summary>两轴有序平面中的工程坐标，不依赖显示框架。</summary>
    public sealed class CoordinatedPlanePoint
    {
        public CoordinatedPlanePoint(double x, double y) { X = x; Y = y; }
        public double X { get; }
        public double Y { get; }
    }

    /// <summary>校验端点圆心圆弧并提供弧长及解析极值，避免只检查终点遗漏途中越限。</summary>
    public sealed class CoordinatedArcGeometry
    {
        private readonly CoordinatedPlanePoint _start, _end, _center;
        public double Radius { get; }
        public double StartAngle { get; }
        public double SignedSweep { get; }
        public double Length => Radius * Math.Abs(SignedSweep);

        public CoordinatedArcGeometry(double startX, double startY, double endX, double endY,
            double centerX, double centerY, bool clockwise)
        {
            foreach (double value in new[] { startX, startY, endX, endY, centerX, centerY })
                if (!Finite(value)) throw new ArgumentException("圆弧坐标必须为有限数。");
            _start = new CoordinatedPlanePoint(startX, startY);
            _end = new CoordinatedPlanePoint(endX, endY);
            _center = new CoordinatedPlanePoint(centerX, centerY);
            double dx = startX - centerX, dy = startY - centerY;
            Radius = Math.Sqrt(dx * dx + dy * dy);
            double ex = endX - centerX, ey = endY - centerY;
            double endRadius = Math.Sqrt(ex * ex + ey * ey);
            if (!Finite(Radius) || !Finite(endRadius) || Radius <= 1e-9
                || Math.Abs(Radius - endRadius) > Math.Max(1e-6, Radius * 1e-6)
                || Math.Abs(startX - endX) + Math.Abs(startY - endY) < 1e-9)
                throw new ArgumentException("起点、终点和圆心不构成有效非整圆圆弧。");
            StartAngle = Math.Atan2(dy, dx);
            double angle = Math.Atan2(ey, ex);
            double sweep = Positive(clockwise ? StartAngle - angle : angle - StartAngle);
            SignedSweep = clockwise ? -sweep : sweep;
            if (sweep <= 1e-12 || !Finite(Length)) throw new ArgumentException("圆弧角度或弧长无效。");
        }

        public CoordinatedPlanePoint At(double progress)
        {
            if (!Finite(progress) || progress < 0 || progress > 1) throw new ArgumentOutOfRangeException(nameof(progress));
            if (progress == 0) return _start;
            if (progress == 1) return _end;
            double angle = StartAngle + SignedSweep * progress;
            return new CoordinatedPlanePoint(_center.X + Radius * Math.Cos(angle), _center.Y + Radius * Math.Sin(angle));
        }

        /// <summary>包含起终点及经过的四个象限极值；这是完整包围范围，无离散采样误差。</summary>
        public IReadOnlyList<CoordinatedPlanePoint> CriticalPoints()
        {
            var points = new List<CoordinatedPlanePoint> { _start, _end };
            for (int i = 0; i < 4; i++)
            {
                double angle = i * Math.PI / 2;
                double distance = Positive(SignedSweep < 0 ? StartAngle - angle : angle - StartAngle);
                if (distance <= Math.Abs(SignedSweep) + 1e-12)
                    points.Add(new CoordinatedPlanePoint(_center.X + Radius * Math.Cos(angle), _center.Y + Radius * Math.Sin(angle)));
            }
            return points.AsReadOnly();
        }

        private static double Positive(double value) => (value % (2 * Math.PI) + 2 * Math.PI) % (2 * Math.PI);
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
