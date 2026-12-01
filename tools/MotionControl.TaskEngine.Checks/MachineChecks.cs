using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Device.InMemory;

namespace MotionControl.TaskEngine.Checks
{
    /// <summary>设备级持续运行检查，仅创建内存设备和独立临时文件。</summary>
    internal static partial class MachineChecks
    {
        /// <summary>每组结束后必须关闭的控制器。</summary>
        private static readonly List<TaskMachineController> Machines = new List<TaskMachineController>();

        /// <summary>逐项验证整机链路，失败时仍等待全部工位收尾。</summary>
        internal static int RunAll()
        {
            var checks = new Dictionary<string, Func<Task>> {
                { "设备清单校验和持久化", Configuration },
                { "工位操作独立任务、启动许可与停止核查", OperatorActions },
                { "初始化先后与定义冻结", Initialization },
                { "单步调试初始化、工位隔离及并行步骤", StepDebugIsolation },
                { "单步调试请求复核与过期许可拒绝", StepDebugRequest },
                { "单步调试续跑前复核已授权步骤的交接请求", StepDebugResumeRequest },
                { "单步调试暂停、复位恢复、超时及停止", StepDebugRecovery },
                { "快慢工位独立循环及统一暂停", IndependentCycles },
                { "旧完成信号及未知信号处理", OldAndUnknownSignals },
                { "输入采样后端读取失败不写变量", InputReadFailure },
                { "互斥输入超时复位后重新采样", ExclusiveInputTimeoutRecovery },
                { "互斥输入读取失败不放行", ExclusiveInputReadFailure },
                { "输出等待超时复位后重新读回", OutputWaitTimeoutRecovery },
                { "输出读回错误不放行", OutputWaitReadFailure },
                { "混合级别超时报警批量上报并等待整机复位", LinkedTimeoutAlarms },
                { "延时节点超时报警及父级超时隔离", DelayTimeoutAlarm },
                { "具名设备动作失败进入当前报警", DeviceActionFailureAlarm },
                { "具名设备动作正常暂停不生成报警", DeviceActionPauseDoesNotAlarm },
                { "具名动作故障且其他工位停轴失败仍留报警", DeviceActionAlarmWhenOtherStopFails },
                { "非停机超时保留运行并允许其他工位生产", NonStopTimeoutContinuesProduction },
                { "并行条件共享报警时分别恢复", ParallelConditionsShareAlarm },
                { "上层超时可能先于等待步骤报警", ParentDeadlineCanPreemptWaitAlarm },
                { "三工位三十周期连续交接", ProductionPipeline },
                { "故障暂停整机并保留已完成步骤", FaultAndStepRecovery },
                { "记录写入返回不确定后重试保留时间和内容", RecordCommitRecovery },
                { "相对单轴及轴组故障终点", RelativeTargetRecovery },
                { "命令前复核与原工步恢复", CommandInterlockRecovery },
                { "节点超时与区域退出恢复", TimeoutAndExitRecovery },
                { "父步骤超时不重放及规模超限终止", ParentTimeoutAndExpansionLimit },
                { "外部停机条件锁存", StopAlarm },
                { "暂停停轴期间并发报警优先锁存", PauseFaultRace },
                { "启动检查与报警锁存原子协调", AlarmBetweenStartCheckAndPermit },
                { "准备任务登记与报警锁存原子协调", AlarmDuringPreparationRegistration },
                { "准备完成检查与报警锁存原子协调", AlarmDuringPreparationCompletion },
                { "日志写入失败和取消的结算窗口禁止复位", JournalFailureSettlementBlocksReset },
                { "在途确认与输出异常隔离后才允许暂停", PauseWaitsForDeviceOperations },
                { "请求提前撤销不重做动作", EarlyRequestWithdrawal },
                { "单请求无效后禁止新动作", () => SingleRequestNextAction("撤销请求") },
                { "单请求未知后禁止新动作", () => SingleRequestNextAction("请求未知") },
                { "单请求完成提前置位禁止新动作", () => SingleRequestNextAction("完成提前置位") },
                { "单请求读取失败禁止新动作", () => SingleRequestNextAction("读取失败") },
                { "单请求暂停恢复复核握手", () => SingleRequestResume("请求未知") },
                { "单请求暂停恢复拒绝请求撤销", () => SingleRequestResume("撤销请求") },
                { "单请求暂停恢复拒绝提前完成", () => SingleRequestResume("完成提前置位") },
                { "单请求暂停恢复拒绝读取失败", () => SingleRequestResume("读取失败") },
                { "单请求正常暂停继续保留步骤", SingleRequestNormalResume },
                { "单请求资源排队后复核请求", SingleRequestAfterResourceQueue },
                { "单请求撤销后不写新输出", SingleRequestOutputRefused },
                { "单请求任务直接写完成反馈拒绝", SingleRequestCompletionWriteRejected },
                { "多请求配置引用与信号校验", MultiRequestConfiguration },
                { "同工位两请求分别执行与复归", MultiRequestDispatch },
                { "多请求首次启动拒绝遗留高电平", MultiRequestRejectsStaleInitialRequest },
                { "多请求暂停恢复保留绑定身份", MultiRequestResumeKeepsBinding },
                { "多请求中途撤销禁止下一动作", MultiRequestWithdrawalStopsNextAction },
                { "多请求运行期另一完成反馈独立复归", OtherCompletionClearsWhileTaskRuns },
                { "多请求任务直接写完成反馈拒绝", MultiRequestCompletedWriteRejected },
                { "整机所有权及终止关闭", OwnershipAndAbort }
            };
            int failures = 0;
            foreach (var check in checks)
            {
                try { check.Value().GetAwaiter().GetResult(); Console.WriteLine("[通过] 整机运行：" + check.Key); }
                catch (Exception error) { failures++; Console.Error.WriteLine("[失败] 整机运行：" + check.Key + "\n" + error); }
                finally
                {
                    foreach (var machine in Machines)
                    {
                        try { Wait(machine.CloseAsync()).GetAwaiter().GetResult(); }
                        catch (Exception error) { failures++; Console.Error.WriteLine("[失败] 整机收尾：" + error); }
                    }
                    Machines.Clear();
                }
            }
            Console.WriteLine("设备级内存运行检查完成：共 " + checks.Count + " 组，失败 " + failures + " 组。未连接控制器。");
            return failures;
        }

        /// <summary>提供各工位交接及产品编号变量，复用原轴/IO/示教目录。</summary>
        private static InMemoryTaskDevice Device()
        {
            var source = TaskFixtures.Catalog();
            var variables = source.Variables.ToDictionary(pair => pair.Key, pair => pair.Value);
            foreach (string name in new[] { "Feed.Request", "Feed.Complete", "Inspect.Request", "Inspect.Complete", "Unload.Request", "Unload.Complete" })
                variables.Add(name, DeviceVariableType.Boolean);
            foreach (string name in new[] { "Source.Id", "Load.Id", "Inspect.Id", "Unload.Id" }) variables.Add(name, DeviceVariableType.UInt32);
            var device = new InMemoryTaskDevice(new TaskResourceCatalog(source.Axes.Values, source.Inputs, source.Outputs,
                variables, source.TeachPoints, new[] { "Zone:Camera" },
                alarmCodes: source.AlarmCodes, alarmDefinitions: source.AlarmDefinitions));
            foreach (string axis in device.Catalog.Axes.Keys) device.ConfigureAxis(axis, 0, true, true);
            return device;
        }

        /// <summary>构造一个明确命名的任务。</summary>
        private static TaskDefinition TaskDefinition(string id, params TaskNode[] nodes)
        {
            var task = TaskFixtures.Task(nodes); task.TaskId = id; task.Name = id; return task;
        }

        /// <summary>构造具体工位配置。</summary>
        private static StationTaskConfiguration Station(string id, string taskId, StationTaskMode mode)
        {
            return new StationTaskConfiguration { StationId = id, Name = id, TaskId = taskId, Mode = mode, CycleIntervalMs = 1 };
        }

        /// <summary>构造需要复位才能启动的设备控制器，并登记收尾。</summary>
        private static TaskMachineController Machine(InMemoryTaskDevice device, IEnumerable<TaskDefinition> tasks,
            params StationTaskConfiguration[] stations)
        {
            var machine = new TaskMachineController(new TaskMachineConfiguration { MachineId = "Test01", Name = "内存检查设备",
                Stations = stations.ToList() }, tasks, device);
            Machines.Add(machine); return machine;
        }

        /// <summary>按工位标识读取快照。</summary>
        private static StationTaskSnapshot State(TaskMachineController machine, string id)
        {
            return machine.GetSnapshot().Stations.Single(station => station.StationId == id);
        }

        /// <summary>最多等待五秒观察状态，不靠固定长延时猜测动作。</summary>
        private static async Task Until(Func<bool> condition, string reason)
        {
            var timer = Stopwatch.StartNew();
            while (!condition())
            {
                if (timer.ElapsedMilliseconds > 5000) throw new TimeoutException(reason);
                await Task.Delay(5).ConfigureAwait(false);
            }
        }

        /// <summary>关闭本身限时，防止检查器被泄漏的工位卡住。</summary>
        private static async Task Wait(Task operation)
        {
            if (await Task.WhenAny(operation, Task.Delay(10000)).ConfigureAwait(false) != operation)
                throw new TimeoutException("整机操作超过十秒未收尾。");
            await operation.ConfigureAwait(false);
        }

        /// <summary>验证异常后关闭被拒绝且会话不释放，再移除这台仅用于检查的内存设备。</summary>
        private static async Task ExpectCloseBlocked(TaskMachineController machine)
        {
            bool blocked = false;
            try { await Wait(machine.CloseAsync()); }
            catch (InvalidOperationException) { blocked = true; }
            CheckAssert.True(blocked && machine.GetSnapshot().State == TaskMachineState.Stopped,
                "未确认状态必须保留控制权，不能关闭或重新启动会话。");
            Machines.Remove(machine);
        }

        /// <summary>按现有变量类型读取文本。</summary>
        private static string Value(InMemoryTaskDevice device, string name)
        {
            return device.ReadVariables().Single(value => value.Name == name).CurrentValue;
        }

        /// <summary>按 bool 语义核对交接，不把变量存储的 True/False 大小写当作逻辑差异。</summary>
        private static bool? BooleanValue(InMemoryTaskDevice device, string name)
        {
            var value = device.ReadVariables().Single(item => item.Name == name);
            return value.HasValue ? (bool?)bool.Parse(value.CurrentValue) : null;
        }

        /// <summary>构造一次变量复制，不通过 C# 代码替代任务引擎执行。</summary>
        private static SetVariableNode CopyValue(string id, string target, string source)
        {
            return new SetVariableNode { Id = id, Name = id, VariableName = target,
                Value = new TaskValueBinding { Source = TaskValueSource.Variable, VariableName = source } };
        }

        /// <summary>构造清楚的普通顺序节点。</summary>
        private static SequenceNode Sequence(string id, params TaskNode[] nodes)
        {
            return new SequenceNode { Id = id, Name = id, Children = nodes.ToList() };
        }
    }
}
