using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Validation;

namespace MotionControl.TaskEngine.Checks
{
    internal static partial class MachineChecks
    {
        internal static int RunHandshakeContractChecks()
        {
            try { SingleRequestCompletionWriteRejected().GetAwaiter().GetResult(); Console.WriteLine("[通过] 单请求完成信号唯一发布与合法请求写入"); return 0; }
            catch (Exception error) { Console.Error.WriteLine("[失败] " + error); return 1; }
        }

        /// <summary>所有可静态识别的写入都要保护交接完成信号，合法请求和普通变量仍允许由任务写入。</summary>
        private static Task SingleRequestCompletionWriteRejected()
        {
            var source = Device().Catalog;
            var catalog = new TaskResourceCatalog(source.Axes.Values, new[] { "PartReady", "RejectReady" }, source.Outputs,
                source.Variables.ToDictionary(pair => pair.Key, pair => pair.Value), source.TeachPoints, new[] { "Zone:Camera" },
                alarmCodes: source.AlarmCodes, alarmDefinitions: source.AlarmDefinitions);
            var station = Station("transfer", "Transfer", StationTaskMode.OnRequest);
            station.RequestVariable = "Feed.Request"; station.CompletedVariable = "Feed.Complete";
            var configuration = new TaskMachineConfiguration { MachineId = "Contract", Name = "交接契约检查",
                Stations = new List<StationTaskConfiguration> { station } };
            var writers = new TaskNode[]
            {
                new SetVariableNode { Id = "assign", Name = "提前完成", VariableName = "Feed.Complete", Value = Boolean(true) },
                new ReadInputNode { Id = "read", Name = "采样覆盖完成", InputName = "PartReady", VariableName = "Feed.Complete" },
                new WaitExclusiveInputsNode { Id = "pair", Name = "结果覆盖完成", FirstInputName = "PartReady", SecondInputName = "RejectReady",
                    FirstVariableName = "Feed.Complete", SecondVariableName = "Process.Ready", TimeoutMs = 1000,
                    TimeoutAlarmCodes = new List<string> { "DEMO_SENSOR_TIMEOUT" } },
                new SetVariableNode { Id = "reset", Name = "提前复归完成", VariableName = "feed.complete", Value = Boolean(false) }
            };
            foreach (var writer in writers)
            {
                var task = TaskDefinition("Transfer", writer);
                CheckAssert.NoErrors(new TaskDefinitionValidator().Validate(task, catalog));
                var errors = TaskMachineConfigurationValidator.Validate(configuration, new[] { task }, catalog);
                CheckAssert.True(errors.Any(error => error.IndexOf("完成", StringComparison.Ordinal) >= 0
                    && error.IndexOf("Feed.Complete", StringComparison.OrdinalIgnoreCase) >= 0), "单请求任务允许直接覆盖完成反馈：" + writer.Kind);
            }
            var child = TaskDefinition("Child", writers[0]);
            var caller = TaskDefinition("Transfer", new CallTaskNode { Id = "call", Name = "调用工艺", TaskId = "Child" });
            CheckAssert.True(TaskMachineConfigurationValidator.Validate(configuration, new[] { caller, child }, catalog)
                .Any(error => error.Contains("Child") && error.Contains("Feed.Complete")), "子任务绕过了完成信号写保护。");
            var allowed = TaskDefinition("Transfer",
                new SetVariableNode { Id = "request", Name = "请求下一工位", VariableName = "Feed.Request", Value = Boolean(true) },
                new SetVariableNode { Id = "ordinary", Name = "保存工艺状态", VariableName = "Process.Ready", Value = Boolean(true) });
            CheckAssert.True(TaskMachineConfigurationValidator.Validate(configuration, new[] { allowed }, catalog).Count == 0,
                "合法请求方或普通变量写入被误拒绝。");
            return Task.CompletedTask;
        }

        private static TaskValueBinding Boolean(bool value) => new TaskValueBinding
        { Source = TaskValueSource.Constant, DataType = DeviceVariableType.Boolean, Constant = value ? "true" : "false" };
    }
}
