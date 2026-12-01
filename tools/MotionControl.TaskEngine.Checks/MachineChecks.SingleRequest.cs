using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.TaskEngine.Checks
{
    internal static partial class MachineChecks
    {
        /// <summary>单请求工位的新动作须复核原握手，已接受运动沿原停稳收尾路径处理。</summary>
        internal static int RunSingleRequestChecks()
        {
            int failures = 0;
            foreach (string invalidation in new[] { "撤销请求", "请求未知", "完成提前置位", "读取失败" })
            {
                string captured = invalidation;
                SingleRequestCheck("新动作前" + captured, () => SingleRequestNextAction(captured), ref failures);
                SingleRequestCheck("暂停恢复前" + captured, () => SingleRequestResume(captured), ref failures);
            }
            SingleRequestCheck("正常暂停保留步骤继续", SingleRequestNormalResume, ref failures);
            SingleRequestCheck("资源排队后重新复核请求", SingleRequestAfterResourceQueue, ref failures);
            SingleRequestCheck("撤销请求不写新输出", SingleRequestOutputRefused, ref failures);
            SingleRequestCheck("已接受单运动完成后只恢复交接", EarlyRequestWithdrawal, ref failures);
            Console.WriteLine("单请求工位检查：12 组，失败 " + failures + "。未连接控制器。");
            return failures;
        }

        private static void SingleRequestCheck(string name, Func<Task> check, ref int failures)
        {
            try { check().GetAwaiter().GetResult(); Console.WriteLine("[通过] 单请求：" + name); }
            catch (Exception error) { failures++; Console.Error.WriteLine("[失败] 单请求：" + name + "\n" + error); }
            finally
            {
                foreach (var machine in Machines)
                {
                    try { Wait(machine.CloseAsync()).GetAwaiter().GetResult(); }
                    catch (Exception error) { failures++; Console.Error.WriteLine("[失败] 单请求收尾：" + error); }
                }
                Machines.Clear();
            }
        }

        private static TaskDefinition SingleRequestDefinition()
        {
            var move = TaskFixtures.Move("handover-next");
            move.Profile.Speed = 1000;
            return TaskDefinition("SingleRequest",
                new SetVariableNode { Id = "accepted", Name = "记录接收请求", VariableName = "Process.Ready",
                    Value = new TaskValueBinding { Source = TaskValueSource.Constant,
                        DataType = DeviceVariableType.Boolean, Constant = "true" } },
                new WaitInputNode { Id = "handover-wait", Name = "等待搬运让位", InputName = "PartReady", Expected = true,
                    TimeoutMs = 30000, TimeoutAlarmCodes = new List<string> { "DEMO_SENSOR_TIMEOUT" } }, move);
        }

        private static TaskMachineController SingleRequestMachine(DelayedDevice device)
        {
            var station = Station("single", "SingleRequest", StationTaskMode.OnRequest);
            station.RequestVariable = "Feed.Request";
            station.CompletedVariable = "Feed.Complete";
            var machine = new TaskMachineController(new TaskMachineConfiguration { MachineId = "Test01", Name = "单请求交接",
                Stations = new List<StationTaskConfiguration> { station } }, new[] { SingleRequestDefinition() }, device);
            Machines.Add(machine);
            return machine;
        }

        private static async Task SingleRequestNextAction(string invalidation)
        {
            var inner = Device();
            inner.SetVariable("Feed.Request", "false"); inner.SetVariable("Feed.Complete", "false");
            inner.SetVariable("Process.Ready", "false"); inner.SetInput("PartReady", false);
            var device = new DelayedDevice(inner);
            var machine = SingleRequestMachine(device);
            machine.Reset(); machine.Start();
            inner.SetVariable("Feed.Request", "true");
            await Until(() => State(machine, "single").Run?.Nodes.Any(node => node.NodeId == "handover-wait") == true,
                "前置等待未进入，不能验证新动作的握手复核。");
            InvalidateSingleRequest(inner, device, invalidation);
            inner.SetInput("PartReady", true);
            await Until(() => machine.GetSnapshot().State == TaskMachineState.Faulted,
                "单请求无效后未锁存故障。");
            await Until(() => machine.IsPauseSettlementConfirmed, "单请求故障未完成暂停收尾。");
            CheckAssert.True(inner.ReadAxis("X").AcceptedCommands == 0 && State(machine, "single").CompletedCycles == 0,
                "单请求" + invalidation + "后仍提交了下一轴动作或完成周期。");
            CheckAssert.True(machine.GetSnapshot().Faults.Any(fault => fault.Message.Contains("Feed.Request")),
                "单请求故障缺少实际请求变量名。");
        }

        private static async Task SingleRequestResume(string invalidation)
        {
            var inner = Device();
            inner.SetVariable("Feed.Request", "false"); inner.SetVariable("Feed.Complete", "false");
            inner.SetVariable("Process.Ready", "false"); inner.SetInput("PartReady", false);
            var device = new DelayedDevice(inner);
            var machine = SingleRequestMachine(device);
            machine.Reset(); machine.Start(); inner.SetVariable("Feed.Request", "true");
            await Until(() => State(machine, "single").Run?.Nodes.Any(node => node.NodeId == "handover-wait") == true,
                "未进入原请求周期。");
            await machine.PauseAsync();
            string execution = State(machine, "single").Run.Nodes.Single(node => node.NodeId == "handover-wait").ExecutionId;
            InvalidateSingleRequest(inner, device, invalidation);
            machine.Reset();
            bool refused = false;
            try { machine.Start(); }
            catch (InvalidOperationException) { refused = true; }
            CheckAssert.True(refused && machine.GetSnapshot().State == TaskMachineState.Ready
                && inner.ReadAxis("X").AcceptedCommands == 0,
                "单请求" + invalidation + "后仍给暂停周期发放继续许可。");
            CheckAssert.True(State(machine, "single").Run.Nodes.Single(node => node.NodeId == "handover-wait").ExecutionId == execution,
                "拒绝继续时丢失了原工步身份。");
        }

        private static async Task SingleRequestNormalResume()
        {
            var inner = Device();
            inner.SetVariable("Feed.Request", "true"); inner.SetVariable("Feed.Complete", "false");
            inner.SetVariable("Process.Ready", "false"); inner.SetInput("PartReady", false);
            var machine = SingleRequestMachine(new DelayedDevice(inner));
            machine.Reset(); machine.Start();
            await Until(() => State(machine, "single").Run?.Nodes.Any(node => node.NodeId == "handover-wait") == true,
                "未接受当前有效请求。");
            await machine.PauseAsync();
            string execution = State(machine, "single").Run.Nodes.Single(node => node.NodeId == "handover-wait").ExecutionId;
            machine.Reset(); machine.Start(); inner.SetInput("PartReady", true);
            await Until(() => BooleanValue(inner, "Feed.Complete") == true, "正常请求续跑未发布完成。");
            CheckAssert.True(inner.ReadAxis("X").AcceptedCommands == 1 && State(machine, "single").CompletedCycles == 1
                && State(machine, "single").Run.Nodes.Single(node => node.NodeId == "handover-wait").ExecutionId == execution,
                "正常单请求恢复重复动作、丢失步骤或少计周期。");
            inner.SetVariable("Feed.Request", "false");
            await Until(() => BooleanValue(inner, "Feed.Complete") == false, "正常请求完成未复归。");
        }

        private static void InvalidateSingleRequest(MotionControl.TaskEngine.Device.InMemory.InMemoryTaskDevice inner,
            DelayedDevice device, string invalidation)
        {
            if (invalidation == "撤销请求") inner.SetVariable("Feed.Request", "false");
            else if (invalidation == "请求未知") inner.SetVariable("Feed.Request", null);
            else if (invalidation == "完成提前置位") inner.SetVariable("Feed.Complete", "true");
            else device.FailHandshakeRead = true;
        }

        private static async Task SingleRequestAfterResourceQueue()
        {
            var inner = Device();
            inner.SetVariable("Feed.Request", "false"); inner.SetVariable("Feed.Complete", "false");
            inner.SetVariable("Inspect.Request", "false"); inner.SetVariable("Process.Ready", "false");
            var holder = TaskDefinition("Holder", new ResourceScopeNode { Id = "held-zone", Name = "搬运区域占用",
                Resources = new List<string> { "Axis:X" }, Body = Sequence("held-body", new WaitConditionNode {
                    Id = "wait-unlock", Name = "等待让位", TimeoutMs = 30000,
                    TimeoutAlarmCodes = new List<string> { "DEMO_SENSOR_TIMEOUT" }, Condition = new TaskCondition {
                        Kind = TaskConditionKind.Compare, Comparison = TaskComparison.Equal,
                        Left = new TaskValueBinding { Source = TaskValueSource.Variable, VariableName = "Inspect.Request" },
                        Right = new TaskValueBinding { Source = TaskValueSource.Constant, DataType = DeviceVariableType.Boolean, Constant = "true" } } }) });
            var move = TaskFixtures.Move("queued-motion"); move.Profile.Speed = 1000;
            var task = TaskDefinition("Queued", move);
            var request = Station("queued", "Queued", StationTaskMode.OnRequest);
            request.RequestVariable = "Feed.Request"; request.CompletedVariable = "Feed.Complete";
            var machine = Machine(inner, new[] { holder, task }, Station("holder", "Holder", StationTaskMode.Once), request);
            machine.Reset(); machine.Start();
            await Until(() => inner.ReadResources().Any(item => item.State == Resources.TaskResourceState.Held),
                "前置占用未建立。");
            inner.SetVariable("Feed.Request", "true");
            await Until(() => inner.ReadResources().Any(item => item.State == Resources.TaskResourceState.Waiting),
                "未进入实际轴资源队列。");
            inner.SetVariable("Feed.Request", "false"); inner.SetVariable("Inspect.Request", "true");
            await Until(() => machine.GetSnapshot().State == TaskMachineState.Faulted && machine.IsPauseSettlementConfirmed,
                "资源队列退出后没有拒绝过期请求。");
            CheckAssert.True(inner.ReadAxis("X").AcceptedCommands == 0 && State(machine, "queued").CompletedCycles == 0,
                "只在排队前核对请求，取得资源后仍下发过期轴命令。");
            CheckAssert.True(inner.ReadResources().Count == 0, "未下发轴命令却遗留新的资源占用。");
        }

        private static async Task SingleRequestOutputRefused()
        {
            var inner = Device();
            inner.SetVariable("Feed.Request", "true"); inner.SetVariable("Feed.Complete", "false");
            inner.SetVariable("Process.Ready", "false"); inner.SetInput("PartReady", false); inner.WriteOutput("Vacuum", false);
            var definition = SingleRequestDefinition();
            var root = (SequenceNode)definition.Root;
            root.Children[root.Children.Count - 1] = new SetOutputNode { Id = "new-output", Name = "吸取下一个物料",
                OutputName = "Vacuum", Value = true };
            var station = Station("single", definition.TaskId, StationTaskMode.OnRequest);
            station.RequestVariable = "Feed.Request"; station.CompletedVariable = "Feed.Complete";
            var machine = Machine(inner, new[] { definition }, station);
            machine.Reset(); machine.Start();
            await Until(() => State(machine, "single").Run?.Nodes.Any(node => node.NodeId == "handover-wait") == true,
                "输出检查未进入前置等待。");
            inner.SetVariable("Feed.Request", "false"); inner.SetInput("PartReady", true);
            await Until(() => machine.GetSnapshot().State == TaskMachineState.Faulted && machine.IsPauseSettlementConfirmed,
                "撤销请求没有拒绝后续输出。");
            CheckAssert.True(inner.ReadOutput("Vacuum") == false && State(machine, "single").CompletedCycles == 0,
                "请求撤销后仍写了新的生产输出。");
        }
    }
}
