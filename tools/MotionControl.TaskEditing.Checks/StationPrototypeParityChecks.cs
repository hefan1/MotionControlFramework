using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Editing;
using Newtonsoft.Json.Linq;

namespace MotionControl.TaskEditing.Checks
{
    internal static partial class Program
    {
        /// <summary>工位配置原型对照：只操作隔离草稿，不连接设备。</summary>
        private static int StationPrototypeParity()
        {
            int failed = 0;
            Check("新工位默认单次执行、20 ms、停用", NewStationUsesPrototypeDefaults, ref failed);
            Check("筛选隐藏所选行并在右侧保留工位", StationFilterKeepsRightEditor, ref failed);
            Check("无配置权限时工位增删按钮禁用", StationMutationButtonsRequirePermission, ref failed);
            Check("无配置权限时直接调用新增入口不改草稿", AddStationHandlerRequiresPermission, ref failed);
            Check("第二自动任务进入任务引用清单", AdditionalAutomaticTaskIsReferenced, ref failed);
            Console.WriteLine("工位配置原型对照：5 组，失败 " + failed + "。仅隔离 WPF 控件检查，不代表正式窗口验收。");
            return failed == 0 ? 0 : 1;
        }

        private static int StationAutomaticUi()
        {
            int failed = 0;
            Check("其他自动任务添加并同步首项后保存草稿", AdditionalAutomaticTaskDraftRoundTrip, ref failed);
            Check("移除最后一项恢复旧单任务配置", RemovingLastAdditionalTaskRestoresLegacy, ref failed);
            Check("多自动任务工位不能切换单次执行", MultiTaskStationCannotSwitchToOnce, ref failed);
            Check("候选输入保持干净且无权限直调添加无效", CandidateFieldsAndPermission, ref failed);
            Check("工位操作候选排除所有自动任务", OperatorActionCandidatesExcludeAutomaticTasks, ref failed);
            Check("工位操作即时拒绝追加自动任务", OperatorActionRejectsAutomaticTask, ref failed);
            Console.WriteLine("工位多自动任务表单：6 组，失败 " + failed + "。仅隔离 WPF 控件检查。");
            return failed == 0 ? 0 : 1;
        }

        private static void AdditionalAutomaticTaskDraftRoundTrip()
        {
            using (var test = new Workspace())
            {
                var page = AutomaticTaskPage(test);
                var station = PageWorkspace(page).Machine.Stations.Single();
                FillAdditionalTaskCandidate(page);
                Assert(!page.HasUnsavedChanges, "只填写待添加任务的候选输入就误标记工位草稿为已修改。");
                FindButton(page, "添加自动任务").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(station.AutomaticTasks?.Count == 2 && page.HasUnsavedChanges,
                    "添加其他任务没有形成两个真实绑定并标记草稿修改。");
                Assert(station.AutomaticTasks[0].TaskId == station.TaskId
                    && station.AutomaticTasks[0].RequestVariable == station.RequestVariable
                    && station.AutomaticTasks[0].CompletedVariable == station.CompletedVariable
                    && station.AutomaticTasks[1].TaskId == "Transfer"
                    && station.AutomaticTasks[1].RequestVariable == "B.Request"
                    && station.AutomaticTasks[1].CompletedVariable == "B.Completed",
                    "新增项或兼容旧字段的首项没有正确保存稳定引用。");
                ((ComboBox)PrivateField(page, "_stationTask")).SelectedValue = "Inspect";
                ((ComboBox)PrivateField(page, "_request")).SelectedValue = "C.Request";
                ((ComboBox)PrivateField(page, "_complete")).SelectedValue = "C.Completed";
                ((Button)page.FindName("SaveAndCheckButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var saved = test.Store.Load(Workspace.Id).Machine.Stations.Single();
                Assert(saved.AutomaticTasks?.Count == 2 && saved.TaskId == "Inspect"
                    && saved.RequestVariable == "C.Request" && saved.CompletedVariable == "C.Completed"
                    && saved.AutomaticTasks[0].TaskId == saved.TaskId
                    && saved.AutomaticTasks[0].RequestVariable == saved.RequestVariable
                    && saved.AutomaticTasks[0].CompletedVariable == saved.CompletedVariable,
                    "修改主任务或握手字段后没有同步首项并保存到草稿文件。");
            }
        }

        private static void RemovingLastAdditionalTaskRestoresLegacy()
        {
            using (var test = new Workspace())
            {
                var page = AutomaticTaskPage(test);
                FillAdditionalTaskCandidate(page);
                FindButton(page, "添加自动任务").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var station = PageWorkspace(page).Machine.Stations.Single();
                Assert(station.AutomaticTasks?.Count == 2, "未建立待移除的第二任务。");
                var panel = (StackPanel)PrivateField(page, "_automaticTasksPanel");
                var remove = FindButton(panel, "移除");
                Assert(remove != null && ReferenceEquals(remove.Tag, station.AutomaticTasks[1]), "没有定位第二任务的移除入口。");
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(station.AutomaticTasks == null && station.TaskId == "Load"
                    && station.RequestVariable == "A.Request" && station.CompletedVariable == "A.Completed",
                    "移除最后一个追加任务后没有回到兼容旧版的单任务结构。");
                ((Button)page.FindName("SaveAndCheckButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(test.Store.Load(Workspace.Id).Machine.Stations.Single().AutomaticTasks == null,
                    "移除最后一项后，草稿文件仍保留多任务结构。");
            }
        }

        private static void MultiTaskStationCannotSwitchToOnce()
        {
            using (var test = new Workspace())
            {
                var page = AutomaticTaskPage(test);
                FillAdditionalTaskCandidate(page);
                FindButton(page, "添加自动任务").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var mode = (ComboBox)PrivateField(page, "_mode");
                mode.SelectedValue = StationTaskMode.Once;
                Assert(Equals(mode.SelectedValue, StationTaskMode.OnRequest)
                    && PageWorkspace(page).Machine.Stations.Single().AutomaticTasks?.Count == 2,
                    "含追加任务时切换单次执行，静默丢失了多请求配置。");
            }
        }

        private static void CandidateFieldsAndPermission()
        {
            using (var test = new Workspace())
            {
                var page = AutomaticTaskPage(test);
                FillAdditionalTaskCandidate(page);
                Assert(!page.HasUnsavedChanges, "候选输入在点击添加前就污染了工位草稿状态。");
                page.OperatorIdentity = null;
                var station = PageWorkspace(page).Machine.Stations.Single();
                string activeBefore = test.ActiveBytes();
                typeof(TaskConfigurationView).GetMethod("AddStationAutomaticTask_Click", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(page, new object[] { page, new RoutedEventArgs(Button.ClickEvent) });
                Assert(station.AutomaticTasks == null && !page.HasUnsavedChanges
                    && test.ActiveBytes() == activeBefore,
                    "无配置权限时直接调用添加入口仍修改草稿或运行文件。");
            }
        }

        private static void OperatorActionCandidatesExcludeAutomaticTasks()
        {
            using (var test = new Workspace())
            {
                var page = AutomaticTaskPage(test);
                FillAdditionalTaskCandidate(page);
                FindButton(page, "添加自动任务").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var station = PageWorkspace(page).Machine.Stations.Single();
                Assert(station.AutomaticTasks?.Count == 2, "未建立双任务工位，无法检查操作按钮候选。");
                var choices = (ComboBox)PrivateField(page, "_newOperatorActionTask");
                var taskIds = choices.Items.Cast<ComboBoxItem>().Select(item => item.Tag as string).ToArray();
                Assert(!taskIds.Contains("Load") && !taskIds.Contains("Transfer") && taskIds.Contains("Inspect"),
                    "工位操作按钮候选仍包含主任务或追加自动任务，或误删了独立任务。");
            }
        }

        private static void OperatorActionRejectsAutomaticTask()
        {
            using (var test = new Workspace())
            {
                var page = AutomaticTaskPage(test);
                FillAdditionalTaskCandidate(page);
                FindButton(page, "添加自动任务").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var station = PageWorkspace(page).Machine.Stations.Single();
                Assert(station.AutomaticTasks?.Count == 2 && station.OperatorActions.Count == 0,
                    "未建立可验证的双任务工位与空操作按钮列表。");
                // 模拟旧页面保留的选项或外部直接调用：事件入口仍须实时复核任务归属。
                ((TextBox)PrivateField(page, "_newOperatorActionName")).Text = "错误的操作按钮";
                var choices = (ComboBox)PrivateField(page, "_newOperatorActionTask");
                if (!choices.Items.Cast<ComboBoxItem>().Any(item => Equals(item.Tag, "Transfer")))
                    choices.Items.Add(new ComboBoxItem { Content = "旧候选 Transfer", Tag = "Transfer" });
                choices.SelectedValue = "Transfer";
                string activeBefore = test.ActiveBytes();
                typeof(TaskConfigurationView).GetMethod("AddOperatorAction_Click", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(page, new object[] { page, new RoutedEventArgs(Button.ClickEvent) });
                var reason = ((TextBlock)page.FindName("StatusText")).Text;
                Assert(station.OperatorActions.Count == 0 && test.ActiveBytes() == activeBefore
                    && (reason.Contains("自动") || reason.Contains("生产")),
                    "新增操作按钮事件没有即时拒绝已经分配给自动生产的追加任务。");
            }
        }

        private static TaskConfigurationView AutomaticTaskPage(Workspace test)
        {
            string variablePath = Path.Combine(test.Configuration.GetMachineDirectory(Workspace.Id),
                "Parameters", "DeviceVariables.json");
            var document = JObject.Parse(File.ReadAllText(variablePath));
            var variables = (JArray)document["variables"];
            foreach (string name in new[] { "A.Request", "A.Completed", "B.Request", "B.Completed", "C.Request", "C.Completed" })
                variables.Add(new JObject { ["name"] = name, ["dataType"] = "Boolean",
                    ["initialValue"] = "false", ["allowOperatorWrite"] = true });
            File.WriteAllText(variablePath, document.ToString());
            var draft = test.Store.Load(Workspace.Id, false);
            draft.Machine.Stations.RemoveRange(1, draft.Machine.Stations.Count - 1);
            var station = draft.Machine.Stations.Single();
            station.Mode = StationTaskMode.OnRequest;
            station.CycleIntervalMs = 20;
            station.RequestVariable = "A.Request";
            station.CompletedVariable = "A.Completed";
            test.Store.SaveDraft(draft);
            var page = new TaskConfigurationView(test.Configuration, Workspace.Id, () => null);
            page.OperatorIdentity = TestIdentity.Engineer();
            return page;
        }

        private static void FillAdditionalTaskCandidate(TaskConfigurationView page)
        {
            ((TextBox)PrivateField(page, "_newAutomaticTaskName")).Text = "搬运交接";
            ((ComboBox)PrivateField(page, "_newAutomaticTaskTask")).SelectedValue = "Transfer";
            ((ComboBox)PrivateField(page, "_newAutomaticTaskRequest")).SelectedValue = "B.Request";
            ((ComboBox)PrivateField(page, "_newAutomaticTaskComplete")).SelectedValue = "B.Completed";
        }

        private static object PrivateField(TaskConfigurationView page, string name)
        { return typeof(TaskConfigurationView).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(page); }

        private static void NewStationUsesPrototypeDefaults()
        {
            using (var test = new Workspace())
            {
                var page = new TaskConfigurationView(test.Configuration, Workspace.Id, () => null);
                page.OperatorIdentity = TestIdentity.Engineer();
                var draft = PageWorkspace(page);
                int before = draft.Machine.Stations.Count;
                InvokeAddStation(page);
                Assert(draft.Machine.Stations.Count == before + 1, "新增入口没有生成工位草稿。");
                var station = draft.Machine.Stations.Last();
                Assert(!station.Enabled && station.Mode == StationTaskMode.Once && station.CycleIntervalMs == 20,
                    "原型新增工位应默认停用、单次执行、20 ms；实际为 " + station.Mode + "/" + station.CycleIntervalMs + " ms。");
                Assert(string.IsNullOrEmpty(station.TaskId), "新工位不应自动绑定任务。");
            }
        }

        private static void StationFilterKeepsRightEditor()
        {
            using (var test = new Workspace())
            {
                var page = new TaskConfigurationView(test.Configuration, Workspace.Id, () => null);
                page.OperatorIdentity = TestIdentity.Engineer();
                var grid = (DataGrid)page.FindName("StationsGrid");
                var search = (TextBox)page.FindName("StationSearchBox");
                Assert(grid.Items.Count > 0 && grid.SelectedItem != null, "隔离配置没有可筛选的已选工位。");
                object selected = grid.SelectedItem;
                object station = selected.GetType().GetProperty("Source").GetValue(selected);
                int count = grid.Items.Count;
                string before = test.ActiveBytes();
                search.Text = "no-station-can-match-this-query";
                Assert(grid.Items.Count == 0, "不匹配的筛选仍把当前所选工位强行留在列表。");
                Assert(ReferenceEquals(SelectedStation(page), station), "筛选改变了右侧正在编辑的工位。");
                Assert(ContainsText((DependencyObject)page.FindName("StationSettingsCard"), "不在筛选结果中"),
                    "右侧没有提示当前所选工位已被列表筛选隐藏。");
                Assert(!page.HasUnsavedChanges && test.ActiveBytes() == before, "只读筛选修改了草稿或运行文件。");
                search.Clear();
                Assert(grid.Items.Count == count && ReferenceEquals(grid.SelectedItem, selected)
                    && ReferenceEquals(SelectedStation(page), station), "清空筛选未恢复原工位选择与右侧编辑内容。");
            }
        }

        private static void StationMutationButtonsRequirePermission()
        {
            using (var test = new Workspace())
            {
                var page = new TaskConfigurationView(test.Configuration, Workspace.Id, () => null);
                page.OperatorIdentity = TestIdentity.Engineer();
                var add = FindButton(page, "新增工位");
                var remove = FindButton(page, "移除工位");
                Assert(add != null && remove != null && add.IsEnabled && remove.IsEnabled,
                    "工程师没有可操作的工位增删入口，检查前置条件不成立。");
                page.OperatorIdentity = null;
                Assert(!add.IsEnabled && !remove.IsEnabled, "缺少工位配置权限时，新增或移除按钮仍可用。");
            }
        }

        private static void AddStationHandlerRequiresPermission()
        {
            using (var test = new Workspace())
            {
                var page = new TaskConfigurationView(test.Configuration, Workspace.Id, () => null);
                page.OperatorIdentity = null;
                var draft = PageWorkspace(page);
                int before = draft.Machine.Stations.Count;
                string activeBefore = test.ActiveBytes();
                InvokeAddStation(page);
                Assert(draft.Machine.Stations.Count == before && !page.HasUnsavedChanges
                    && test.ActiveBytes() == activeBefore, "直接调用新增入口绕过权限并改变工位草稿。");
            }
        }

        private static void AdditionalAutomaticTaskIsReferenced()
        {
            using (var test = new Workspace())
            {
                var draft = test.Store.Load(Workspace.Id);
                var station = draft.Machine.Stations.First();
                string otherTaskId = draft.Tasks.Select(task => task.Definition.TaskId)
                    .First(id => !string.Equals(id, station.TaskId, StringComparison.OrdinalIgnoreCase));
                station.AutomaticTasks = new List<StationAutomaticTaskConfiguration>
                {
                    new StationAutomaticTaskConfiguration { BindingId = "Primary", Name = "主任务",
                        TaskId = station.TaskId, RequestVariable = station.RequestVariable,
                        CompletedVariable = station.CompletedVariable },
                    new StationAutomaticTaskConfiguration { BindingId = "Additional", Name = "追加任务",
                        TaskId = otherTaskId, RequestVariable = "Other.Request", CompletedVariable = "Other.Complete" }
                };
                var references = test.Store.FindTaskReferences(draft, otherTaskId);
                Assert(references.Any(item => item.Kind == TaskWorkspaceReferenceKind.ProductionStation
                    && item.OwnerId == station.StationId && item.FieldPath.EndsWith("automaticTasks[1].taskId")),
                    "第二自动任务没有进入任务引用清单；任务库可能误判为未引用并允许删除。");
            }
        }

        private static TaskWorkspaceDocument PageWorkspace(TaskConfigurationView page)
        { return (TaskWorkspaceDocument)typeof(TaskConfigurationView)
            .GetField("_workspace", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(page); }

        private static object SelectedStation(TaskConfigurationView page)
        { return typeof(TaskConfigurationView)
            .GetField("_station", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(page); }

        private static void InvokeAddStation(TaskConfigurationView page)
        { typeof(TaskConfigurationView).GetMethod("AddStation_Click", BindingFlags.Instance | BindingFlags.NonPublic)
            .Invoke(page, new object[] { page, new RoutedEventArgs(Button.ClickEvent) }); }

        private static bool ContainsText(DependencyObject root, string fragment)
        {
            if (root is TextBlock text && text.Text?.Contains(fragment) == true) return true;
            foreach (object child in LogicalTreeHelper.GetChildren(root))
                if (child is DependencyObject node && ContainsText(node, fragment)) return true;
            return false;
        }
    }
}
