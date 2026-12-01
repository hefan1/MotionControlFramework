using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;

namespace MotionControl.TaskEngine.Machine
{
    /// <summary>设备内共用机构的关联清单；动作引用现有工位按钮，执行仍使用该工位的任务作用域。</summary>
    public sealed class TaskSharedMechanismConfiguration
    {
        public string Id { get; set; }
        public string Name { get; set; }
        [JsonProperty(NullValueHandling = NullValueHandling.Include)]
        public List<string> StationIds { get; set; } = new List<string>();
        [JsonProperty(NullValueHandling = NullValueHandling.Include)]
        public List<string> AxisNames { get; set; } = new List<string>();
        [JsonProperty(NullValueHandling = NullValueHandling.Include)]
        public List<string> InputNames { get; set; } = new List<string>();
        [JsonProperty(NullValueHandling = NullValueHandling.Include)]
        public List<string> OutputNames { get; set; } = new List<string>();
        [JsonProperty(NullValueHandling = NullValueHandling.Include)]
        public List<string> PreparationIds { get; set; } = new List<string>();
        /// <summary>仅展示已有资源；占用与释放仍由绑定任务中的 ResourceScope 执行。</summary>
        [JsonProperty(NullValueHandling = NullValueHandling.Include)]
        public List<string> ResourceNames { get; set; } = new List<string>();
        [JsonProperty(NullValueHandling = NullValueHandling.Include)]
        public List<TaskSharedMechanismAction> Actions { get; set; } = new List<TaskSharedMechanismAction>();
        [JsonProperty(NullValueHandling = NullValueHandling.Include)]
        public List<TaskSharedMechanismTeachPoint> TeachPoints { get; set; } = new List<TaskSharedMechanismTeachPoint>();

        internal TaskSharedMechanismConfiguration Copy() => new TaskSharedMechanismConfiguration
        {
            Id = Id, Name = Name, StationIds = new List<string>(StationIds), AxisNames = new List<string>(AxisNames),
            InputNames = new List<string>(InputNames), OutputNames = new List<string>(OutputNames),
            PreparationIds = new List<string>(PreparationIds), ResourceNames = new List<string>(ResourceNames),
            Actions = Actions.Select(action => new TaskSharedMechanismAction { StationId = action.StationId, ActionId = action.ActionId }).ToList(),
            TeachPoints = TeachPoints.Select(point => new TaskSharedMechanismTeachPoint { AxisName = point.AxisName, PointId = point.PointId }).ToList()
        };
    }

    /// <summary>明确引用已发布的工位操作；不重复保存任务正文，也不使用隐含设备级变量作用域。</summary>
    public sealed class TaskSharedMechanismAction
    {
        public string StationId { get; set; }
        public string ActionId { get; set; }
    }

    /// <summary>已有示教点的明确引用；机构清单不复制坐标，不提供绕过轴操作准入的运动入口。</summary>
    public sealed class TaskSharedMechanismTeachPoint
    {
        public string AxisName { get; set; }
        public string PointId { get; set; }
    }
}
