using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.TaskEngine.Checks
{
    /// <summary>通过设备读回验证单步授权边界，使用隔离内存设备。</summary>
    internal static partial class MachineChecks
    {
        /// <summary>验证初始化先获许可，两个工位独立，完整并行段只需要一次同级许可。</summary>
        private static async Task StepDebugIsolation()
        {
            var device = Device();
            device.WriteOutput("Vacuum", false);
            device.WriteVariable("Feed.Request", false);
            device.WriteVariable("Inspect.Request", false);
            device.WriteVariable("Unload.Request", false);
            var init = TaskDefinition("Init", new SetOutputNode { Id = "vacuum", Name = "启动真空", OutputName = "Vacuum", Value = true });
            var first = TaskDefinition("First", new ParallelGroupNode { Id = "parallel", Name = "并行段", Branches = {
                Sequence("feed-branch", DebugSet("feed", "Feed.Request")), Sequence("inspect-branch", DebugSet("inspect", "Inspect.Request")) } },
                DebugSet("unload", "Unload.Request"));
            var second = TaskDefinition("Second", new SetOutputNode { Id = "off", Name = "关闭真空", OutputName = "Vacuum", Value = false });
            var configuration = new TaskMachineConfiguration { MachineId = "Test01", Name = "单步初始化设备", InitializationTaskId = "Init", Stations = {
                Station("A", first.TaskId, StationTaskMode.Once), Station("B", second.TaskId, StationTaskMode.Once) } };
            var machine = new TaskMachineController(configuration, new[] { init, first, second }, device);
            Machines.Add(machine);
            machine.Reset();
            CheckAssert.Throws(() => machine.StartStepDebug(publish => { throw new System.InvalidOperationException("停止已登记"); }),
                "启动许可被门禁拒绝时不能进入单步模式。");
            machine.StartStepDebug();
            await Until(() => machine.GetSnapshot().Initialization?.PendingDebugStepId != null, "初始化未停在首步。");
            var snapshot = machine.GetSnapshot();
            CheckAssert.True(snapshot.IsStepDebug && !snapshot.InitializationCompleted && device.ReadOutput("Vacuum") == false
                && State(machine, "A").PendingDebugStepId == null && State(machine, "B").PendingDebugStepId == null,
                "进入调试提前执行初始化或放行了生产工位。");
            CheckAssert.Throws(() => machine.ReleaseDebugStep(snapshot.Initialization.StationId, snapshot.Initialization.PendingDebugStepId,
                publish => { throw new System.InvalidOperationException("停止已登记"); }), "停止后不能发放单步许可。");
            CheckAssert.True(machine.GetSnapshot().Initialization.PendingDebugStepId == snapshot.Initialization.PendingDebugStepId
                && device.ReadOutput("Vacuum") == false, "单步门禁拒绝后仍执行或清除了待执行步骤。");
            machine.ReleaseDebugStep(snapshot.Initialization.StationId, snapshot.Initialization.PendingDebugStepId);
            await Until(() => State(machine, "A").PendingDebugStepId != null && State(machine, "B").PendingDebugStepId != null, "初始化后未放行工位。");
            var firstStep = State(machine, "A");
            CheckAssert.True(firstStep.PendingDebugNodeId == "parallel" && device.ReadOutput("Vacuum") == true,
                "原初始化输出或并行步骤位置错误。");
            CheckAssert.Throws(() => machine.ReleaseDebugStep("B", firstStep.PendingDebugStepId), "错误工位不能跨用许可。");
            machine.ReleaseDebugStep("A", firstStep.PendingDebugStepId);
            await Until(() => State(machine, "A").PendingDebugNodeId == "unload", "并行段未完整汇合后停在下一步。");
            CheckAssert.True(BooleanValue(device, "Feed.Request") == true && BooleanValue(device, "Inspect.Request") == true
                && BooleanValue(device, "Unload.Request") == false && device.ReadOutput("Vacuum") == true,
                "并行分支遗漏、越过下一步或其他工位被意外执行。");
            machine.ReleaseDebugStep("B", State(machine, "B").PendingDebugStepId);
            await Until(() => State(machine, "B").State == StationTaskState.Completed, "选中的 B 工位未完成。");
            CheckAssert.True(device.ReadOutput("Vacuum") == false && State(machine, "A").PendingDebugNodeId == "unload",
                "执行 B 工位影响了 A 工位的等待位置。");
        }

        /// <summary>已获许可的步骤暂停后先复核请求，信号恢复后继续原动作而不重放整个工步。</summary>
        private static async Task StepDebugResumeRequest()
        {
            var device = Device();
            device.SetInput("PartReady", false);
            device.WriteVariable("Feed.Request", true);
            device.WriteVariable("Feed.Complete", false);
            device.WriteVariable("Inspect.Request", true);
            device.WriteVariable("Inspect.Complete", false);
            device.WriteOutput("Vacuum", false);
            var wait = new WaitInputNode { Id = "sensor", Name = "等待传感器", InputName = "PartReady", Expected = true,
                TimeoutMs = 2000, TimeoutAlarmCodes = new List<string> { "DEMO_SENSOR_TIMEOUT" } };
            var feed = TaskDefinition("Feed", Sequence("group", wait,
                new SetOutputNode { Id = "vacuum", Name = "开启真空", OutputName = "Vacuum", Value = true }));
            var inspect = TaskDefinition("Inspect", TaskFixtures.Delay("inspect"));
            var first = Station("A", feed.TaskId, StationTaskMode.OnRequest);
            first.RequestVariable = "Feed.Request"; first.CompletedVariable = "Feed.Complete";
            var second = Station("B", inspect.TaskId, StationTaskMode.OnRequest);
            second.RequestVariable = "Inspect.Request"; second.CompletedVariable = "Inspect.Complete";
            var machine = Machine(device, new[] { feed, inspect }, first, second);
            machine.Reset();
            machine.StartStepDebug();
            await Until(() => State(machine, "A").PendingDebugStepId != null && State(machine, "B").PendingDebugStepId != null,
                "请求工位未停在待执行步。");
            machine.ReleaseDebugStep("A", State(machine, "A").PendingDebugStepId);
            await Until(() => State(machine, "A").Run?.Nodes.Any(node => node.NodeId == "sensor" && node.State == TaskNodeState.Waiting) == true,
                "获授权的步骤未进入工艺等待。");
            string previousRun = State(machine, "A").Run.RunId;
            await machine.PauseAsync();
            device.WriteVariable("Feed.Request", false);
            device.WriteVariable("Inspect.Request", false);
            device.SetInput("PartReady", true);
            machine.Reset();
            CheckAssert.Throws(machine.ValidateStepDebugStartPrerequisites, "撤回的在途请求未被调试续跑预检拒绝。");
            CheckAssert.Throws(machine.StartStepDebug, "撤回的在途请求未被调试续跑拒绝。");
            CheckAssert.True(machine.GetSnapshot().State == TaskMachineState.Ready && device.ReadOutput("Vacuum") == false,
                "拒绝恢复时改变了模式状态或下发了后续动作。");
            device.WriteVariable("Feed.Request", true);
            machine.ValidateStepDebugStartPrerequisites();
            machine.StartStepDebug();
            await Until(() => BooleanValue(device, "Feed.Complete") == true, "请求恢复后原步骤未从原位置完成。");
            CheckAssert.True(device.ReadOutput("Vacuum") == true && State(machine, "A").Run.RunId == previousRun
                && State(machine, "B").PendingDebugNodeId == "inspect" && BooleanValue(device, "Inspect.Complete") == false,
                "恢复重开了工步、越过待授权工位，或将另一未授权工位的撤回当作续跑阻塞。");
        }

        /// <summary>验证滞留时撤回请求不能下发，循环再到相同节点时不接受旧许可。</summary>
        private static async Task StepDebugRequest()
        {
            var device = Device();
            device.WriteVariable("Feed.Request", false);
            device.WriteVariable("Feed.Complete", false);
            device.WriteOutput("Vacuum", false);
            var task = TaskDefinition("Feed", new SetOutputNode { Id = "vacuum", Name = "启动真空", OutputName = "Vacuum", Value = true });
            var station = Station("A", task.TaskId, StationTaskMode.OnRequest);
            station.RequestVariable = "Feed.Request";
            station.CompletedVariable = "Feed.Complete";
            var machine = Machine(device, new[] { task }, station);
            machine.Reset();
            machine.StartStepDebug();
            await Until(() => State(machine, "A").State == StationTaskState.WaitingRequest, "工位没有等待真实请求。");
            CheckAssert.True(State(machine, "A").PendingDebugStepId == null, "请求未有效时发放了步骤许可。");
            device.WriteVariable("Feed.Request", true);
            await Until(() => State(machine, "A").PendingDebugStepId != null, "有效请求未进入单步等待。");
            string oldId = State(machine, "A").PendingDebugStepId;
            device.WriteVariable("Feed.Request", false);
            CheckAssert.Throws(() => machine.ReleaseDebugStep("A", oldId), "撤回请求后仍接受调试执行。");
            CheckAssert.True(device.ReadOutput("Vacuum") == false && BooleanValue(device, "Feed.Complete") == false,
                "无请求单步提前写了输出或发布完成。");
            device.WriteVariable("Feed.Request", true);
            machine.ReleaseDebugStep("A", oldId);
            await Until(() => BooleanValue(device, "Feed.Complete") == true, "完成后没有按原协议发布交接。");
            device.WriteVariable("Feed.Request", false);
            await Until(() => BooleanValue(device, "Feed.Complete") == false, "没有按原协议复归交接。");
            device.WriteVariable("Feed.Request", true);
            await Until(() => State(machine, "A").PendingDebugNodeId == "vacuum", "新请求未回到相同定义节点。");
            CheckAssert.True(State(machine, "A").PendingDebugStepId != oldId, "跨周期重复使用了步骤许可。");
            CheckAssert.Throws(() => machine.ReleaseDebugStep("A", oldId), "接受了旧周期的步骤许可。");
        }

        /// <summary>等待点击时不消耗父级时限，暂停及报警沿原路径处理，停止后拒绝许可。</summary>
        private static async Task StepDebugRecovery()
        {
            var device = Device();
            device.SetInput("PartReady", false);
            device.WriteOutput("Vacuum", false);
            var wait = new WaitInputNode { Id = "wait", Name = "等待传感器", InputName = "PartReady", Expected = true,
                TimeoutMs = 80, TimeoutAlarmCodes = new List<string> { "DEMO_SENSOR_TIMEOUT" } };
            var task = TaskDefinition("Job", wait,
                new SetOutputNode { Id = "vacuum", Name = "启动真空", OutputName = "Vacuum", Value = true });
            task.Root.TimeoutMs = 220;
            var machine = Machine(device, new[] { task }, Station("A", task.TaskId, StationTaskMode.Once));
            machine.Reset();
            machine.StartStepDebug();
            await Until(() => State(machine, "A").PendingDebugStepId != null, "未等待首步授权。");
            string firstStepId = State(machine, "A").PendingDebugStepId;
            await Task.Delay(280);
            CheckAssert.True(machine.GetSnapshot().State == TaskMachineState.Running && State(machine, "A").Run.ActiveMilliseconds < 220,
                "等待点击消耗了任务活动时限。");
            await machine.PauseAsync();
            CheckAssert.Throws(() => machine.ReleaseDebugStep("A", firstStepId), "暂停时接收了步骤许可。");
            machine.Reset();
            CheckAssert.Throws(machine.Start, "在调试会话切换到了普通启动。");
            machine.StartStepDebug();
            CheckAssert.Throws(() => machine.ReleaseDebugStep("A", firstStepId), "恢复后仍接受暂停前的旧许可。");
            machine.ReleaseDebugStep("A", State(machine, "A").PendingDebugStepId);
            await Until(() => machine.GetSnapshot().State == TaskMachineState.Faulted, "运行中的步骤没有按时限报警暂停。");
            CheckAssert.True(device.ReadOutput("Vacuum") == false, "故障后下一步提前执行。");
            device.SetInput("PartReady", true);
            await Until(() => machine.IsPauseSettlementConfirmed, "调试故障的暂停收尾没有完成。");
            machine.Reset();
            machine.StartStepDebug();
            await Until(() => State(machine, "A").PendingDebugNodeId == "vacuum", "恢复原等待步后未停在下一步。");
            string nextId = State(machine, "A").PendingDebugStepId;
            await machine.AbortAsync();
            CheckAssert.True(State(machine, "A").PendingDebugStepId == null && device.ReadOutput("Vacuum") == false,
                "终止后的许可没有收尾清除。");
            CheckAssert.Throws(() => machine.ReleaseDebugStep("A", nextId), "终止后还可执行调试步骤。");
        }

        /// <summary>构造用于观察工位越步的布尔变量写入。</summary>
        private static SetVariableNode DebugSet(string id, string variable)
        {
            return new SetVariableNode { Id = id, Name = id, VariableName = variable, Value = new TaskValueBinding {
                Source = TaskValueSource.Constant, DataType = MotionControl.Framework.Contracts.Variables.DeviceVariableType.Boolean, Constant = "true" } };
        }
    }
}
