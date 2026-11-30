using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Device.InMemory;
using MotionControl.TaskEngine.Execution;
using MotionControl.TaskEngine.Resources;
using MotionControl.TaskEngine.Validation;

namespace MotionControl.TaskEngine.Checks
{
    /// <summary>具名设备动作的登记、发布前拒绝及异步收尾；只使用内存设备。</summary>
    internal static class DeviceActionChecks
    {
        internal static int RunAll()
        {
            int failures = 0;
            Run("JSON 仅保存稳定动作 ID 和参数", JsonRoundTrip, ref failures);
            Run("重复登记与未知动作拒绝", RegistrationAndValidation, ref failures);
            Run("参数、资源与能力在开始前拒绝", InvalidDefinition, ref failures);
            Run("正式任务保存与装载均需登记表", PersistencePreflight, ref failures);
            Run("设备动作成功需明确反馈", ConfirmedExecution, ref failures);
            Run("取消等待设备动作收尾", CancellationWaitsForCleanup, ref failures);
            Run("暂停等待设备动作收尾且不自动重发", PauseWaitsForCleanup, ref failures);
            Run("暂停快照的迟到回调不取消已完成动作", LatePauseCallbackAfterCompletion, ref failures);
            Run("动作时限到期先等待停止收尾", TimeoutWaitsForCleanup, ref failures);
            return failures;
        }

        private static void Run(string name, Action check, ref int failures)
        {
            try { check(); Console.WriteLine("[通过] 具名动作：" + name); }
            catch (Exception error) { failures++; Console.Error.WriteLine("[失败] 具名动作：" + name + "\n" + error); }
        }

        private static DeviceActionNode Node(string force = "12")
        {
            return new DeviceActionNode { Id = "pick", Name = "设备取料", ActionId = "tool.pick",
                Parameters = new Dictionary<string, string> { { "force", force } } };
        }

        private static DeviceActionRegistry Registry(DeviceActionHandler handler = null, string[] capabilities = null)
        {
            var registry = new DeviceActionRegistry(capabilities ?? new[] { "Vacuum" });
            registry.Register(new DeviceActionDescriptor("tool.pick", "设备取料",
                new[] { new DeviceActionParameterDescriptor("force", "取料力度", DeviceActionParameterType.Number) },
                new[] { "Zone:Camera" }, new[] { "Vacuum" }),
                handler ?? ((context, token) => Task.FromResult(DeviceActionResult.Confirmed)));
            return registry;
        }

        private static void JsonRoundTrip()
        {
            var copy = TaskDefinitionJson.Deserialize(TaskDefinitionJson.Serialize(TaskFixtures.Task(Node())));
            var node = ((SequenceNode)copy.Root).Children.Single() as DeviceActionNode;
            CheckAssert.True(node != null && node.Kind == "DeviceAction" && node.ActionId == "tool.pick"
                && node.Parameters["force"] == "12", "动作 ID 或参数未按固定节点格式保存。");
        }

        private static void RegistrationAndValidation()
        {
            var registry = Registry();
            CheckAssert.Throws(() => registry.Register(new DeviceActionDescriptor("TOOL.PICK", "重复",
                new DeviceActionParameterDescriptor[0], new string[0], new string[0]),
                (context, token) => Task.FromResult(DeviceActionResult.Confirmed)), "大小写不同的重复动作 ID 被接受。");
            var unknown = Node(); unknown.ActionId = "tool.unknown";
            CheckAssert.HasError(new TaskDefinitionValidator(registry).Validate(TaskFixtures.Task(unknown), TaskFixtures.Catalog()), "未登记");
            CheckAssert.Throws(() => new TaskExecutionEngine().Start(TaskFixtures.Task(Node()),
                new InMemoryTaskDevice(TaskFixtures.Catalog())), "未提供登记表仍启动了设备动作。");
        }

        private static void InvalidDefinition()
        {
            var registry = Registry();
            CheckAssert.HasError(new TaskDefinitionValidator(registry).Validate(TaskFixtures.Task(Node("bad")), TaskFixtures.Catalog()), "force");
            var extra = Node(); extra.Parameters["unknown"] = "1";
            CheckAssert.HasError(new TaskDefinitionValidator(registry).Validate(TaskFixtures.Task(extra), TaskFixtures.Catalog()), "unknown");
            CheckAssert.HasError(new TaskDefinitionValidator(Registry(capabilities: new string[0]))
                .Validate(TaskFixtures.Task(Node()), TaskFixtures.Catalog()), "Vacuum");
            var scope = new ResourceScopeNode { Id = "scope", Name = "范围", Resources = new List<string> { "Axis:X" },
                Body = new SequenceNode { Id = "body", Name = "正文", Children = new List<TaskNode> { Node() } } };
            CheckAssert.HasError(new TaskDefinitionValidator(registry).Validate(TaskFixtures.Task(scope), TaskFixtures.Catalog()), "Zone:Camera");
        }

        private static void PersistencePreflight()
        {
            using (var workspace = new TestWorkspace())
            {
                var definition = TaskFixtures.Task(Node());
                var registered = new TaskDefinitionStore(workspace.Store, Registry());
                registered.Save("Test01", "Action.json", definition, TaskFixtures.Catalog());
                CheckAssert.True(registered.Load("Test01", "Action.json", TaskFixtures.Catalog()).TaskId == "Transfer",
                    "登记动作未能正式装载。");
                var withoutRegistration = new TaskDefinitionStore(workspace.Store);
                CheckAssert.Throws(() => withoutRegistration.Load("Test01", "Action.json", TaskFixtures.Catalog()),
                    "未登记 handler 仍正式装载任务。");
                CheckAssert.Throws(() => withoutRegistration.Save("Test01", "Other.json", definition, TaskFixtures.Catalog()),
                    "未登记 handler 仍保存运行任务文件。");
            }
        }

        private static void ConfirmedExecution()
        {
            var device = new InMemoryTaskDevice(TaskFixtures.Catalog());
            bool sawResource = false;
            var registry = Registry((context, token) =>
            {
                sawResource = context.Device.ReadResources().Any(item => item.State == TaskResourceState.Held
                    && item.Resources.Contains("Zone:Camera"));
                return Task.FromResult(DeviceActionResult.Confirmed);
            });
            TaskRun run = new TaskExecutionEngine(registry).Start(TaskFixtures.Task(Node()), device);
            var result = run.Completion.GetAwaiter().GetResult();
            CheckAssert.True(result.State == TaskRunState.Completed && sawResource, "动作未在所需资源占用下确认完成。");

            var unconfirmed = Registry((context, token) => Task.FromResult(DeviceActionResult.Unconfirmed("取料反馈未知")));
            run = new TaskExecutionEngine(unconfirmed).Start(TaskFixtures.Task(Node()), device);
            result = run.Completion.GetAwaiter().GetResult();
            CheckAssert.True(result.State == TaskRunState.Failed && result.Error.Message.Contains("取料反馈未知")
                && device.ReadResources().Any(item => item.State == TaskResourceState.Blocked), "未知反馈被当作成功或资源未隔离。");
        }

        private static void CancellationWaitsForCleanup()
        {
            var device = new InMemoryTaskDevice(TaskFixtures.Catalog());
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var settle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registry = Registry(async (context, token) =>
            {
                entered.TrySetResult(true);
                while (!token.IsCancellationRequested) await Task.Delay(10).ConfigureAwait(false);
                await settle.Task.ConfigureAwait(false);
                return DeviceActionResult.Stopped;
            });
            TaskRun run = new TaskExecutionEngine(registry).Start(TaskFixtures.Task(Node()), device);
            if (!entered.Task.Wait(3000)) throw new TimeoutException("设备动作没有开始。");
            run.Cancel();
            CheckAssert.True(!run.Completion.Wait(50), "设备动作未收尾就结束了运行。");
            settle.TrySetResult(true);
            if (!run.Completion.Wait(3000)) throw new TimeoutException("设备动作收尾后运行未结束。");
            CheckAssert.True(run.Completion.Result.State == TaskRunState.Cancelled
                && device.ReadResources().Count == 0, "已确认停止仍未完成取消与资源释放。");
        }

        private static void PauseWaitsForCleanup()
        {
            var device = new InMemoryTaskDevice(TaskFixtures.Catalog());
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var settle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int calls = 0;
            var registry = Registry(async (context, token) =>
            {
                Interlocked.Increment(ref calls);
                entered.TrySetResult(true);
                while (!token.IsCancellationRequested) await Task.Delay(10).ConfigureAwait(false);
                await settle.Task.ConfigureAwait(false);
                return DeviceActionResult.Stopped;
            });
            TaskRun run = new TaskExecutionEngine(registry).Start(TaskFixtures.Task(Node()), device);
            if (!entered.Task.Wait(3000)) throw new TimeoutException("设备动作没有开始。");
            Task paused = run.PauseAndWaitAsync();
            CheckAssert.True(!paused.Wait(50), "暂停在设备停止收尾前已确认。");
            settle.TrySetResult(true);
            if (!paused.Wait(3000)) throw new TimeoutException("设备动作收尾后暂停未结束。");
            if (!run.Completion.Wait(3000)) throw new TimeoutException("被中断的动作未进入终态。");
            CheckAssert.True(run.Completion.Result.State == TaskRunState.Failed && calls == 1
                && device.ReadResources().Count == 0, "暂停后动作被重发或资源未收尾。");
        }

        private static void TimeoutWaitsForCleanup()
        {
            var device = new InMemoryTaskDevice(TaskFixtures.Catalog());
            var stopRequested = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var settle = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registry = Registry(async (context, token) =>
            {
                while (!token.IsCancellationRequested) await Task.Delay(10).ConfigureAwait(false);
                stopRequested.TrySetResult(true);
                await settle.Task.ConfigureAwait(false);
                return DeviceActionResult.Stopped;
            });
            var node = Node(); node.TimeoutMs = 30;
            TaskRun run = new TaskExecutionEngine(registry).Start(TaskFixtures.Task(node), device);
            try
            {
                if (!stopRequested.Task.Wait(3000)) throw new TimeoutException("步骤超时未向设备动作请求停止。");
                CheckAssert.True(!run.Completion.Wait(50), "设备停止收尾前运行已结束。");
                settle.TrySetResult(true);
                if (!run.Completion.Wait(3000)) throw new TimeoutException("设备收尾后超时结果未结束。");
                CheckAssert.True(run.Completion.Result.State == TaskRunState.Failed
                    && run.Completion.Result.Error.Message.Contains("超时") && device.ReadResources().Count == 0,
                    "动作超时未保留错误或未完成安全收尾。");
            }
            finally { run.Cancel(); settle.TrySetResult(true); }
        }

        /// <summary>暂停先快照停轴回调、后排入线程池；动作恰在两者之间完成时回调仍必须安全。</summary>
        private static void LatePauseCallbackAfterCompletion()
        {
            var device = new InMemoryTaskDevice(TaskFixtures.Catalog());
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var finish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var registry = Registry(async (context, token) =>
            {
                entered.TrySetResult(true);
                await finish.Task.ConfigureAwait(false);
                return DeviceActionResult.Confirmed;
            });
            TaskRun run = new TaskExecutionEngine(registry).Start(TaskFixtures.Task(Node()), device);
            try
            {
                if (!entered.Task.Wait(3000)) throw new TimeoutException("设备动作没有开始。");
                var callbacksField = typeof(TaskRun).GetField("_pauseStopActions",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (callbacksField == null) throw new InvalidOperationException("无法观察暂停回调快照。");
                Func<Task> lateCallback = null;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 3000 && lateCallback == null)
                {
                    var callbacks = (List<Func<Task>>)callbacksField.GetValue(run);
                    if (callbacks.Count > 0) lateCallback = callbacks[0];
                    else Thread.Sleep(5);
                }
                if (lateCallback == null) throw new TimeoutException("设备动作没有登记暂停收尾。");
                finish.TrySetResult(true);
                if (!run.Completion.Wait(3000)) throw new TimeoutException("设备动作没有完成。");
                CheckAssert.True(run.Completion.Result.State == TaskRunState.Completed, "动作未按确认反馈完成。");
                lateCallback().GetAwaiter().GetResult();
                CheckAssert.True(device.ReadResources().Count == 0,
                    "迟到的暂停回调把已确认动作误判为资源未确认。");
            }
            finally { finish.TrySetResult(true); run.Cancel(); }
        }
    }
}
