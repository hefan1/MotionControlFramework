using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.DeviceScenarios.Checks
{
    /// <summary>设备差异只在此验证样例定义，不加入通用产品程序集。</summary>
    internal sealed class ScenarioDefinition
    {
        internal string Key, Name;
        internal string[] Axes;
        internal Dictionary<string, int> Inputs, Outputs;
        internal List<TaskDefinition> Tasks = new List<TaskDefinition>();
        internal List<StationTaskConfiguration> Stations = new List<StationTaskConfiguration>();
        internal List<string> BooleanVariables = new List<string>();
        internal List<string> Regions = new List<string>();
        internal string CompletedStation;
        internal int FaultOutput = 4;
        internal bool FeedbackFault;
        private int _node;

        internal static ScenarioDefinition Create(string key)
        {
            var definition = new ScenarioDefinition { Key = key,
                Inputs = new Dictionary<string, int> { { "EmergencyStop", 0 }, { "SourcePresent", 1 }, { "OutletClear", 2 } },
                Outputs = new Dictionary<string, int>() };
            switch (key)
            {
                case "gantry": definition.Gantry(); break;
                case "buffer": definition.Buffer(); break;
                case "path": definition.Path(); break;
                default: throw new ArgumentException("设备类型只支持 gantry、buffer、path。");
            }
            var prepare = new List<TaskNode>();
            // 竖直机构先回零，再建立水平机构坐标；顺序属于设备样例。
            foreach (string axis in definition.Axes.OrderByDescending(name => name.EndsWith("_Z", StringComparison.Ordinal)))
            {
                prepare.Add(new AxisCommandNode { Id = definition.Id(), Name = axis + "回零", AxisName = axis,
                    Command = TaskAxisCommand.Home, TimeoutMs = 10000 });
                prepare.Add(definition.Move(axis, 0));
            }
            definition.Tasks.Add(new TaskDefinition { TaskId = "PrepareDevice", Name = "设备回零待机",
                Root = definition.Sequence("先回零再确认待机位置", prepare.ToArray()) });
            return definition;
        }

        private void Gantry()
        {
            Name = "双轴龙门上下料"; Axes = new[] { "Gantry_X", "Gantry_Z" }; CompletedStation = "Gantry";
            Actuator("Grip", 4); Material("GripPart", 6); Regions.Add("TransferArea");
            var cycle = Sequence("等待来料并执行龙门搬运", Wait("SourcePresent", true, 10000),
                Scope("占用龙门作业区", "TransferArea", Sequence("取料、让位、放料",
                Move("Gantry_Z", 10), Output("Grip", true), Pair("Grip", true),
                Pair("GripPart", true), Move("Gantry_Z", 0),
                At("Gantry_Z", 0), Move("Gantry_X", 20),
                Move("Gantry_Z", 10), Output("Grip", false), Pair("Grip", false), Pair("GripPart", false),
                Move("Gantry_Z", 0), At("Gantry_Z", 0), Move("Gantry_X", 0))), Gap(3000));
            AddStation("Gantry", Name, cycle);
        }

        private void Buffer()
        {
            Name = "双工位缓存与分拣"; Axes = new[] { "Infeed_X", "Sort_X" }; CompletedStation = "Sort";
            Actuator("Pusher", 4); Material("BufferPart", 6); Actuator("SortGrip", 8); Material("SortPart", 10);
            Regions.Add("BufferZone");
            var load = Scope("占用缓存交接区", "BufferZone", Sequence("推料到缓存并退出",
                Move("Infeed_X", 20), Output("Pusher", true), Pair("Pusher", true), Pair("BufferPart", true),
                Output("Pusher", false), Pair("Pusher", false), Move("Infeed_X", 0), Gap()),
                new[] { "Infeed_X" }, new[] { "Pusher" });
            AddStation("Infeed", "上料推送", Sequence("等待缓存空位", Wait("SourcePresent", true, 10000),
                Pair("BufferPart", false, 30000), load));
            var pick = Scope("缓存区取料后让出区域", "BufferZone", Sequence("夹取缓存物料并退出交接区域",
                At("Infeed_X", 0), Output("SortGrip", true), Pair("SortGrip", true), Pair("SortPart", true),
                Pair("BufferPart", false), Move("Sort_X", 10), At("Sort_X", 10), Pair("SortGrip", true),
                Pair("SortPart", true), Pair("BufferPart", false)), new[] { "Sort_X" }, new[] { "SortGrip" });
            var returning = Scope("占用交接区返回取料位置", "BufferZone", Move("Sort_X", 0), new[] { "Sort_X" }, new[] { "SortGrip" });
            var sort = Scope("分拣机构持料到出口", null, Sequence("确认出料条件并完成搬运",
                Wait("OutletClear", true, 30000), Move("Sort_X", 40), Output("SortGrip", false), Pair("SortGrip", false),
                Pair("SortPart", false)), new[] { "Sort_X" }, new[] { "SortGrip" });
            AddStation("Sort", "缓存取料与分拣", Sequence("等待缓存来料", Pair("BufferPart", true, 30000), pick, sort, returning, Gap()));
        }

        private void Path()
        {
            Name = "XYZ工作台线弧加工"; Axes = new[] { "Process_X", "Process_Y", "Process_Z" }; CompletedStation = "Process";
            Inputs.Add("ToolActive", 4); Inputs.Add("InspectionComplete", 8);
            Outputs.Add("Tool", 4); Outputs.Add("InspectionTrigger", 8); Regions.Add("ProcessArea");
            FaultOutput = 8; FeedbackFault = true;
            var path = new CoordinatedPathNode { Id = Id(), Name = "直线、圆弧与空移返回", ControllerId = "Card01",
                FirstAxis = Axes[0], SecondAxis = Axes[1], StartX = 0, StartY = 0, StartTolerance = 0.05,
                TimeoutMs = 20000, Profile = Profile(), Segments = new List<TaskPathSegment> {
                    new TaskPathSegment { Kind = TaskPathSegmentKind.Linear, X = 10, Y = 0,
                        StartOutput = new TaskPathOutput { Name = "Tool", Value = true } },
                    new TaskPathSegment { Kind = TaskPathSegmentKind.Arc, X = 20, Y = 10, CenterX = 20, CenterY = 0,
                        Clockwise = true, EndOutput = new TaskPathOutput { Name = "Tool", Value = false } },
                    new TaskPathSegment { Kind = TaskPathSegmentKind.Rapid, X = 0, Y = 0 } } };
            AddStation("Process", "加工与完成确认", Scope("工作台加工区域", "ProcessArea", Sequence("加工、检测和让位",
                Wait("SourcePresent", true, 10000), At(Axes[2], 0), path,
                Move(Axes[2], 5), Output("InspectionTrigger", true), Wait("InspectionComplete", true),
                Output("InspectionTrigger", false), Wait("InspectionComplete", false), Move(Axes[2], 0), Gap())));
        }

        private void Actuator(string name, int channel)
        { Outputs.Add(name, channel); Inputs.Add(name + "Closed", channel); Inputs.Add(name + "Released", channel + 1); }
        private void Material(string name, int channel)
        { Inputs.Add(name + "Present", channel); Inputs.Add(name + "Empty", channel + 1); }
        private string Id() => "step-" + (++_node).ToString(CultureInfo.InvariantCulture);
        private static TaskMotionProfile Profile() => new TaskMotionProfile { Speed = 40, Acceleration = 400, Deceleration = 400 };
        private SequenceNode Sequence(string name, params TaskNode[] nodes) => new SequenceNode {
            Id = Id(), Name = name, TimeoutMs = 60000, Children = nodes.ToList() };
        private MoveAxisNode Move(string axis, double position) => new MoveAxisNode { Id = Id(), Name = axis + "定位至" + position,
            AxisName = axis, Mode = TaskMoveMode.Absolute, Target = Constant(position.ToString(CultureInfo.InvariantCulture), DeviceVariableType.Number),
            Profile = Profile(), TimeoutMs = 10000 };
        private SetOutputNode Output(string output, bool value) => new SetOutputNode {
            Id = Id(), Name = (value ? "开启" : "关闭") + output, OutputName = output, Value = value, TimeoutMs = 3000 };
        private WaitAxisPositionNode At(string axis, double position) => new WaitAxisPositionNode {
            Id = Id(), Name = "确认" + axis + "已让位停稳", AxisName = axis, Position = position, Tolerance = 0.05,
            TimeoutMs = 2000, TimeoutAlarmCodes = new List<string> { "SCENARIO_FEEDBACK_TIMEOUT" } };
        private WaitInputNode Wait(string input, bool expected, int timeout = 2000) => new WaitInputNode {
            Id = Id(), Name = "等待" + input + (expected ? "有效" : "释放"), InputName = input, Expected = expected,
            TimeoutMs = timeout, TimeoutAlarmCodes = new List<string> { "SCENARIO_FEEDBACK_TIMEOUT" } };
        private WaitExclusiveInputsNode Pair(string name, bool first, int timeout = 2000)
        {
            bool actuator = Outputs.ContainsKey(name);
            string firstName = name + (actuator ? "Closed" : "Present"), secondName = name + (actuator ? "Released" : "Empty");
            foreach (string variable in new[] { firstName, secondName }) if (!BooleanVariables.Contains(variable)) BooleanVariables.Add(variable);
            return new WaitExclusiveInputsNode { Id = Id(), Name = "确认" + firstName + " / " + secondName,
                FirstInputName = firstName, SecondInputName = secondName, FirstVariableName = firstName, SecondVariableName = secondName,
                RequiredFirstValue = first, TimeoutMs = timeout, TimeoutAlarmCodes = new List<string> { "SCENARIO_FEEDBACK_TIMEOUT" } };
        }
        private ResourceScopeNode Scope(string name, string region, TaskNode body, string[] axes = null, string[] outputs = null)
        {
            // 工位只占用自己的机构；共享区域在完成物料交接并退出后立即让出。
            var resources = (axes ?? Axes).Select(axis => "Axis:" + axis)
                .Concat((outputs ?? Outputs.Keys.ToArray()).Select(output => "Output:" + output)).ToList();
            if (region != null) resources.Add(region);
            return new ResourceScopeNode { Id = Id(), Name = name, Resources = resources,
                Body = body is SequenceNode ? body : Sequence(name, body),
                TimeoutMs = 90000 };
        }
        private DelayNode Gap(int milliseconds = 120) => new DelayNode { Id = Id(), Name = "等待下一周期间隔",
            Milliseconds = milliseconds, TimeoutMs = Math.Max(1000, milliseconds + 1000) };
        private void AddStation(string id, string name, TaskNode body)
        {
            Tasks.Add(new TaskDefinition { TaskId = id + "Cycle", Name = name + "循环", Root = Sequence(name + "生产循环", body) });
            Stations.Add(new StationTaskConfiguration { StationId = id, Name = name, TaskId = id + "Cycle", Enabled = true,
                Mode = StationTaskMode.Cyclic, CycleIntervalMs = 20 });
        }
        private static TaskValueBinding Constant(string value, DeviceVariableType type) => new TaskValueBinding {
            Source = TaskValueSource.Constant, DataType = type, Constant = value };
    }
}
