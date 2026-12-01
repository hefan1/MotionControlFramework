using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Projection;
using MotionControl.TaskEngine.Resources;
using MotionControl.TaskEngine.Validation;
using Newtonsoft.Json.Linq;

namespace MotionControl.CoordinatedPath.Checks
{
    internal static partial class ActualChecks
    {
        private static readonly TaskDeviceCapabilities PathCapabilities = new TaskDeviceCapabilities("Virtual", false, false, true, true);

        private static async Task SavedTaskExecution()
        {
            var draft = new DraftFixture();
            string original = File.ReadAllText(draft.ActiveTaskFile);
            var saved = draft.Paths.SaveNew(draft.Paths.ReadNew(), "保存的直线圆弧空移", PathNode());
            Check(!File.Exists(Path.Combine(draft.Store.GetMachineDirectory(draft.Id), "Tasks", saved.TaskId + ".json"))
                && File.ReadAllText(draft.ActiveTaskFile) == original, "草稿保存越过应用入口改变了运行任务");
            var document = draft.Workspace.Load(draft.Id);
            document.Machine.Stations[0].TaskId = saved.TaskId;
            draft.Workspace.SaveDraft(document);
            var applied = draft.Workspace.Apply(document, out string warning);
            Check(warning == null, "应用产生未处理警告：" + warning);
            var task = applied.Tasks.Single(item => item.Definition.TaskId == saved.TaskId).Definition;
            Check(task.Root is SequenceNode sequence && sequence.Children[0] is CoordinatedPathNode, "保存成了没有执行语义的伪节点");
            using (var f = await Fixture.Create(task: task))
            {
                await f.Device.CreateOperations(f.Machine).StartAsync();
                await f.Moving();
                // 自动流程绑定整机会话，不以屏幕人员持续登录作为运行令牌。
                f.Runtime.OperatorIdentity.Logout();
                await Until(() => Task.FromResult(f.Machine.GetSnapshot().Stations[0].State == StationTaskState.Completed));
                await f.Position(-1, 1);
                Check(!await f.Output("Process") && await f.Output("Done"), "正式自动任务没有依序实写起终点逻辑DO");
                Check(f.Device.ReadResources().Count == 0, "成功路径未释放完整资源组");
                await f.Runtime.StopPanelAsync(CancellationToken.None);
            }
        }

        private static async Task DraftRevisionProtection()
        {
            var draft = new DraftFixture();
            var first = draft.Paths.SaveNew(draft.Paths.ReadNew(), "原路径", PathNode());
            var document = draft.Workspace.Load(draft.Id);
            var target = document.Tasks.Single(item => item.Definition.TaskId == first.TaskId).Definition;
            var originalPath = (CoordinatedPathNode)((SequenceNode)target.Root).Children[0];
            originalPath.TimeoutMs = 12345; originalPath.TimeoutAlarmCodes.Add("PATH_TIMEOUT");
            ((SequenceNode)target.Root).Children.Add(new DelayNode { Id = "keep", Name = "必须保留的后续动作", Milliseconds = 7 });
            draft.Workspace.SaveDraft(document);
            var linked = draft.Paths.ReadLinked(target, first.NodeId);
            var stale = draft.Paths.ReadLinked(target, first.NodeId);
            var changed = PathNode(); changed.Segments[2].X = -0.5;
            var updated = draft.Paths.SaveUpdate(linked, "更新路径", changed);
            document = draft.Workspace.Load(draft.Id);
            target = document.Tasks.Single(item => item.Definition.TaskId == first.TaskId).Definition;
            Check(target.Name == "更新路径" && ((SequenceNode)target.Root).Children.Count == 2
                && ((SequenceNode)target.Root).Children[1].Id == "keep" && document.Tasks.Any(item => item.Definition.TaskId == "idle"),
                "局部路径更新丢失了其他节点或任务");
            string bytes = File.ReadAllText(draft.DraftFile);
            await Reject(() => { draft.Paths.SaveUpdate(stale, "旧页面覆盖", PathNode()); return Task.CompletedTask; });
            Check(File.ReadAllText(draft.DraftFile) == bytes, "旧草稿凭证改变了新草稿");
            var wrongRevision = TaskDefinitionJson.Deserialize(TaskDefinitionJson.Serialize(target)); wrongRevision.Revision++;
            await Reject(() => { draft.Paths.ReadLinked(wrongRevision, first.NodeId); return Task.CompletedTask; });
            var current = draft.Paths.ReadLinked(target, first.NodeId);
            draft.Store.SaveJson(draft.Id, "Tasks/idle.json", JObject.Parse(TaskDefinitionJson.Serialize(IdleTask("外部修改"))));
            await Reject(() => { draft.Paths.SaveUpdate(current, "来源旧覆盖", PathNode()); return Task.CompletedTask; });
            Check(File.ReadAllText(draft.DraftFile) == bytes, "来源变化后覆盖了草稿");
            Check(updated.Path.Segments[2].X == -0.5 && updated.Path.TimeoutMs == 12345 && updated.Path.TimeoutAlarmCodes.SequenceEqual(new[] { "PATH_TIMEOUT" }),
                "更新轨迹丢失了原任务的超时时限或报警关联");
        }

        private static async Task TaskPathContracts()
        {
            var draft = new DraftFixture(); var definition = Definition(PathNode());
            var catalog = new TaskResourceCatalogLoader(draft.Store).Load(draft.Id);
            var validator = new TaskDefinitionValidator();
            Check(!validator.Validate(definition, catalog).Any(item => item.Severity == TaskIssueSeverity.Error), "有效轨迹任务未通过静态校验");
            var copy = TaskDefinitionJson.Deserialize(TaskDefinitionJson.Serialize(definition));
            Check(((CoordinatedPathNode)((SequenceNode)copy.Root).Children[0]).Segments[1].Kind == TaskPathSegmentKind.Arc, "JSON丢失圆弧参数");
            var json = JObject.Parse(TaskDefinitionJson.Serialize(definition));
            ((JObject)json["root"]["children"][0]).Remove("startTolerance");
            await Reject(() => { TaskDefinitionJson.Deserialize(json.ToString()); return Task.CompletedTask; });
            Check(new TaskDeviceCapabilityValidator().Validate(new[] { definition }, new TaskDeviceCapabilities("unsupported", false, false)).Count > 0,
                "未声明路径能力的后端未在任何前序动作前拒绝");
            var scope = new ResourceScopeNode { Id = "scope", Name = "缺少输出的资源范围", Resources = new List<string> { "Axis:X", "Axis:Y" },
                Body = new SequenceNode { Id = "body", Name = "轨迹正文", Children = new List<TaskNode> { PathNode() } } };
            ((SequenceNode)copy.Root).Children = new List<TaskNode> { scope };
            Check(validator.Validate(copy, catalog).Any(item => item.Severity == TaskIssueSeverity.Error && item.Message.Contains("Output:")), "范围未声明DO仍通过资源检查");
            var saved = draft.Paths.SaveNew(draft.Paths.ReadNew(), "投影路径", PathNode());
            var projection = TaskProjectProjection.FromDraft(draft.Workspace.Load(draft.Id), catalog);
            Check(projection.References.Any(item => item.TaskId == saved.TaskId && item.Kind == "Axis" && item.Target == "X")
                && projection.References.Any(item => item.TaskId == saved.TaskId && item.Kind == "Output" && item.Target == "Process"), "轨迹引用未进入工程投影");
        }

        private static async Task TaskPathStartMismatch()
        {
            var path = PathNode(); path.StartX = 0.5; path.StartTolerance = 0.1;
            using (var f = await Fixture.Create(task: Definition(path)))
            {
                await f.Device.CreateOperations(f.Machine).StartAsync();
                await Until(() => Task.FromResult(f.Machine.GetSnapshot().State == TaskMachineState.Faulted));
                await f.Position(0, 0);
                Check(!await f.Output("Process") && !await f.Output("Done"), "保存起点不符仍产生了运动/输出");
            }
        }

        private static Task TaskPathPanelStop() => InterruptedTaskPath(false);
        private static Task TaskPathAlarmStop() => InterruptedTaskPath(true);
        private static async Task TaskPathTimeoutAlarm()
        {
            var path = PathNode(); path.Profile.Speed = .3; path.TimeoutMs = 180;
            path.TimeoutAlarmCodes.Add("PATH_TIMEOUT");
            var alarm = new TaskAlarmInfo("PATH_TIMEOUT", "轨迹执行超过时限", MotionControl.Framework.Contracts.Alarms.MachineAlarmKind.StopMachine);
            using (var f = await Fixture.Create(task: Definition(path), alarms: new[] { alarm }))
            {
                await f.Device.CreateOperations(f.Machine).StartAsync();
                await Until(() => Task.FromResult(f.Machine.GetSnapshot().State == TaskMachineState.Faulted));
                Check(await f.Stopped() && !await f.Output("Done"), "轨迹超时后未停止组或仍写后段DO");
                Check(f.Runtime.AlarmService.Alarms.Any(item => item.Definition.Code == "PATH_TIMEOUT"), "任务声明的轨迹超时关联报警被静默忽略");
                Check(f.Device.ReadResources().Any(item => item.State == TaskResourceState.Blocked && item.Resources.Contains("Output:Process")), "超时中断未保留路径资源");
            }
        }
        private static async Task TaskPathPauseIntent()
        {
            var task = Definition(PathNode());
            ((SequenceNode)task.Root).Children.Insert(0, new DelayNode { Id = "register-pause-check", Name = "登记同会话其他停止调用", Milliseconds = 500 });
            using (var f = await Fixture.Create(task: task))
            using (var entered = new ManualResetEventSlim())
            using (var release = new ManualResetEventSlim())
            {
                await f.Device.CreateOperations(f.Machine).StartAsync();
                await Until(() => Task.FromResult(f.Machine.GetSnapshot().Stations[0].Run != null));
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
                var station = ((System.Collections.IEnumerable)typeof(TaskMachineController).GetField("_stations", flags).GetValue(f.Machine)).Cast<object>().First();
                var run = station.GetType().GetProperty("CurrentRun", flags).GetValue(station);
                var stopMethod = run.GetType().GetMethod("RegisterPauseStopAction", flags);
                Func<Task> queuedStop = () => { entered.Set(); release.Wait(); return Task.CompletedTask; };
                using ((IDisposable)stopMethod.Invoke(run, new object[] { queuedStop, null }))
                {
                    await f.Moving();
                    Task pause = f.Machine.PauseAsync();
                    bool advanced;
                    try
                    {
                        await Until(() => Task.FromResult(entered.IsSet));
                        await Task.Delay(1200);
                        advanced = (await f.Y.ReadStatusAsync(CancellationToken.None)).Position > .01 || await f.Output("Done");
                    }
                    finally
                    {
                        release.Set();
                        // 路径已不可重放，资源核查门禁可以明确拒绝“可继续暂停”。
                        try { await pause; } catch (InvalidOperationException) { }
                    }
                    Check(!advanced, "任务暂停意图已冻结，但等候异步停止回调时仍推进了后段圆弧或DO。");
                    Check(await f.Stopped() && !await f.Output("Done"), "暂停意图收尾未停稳或终点DO已发生");
                }
            }
        }
        private static async Task TaskPathAbortInFlight()
        {
            foreach (string command in new[] { "writeOutput", "moveArc" })
            {
                var path = PathNode(); path.Segments = new List<TaskPathSegment> { new TaskPathSegment {
                    Kind = TaskPathSegmentKind.Arc, X = 2, Y = 2, CenterX = 0, CenterY = 2,
                    StartOutput = new TaskPathOutput { Name = "Process", Value = true }, EndOutput = new TaskPathOutput { Name = "Done", Value = true } } };
                using (var f = await Fixture.Create(task: Definition(path)))
                {
                    f.Fault(command, "delayBefore", 600);
                    await f.Device.CreateOperations(f.Machine).StartAsync();
                    await Until(() => Task.FromResult(!f.Raw("{\"command\":\"readCommandFault\",\"targetCommand\":\"" + command + "\",\"targetIndex\":0}").Contains("\"configured\":true")));
                    await f.Machine.AbortAsync();
                    await f.Position(0, 0);
                    Check(await f.Output("Process") && !await f.Output("Done"), "终止未等待原DO结果，或迟到圆弧仍发生运动/终点事件：" + command);
                    Check(f.Device.ReadResources().Any(item => item.State == TaskResourceState.Blocked
                        && item.Resources.Contains("Output:Process") && item.Resources.Contains("Axis:X")), "在途终止后提前释放了路径轴与DO资源");
                    await Reject(() => f.Machine.CloseAsync());
                }
            }
        }
        private static async Task InterruptedTaskPath(bool alarm)
        {
            var path = PathNode(); path.Profile.Speed = 0.7;
            using (var f = await Fixture.Create(task: Definition(path)))
            {
                var operations = f.Device.CreateOperations(f.Machine);
                await operations.StartAsync(); await f.Moving();
                if (alarm) await f.Machine.SetStopAlarmAsync("PATH_CHECK", "路径中断检查", true);
                else
                {
                    Exception stopFeedback = null;
                    try { await f.Runtime.StopPanelAsync(CancellationToken.None); } catch (Exception error) { stopFeedback = error; }
                    Check(stopFeedback != null && stopFeedback.Message.Contains("重放"), "顶栏未解释路径中断后禁止重放并保留资源的原因：" + stopFeedback?.Message);
                }
                await Until(() => Task.FromResult(f.Device.ReadResources().Any(item => item.State == TaskResourceState.Blocked)));
                Check(await f.Stopped() && await f.Output("Process") && !await f.Output("Done"), "路径中断未停稳或后段DO已写入");
                var blocked = f.Device.ReadResources().Where(item => item.State == TaskResourceState.Blocked).ToArray();
                Check(blocked.Any(item => new[] { "Axis:X", "Axis:Y", "Output:Process", "Output:Done" }.All(name => item.Resources.Contains(name)))
                    && blocked.Any(item => item.Detail.Contains("重放")), "中断未保留整条路径轴/DO资源与不可重放原因");
                var x = (await f.X.ReadStatusAsync(CancellationToken.None)).Position;
                await Reject(() => operations.ResetAsync());
                await Reject(() => operations.StartAsync());
                await Task.Delay(80);
                Check(Math.Abs((await f.X.ReadStatusAsync(CancellationToken.None)).Position - x) < 0.000001 && !await f.Output("Done"), "重启尝试重复了已中断路径");
            }
        }

        private static CoordinatedPathNode PathNode() => new CoordinatedPathNode {
            Id = "path", Name = "真实多段轨迹", TimeoutMs = 30000, ControllerId = "Test", FirstAxis = "X", SecondAxis = "Y",
            StartX = 0, StartY = 0, StartTolerance = 0, Profile = new TaskMotionProfile { Speed = 3, Acceleration = 20, Deceleration = 20 },
            Segments = new List<TaskPathSegment> {
                new TaskPathSegment { Kind = TaskPathSegmentKind.Linear, X = 2, Y = 0, StartOutput = new TaskPathOutput { Name = "Process", Value = true } },
                new TaskPathSegment { Kind = TaskPathSegmentKind.Arc, X = -2, Y = 2, Relative = true, CenterX = -2, CenterY = 0 },
                new TaskPathSegment { Kind = TaskPathSegmentKind.Rapid, X = -1, Y = -1, Relative = true,
                    StartOutput = new TaskPathOutput { Name = "Process", Value = false }, EndOutput = new TaskPathOutput { Name = "Done", Value = true } }
            } };
        private static TaskDefinition Definition(TaskNode path) => new TaskDefinition { TaskId = "saved-path", Name = "已保存路径任务",
            Root = new SequenceNode { Id = "root", Name = "自动路径", TimeoutMs = 60000, Children = new List<TaskNode> { path } } };
        private static TaskDefinition IdleTask(string name) => new TaskDefinition { TaskId = "idle", Name = name,
            Root = new SequenceNode { Id = "idle-root", Name = "等待", Children = new List<TaskNode> { new DelayNode { Id = "idle-delay", Name = "等待", Milliseconds = 1 } } } };

        private sealed class DraftFixture
        {
            internal readonly string Id = "PathDraft";
            internal readonly MachineConfigurationStore Store;
            internal readonly TaskWorkspaceStore Workspace;
            internal readonly CoordinatedPathTaskDraftStore Paths;
            internal string ActiveTaskFile => Path.Combine(Store.GetMachineDirectory(Id), "Tasks/idle.json");
            internal string DraftFile => Path.Combine(Store.GetMachineDirectory(Id), "Drafts/TaskWorkspace.json");
            internal DraftFixture()
            {
                string root = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "../../../../../artifacts/path-task-drafts", ActualChecks.Id()));
                Store = new MachineConfigurationStore(root);
                Store.SaveJson(Id, "HardwareConfig/AxisParameters.json", JObject.FromObject(new { schemaVersion = 1,
                    axes = new[] { new { name = "X", controllerId = "Test", axisNumber = 0, engineeringUnit = "mm", minimumPosition = -10, maximumPosition = 10, positionTolerance = .01 },
                        new { name = "Y", controllerId = "Test", axisNumber = 1, engineeringUnit = "mm", minimumPosition = -10, maximumPosition = 10, positionTolerance = .01 } } }));
                Store.SaveJson(Id, "HardwareConfig/IoMapping.json", JObject.FromObject(new { schemaVersion = 1,
                    digitalInputs = new[] { new { name = "Emergency", controllerId = "Test", channel = 900, activeHigh = true } },
                    digitalOutputs = new[] { new { name = "Process", controllerId = "Test", channel = 0, activeHigh = true }, new { name = "Done", controllerId = "Test", channel = 1, activeHigh = true } } }));
                new MachineAlarmCatalogStore(Store).Save(Id, new MachineAlarmCatalogDocument { Alarms = new List<MachineAlarmCatalogEntry> {
                    new MachineAlarmCatalogEntry { Code = "PATH_TIMEOUT", Message = "轨迹超时", Kind = MotionControl.Framework.Contracts.Alarms.MachineAlarmKind.StopMachine } } });
                Store.SaveJson(Id, "Tasks/idle.json", JObject.Parse(TaskDefinitionJson.Serialize(IdleTask("原任务"))));
                var machine = new TaskMachineConfiguration { MachineId = Id, Name = "轨迹任务草稿检查", Stations = new List<StationTaskConfiguration> {
                    new StationTaskConfiguration { StationId = "S1", Name = "路径工位", TaskId = "idle", Mode = StationTaskMode.Once, Enabled = true } } };
                new TaskMachineConfigurationStore(Store).Save(Id, machine, new[] { IdleTask("原任务") }, new TaskResourceCatalogLoader(Store).Load(Id));
                Workspace = new TaskWorkspaceStore(Store, PathCapabilities); Paths = new CoordinatedPathTaskDraftStore(Store, Id, PathCapabilities);
            }
        }
    }
}
