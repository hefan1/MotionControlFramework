using System.Collections.Generic;

namespace MotionControl.TaskEngine.Definitions
{
    /// <summary>逐段到位停稳的同卡两轴路径；中断后不得自动重放已有运动或输出。</summary>
    public sealed class CoordinatedPathNode : TaskNode
    {
        public override string Kind => "CoordinatedPath";
        public string ControllerId { get; set; }
        public string FirstAxis { get; set; }
        public string SecondAxis { get; set; }
        /// <summary>保存时确认的工程起点，运行只核对，不自动移动到此处。</summary>
        public double StartX { get; set; }
        public double StartY { get; set; }
        /// <summary>各轴相对保存起点的最大允许偏差，单位 mm；零表示精确核对。</summary>
        public double StartTolerance { get; set; }
        public TaskMotionProfile Profile { get; set; }
        public List<TaskPathSegment> Segments { get; set; } = new List<TaskPathSegment>();
        public List<string> TimeoutAlarmCodes { get; set; } = new List<string>();

        /// <summary>整条路径持有的轴和边界输出，调用方按不区分大小写去重。</summary>
        public IEnumerable<string> ResourceNames()
        {
            yield return "Axis:" + FirstAxis; yield return "Axis:" + SecondAxis;
            if (Segments == null) yield break;
            foreach (var segment in Segments)
            {
                if (segment?.StartOutput != null) yield return "Output:" + segment.StartOutput.Name;
                if (segment?.EndOutput != null) yield return "Output:" + segment.EndOutput.Name;
            }
        }
    }

    public enum TaskPathSegmentKind { Linear, Arc, Rapid }

    /// <summary>路径原始工程参数；相对坐标的终点及圆心均以该段起点为基准。</summary>
    public sealed class TaskPathSegment
    {
        public TaskPathSegmentKind Kind { get; set; }
        public bool Relative { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double CenterX { get; set; }
        public double CenterY { get; set; }
        public bool Clockwise { get; set; }
        public TaskPathOutput StartOutput { get; set; }
        public TaskPathOutput EndOutput { get; set; }
    }

    /// <summary>段起点或已停稳终点的逻辑输出事件，不隐含物理通道或安全电平。</summary>
    public sealed class TaskPathOutput
    {
        public string Name { get; set; }
        public bool Value { get; set; }
    }
}
