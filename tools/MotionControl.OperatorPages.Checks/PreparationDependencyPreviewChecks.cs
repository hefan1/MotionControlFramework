using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Flow;
using MotionControl.Framework.Contracts.Preparation;
using MotionControl.Framework.Contracts.Safety;
using MotionControl.Framework.Runtime.Alarms;
using MotionControl.Framework.Runtime.Machine;
using MotionControl.Host.Wpf.Operation;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>以隔离准备项核对依赖拓扑、验收状态和任务定义未发布的显示边界。</summary>
    internal static class PreparationDependencyPreviewChecks
    {
        internal static void Run()
        {
            int loadCalls = 0;
            bool taskPublished = false;
            bool sessionReadFails = false;
            Action beforeSessionReply = null;
            var page = new EquipmentPreparationView(() => { loadCalls++; return Task.CompletedTask; }, null,
                (observedRuntime, session) => { beforeSessionReply?.Invoke(); if (sessionReadFails) throw new InvalidOperationException("准备会话检查故障"); return taskPublished; });
            var basis = new Step("Base");
            var middle = new Step("Middle", "Base");
            var last = new Step("Selected", "Middle", "Base");
            var other = new Step("Other");
            var steps = new[] { last, other, middle, basis };
            var card = new GuardCard { IsConnected = true };
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }),
                new MachineAlarmService(), new SafeInput(), controlOwner: MachineControlOwner.None);
            runtime.ConfigurePreparations(steps);
            runtime.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
            runtime.OperatorIdentity = TestIdentity.Engineer();
            page.SetRuntime(runtime);
            ((Button)page.FindName("PrepareAllButton")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            Require(steps.Sum(step => step.ActionCalls) == 0 && !runtime.IsPreparing,
                "未完成操作员确认就执行了设备准备。");
            loadCalls = 0;
            // 通过真实 Runtime 完成一个无轴、无 IO 的测试前置项，此后的页面操作只允许观察。
            runtime.PrepareAsync("Base", CancellationToken.None).GetAwaiter().GetResult();
            int executionCalls = steps.Sum(step => step.ActionCalls);
            page.SetRuntime(runtime);
            var grid = (DataGrid)page.FindName("StationsGrid");
            var text = (TextBlock)page.FindName("DependencyPreviewText");
            grid.SelectedItem = grid.Items.Cast<object>().Single(row =>
                Equals(row.GetType().GetProperty("Id").GetValue(row), "Selected"));
            var actions = page.FindName("PreparationActionsList") as ItemsControl;
            Require(actions != null && actions.Items.Cast<object>().Select(item => (string)item.GetType().GetProperty("Description").GetValue(item)).SequenceEqual(new[] { "Selected动作" }),
                "准备步骤应只显示所选准备项的配置动作，不混入前置项。");
            Require(text.Text.Contains("1. Base [Base] · 已准备，仅复核")
                && text.Text.Contains("2. Middle [Middle] · 需执行") && text.Text.Contains("3. Selected [Selected] · 需执行")
                && !text.Text.Contains("Other"), "所选准备范围、排序或已完成前置项的处理说明不正确。");
            var search = (TextBox)page.FindName("PreparationSearchBox");
            search.Text = "selected";
            Require(grid.Items.Count == 1 && grid.SelectedItem != null && text.Text.Contains("1. Base [Base]")
                && text.Text.Contains("2. Middle [Middle]"),
                "清单筛选丢失了有效选择或改变了 Runtime 的前置范围。");
            search.Text = string.Empty;
            Require(grid.Items.Count == steps.Length, "清除筛选后未恢复本次会话的完整准备清单。");
            Require(!runtime.ReadPreparationSelection("Missing", out long projectionVersion).Any()
                && projectionVersion == runtime.PreparationConfigurationVersion, "缺少工位时未返回当前配置的空投影。");
            page.SetLanguage("en-US");
            Require(text.Text.Contains("Prepared; recheck only") && text.Text.Contains("3. Selected"), "英文准备详情未同步更新。");
            var taskOwner = new object();
            runtime.AcquireTaskEngineControlAsync(taskOwner, CancellationToken.None).GetAwaiter().GetResult();
            page.SetLanguage("en-US");
            Require(text.Text.Contains("No task preparation session") && !text.Text.Contains("[Base]"), "未发布的任务会话显示了设备准备定义。");
            Require(actions.Items.Count == 0, "任务会话未确认时仍显示旧准备项动作。");
            Require(grid.Items.Count == 0 && ((TextBlock)page.FindName("SummaryText")).Text.Contains("unconfirmed")
                && ((Button)page.FindName("PrepareSelectedButton")).IsEnabled
                && ((Button)page.FindName("PrepareAllButton")).IsEnabled,
                "任务准备会话未发布时显示了其他入口的工位，或阻断了按需读取后执行全部回零的入口。");
            var taskBase = new Step("TaskBase");
            var taskSelection = new Step("TaskSelect", "TaskBase");
            runtime.ConfigurePreparations(new[] { taskSelection, taskBase });
            taskPublished = true;
            page.SetLanguage("en-US");
            grid.SelectedItem = grid.Items.Cast<object>().Single(row =>
                Equals(row.GetType().GetProperty("Id").GetValue(row), "TaskSelect"));
            Require(text.Text.Contains("Task session preparation order") && text.Text.Contains("[TaskBase]")
                && !text.Text.Contains("[Base]"), "已发布的任务来源没有区分。");
            // 同一连接和 owner，在读取投影后的发布会话核对中短暂换定义，再装回同一批对象。
            long safetyVersion = runtime.SafetyObservationVersion;
            long preparationVersion = runtime.PreparationConfigurationVersion;
            object selectedBeforeRoundTrip = grid.SelectedItem;
            int replies = 0;
            beforeSessionReply = () =>
            {
                if (++replies != 2) return;
                runtime.ConfigurePreparations(new[] { new Step("Replacement") });
                runtime.ConfigurePreparations(new[] { taskSelection, taskBase });
            };
            page.SetLanguage("en-US");
            Require(runtime.PreparationConfigurationVersion != preparationVersion && runtime.SafetyObservationVersion == safetyVersion
                && text.Text.Contains("unknown") && !text.Text.Contains("[TaskBase]"), "准备配置往返后仍发布旧依赖范围。");
            beforeSessionReply = null;
            page.SetLanguage("en-US");
            Require(!ReferenceEquals(selectedBeforeRoundTrip, grid.SelectedItem), "准备代次变化后仍复用了旧选择对象。");
            grid.SelectedItem = grid.Items.Cast<object>().Single(row =>
                Equals(row.GetType().GetProperty("Id").GetValue(row), "TaskSelect"));
            Require(text.Text.Contains("[TaskBase]"), "新一轮没有恢复当前代次的准备范围。");
            taskSelection.Requires.Add("Missing");
            page.SetLanguage("en-US");
            Require(text.Text.Contains("unknown") && !text.Text.Contains("[Base]"), "依赖损坏时仍沿用旧范围。");
            sessionReadFails = true;
            page.SetLanguage("en-US");
            Require(grid.Items.Count == 0 && grid.SelectedItem == null
                && ((Button)page.FindName("PrepareSelectedButton")).IsEnabled
                && ((Button)page.FindName("PrepareAllButton")).IsEnabled
                && ((TextBox)page.FindName("DiagnosticText")).Text.Contains("准备会话检查故障"),
                "准备会话读取异常后没有保留诊断，或仍展示工位/允许回零。");
            ((Button)page.FindName("PrepareSelectedButton")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            Require(((TextBlock)page.FindName("ErrorText")).Text.Contains("选择") || ((TextBlock)page.FindName("ErrorText")).Text.Contains("Select"),
                "未选择工位时未给出拒绝原因。");
            Require(steps.Sum(step => step.ActionCalls) == executionCalls && taskBase.ActionCalls == 0
                && taskSelection.ActionCalls == 0 && loadCalls == 0 && card.Calls == 0,
                "只读预览执行了设备准备检查、装载或控制器调用。");
            runtime.ReleaseTaskEngineControl(taskOwner);
        }

        /// <summary>提交期间同名工位换定义时必须拒绝旧选择，且全部准备仍可按需读取。</summary>
        internal static async Task RunSubmissionAsync()
        {
            var identity = TestIdentity.Engineer();
            var card = new GuardCard { IsConnected = true };
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { card }),
                new MachineAlarmService(), new SafeInput(), controlOwner: MachineControlOwner.None);
            runtime.OperatorIdentity = identity;
            var original = new Step("SameId");
            var replacement = new Step("SameId");
            runtime.ConfigurePreparations(new[] { original });
            await runtime.ConnectAsync(CancellationToken.None);
            var release = new TaskCompletionSource<bool>();
            bool loading = false;
            var page = new EquipmentPreparationView(async () => { loading = true; await release.Task; }, null);
            page.SetRuntime(runtime);
            var grid = (DataGrid)page.FindName("StationsGrid");
            grid.SelectedItem = grid.Items.Cast<object>().Single();
            ((Button)page.FindName("PrepareSelectedButton")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            Require(loading, "所选准备没有进入预期的异步提交阶段。");
            runtime.ConfigurePreparations(new[] { replacement });
            release.SetResult(true);
            var errorText = (TextBlock)page.FindName("ErrorText");
            for (int i = 0; i < 200 && string.IsNullOrWhiteSpace(errorText.Text); i++) await Task.Delay(10);
            Require(!string.IsNullOrWhiteSpace(errorText.Text) && original.ActionCalls == 0 && replacement.ActionCalls == 0
                && card.Calls == 0, "同 ID 准备范围改变后的拒绝不准确：错误=" + errorText.Text + "，原动作=" + original.ActionCalls + "，新动作=" + replacement.ActionCalls + "，选择=" + (grid.SelectedItem == null ? "空" : "非空"));

            var releaseAll = new TaskCompletionSource<bool>();
            bool loadingAll = false;
            var allPage = new EquipmentPreparationView(async () => { loadingAll = true; await releaseAll.Task; }, null);
            allPage.SetRuntime(runtime);
            ((Button)allPage.FindName("PrepareAllButton")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            Require(loadingAll, "全部准备没有进入预期的异步提交阶段。");
            var replacementAll = new Step("SameId");
            runtime.ConfigurePreparations(new[] { replacementAll });
            releaseAll.SetResult(true);
            var allError = (TextBlock)allPage.FindName("ErrorText");
            for (int i = 0; i < 200 && string.IsNullOrWhiteSpace(allError.Text); i++) await Task.Delay(10);
            Require(!string.IsNullOrWhiteSpace(allError.Text) && replacement.ActionCalls == 0 && replacementAll.ActionCalls == 0,
                "全部准备范围变化后执行了操作员未确认的新定义。");

            var changedRuntime = new MachineRuntime(new MotionCardGroup(new[] { new GuardCard { IsConnected = true } }), new MachineAlarmService(), new SafeInput(), controlOwner: MachineControlOwner.None);
            changedRuntime.OperatorIdentity = identity;
            var oldOwnerStep = new Step("SameId");
            var newOwnerStep = new Step("SameId");
            changedRuntime.ConfigurePreparations(new[] { oldOwnerStep });
            await changedRuntime.ConnectAsync(CancellationToken.None);
            var changedPage = new EquipmentPreparationView(null, null, (observed, session) => true);
            changedPage.SetRuntime(changedRuntime);
            var newOwner = new object();
            await changedRuntime.AcquireTaskEngineControlAsync(newOwner, CancellationToken.None);
            changedRuntime.ConfigurePreparations(new[] { newOwnerStep });
            ((Button)changedPage.FindName("PrepareAllButton")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            var changedError = (TextBlock)changedPage.FindName("ErrorText");
            for (int i = 0; i < 200 && string.IsNullOrWhiteSpace(changedError.Text); i++) await Task.Delay(10);
            Require(!string.IsNullOrWhiteSpace(changedError.Text) && oldOwnerStep.ActionCalls == 0 && newOwnerStep.ActionCalls == 0,
                "入口变化后把仍显示的旧范围当成未读取，执行了未确认的新入口准备。");
            changedRuntime.ReleaseTaskEngineControl(newOwner);

            long staleVersion = runtime.PreparationConfigurationVersion;
            long safetyVersion = runtime.SafetyObservationVersion;
            runtime.ConfigurePreparations(new[] { new Step("SameId") });
            try
            {
                await runtime.PrepareAsync("SameId", runtime.ConnectionSessionId, staleVersion,
                    runtime.ControlOwner, safetyVersion, CancellationToken.None);
                throw new InvalidOperationException("准备配置变化后命令锁没有拒绝旧代次。");
            }
            catch (InvalidOperationException error)
            {
                Require(error.Message.Contains("范围或会话已变化"), "命令锁未报告准备范围变化：" + error.Message);
            }

            var taskRuntime = new MachineRuntime(new MotionCardGroup(new[] { new GuardCard { IsConnected = true } }), new MachineAlarmService(), new SafeInput(), controlOwner: MachineControlOwner.TaskEngine);
            taskRuntime.OperatorIdentity = identity;
            await taskRuntime.ConnectAsync(CancellationToken.None);
            var taskStep = new Step("TaskStation");
            bool published = false;
            var taskPage = new EquipmentPreparationView(() =>
            {
                if (!published)
                {
                    taskRuntime.ConfigurePreparations(new[] { taskStep });
                    published = true;
                }
                return Task.CompletedTask;
            }, null, (observed, session) => published, (title, message, button) => Task.FromResult(true));
            taskPage.SetRuntime(taskRuntime);
            ((Button)taskPage.FindName("PrepareAllButton")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            await WaitForPreparationPageIdleAsync(taskPage);
            Require(published && taskStep.ActionCalls == 0
                && ((TextBlock)taskPage.FindName("InitializationPreviewText")).Text.Contains("TaskStation动作")
                && ((System.Windows.FrameworkElement)taskPage.FindName("InitializationPreviewPanel")).Visibility == System.Windows.Visibility.Visible,
                "任务准备按需发布后应先展示完整动作，不能首击就执行。");
            ((Button)taskPage.FindName("PrepareAllButton")).RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && (taskStep.ActionCalls < 2 || !taskRuntime.IsPrepared); i++) await Task.Delay(10);
            Require(published && taskStep.ActionCalls > 0 && taskRuntime.IsPrepared,
                "任务准备未发布时无法按需装载并执行全部准备。published=" + published
                + "，ActionCalls=" + taskStep.ActionCalls + "，IsPrepared=" + taskRuntime.IsPrepared
                + "，State=" + taskRuntime.State
                + "，Error=" + ((TextBlock)taskPage.FindName("ErrorText")).Text);

            var activeRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var activeEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var running = new Step("Selected", "Base")
            {
                Execute = () => { activeEntered.TrySetResult(true); return activeRelease.Task; }
            };
            runtime.ConfigurePreparations(new[] { running, new Step("Other"), new Step("Base") });
            var activeSession = runtime.ConnectionSessionId;
            Task preparation = runtime.PrepareAsync("Selected", CancellationToken.None);
            try
            {
                if (await Task.WhenAny(activeEntered.Task, preparation, Task.Delay(3000)) != activeEntered.Task)
                    throw new InvalidOperationException("隔离准备没有到达所选范围中的执行项。");
                var active = runtime.ReadActivePreparationScope(activeSession);
                Require(active.Select(item => item.StationId).SequenceEqual(new[] { "Base", "Selected" })
                    && active[0].IsPrepared && active[1].State == StationPreparationState.Preparing
                    && runtime.ReadActivePreparationScope(Guid.NewGuid()).Count == 0,
                    "本次已接受范围、当前准备进度或会话证据不正确。");
            }
            finally { activeRelease.TrySetResult(true); await preparation; }
            Require(runtime.ReadActivePreparationScope(activeSession).Count == 0, "准备完成后仍报告进行中的准备范围。");
        }

        internal static async Task RunConfirmationAsync()
        {
            var runtime = new MachineRuntime(new MotionCardGroup(new[] { new GuardCard { IsConnected = true } }), new MachineAlarmService(), new SafeInput(), controlOwner: MachineControlOwner.None);
            runtime.OperatorIdentity = TestIdentity.Engineer();
            var step = new Step("实际设备准备");
            runtime.ConfigurePreparations(new[] { step });
            await runtime.ConnectAsync(CancellationToken.None);
            var pending = new TaskCompletionSource<bool>();
            int confirmations = 0; string shown = null;
            var page = new EquipmentPreparationView(null, null, null, (title, message, button) =>
            { confirmations++; shown = message; return pending.Task; });
            page.SetRuntime(runtime);
            var prepareButton = (Button)page.FindName("PrepareAllButton");
            prepareButton.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            await WaitForPreparationPageIdleAsync(page);
            Require(confirmations == 0 && step.ActionCalls == 0
                && ((TextBlock)page.FindName("InitializationPreviewText")).Text.Contains("实际设备准备动作"),
                "首次点击应在页内展示完整动作，不得确认或执行准备。");
            prepareButton.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && confirmations == 0; i++) await Task.Delay(10);
            Require(confirmations == 1 && shown.Contains("1 个工位") && shown.Contains("1 项配置动作")
                && !shown.Contains("实际设备准备动作") && step.ExecutionCalls == 0,
                "确认框应显示简短范围摘要，完整动作仍留在页内，确认前不得执行。");
            pending.SetResult(false);
            await WaitForPreparationPageIdleAsync(page);
            Require(step.ExecutionCalls == 0 && !runtime.IsPreparing, "取消确认不得执行准备。");
            pending = new TaskCompletionSource<bool>();
            prepareButton.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && confirmations < 2; i++) await Task.Delay(10);
            Require(confirmations == 2, "第二次请求未显示确认。");
            pending.SetResult(true);
            for (int i = 0; i < 200 && (step.ExecutionCalls != 1 || runtime.IsPreparing); i++) await Task.Delay(10);
            await WaitForPreparationPageIdleAsync(page);
            Require(step.ExecutionCalls == 1 && runtime.IsPrepared, "确认后应执行一次已配置准备。");
            runtime.ConfigurePreparations(new[] { step });
            page.SetRuntime(runtime);
            pending = new TaskCompletionSource<bool>();
            prepareButton.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            await WaitForPreparationPageIdleAsync(page);
            Require(confirmations == 2 && ((TextBlock)page.FindName("InitializationPreviewText")).Text.Contains("实际设备准备动作"),
                "重读配置后应先展示当前动作，不得沿用旧确认。");
            prepareButton.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && confirmations < 3; i++) await Task.Delay(10);
            Require(confirmations == 3, "配置变化测试没有进入确认：" + ((TextBlock)page.FindName("ErrorText")).Text
                + "；状态=" + runtime.State + "；准备中=" + runtime.IsPreparing + "；次数=" + confirmations);
            var replacement = new Step("新定义");
            runtime.ConfigurePreparations(new[] { replacement });
            pending.SetResult(true);
            await WaitForPreparationPageIdleAsync(page);
            Require(step.ExecutionCalls == 1 && replacement.ExecutionCalls == 0 && !runtime.IsPreparing, "确认期间准备定义变化不得执行旧动作。");
            page.SetRuntime(runtime);
            pending = new TaskCompletionSource<bool>();
            prepareButton.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            await WaitForPreparationPageIdleAsync(page);
            Require(confirmations == 3 && ((TextBlock)page.FindName("InitializationPreviewText")).Text.Contains("新定义动作"),
                "替换准备定义后应先展示新动作，不得直接确认旧范围。");
            prepareButton.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 200 && confirmations < 4; i++) await Task.Delay(10);
            Require(confirmations == 4, "停止测试没有进入确认。");
            await runtime.StopPreparationAsync(CancellationToken.None);
            pending.SetResult(true);
            await WaitForPreparationPageIdleAsync(page);
            Require(replacement.ExecutionCalls == 0 && !runtime.IsPreparing, "停止后不得执行先前确认。");
            runtime.ConfigurePanelMode("screen", "both");
            page.SetRuntime(runtime);
            prepareButton.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            await WaitForPreparationPageIdleAsync(page);
            Require(confirmations == 4 && replacement.ExecutionCalls == 0
                && ((TextBlock)page.FindName("InitializationPreviewText")).Text.Contains("新定义动作"),
                "模式反馈未知时允许只读查看动作，但不得确认或执行。");
            prepareButton.RaiseEvent(new System.Windows.RoutedEventArgs(Button.ClickEvent));
            await WaitForPreparationPageIdleAsync(page);
            for (int i = 0; i < 200 && string.IsNullOrWhiteSpace(((TextBlock)page.FindName("ErrorText")).Text); i++) await Task.Delay(10);
            Require(confirmations == 4 && replacement.ExecutionCalls == 0
                && ((TextBlock)page.FindName("ErrorText")).Text.Contains("模式"),
                "手自动反馈未知时不得确认或执行准备。确认次数=" + confirmations
                + "，执行次数=" + replacement.ExecutionCalls
                + "，错误=" + ((TextBlock)page.FindName("ErrorText")).Text);
        }

        private static async Task WaitForPreparationPageIdleAsync(EquipmentPreparationView page)
        {
            var busy = typeof(EquipmentPreparationView).GetField("_commandInProgress",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            for (int i = 0; i < 300; i++)
            {
                if (!(bool)busy.GetValue(page)) return;
                await Task.Delay(10);
            }
            throw new InvalidOperationException("准备页异步命令未完成收尾。");
        }

        private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }

        private sealed class SafeInput : IMachineSafetyStatus
        {
            public Task<bool> ReadEmergencyStopActiveAsync(CancellationToken token) { return Task.FromResult(false); }
        }

        /// <summary>测试准备项无设备动作；统计正式准备调用以辨别只读页面的额外调用。</summary>
        private sealed class Step : IStationPreparation, IPreparationActionPreview
        {
            public string StationId { get; }
            public string StationName => StationId;
            internal readonly List<string> Requires;
            internal int ActionCalls;
            internal int ExecutionCalls;
            public IReadOnlyList<string> PreparationActions => new[] { StationName + "动作" };
            /// <summary>测试可暂停在明确的准备项，便于读取实际执行范围。</summary>
            internal Func<Task> Execute;
            public IReadOnlyCollection<string> Dependencies => Requires;
            internal Step(string id, params string[] dependencies) { StationId = id; Requires = dependencies.ToList(); }
            public Task ValidateStartAsync(CancellationToken token) { ActionCalls++; return Task.CompletedTask; }
            public Task ExecuteAsync(IProgress<StationPreparationProgress> progress, CancellationToken token)
            { ActionCalls++; ExecutionCalls++; return Execute?.Invoke() ?? Task.CompletedTask; }
            public Task ValidateReadyAsync(CancellationToken token) { ActionCalls++; return Task.CompletedTask; }
        }
    }
}
