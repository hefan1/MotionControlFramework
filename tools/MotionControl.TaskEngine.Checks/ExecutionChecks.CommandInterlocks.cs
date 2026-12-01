using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Resources;
using MotionControl.TaskEngine.Validation;

namespace MotionControl.TaskEngine.Checks
{
    /// <summary>旧步骤确认后，设备条件仍须在实际提交命令前重新读取。</summary>
    internal static partial class ExecutionChecks
    {
        internal static int RunCommandInterlockChecks()
        {
            var checks = new Dictionary<string, Func<Task>> {
                { "定位前输入未知或无效", CommandInputChangedBeforeMove },
                { "输出前输入未知", CommandInputChangedBeforeOutput },
                { "定位前轴位置改变", CommandAxisChangedBeforeMove },
                { "范围遗漏互锁轴资源", CommandInterlockScopeMissingAxis },
                { "整组排队后重新采样输入", CommandInterlockQueueRecheck },
                { "命令互锁定义与文件往返", CommandInterlockDefinitions }
            };
            int failures = 0;
            foreach (var check in checks)
            {
                try { check.Value().GetAwaiter().GetResult(); Console.WriteLine("[通过] " + check.Key); }
                catch (Exception error) { failures++; Console.Error.WriteLine("[失败] " + check.Key + "\n" + error); }
                finally
                {
                    foreach (TaskRun run in Runs) run.Cancel();
                    try { Task.WhenAll(Runs.Select(Complete)).GetAwaiter().GetResult(); }
                    catch (Exception error) { failures++; Console.Error.WriteLine("[失败] 命令互锁收尾：" + error); }
                    Runs.Clear();
                }
            }
            return failures;
        }

        private static DelayNode BeforeCommandDelay() => new DelayNode {
            Id = "before-command", Name = "已确认条件后等待命令", Milliseconds = 300, TimeoutMs = 2000 };

        private static async Task CommandInputChangedBeforeMove()
        {
            foreach (bool? changed in new bool?[] { null, false })
            {
                var device = Device(); device.SetInput("PartReady", true);
                var move = TaskFixtures.Move(); move.CommandInterlock = InputInterlock(true);
                TaskRun run = Start(TaskFixtures.Task(Input(), BeforeCommandDelay(), move), device);
                await Until(() => HasNode(run, "before-command", TaskNodeState.Waiting), "未进入命令前等待。");
                CheckAssert.True(run.Pause(), "条件已确认后未能暂停。");
                await Until(() => run.GetSnapshot().PauseStatus == TaskPauseStatus.Confirmed,
                    "定位前暂停未完成收尾。");
                device.SetInput("PartReady", changed);
                CheckAssert.True(run.Resume(), "定位前暂停已确认，但运行未接受继续。");
                Failure(await Complete(run), "PartReady");
                CheckAssert.True(device.ReadAxis("X").AcceptedCommands == 0,
                    "输入变为" + (changed.HasValue ? "无效" : "未知") + "后仍提交定位。");
            }
        }

        private static async Task CommandInputChangedBeforeOutput()
        {
            var device = Device(); device.SetInput("PartReady", true);
            var output = Output(); output.CommandInterlock = InputInterlock(true);
            TaskRun run = Start(TaskFixtures.Task(Input(), BeforeCommandDelay(), output), device);
            await Until(() => HasNode(run, "before-command", TaskNodeState.Waiting), "输出前等待尚未开始。");
            CheckAssert.True(run.Pause(), "输出前未能暂停。");
            await Until(() => run.GetSnapshot().PauseStatus == TaskPauseStatus.Confirmed,
                "输出前暂停未完成收尾。");
            device.SetInput("PartReady", null);
            CheckAssert.True(run.Resume(), "输出前暂停已确认，但运行未接受继续。");
            Failure(await Complete(run), "PartReady");
            CheckAssert.True(device.ReadOutput("Vacuum") == null, "输入未知后仍写了输出。");
        }

        private static async Task CommandAxisChangedBeforeMove()
        {
            var device = Device(); device.ConfigureAxis("Y", 1, true, true);
            var move = TaskFixtures.Move();
            move.CommandInterlock = new TaskInterlock { Axes = new List<TaskAxisInterlock> {
                new TaskAxisInterlock { AxisName = "Y", MinimumPosition = 0, MaximumPosition = 0 } } };
            var scope = ResourceScope("guarded", new[] { "Axis:X", "Axis:Y" }, move);
            Failure(await Complete(Start(TaskFixtures.Task(scope), device)), "Y");
            CheckAssert.True(device.ReadAxis("X").AcceptedCommands == 0 && device.ReadAxis("Y").Position == 1,
                "让位轴不在指定位置仍提交动作。");
        }

        private static Task CommandInterlockScopeMissingAxis()
        {
            var move = TaskFixtures.Move();
            move.CommandInterlock = new TaskInterlock { Axes = new List<TaskAxisInterlock> {
                new TaskAxisInterlock { AxisName = "Y", MinimumPosition = 0, MaximumPosition = 0 } } };
            var definition = TaskFixtures.Task(ResourceScope("missing-guard-axis", new[] { "Axis:X" }, move));
            var issues = new TaskDefinitionValidator().Validate(definition, TaskFixtures.Catalog());
            CheckAssert.True(issues.Any(issue => issue.Severity == TaskIssueSeverity.Error
                && issue.Field.IndexOf("commandInterlock", StringComparison.OrdinalIgnoreCase) >= 0
                && issue.Message.Contains("Axis:Y")), "范围遗漏互锁轴 Y 却通过任务检查。");
            return Task.CompletedTask;
        }

        private static async Task CommandInterlockQueueRecheck()
        {
            var device = Device(); device.SetInput("PartReady", true);
            // 持有者以独立 DO 读回等待释放 Y，不用待复核的 PartReady 同时控制队列。
            var release = new WaitOutputNode { Id = "release", Name = "等待区域释放", OutputName = "Vacuum", Expected = false,
                TimeoutAlarmCodes = new List<string> { "DEMO_SENSOR_TIMEOUT" } };
            TaskRun owner = Start(TaskFixtures.Task(ResourceScope("owner", new[] { "Axis:Y" }, release)), device);
            await Until(() => HasNode(owner, "release", TaskNodeState.Waiting), "原任务未持有互锁轴。");
            var move = TaskFixtures.Move();
            move.CommandInterlock = InputInterlock(true);
            move.CommandInterlock.Axes.Add(new TaskAxisInterlock { AxisName = "Y", MinimumPosition = 0, MaximumPosition = 0 });
            TaskRun waiting = Start(TaskFixtures.Task(move), device);
            await WaitResource(device, waiting, TaskResourceState.Waiting);
            CheckAssert.True(device.ReadAxis("X").AcceptedCommands == 0,
                "互锁轴 Y 仍被占用，动作却提前提交。");
            device.SetInput("PartReady", null);
            device.WriteOutput("Vacuum", false);
            Success(await Complete(owner));
            Failure(await Complete(waiting), "PartReady");
            CheckAssert.True(device.ReadAxis("X").AcceptedCommands == 0 && device.ReadResources().Count == 0,
                "排队后输入已未知仍下发动作，或未清理自身资源申请。");
        }

        private static Task CommandInterlockDefinitions()
        {
            var move = TaskFixtures.Move(); move.CommandInterlock = InputInterlock(true);
            move.CommandInterlock.Axes.Add(new TaskAxisInterlock { AxisName = "Y", MinimumPosition = 0, MaximumPosition = 0 });
            var output = Output(); output.CommandInterlock = InputInterlock(true);
            var definition = TaskFixtures.Task(ResourceScope("guarded", new[] { "Axis:X", "Axis:Y", "Output:Vacuum" }, move, output));
            var validator = new TaskDefinitionValidator();
            CheckAssert.NoErrors(validator.Validate(definition, TaskFixtures.Catalog()));
            var restored = TaskDefinitionJson.Deserialize(TaskDefinitionJson.Serialize(definition));
            var body = (SequenceNode)((ResourceScopeNode)((SequenceNode)restored.Root).Children[0]).Body;
            CheckAssert.True(((MoveAxisNode)body.Children[0]).CommandInterlock?.Axes.Count == 1
                && ((SetOutputNode)body.Children[1]).CommandInterlock?.Inputs.Count == 1,
                "保存后命令互锁丢失。");
            move.CommandInterlock.Inputs[0].Expected = null;
            CommandGuardError(validator, definition, "未填写 DI 期望状态");
            move.CommandInterlock.Inputs[0].Expected = true;
            move.CommandInterlock.Inputs[0].InputName = "Vacuum";
            CommandGuardError(validator, definition, "把 DO 当 DI");
            move.CommandInterlock.Inputs[0].InputName = "PartReady";
            move.CommandInterlock.Axes[0].MinimumPosition = -101;
            CommandGuardError(validator, definition, "互锁轴越过行程");
            move.CommandInterlock.Axes[0].MinimumPosition = 0;
            output.CommandInterlock = new TaskInterlock();
            CommandGuardError(validator, definition, "空条件不应放行");
            return Task.CompletedTask;
        }

        private static void CommandGuardError(TaskDefinitionValidator validator, TaskDefinition definition, string description)
        {
            var issues = validator.Validate(definition, TaskFixtures.Catalog());
            CheckAssert.True(issues.Any(issue => issue.Severity == TaskIssueSeverity.Error
                && issue.Field.IndexOf("commandInterlock", StringComparison.OrdinalIgnoreCase) >= 0), description);
        }
    }
}
