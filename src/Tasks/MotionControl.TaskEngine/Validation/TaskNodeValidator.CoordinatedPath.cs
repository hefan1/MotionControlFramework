using System;
using System.Linq;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.TaskEngine.Definitions;

namespace MotionControl.TaskEngine.Validation
{
    internal sealed partial class TaskNodeValidator
    {
        private void CheckCoordinatedPath(CoordinatedPathNode node, string path)
        {
            CheckProfile(node.Profile, node, path + ".profile");
            CheckAlarmReferences(node.TimeoutAlarmCodes, node, path + ".timeoutAlarmCodes");
            var first = FindAxis(node.FirstAxis, node, path + ".firstAxis");
            var second = FindAxis(node.SecondAxis, node, path + ".secondAxis");
            if (string.Equals(node.FirstAxis, node.SecondAxis, StringComparison.OrdinalIgnoreCase)) Error(node, path, "路径必须选择两根不同的轴。");
            if (first == null || second == null) return;
            foreach (var axis in new[] { first, second })
            {
                if (!string.Equals(axis.ControllerId, node.ControllerId, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(axis.EngineeringUnit, "mm", StringComparison.OrdinalIgnoreCase)
                    || !axis.PositionTolerance.HasValue || !FinitePathValue(axis.PositionTolerance.Value) || axis.PositionTolerance.Value <= 0
                    || !axis.MinimumPosition.HasValue || !axis.MaximumPosition.HasValue)
                    Error(node, path, "路径轴须同卡、毫米单位，并配置有效行程及到位容差：" + axis.Name);
            }
            if (!FinitePathValue(node.StartX) || !FinitePathValue(node.StartY) || !FinitePathValue(node.StartTolerance) || node.StartTolerance < 0)
            { Error(node, path + ".startTolerance", "保存起点及允许误差必须为有限数，允许误差不能为负。"); return; }
            if (node.Segments == null || node.Segments.Count < 1 || node.Segments.Count > 10000)
            { Error(node, path + ".segments", "路径必须包含 1 到 10000 段。"); return; }
            void Range(double x, double y, string itemPath)
            {
                if (!FinitePathValue(x) || !FinitePathValue(y)
                    || first.MinimumPosition.HasValue && x < first.MinimumPosition || first.MaximumPosition.HasValue && x > first.MaximumPosition
                    || second.MinimumPosition.HasValue && y < second.MinimumPosition || second.MaximumPosition.HasValue && y > second.MaximumPosition)
                    Error(node, itemPath, "路径坐标无效或超出配置行程。");
            }
            double sx = node.StartX, sy = node.StartY; Range(sx, sy, path + ".start");
            for (int i = 0; i < node.Segments.Count; i++)
            {
                var segment = node.Segments[i]; string itemPath = path + ".segments[" + i + "]";
                if (segment == null || !Enum.IsDefined(typeof(TaskPathSegmentKind), segment.Kind)) { Error(node, itemPath, "路径段类型无效。"); continue; }
                double x = segment.Relative ? sx + segment.X : segment.X, y = segment.Relative ? sy + segment.Y : segment.Y;
                Range(x, y, itemPath);
                if (segment.Kind == TaskPathSegmentKind.Arc)
                {
                    try
                    {
                        var geometry = new CoordinatedArcGeometry(sx, sy, x, y, segment.Relative ? sx + segment.CenterX : segment.CenterX,
                            segment.Relative ? sy + segment.CenterY : segment.CenterY, segment.Clockwise);
                        foreach (var point in geometry.CriticalPoints()) Range(point.X, point.Y, itemPath);
                    }
                    catch (ArgumentException error) { Error(node, itemPath, error.Message); }
                }
                foreach (var output in new[] { segment.StartOutput, segment.EndOutput })
                    if (output != null && (!ValidName(output.Name) || !_catalog.Outputs.Contains(output.Name, StringComparer.OrdinalIgnoreCase)))
                        Error(node, itemPath, "路径段输出未配置：" + output.Name);
                sx = x; sy = y;
            }
        }
        private static bool FinitePathValue(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }
}
