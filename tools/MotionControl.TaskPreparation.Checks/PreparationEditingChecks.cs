using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Preparation;
using MotionControl.TaskEngine.Validation;
using Newtonsoft.Json.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;

namespace MotionControl.TaskPreparation.Checks
{
    /// <summary>独立准备编辑检查只使用唯一临时配置，不打开界面、不连接控制器。</summary>
    internal static class PreparationEditingChecks
    {
        /// <summary>逐组核对新建、已发布引用、检查失效、锁和原子替换边界。</summary>
        internal static void Run()
        {
            var failures = new List<Exception>();
            foreach (Action check in new Action[] { EmptyAndPublishedReferences, CheckedContentAndSources,
                LocksAndGates, AtomicReplacement, DisplayStationCompatibility, CrossWorkspaceOwnership, PreparationKeepsTaskDraft,
                InstalledResultSurvivesLaterFailures })
            {
                try { check(); Console.WriteLine("[通过] 准备配置独立编辑：" + check.Method.Name); }
                catch (Exception error) { failures.Add(error); Console.Error.WriteLine("[失败] " + check.Method.Name + "：" + error); }
            }
            if (failures.Count > 0) throw new AggregateException("准备配置独立编辑检查失败。", failures);
        }

        /// <summary>缺文件可以编辑；准备任务和显示工位只能引用已发布文件，任务草稿保持原字节。</summary>
        private static void EmptyAndPublishedReferences()
        {
            using (var fixture = new Fixture())
            {
                var document = fixture.Store.LoadForEditing(Fixture.Id);
                Ensure(document.Configuration.SchemaVersion == 1 && document.Configuration.Stations.Count == 0,
                    "缺文件没有返回空准备编辑内容。");
                Ensure(!File.Exists(fixture.PreparationPath), "读取空准备配置却创建了文件。");
                Ensure(fixture.Store.Check(document).Any(issue => issue.Severity == TaskIssueSeverity.Error), "空准备配置被接受。");

                var taskDraft = fixture.Workspace.Load(Fixture.Id, false);
                taskDraft.Tasks.Add(new TaskWorkspaceTask { FileName = "DraftOnly.json", Definition = NewTask("DraftOnly") });
                taskDraft.Machine.Stations.Add(new StationTaskConfiguration { StationId = "DraftStation", Name = "草稿工位", TaskId = "Work" });
                fixture.Workspace.SaveDraft(taskDraft);
                byte[] draftBytes = File.ReadAllBytes(fixture.DraftPath);
                document.Configuration.Stations.Add(NewPreparation());
                document.Configuration.Stations[0].TaskId = "DraftOnly";
                Ensure(fixture.Store.Check(document).Any(issue => issue.Field.EndsWith(".taskId")), "仅草稿任务被用于更新准备文件。");
                document.Configuration.Stations[0].TaskId = "Work";
                document.Configuration.Stations[0].StationIds.Add("DraftStation");
                Ensure(fixture.Store.Check(document).Any(issue => issue.Field.Contains(".stationIds")), "仅草稿工位被用作正式显示关联。");
                document.Configuration.Stations[0].StationIds.Clear();
                document.Configuration.Stations[0].StationIds.Add("production");
                RequireValid(fixture.Store.Check(document));
                string active = fixture.ActiveBytes();
                var applied = fixture.Store.Apply(document, () => true);
                Ensure(applied.BaseSignature == fixture.Workspace.ComputeSignature(Fixture.Id), "更新后来源签名不一致。");
                Ensure(fixture.Store.Load(Fixture.Id).Stations[0].StationIds.Single() == "production", "显示关联没有原样保存。");
                Ensure(active == fixture.ActiveBytes() && draftBytes.SequenceEqual(File.ReadAllBytes(fixture.DraftPath)),
                    "更新准备文件修改了任务、工位或任务草稿。");
                var current = fixture.Workspace.Load(Fixture.Id, false);
                RequireValid(fixture.Workspace.Check(current));
                current.Machine.Stations.Clear();
                Ensure(fixture.Workspace.Check(current).Any(issue => issue.Field.Contains(".stationIds")),
                    "任务工作区删除已关联工位时没有定位准备文件引用。");
                current.Machine.Stations = null;
                Ensure(fixture.Workspace.Check(current).Any(issue => issue.Field.Contains(".stationIds")),
                    "空工位列表应返回引用错误，不能中断整个工作区检查。");
            }
        }

        /// <summary>内容修改及正式任务或准备文件变化均使旧检查失效，不覆盖更新的来源。</summary>
        private static void CheckedContentAndSources()
        {
            using (var fixture = new Fixture())
            {
                var document = fixture.ValidDocument();
                Reject(() => fixture.Store.Apply(document, () => true));
                RequireValid(fixture.Store.Check(document));
                document.Configuration.Stations[0].Name = "检查后修改";
                Reject(() => fixture.Store.Apply(document, () => true));
                Ensure(!File.Exists(fixture.PreparationPath), "检查后的编辑仍写入了文件。");
                RequireValid(fixture.Store.Check(document));
                File.AppendAllText(fixture.TaskPath, Environment.NewLine);
                Reject(() => fixture.Store.Apply(document, () => true));
                RequireValid(fixture.Store.Check(document));
                fixture.Store.Apply(document, () => true);
                Ensure(fixture.Store.Load(Fixture.Id).Stations[0].Name == "检查后修改", "更新任务引用后丢失准备草稿。");

                document = fixture.ValidDocument();
                RequireValid(fixture.Store.Check(document));
                fixture.Configuration.SaveJson(Fixture.Id, TaskStationPreparationStore.RelativePath,
                    new TaskStationPreparationConfiguration { SchemaVersion = 1, Stations = new List<TaskStationPreparationDefinition> { NewPreparation() } });
                byte[] changed = File.ReadAllBytes(fixture.PreparationPath);
                Reject(() => fixture.Store.Apply(document, () => true));
                Ensure(fixture.Store.Check(document).Any(issue => issue.Severity == TaskIssueSeverity.Error), "外部准备文件变化后允许旧草稿重新检查。");
                Ensure(changed.SequenceEqual(File.ReadAllBytes(fixture.PreparationPath)), "旧编辑覆盖了外部准备文件。");
            }
        }

        /// <summary>复用任务草稿锁，检查待恢复标记并在落盘前再次检查运行门禁及来源。</summary>
        private static void LocksAndGates()
        {
            using (var fixture = new Fixture())
            {
                var document = fixture.ValidDocument();
                RequireValid(fixture.Store.Check(document));
                Directory.CreateDirectory(Path.GetDirectoryName(fixture.DraftPath));
                using (var held = new FileStream(Path.Combine(Path.GetDirectoryName(fixture.DraftPath), "TaskWorkspace.lock"),
                    FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                    Reject(() => fixture.Store.Apply(document, () => true));
                Reject(() => fixture.Store.Apply(document, () => false));
                int calls = 0;
                Reject(() => fixture.Store.Apply(document, () => ++calls == 1));
                Ensure(calls == 2 && !File.Exists(fixture.PreparationPath), "落盘前没有重复检查门禁。");

                calls = 0;
                Reject(() => fixture.Store.Apply(document, () =>
                {
                    if (++calls == 2) File.AppendAllText(fixture.TaskPath, Environment.NewLine);
                    return true;
                }));
                Ensure(!File.Exists(fixture.PreparationPath), "最终门禁期间来源改变仍写文件。");
                document = fixture.ValidDocument();
                RequireValid(fixture.Store.Check(document));
                string marker = Path.Combine(Path.GetDirectoryName(fixture.DraftPath), "TaskApplyPending.json");
                File.WriteAllText(marker, "{}");
                Reject(() => fixture.Store.Apply(document, () => true));
                Ensure(!File.Exists(fixture.PreparationPath), "任务恢复标记存在时仍写准备文件。");
                File.Delete(marker);
                string projectMarker = Path.Combine(fixture.Configuration.GetMachineDirectory(Fixture.Id), "Runtime/EquipmentProjectApplyPending.json");
                Directory.CreateDirectory(projectMarker);
                Reject(() => fixture.Store.Apply(document, () => true));
                Ensure(!File.Exists(fixture.PreparationPath), "工程恢复标记为目录时仍写准备文件。");
            }
        }

        /// <summary>替换被拒绝时旧文件与任务保持原字节，临时文件清理后可重新检查并更新。</summary>
        private static void AtomicReplacement()
        {
            using (var fixture = new Fixture())
            {
                var document = fixture.ValidDocument();
                RequireValid(fixture.Store.Check(document));
                document = fixture.Store.Apply(document, () => true);
                byte[] original = File.ReadAllBytes(fixture.PreparationPath);
                string tasks = fixture.ActiveBytes();
                document.Configuration.Stations[0].Name = "更新名称";
                RequireValid(fixture.Store.Check(document));
                using (var held = new FileStream(fixture.PreparationPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                    Reject(() => fixture.Store.Apply(document, () => true));
                Ensure(original.SequenceEqual(File.ReadAllBytes(fixture.PreparationPath)) && tasks == fixture.ActiveBytes(),
                    "原子替换失败破坏了旧准备文件或任务文件。");
                Ensure(Directory.GetFiles(Path.GetDirectoryName(fixture.PreparationPath), "*.tmp").Length == 0, "失败后残留临时文件。");
                fixture.Store.Apply(document, () => true);
                Ensure(fixture.Store.Load(Fixture.Id).Stations[0].Name == "更新名称", "释放目标文件后无法更新。");
            }
        }

        /// <summary>旧文件缺显示关联时兼容；空值、重复和未知关联拒绝，多个轴与输入验收仍可保存。</summary>
        private static void DisplayStationCompatibility()
        {
            using (var fixture = new Fixture())
            {
                var document = fixture.ValidDocument();
                var json = JObject.FromObject(document.Configuration, JsonSerializer.Create(new JsonSerializerSettings
                    { ContractResolver = new CamelCasePropertyNamesContractResolver() }));
                ((JObject)json["stations"][0]).Remove("stationIds");
                Ensure(TaskStationPreparationStore.Deserialize(json.ToString()).Stations[0].StationIds.Count == 0,
                    "旧文件缺 stationIds 不再兼容。");
                var item = document.Configuration.Stations[0];
                item.StationIds = null;
                Ensure(fixture.Store.Check(document).Any(issue => issue.Severity == TaskIssueSeverity.Error), "显式 null 关联被接受。");
                item.StationIds = new List<string> { "Production", "production" };
                Ensure(fixture.Store.Check(document).Any(issue => issue.Field.Contains(".stationIds")), "重复关联被接受。");
                item.StationIds = new List<string>();
                item.Axes.Add(new TaskPreparationAxis { Name = "Axis1", Position = 0, Tolerance = 0.1 });
                item.Inputs.Add(new TaskPreparationSignal { Name = "DI2", Expected = true });
                RequireValid(fixture.Store.Check(document));
                fixture.Store.Apply(document, () => true);
                var loaded = fixture.Store.Load(Fixture.Id).Stations[0];
                Ensure(loaded.Axes.Count == 1 && loaded.Inputs.Count == 2, "多条验收条件丢失。");
            }
        }

        /// <summary>两个工程标识和正式字节相同也不能交叉应用编辑内容，避免切换工程后写错目录。</summary>
        private static void CrossWorkspaceOwnership()
        {
            using (var first = new Fixture())
            using (var second = new Fixture())
            {
                var document = first.ValidDocument();
                Ensure(document.BaseSignature == second.Workspace.ComputeSignature(Fixture.Id), "测试未建立同签名独立工程。");
                RequireValid(first.Store.Check(document));
                Reject(() => second.Store.Check(document));
                Reject(() => second.Store.Apply(document, () => true));
                Ensure(!File.Exists(second.PreparationPath), "另一工程接收了旧页面的准备内容。");
                first.Store.Apply(document, () => true);
                Ensure(File.Exists(first.PreparationPath), "跨工程拒绝破坏了原工程有效检查。");
            }
        }

        /// <summary>准备文件更新只同步草稿来源，保留磁盘与内存各自的编辑；冲突时不覆盖其他窗口。</summary>
        private static void PreparationKeepsTaskDraft()
        {
            using (var fixture = new Fixture())
            {
                var taskDraft = fixture.Workspace.Load(Fixture.Id, false);
                taskDraft.Machine.Name = "已保存名称";
                fixture.Workspace.SaveDraft(taskDraft);
                DateTime saved = taskDraft.SavedAt;
                taskDraft.Machine.Name = "尚未保存名称";
                var preparation = fixture.ValidDocument();
                RequireValid(fixture.Store.Check(preparation));
                var applied = fixture.Store.Apply(preparation, () => true, taskDraft);
                Ensure(applied.TaskDraftSyncWarning == null, "自身更新后未同步任务草稿来源。");
                Ensure(taskDraft.Machine.Name == "尚未保存名称", "覆盖了内存未保存编辑。");
                var persisted = fixture.Workspace.Load(Fixture.Id);
                Ensure(persisted.Machine.Name == "已保存名称" && persisted.SavedAt == saved, "改变了磁盘草稿内容或保存时间。");
                Ensure(taskDraft.BaseSignature == fixture.Workspace.ComputeSignature(Fixture.Id)
                    && persisted.BaseSignature == taskDraft.BaseSignature, "磁盘与内存的来源基线没有同步。");

                preparation = fixture.Store.LoadForEditing(Fixture.Id);
                RequireValid(fixture.Store.Check(preparation));
                var otherWindow = fixture.Workspace.Load(Fixture.Id);
                otherWindow.Machine.Name = "另一窗口";
                fixture.Workspace.SaveDraft(otherWindow);
                byte[] otherDraft = File.ReadAllBytes(fixture.DraftPath);
                applied = fixture.Store.Apply(preparation, () => true, taskDraft);
                Ensure(applied.TaskDraftSyncWarning != null, "磁盘草稿冲突未报告。");
                Ensure(otherDraft.SequenceEqual(File.ReadAllBytes(fixture.DraftPath)), "覆盖了另一窗口草稿。");
                Ensure(fixture.Store.Load(Fixture.Id) != null, "准备文件更新成功后丢失。");
            }
            using (var fixture = new Fixture())
            {
                var stale = fixture.Workspace.Load(Fixture.Id, false);
                File.AppendAllText(fixture.TaskPath, Environment.NewLine);
                var preparation = fixture.ValidDocument();
                RequireValid(fixture.Store.Check(preparation));
                var applied = fixture.Store.Apply(preparation, () => true, stale);
                Ensure(applied.TaskDraftSyncWarning != null, "原有正式来源变化未报告。");
                Ensure(stale.BaseSignature != fixture.Workspace.ComputeSignature(Fixture.Id), "掩盖了外部正式来源变化。");
                Ensure(fixture.Store.Load(Fixture.Id).Stations.Count == 1, "准备文件成功更新后状态不正确。");
            }
            using (var fixture = new Fixture())
            {
                var unsaved = fixture.Workspace.Load(Fixture.Id, false);
                unsaved.Machine.Name = "仅内存";
                var preparation = fixture.ValidDocument();
                RequireValid(fixture.Store.Check(preparation));
                var applied = fixture.Store.Apply(preparation, () => true, unsaved);
                Ensure(applied.TaskDraftSyncWarning == null && !File.Exists(fixture.DraftPath), "仅内存编辑被意外保存。");
                Ensure(unsaved.Machine.Name == "仅内存" && unsaved.BaseSignature == applied.BaseSignature, "仅内存草稿同步不正确。");
            }
        }

        /// <summary>来源核查和锁释放故障不能掩盖已完成的原子安装，也不能授予旧内容重新覆盖的许可。</summary>
        private static void InstalledResultSurvivesLaterFailures()
        {
            using (var fixture = new Fixture())
            {
                var document = fixture.ValidDocument();
                RequireValid(fixture.Store.Check(document));
                Reject(() => fixture.Store.Apply(document, () => false));
                Ensure(!File.Exists(fixture.PreparationPath), "安装前失败却生成准备文件。");
                var afterInstall = typeof(TaskStationPreparationStore).GetField("_afterInstallForTest", BindingFlags.NonPublic | BindingFlags.Instance);
                afterInstall.SetValue(fixture.Store, (Action)(() => throw new ArgumentException("模拟来源读取异常")));
                var result = fixture.Store.Apply(document, () => true);
                Ensure(result.TaskDraftSyncWarning.Contains("已写入") && File.Exists(fixture.PreparationPath), "写后异常没有准确报告安装结果。");
                Ensure(fixture.Store.Check(result).Any(issue => issue.Severity == TaskIssueSeverity.Error), "来源未知的结果仍允许检查通过。");
                Reject(() => fixture.Store.Apply(document, () => true));
            }
            using (var fixture = new Fixture())
            {
                var document = fixture.ValidDocument();
                RequireValid(fixture.Store.Check(document));
                var wrap = typeof(TaskStationPreparationStore).GetField("_wrapApplyLockForTest", BindingFlags.NonPublic | BindingFlags.Instance);
                wrap.SetValue(fixture.Store, (Func<IDisposable, IDisposable>)(held => new FailingRelease(held)));
                var result = fixture.Store.Apply(document, () => true);
                Ensure(result.TaskDraftSyncWarning.Contains("已写入") && File.Exists(fixture.PreparationPath), "锁释放失败错误报告为写入失败。");
                Ensure(fixture.Store.Check(result).Any(issue => issue.Severity == TaskIssueSeverity.Error), "锁释放失败后仍信任旧来源。");
                wrap.SetValue(fixture.Store, null);
                var loaded = fixture.Store.LoadForEditing(Fixture.Id);
                RequireValid(fixture.Store.Check(loaded));
                fixture.Store.Apply(loaded, () => true);
            }
        }

        /// <summary>先释放真实测试锁，再模拟释放路径失败；不影响其他测试。</summary>
        private sealed class FailingRelease : IDisposable
        {
            private readonly IDisposable _held;
            internal FailingRelease(IDisposable held) { _held = held; }
            public void Dispose() { _held.Dispose(); throw new IOException("模拟释放失败"); }
        }

        /// <summary>创建不动作的已发布任务，使本检查仅覆盖文件及引用边界。</summary>
        private static TaskDefinition NewTask(string id) => new TaskDefinition { TaskId = id, Name = id, Revision = 1,
            Root = new SequenceNode { Id = "root", Name = "流程", TimeoutMs = 1000,
                Children = new List<TaskNode> { new DelayNode { Id = "delay", Name = "延时", Milliseconds = 100, TimeoutMs = 500 } } } };

        /// <summary>准备项使用输入验收，不要求测试连接设备或建立坐标。</summary>
        private static TaskStationPreparationDefinition NewPreparation() => new TaskStationPreparationDefinition
        {
            Id = "Preparation1", Name = "准备项 1", TaskId = "Work",
            Inputs = new List<TaskPreparationSignal> { new TaskPreparationSignal { Name = "DI1", Expected = false } }
        };

        /// <summary>校验失败保留全部可定位问题。</summary>
        private static void RequireValid(IEnumerable<TaskValidationIssue> issues)
        {
            var errors = issues.Where(issue => issue.Severity == TaskIssueSeverity.Error).ToList();
            Ensure(errors.Count == 0, string.Join(Environment.NewLine, errors));
        }

        /// <summary>应拒绝的路径必须确实抛错。</summary>
        private static void Reject(Action action)
        {
            try { action(); }
            catch { return; }
            throw new InvalidOperationException("应拒绝的准备文件更新没有报错。");
        }

        /// <summary>断言失败直接导致检查失败。</summary>
        private static void Ensure(bool valid, string message) { if (!valid) throw new InvalidOperationException(message); }

        /// <summary>建立最小已发布任务与资源，不借用用户设备目录。</summary>
        private sealed class Fixture : IDisposable
        {
            /// <summary>检查使用的设备标识。</summary>
            internal const string Id = "PreparationEditing";
            /// <summary>唯一检查根目录。</summary>
            private readonly string _root = Path.Combine(Path.GetTempPath(), "MotionPreparationEditing", Guid.NewGuid().ToString("N"));
            /// <summary>隔离配置读写入口。</summary>
            internal MachineConfigurationStore Configuration { get; }
            /// <summary>正式任务和草稿读写入口。</summary>
            internal TaskWorkspaceStore Workspace { get; }
            /// <summary>被检查的准备存储入口。</summary>
            internal TaskStationPreparationStore Store { get; }
            /// <summary>准备文件的固定绝对路径。</summary>
            internal string PreparationPath => Path.Combine(Configuration.GetMachineDirectory(Id), TaskStationPreparationStore.RelativePath);
            /// <summary>任务草稿的绝对路径。</summary>
            internal string DraftPath => Path.Combine(Configuration.GetMachineDirectory(Id), "Drafts/TaskWorkspace.json");
            /// <summary>已发布任务的绝对路径。</summary>
            internal string TaskPath => Path.Combine(Configuration.GetMachineDirectory(Id), "Tasks/Work.json");

            /// <summary>创建最小资源目录和已发布文件，未建立准备文件。</summary>
            internal Fixture()
            {
                Configuration = new MachineConfigurationStore(_root);
                Workspace = new TaskWorkspaceStore(Configuration);
                Store = new TaskStationPreparationStore(Configuration);
                Configuration.SaveJson(Id, "HardwareConfig/AxisParameters.json", JObject.Parse("{schemaVersion:1,axes:[{name:'Axis1',controllerId:'Card1',axisNumber:0,minimumPosition:-10,maximumPosition:10}]}"));
                Configuration.SaveJson(Id, "HardwareConfig/IoMapping.json", JObject.Parse("{schemaVersion:1,digitalInputs:[{name:'DI1',controllerId:'Card1',channel:0,activeHigh:true},{name:'DI2',controllerId:'Card1',channel:1,activeHigh:true}],digitalOutputs:[]}"));
                Configuration.SaveJson(Id, "Tasks/Work.json", JObject.Parse(TaskDefinitionJson.Serialize(NewTask("Work"))));
                Configuration.SaveJson(Id, "Parameters/TaskMachine.json", JObject.Parse("{schemaVersion:1,machineId:'PreparationEditing',name:'准备编辑检查',revision:1,namedResources:[],stations:[{stationId:'Production',name:'正式工位',taskId:'Work',enabled:true,mode:'Cyclic',cycleIntervalMs:20}]}"));
            }

            /// <summary>读取当前来源并添加一个合法准备项，尚未检查。</summary>
            internal TaskStationPreparationEditDocument ValidDocument()
            {
                var document = Store.LoadForEditing(Id);
                document.Configuration.Stations.Clear();
                document.Configuration.Stations.Add(NewPreparation());
                return document;
            }

            /// <summary>比较正式任务和工位原字节，避免更新准备时顺带发布任务草稿。</summary>
            internal string ActiveBytes() => Convert.ToBase64String(File.ReadAllBytes(TaskPath)) + "|"
                + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(Configuration.GetMachineDirectory(Id), "Parameters/TaskMachine.json")));

            /// <summary>只删除本项检查创建且严格位于专用临时父目录下的文件。</summary>
            public void Dispose()
            {
                string parent = Path.GetFullPath(Path.Combine(Path.GetTempPath(), "MotionPreparationEditing")) + Path.DirectorySeparatorChar;
                string target = Path.GetFullPath(_root);
                if (!target.StartsWith(parent, StringComparison.OrdinalIgnoreCase) || target.Length <= parent.Length)
                    throw new InvalidOperationException("准备编辑检查清理路径不安全。");
                if (Directory.Exists(target)) Directory.Delete(target, true);
            }
        }
    }
}
