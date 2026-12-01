using System.Collections.Generic;
using Newtonsoft.Json;

namespace MotionControl.TaskEngine.Machine
{
    /// <summary>一台设备的自动运行清单，任务正文仍单独保存在任务定义文件中。</summary>
    public sealed class TaskMachineConfiguration
    {
        /// <summary>配置格式版本，当前只接受 1。</summary>
        public int SchemaVersion { get; set; } = 1;
        /// <summary>设备实例标识，与保存目录一致。</summary>
        public string MachineId { get; set; }
        /// <summary>供界面显示的设备名称。</summary>
        public string Name { get; set; }
        /// <summary>修改已有清单时递增，防止静默覆盖。</summary>
        public int Revision { get; set; } = 1;
        /// <summary>可选启动初始化任务；成功后才放行各工位，暂停不重复初始化。</summary>
        public string InitializationTaskId { get; set; }
        /// <summary>本设备明确配置的共享区域、夹具等命名资源。</summary>
        public List<string> NamedResources { get; set; } = new List<string>();
        /// <summary>共用机构只组织既有工位操作与只读反馈，不建立另一套自动工位或设备控制权。</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Include)]
        public List<TaskSharedMechanismConfiguration> SharedMechanisms { get; set; } = new List<TaskSharedMechanismConfiguration>();
        /// <summary>本设备的工位列表，启动后互相独立推进。</summary>
        public List<StationTaskConfiguration> Stations { get; set; } = new List<StationTaskConfiguration>();
    }

    /// <summary>工位怎样参加自动生产，独立于它引用的任务正文。</summary>
    public sealed class StationTaskConfiguration
    {
        /// <summary>本设备内唯一的工位标识。</summary>
        public string StationId { get; set; }
        /// <summary>工位中文名称。</summary>
        public string Name { get; set; }
        /// <summary>要执行的任务定义标识。</summary>
        public string TaskId { get; set; }
        /// <summary>是否参加本次自动运行；运行清单启动后冻结。</summary>
        [JsonProperty(Required = Required.Always)]
        public bool Enabled { get; set; } = true;
        /// <summary>必须明确选择单次、独立循环或请求触发。</summary>
        [JsonProperty(Required = Required.Always)]
        public StationTaskMode Mode { get; set; }
        /// <summary>周期之间的最小轮询间隔，1–60000 毫秒，默认 20，避免空任务占满线程。</summary>
        public int CycleIntervalMs { get; set; } = 20;
        /// <summary>请求触发模式使用的 bool 变量，请求方写，必须保持到完成信号。</summary>
        public string RequestVariable { get; set; }
        /// <summary>本工位唯一写入的 bool 完成变量；请求方清请求后本工位才清完成。</summary>
        public string CompletedVariable { get; set; }
        /// <summary>同一工位按请求顺序执行多个任务时的绑定。空值沿用旧版单任务交接；首项须与上方任务及信号一致。</summary>
        public List<StationAutomaticTaskConfiguration> AutomaticTasks { get; set; }
        /// <summary>操作员手动触发的独立任务按钮；不参加自动周期，也不热更新已装载会话。</summary>
        public List<StationOperatorActionConfiguration> OperatorActions { get; set; } = new List<StationOperatorActionConfiguration>();
    }

    /// <summary>一个请求触发的自动任务及其独立完成反馈；同一工位一次只执行其中一项。</summary>
    public sealed class StationAutomaticTaskConfiguration
    {
        /// <summary>工位内稳定且唯一的绑定标识，用于保留当前请求身份。</summary>
        public string BindingId { get; set; }
        /// <summary>面向操作员显示的任务名称。</summary>
        public string Name { get; set; }
        /// <summary>任务库中的定义标识。</summary>
        public string TaskId { get; set; }
        /// <summary>请求方保持到完成反馈的布尔变量。</summary>
        public string RequestVariable { get; set; }
        /// <summary>本工位发布并在请求复归后清除的布尔变量。</summary>
        public string CompletedVariable { get; set; }
    }

    /// <summary>工位操作按钮只绑定已发布任务，具体运动和互锁由任务及设备项目定义。</summary>
    public sealed class StationOperatorActionConfiguration
    {
        /// <summary>本工位内稳定且唯一的按钮标识。</summary>
        public string ActionId { get; set; }
        /// <summary>面向操作员的按钮文字。</summary>
        public string Name { get; set; }
        /// <summary>点击时独立运行一次的任务编号。</summary>
        public string TaskId { get; set; }
    }

    /// <summary>工位的周期组织方式。</summary>
    public enum StationTaskMode
    {
        /// <summary>本次生产会话只执行一次。</summary>
        Once,
        /// <summary>各周期独立连续运行，不等待其他工位一起结束。</summary>
        Cyclic,
        /// <summary>每轮请求握手只执行一次，完成信号复归后才接受下一轮。</summary>
        OnRequest
    }
}
