using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.Framework.Wpf.Monitoring
{
    /// <summary>保存单个逻辑轴在只读监控表格中的显示数据。</summary>
    internal sealed class AxisMonitorRow
    {
        /// <summary>当前连接卡提供的逻辑轴对象；断开连接时为空。</summary>
        public IAxis Axis { get; set; }

        /// <summary>设备流程和配置使用的逻辑轴名称。</summary>
        public string LogicalAxisName { get; set; }

        /// <summary>行来自控制器轴回退，而非已确认的设备逻辑轴映射。</summary>
        public bool IsControllerFallback { get; set; }

        /// <summary>映射到的控制卡标识和物理轴号。</summary>
        public string PhysicalAxisText { get; set; }

        /// <summary>逻辑轴位置和速度所用的工程单位。</summary>
        public string EngineeringUnit { get; set; }

        /// <summary>控制器最近一次成功返回的轴状态，用于切换语言时重绘。</summary>
        public AxisStatus LastStatus { get; set; }

        /// <summary>实际位置的显示文字，带工程单位。</summary>
        public string PositionText { get; set; }

        /// <summary>当前速度的显示文字，包含每秒工程单位。</summary>
        public string VelocityText { get; set; }

        /// <summary>当前伺服使能状态的显示文字。</summary>
        public string ServoStateText { get; set; }

        /// <summary>当前轴运动或停止状态的显示文字。</summary>
        public string MotionStateText { get; set; }

        /// <summary>当前轴是否已完成回零的显示文字。</summary>
        public string HomedStateText { get; set; }

        /// <summary>正负硬限位汇总；任一方向未确认时保留未知提示。</summary>
        public string HardLimitText { get; set; }
        /// <summary>正负软限位汇总；任一方向未确认时保留未知提示。</summary>
        public string SoftLimitText { get; set; }
        /// <summary>已确认有方向触发，用于突出显示。</summary>
        public bool HardLimitActive { get; set; }
        /// <summary>已确认软限位触发，用于突出显示。</summary>
        public bool SoftLimitActive { get; set; }

        /// <summary>当前报警状态或报警原因的显示文字。</summary>
        public string AlarmStateText { get; set; }

        /// <summary>轴状态读取结果的显示文字。</summary>
        public string ReadStateText { get; set; }

        /// <summary>最近一次状态读取的故障原因，显示为单元格提示。</summary>
        public string ReadErrorMessage { get; set; }

        /// <summary>标记当前轴状态是否读取失败。</summary>
        public bool HasReadError { get; set; }

        /// <summary>已读到轴状态，但数值无效或运动标志与速度不一致。</summary>
        public bool HasUncertainFeedback { get; set; }

        /// <summary>标记当前状态行是否对应已连接的控制卡。</summary>
        public bool IsConnected { get; set; }

        /// <summary>标记最新成功读取到的轴状态是否包含报警。</summary>
        public bool HasAlarm { get; set; }
    }
}
