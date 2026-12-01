using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.TaskEngine.Checks
{
    /// <summary>同一工位多个请求任务的配置与握手检查，使用内存设备。</summary>
    internal static partial class MachineChecks
    {
        internal static int RunMultiRequestChecks()
        {
            int failures = 0;
            MultiRequestCheck("多请求配置的引用和信号校验", MultiRequestConfiguration, ref failures);
            MultiRequestCheck("同工位两请求分别执行与复归", MultiRequestDispatch, ref failures);
            MultiRequestCheck("首次启动拒绝遗留高电平请求", MultiRequestRejectsStaleInitialRequest, ref failures);
            MultiRequestCheck("暂停恢复保留第二任务身份", MultiRequestResumeKeepsBinding, ref failures);
            MultiRequestCheck("运行中撤销请求禁止第二动作", MultiRequestWithdrawalStopsNextAction, ref failures);
            MultiRequestCheck("第二任务运行时首项完成独立复归", OtherCompletionClearsWhileTaskRuns, ref failures);
            MultiRequestCheck("任务不能直接写多请求完成变量", MultiRequestCompletedWriteRejected, ref failures);
            Console.WriteLine("多请求工位检查：7 组，失败 " + failures + "。未连接控制器。");
            return failures;
        }

        private static void MultiRequestCheck(string name, Func<Task> check, ref int failures)
        {
            try { check().GetAwaiter().GetResult(); Console.WriteLine("[通过] " + name); }
            catch (Exception error) { failures++; Console.Error.WriteLine("[失败] " + name + "\n" + error); }
            finally
            {
                foreach (var machine in Machines)
                {
                    try { Wait(machine.CloseAsync()).GetAwaiter().GetResult(); }
                    catch (Exception error) { failures++; Console.Error.WriteLine("[失败] 多请求工位收尾：" + error); }
                }
                Machines.Clear();
            }
        }

        private static Task MultiRequestConfiguration()
        {
            var device = Device();
            var definitions = MultiRequestDefinitions();
            var station = MultiRequestStation();
            var configuration = new TaskMachineConfiguration { MachineId = "Test01", Name = "双请求检查",
                Stations = new List<StationTaskConfiguration> { station } };
            var errors = TaskMachineConfigurationValidator.Validate(configuration, definitions, device.Catalog);
            CheckAssert.True(errors.Count == 0, "合法的双请求工位被拒绝：" + string.Join("；", errors));

            station.AutomaticTasks[1].CompletedVariable = "Feed.Complete";
            CheckAssert.True(TaskMachineConfigurationValidator.Validate(configuration, definitions, device.Catalog)
                .Any(error => error.Contains("重复") || error.Contains("共用")), "两个绑定共用完成信号未被拒绝。");
            station.AutomaticTasks[1].CompletedVariable = "Inspect.Complete";
            station.AutomaticTasks[1].TaskId = "Missing";
            CheckAssert.True(TaskMachineConfigurationValidator.Validate(configuration, definitions, device.Catalog)
                .Any(error => error.Contains("任务未加载")), "第二个绑定引用缺失任务未被拒绝。");
            station.AutomaticTasks[1].TaskId = "TaskB";
            station.AutomaticTasks[0].TaskId = "TaskB";
            CheckAssert.True(TaskMachineConfigurationValidator.Validate(configuration, definitions, device.Catalog)
                .Any(error => error.Contains("首") || error.Contains("一致")), "首项与旧工位任务字段不一致未被拒绝。");
            station.AutomaticTasks[0].TaskId = "TaskA";
            station.Mode = StationTaskMode.Once;
            station.RequestVariable = null; station.CompletedVariable = null;
            CheckAssert.True(TaskMachineConfigurationValidator.Validate(configuration, definitions, device.Catalog)
                .Any(error => error.Contains("请求") || error.Contains("OnRequest")), "非请求触发工位配置多个自动任务未被拒绝。");
            return Task.CompletedTask;
        }

        private static async Task MultiRequestDispatch()
        {
            var device = Device();
            foreach (string name in new[] { "Feed.Request", "Feed.Complete", "Inspect.Request", "Inspect.Complete" })
                device.SetVariable(name, "false");
            device.SetVariable("Process.Ready", "false");
            device.SetVariable("Product.Count", "0");
            var machine = Machine(device, MultiRequestDefinitions(), MultiRequestStation());
            machine.Reset(); machine.Start();
            device.SetVariable("Feed.Request", "true");
            device.SetVariable("Inspect.Request", "true");
            await Until(() => BooleanValue(device, "Feed.Complete") == true, "首项请求没有发布自己的完成信号。");
            CheckAssert.True(BooleanValue(device, "Process.Ready") == true, "首项完成信号出现但对应任务未执行。");
            await Until(() => BooleanValue(device, "Inspect.Complete") == true,
                "首项请求仍为 true 时，第二项没有执行并发布独立完成信号。");
            CheckAssert.True(Value(device, "Product.Count") == "2" && State(machine, "station").CompletedCycles >= 2,
                "第二项完成信号出现但对应任务未执行，或工位没有记录两次执行。");
            CheckAssert.True(BooleanValue(device, "Feed.Complete") == true,
                "执行第二项时提前清除了尚未撤销的首项完成信号。");
            device.SetVariable("Feed.Request", "false");
            device.SetVariable("Inspect.Request", "false");
            await Until(() => BooleanValue(device, "Feed.Complete") == false
                && BooleanValue(device, "Inspect.Complete") == false, "双请求完成信号没有分别复归。");
        }

        private static async Task MultiRequestRejectsStaleInitialRequest()
        {
            var device = Device();
            foreach (string name in new[] { "Feed.Request", "Feed.Complete", "Inspect.Request", "Inspect.Complete" })
                device.SetVariable(name, "false");
            var machine = Machine(device, MultiRequestDefinitions(), MultiRequestStation());
            machine.Reset();
            device.SetVariable("Feed.Request", "true");
            CheckAssert.Throws(machine.Start, "首次启动接受了旧会话遗留的高电平请求。");
            CheckAssert.True(machine.GetSnapshot().State != TaskMachineState.Running
                && BooleanValue(device, "Feed.Complete") == false, "拒绝旧请求后仍运行或误发完成反馈。");
            device.SetVariable("Feed.Request", "false");
            machine.Start();
            device.SetVariable("Inspect.Request", "true");
            await Until(() => BooleanValue(device, "Inspect.Complete") == true,
                "旧请求复归后启动新会话，第二自动任务未能执行。");
            CheckAssert.True(BooleanValue(device, "Feed.Complete") == false,
                "旧会话高电平请求在新会话里被补执行。");
            device.SetVariable("Inspect.Request", "false");
            await Until(() => BooleanValue(device, "Inspect.Complete") == false,
                "新会话完成反馈未复归。");
        }

        private static async Task MultiRequestResumeKeepsBinding()
        {
            var device = Device();
            foreach (string name in new[] { "Feed.Request", "Feed.Complete", "Inspect.Request", "Inspect.Complete" })
                device.SetVariable(name, "false");
            device.SetVariable("Process.Ready", "false");
            device.SetVariable("Product.Count", "0");
            device.SetInput("PartReady", false);
            var definitions = new[]
            {
                MultiRequestDefinitions()[0],
                TaskDefinition("TaskB", new WaitInputNode { Id = "wait-b", Name = "等待第二任务输入",
                    InputName = "PartReady", Expected = true, TimeoutMs = 30000,
                    TimeoutAlarmCodes = new List<string> { "DEMO_SENSOR_TIMEOUT" } },
                    new SetVariableNode { Id = "mark-b", Name = "执行任务 B", VariableName = "Product.Count",
                        Value = new TaskValueBinding { Source = TaskValueSource.Constant,
                            DataType = DeviceVariableType.UInt32, Constant = "2" } })
            };
            var machine = Machine(device, definitions, MultiRequestStation());
            machine.Reset(); machine.Start();
            device.SetVariable("Inspect.Request", "true");
            await Until(() => State(machine, "station").Run?.TaskId == "TaskB",
                "第二自动任务未开始，无法验证暂停身份。");
            await machine.PauseAsync();
            CheckAssert.True(State(machine, "station").ActiveBindingId == "B"
                && State(machine, "station").ActiveTaskId == "TaskB", "暂停时丢失当前第二任务身份。");
            machine.Reset(); machine.Start();
            device.SetInput("PartReady", true);
            await Until(() => BooleanValue(device, "Inspect.Complete") == true,
                "暂停恢复后第二自动任务未完成。");
            CheckAssert.True(Value(device, "Product.Count") == "2"
                && BooleanValue(device, "Process.Ready") == false
                && BooleanValue(device, "Feed.Complete") == false,
                "暂停恢复改跑第一任务，或第二任务的已授权步骤没有续跑。");
            device.SetVariable("Inspect.Request", "false");
            await Until(() => BooleanValue(device, "Inspect.Complete") == false,
                "恢复后的第二任务完成反馈未复归。");
        }

        private static async Task MultiRequestWithdrawalStopsNextAction()
        {
            var device = Device();
            foreach (string name in new[] { "Feed.Request", "Feed.Complete", "Inspect.Request", "Inspect.Complete" })
                device.SetVariable(name, "false");
            device.SetVariable("Process.Ready", "false");
            device.SetVariable("Product.Count", "0");
            var second = TaskDefinition("TaskB",
                new SetVariableNode { Id = "first-action", Name = "第一动作", VariableName = "Process.Ready",
                    Value = new TaskValueBinding { Source = TaskValueSource.Constant,
                        DataType = DeviceVariableType.Boolean, Constant = "true" } },
                new DelayNode { Id = "between-actions", Name = "动作间隔", Milliseconds = 300 },
                new SetVariableNode { Id = "second-action", Name = "第二动作", VariableName = "Product.Count",
                    Value = new TaskValueBinding { Source = TaskValueSource.Constant,
                        DataType = DeviceVariableType.UInt32, Constant = "2" } });
            var machine = Machine(device, new[] { MultiRequestDefinitions()[0], second }, MultiRequestStation());
            machine.Reset(); machine.Start();
            device.SetVariable("Inspect.Request", "true");
            await Until(() => BooleanValue(device, "Process.Ready") == true,
                "第二任务的第一动作未执行，无法验证中途撤销。");
            device.SetVariable("Inspect.Request", "false");
            await Until(() => machine.GetSnapshot().State == TaskMachineState.Faulted,
                "运行期间撤销请求未使整机锁存故障。");
            await Until(() => machine.IsPauseSettlementConfirmed,
                "请求撤销故障后执行器未完成暂停收尾。");
            CheckAssert.True(Value(device, "Product.Count") == "0"
                && BooleanValue(device, "Inspect.Complete") == false,
                "请求已撤销仍执行第二动作或发布完成信号。");
        }

        private static async Task OtherCompletionClearsWhileTaskRuns()
        {
            var device = Device();
            foreach (string name in new[] { "Feed.Request", "Feed.Complete", "Inspect.Request", "Inspect.Complete" })
                device.SetVariable(name, "false");
            device.SetVariable("Product.Count", "0");
            var second = TaskDefinition("TaskB",
                new WaitConditionNode { Id = "wait-a-clear", Name = "等待首项完成信号复归",
                    TimeoutMs = 30000, TimeoutAlarmCodes = new List<string> { "DEMO_SENSOR_TIMEOUT" },
                    Condition = new TaskCondition { Kind = TaskConditionKind.Compare, Comparison = TaskComparison.Equal,
                        Left = new TaskValueBinding { Source = TaskValueSource.Variable,
                            VariableName = "Feed.Complete" },
                        Right = new TaskValueBinding { Source = TaskValueSource.Constant,
                            DataType = DeviceVariableType.Boolean, Constant = "false" } } },
                new SetVariableNode { Id = "mark-b", Name = "完成第二任务", VariableName = "Product.Count",
                    Value = new TaskValueBinding { Source = TaskValueSource.Constant,
                        DataType = DeviceVariableType.UInt32, Constant = "2" } });
            var machine = Machine(device, new[] { MultiRequestDefinitions()[0], second }, MultiRequestStation());
            machine.Reset(); machine.Start();
            device.SetVariable("Feed.Request", "true");
            await Until(() => BooleanValue(device, "Feed.Complete") == true, "首项未发布完成信号。");
            device.SetVariable("Inspect.Request", "true");
            await Until(() => State(machine, "station").Run?.TaskId == "TaskB",
                "第二任务未进入等待首项反馈复归的步骤。");
            CheckAssert.True(Value(device, "Product.Count") == "0" && BooleanValue(device, "Feed.Complete") == true,
                "首项完成信号尚在，第二任务却已越过等待条件。");
            device.SetVariable("Feed.Request", "false");
            await Until(() => BooleanValue(device, "Feed.Complete") == false,
                "第二任务运行期间未独立清除首项完成反馈。");
            await Until(() => BooleanValue(device, "Inspect.Complete") == true,
                "首项反馈复归后第二任务未继续完成。");
            CheckAssert.True(Value(device, "Product.Count") == "2"
                && machine.GetSnapshot().State == TaskMachineState.Running,
                "处理另一绑定复归干扰了正在执行的第二任务。");
            device.SetVariable("Inspect.Request", "false");
            await Until(() => BooleanValue(device, "Inspect.Complete") == false,
                "第二任务完成反馈未独立复归。");
        }

        private static Task MultiRequestCompletedWriteRejected()
        {
            var device = Device();
            var second = TaskDefinition("TaskB", new SetVariableNode { Id = "forbidden-completion",
                Name = "错误写入完成反馈", VariableName = "Inspect.Complete",
                Value = new TaskValueBinding { Source = TaskValueSource.Constant,
                    DataType = DeviceVariableType.Boolean, Constant = "true" } });
            var configuration = new TaskMachineConfiguration { MachineId = "Test01", Name = "完成信号写入检查",
                Stations = new List<StationTaskConfiguration> { MultiRequestStation() } };
            var errors = TaskMachineConfigurationValidator.Validate(configuration,
                new[] { MultiRequestDefinitions()[0], second }, device.Catalog);
            CheckAssert.True(errors.Any(error => error.Contains("Inspect.Complete")),
                "自动任务直接写自身完成变量未被拒绝，可能绕过任务收尾与请求复归握手。");
            return Task.CompletedTask;
        }

        private static TaskDefinition[] MultiRequestDefinitions()
        {
            return new[]
            {
                TaskDefinition("TaskA", new SetVariableNode { Id = "mark-a", Name = "执行任务 A", VariableName = "Process.Ready",
                    Value = new TaskValueBinding { Source = TaskValueSource.Constant, DataType = DeviceVariableType.Boolean, Constant = "true" } }),
                TaskDefinition("TaskB", new SetVariableNode { Id = "mark-b", Name = "执行任务 B", VariableName = "Product.Count",
                    Value = new TaskValueBinding { Source = TaskValueSource.Constant, DataType = DeviceVariableType.UInt32, Constant = "2" } })
            };
        }

        private static StationTaskConfiguration MultiRequestStation()
        {
            var station = Station("station", "TaskA", StationTaskMode.OnRequest);
            station.RequestVariable = "Feed.Request"; station.CompletedVariable = "Feed.Complete";
            station.AutomaticTasks = new List<StationAutomaticTaskConfiguration>
            {
                new StationAutomaticTaskConfiguration { BindingId = "A", Name = "任务 A", TaskId = "TaskA",
                    RequestVariable = "Feed.Request", CompletedVariable = "Feed.Complete" },
                new StationAutomaticTaskConfiguration { BindingId = "B", Name = "任务 B", TaskId = "TaskB",
                    RequestVariable = "Inspect.Request", CompletedVariable = "Inspect.Complete" }
            };
            return station;
        }
    }
}
