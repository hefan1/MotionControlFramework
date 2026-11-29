using System;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Wpf.Editing;

namespace MotionControl.TaskEditing.Checks
{
    /// <summary>原型交互对齐检查，不打开正式 Host、不连接控制器。</summary>
    internal static partial class Program
    {
        /// <summary>验证搜索、结构查看与名字显示只影响草稿编辑，不改运行文件或稳定引用。</summary>
        private static void PrototypeTaskEditorInteractions()
        {
            using (var test = new Workspace())
            {
                var draft = test.Store.Load(Workspace.Id);
                var task = draft.Tasks.Single(item => item.Definition.TaskId == "Inspect");
                string beforeFiles = test.ActiveBytes();
                var editor = new TaskEditorView(task.Definition, test.Store.LoadCatalog(draft), () => test.Store.LoadCatalog(draft),
                    draft.Tasks.Where(item => item != task).Select(item => item.Definition));
                CheckLongStepHeaderWrap(editor);
                var tree = (TreeView)editor.FindName("StepsTree");
                Assert(((TreeViewItem)tree.SelectedItem).Tag == ((SequenceNode)editor.Definition.Root).Children[0], "打开编辑器未落在第一条工艺步骤。");
                var rows = (System.Collections.Generic.Dictionary<TaskNode, TreeViewItem>)typeof(TaskEditorView)
                    .GetField("_stepItems", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(editor);
                var scope = AllNodes(editor.Definition.Root).OfType<ResourceScopeNode>().First();
                var call = AllNodes(editor.Definition.Root).OfType<CallTaskNode>().First();
                Assert(!rows[scope].IsExpanded, "复杂结构默认全部展开，无法首先看到主流程。");
                var stepSearch = (TextBox)editor.FindName("StepSearchBox");
                stepSearch.Text = call.Id;
                Assert(rows[scope].IsExpanded, "搜索内部步骤没有自动展开所属范围。");
                stepSearch.Clear();
                Assert(!rows[scope].IsExpanded, "清除搜索没有恢复原折叠结构。");
                editor.FocusNode(editor.Definition.Root.Id);
                Assert(((TreeViewItem)tree.SelectedItem).Tag == editor.Definition.Root, "隐藏根标题后丢失任务根参数定位。");
                var branch = AllNodes(editor.Definition.Root).OfType<ConditionBranchNode>().First();
                Assert(!rows[branch].IsExpanded, "未查看的条件分支被展开。");
                editor.FocusNode(branch.Id);
                var details = (StackPanel)editor.FindName("Details");
                var destination = DescendantButtons(details).First(button => ReferenceEquals(button.Tag, branch.WhenTrue));
                destination.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert(ReferenceEquals(((TreeViewItem)tree.SelectedItem).Tag, branch.WhenTrue), "分支入口未打开明确的成立分支。");
                Assert(rows[branch].IsExpanded && rows[branch.WhenTrue].IsExpanded, "查看步骤没有展开分支去向和内部步骤。");
                Assert(!editor.IsDirty, "只查看分支错误地标记为未保存。");
                editor.FocusNode(call.Id);
                Assert(rows[scope].IsExpanded, "直接定位内部步骤没有展开路径。");
                var fields = (System.Collections.Generic.Dictionary<string, FrameworkElement>)typeof(TaskEditorView)
                    .GetField("_fields", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(editor);
                var taskChoice = (ComboBox)fields["Task"];
                string originalId = call.TaskId;
                var target = draft.Tasks.First(item => string.Equals(item.Definition.TaskId, originalId, StringComparison.OrdinalIgnoreCase));
                Assert(((ComboBoxItem)taskChoice.SelectedItem).Content.ToString().Contains(target.Definition.Name), "子任务只显示标识，没有可读名称。");
                editor.FocusNode(branch.Id);
                Assert(call.TaskId == originalId, "只查看子任务导致稳定 ID 改写。");
                Assert(beforeFiles == test.ActiveBytes(), "结构浏览或名称显示改写了运行任务文件。");

                var dialogType = typeof(TaskEditorView).Assembly.GetType("MotionControl.TaskEngine.Wpf.Editing.TaskStepTypeDialog", true);
                var dialog = (Window)Activator.CreateInstance(dialogType, BindingFlags.Instance | BindingFlags.NonPublic, null,
                    new object[] { "zh-CN", "插入位置：等待允许 之后 · 同一级步骤" }, null);
                var types = (ListBox)dialog.FindName("StepTypes");
                var search = (TextBox)dialog.FindName("SearchBox");
                var category = (ComboBox)dialog.FindName("CategoryBox");
                string[] common = { "MoveAxis", "WaitInput", "SetOutput", "WaitOutput", "Delay", "CallTask", "WaitAxisPosition", "ConditionBranch" };
                Assert(types.Items.Cast<ListBoxItem>().Select(item => (string)item.Tag).OrderBy(value => value)
                    .SequenceEqual(common.OrderBy(value => value)), "默认常用目录没有对应原型的八类已支持步骤。");
                Assert(dialog.FindName("InsertButton") == null && types.Items.Cast<ListBoxItem>().All(item => item.Content is Button),
                    "目录仍需多点一次插入或类型卡片不能直接点击。");
                search.Text = "工艺延时";
                Assert(types.Items.Count == 1 && (string)((ListBoxItem)types.Items[0]).Tag == "Delay",
                    "目录未以原型的工艺延时名称展示和搜索新增类型。");
                var selectedKind = dialogType.GetProperty("SelectedKind", BindingFlags.Instance | BindingFlags.NonPublic);
                search.Text = "点位";
                Assert(types.Items.Count == 1 && (string)((ListBoxItem)types.Items[0]).Tag == "MoveAxis", "步骤用途搜索未定位单轴定位。");
                types.SelectedIndex = 0;
                Assert(selectedKind.GetValue(dialog) == null, "只用键盘浏览选择就提前插入了步骤。");
                search.Text = "无匹配XYZ";
                Assert(types.Items.Count == 0 && types.SelectedItem == null && selectedKind.GetValue(dialog) == null, "筛选掉旧类型仍保留或插入旧选择。");
                search.Clear(); category.SelectedValue = "流程组织";
                Assert(types.Items.Count == 6 && types.SelectedItem == null && selectedKind.GetValue(dialog) == null, "分类筛选不准确或筛选触发插入。");
                category.SelectedValue = "全部";
                var factory = typeof(TaskEditorView).Assembly.GetType("MotionControl.TaskEngine.Wpf.Editing.TaskEditorNodes")
                    .GetMethod("New", BindingFlags.Static | BindingFlags.NonPublic);
                foreach (ListBoxItem item in types.Items)
                    Assert(factory.Invoke(null, new object[] { item.Tag }) is TaskNode, "目录提供了正式工厂不支持的步骤。");
                CheckDelayCreationDefaults(test, factory);
                CheckCoordinatedMoveEditing(test.Store.LoadCatalog(draft), factory);
                Assert(types.Items.Count == 21 && types.Items.Cast<ListBoxItem>().Any(item => (string)item.Tag == "CoordinatedMove"), "全部目录缺少直线插补或现有类型。");
                category.SelectedValue = "常用";
                Render((FrameworkElement)dialog.Content, "step-catalog-flow-zh", 580, 500);
                dialog.Close();
                CheckAppendStepPlacement(test);
            }
        }

        /// <summary>插补可新建、编辑合成参数并保存目标，不将它转换为独立轴定位。</summary>
        private static void CheckCoordinatedMoveEditing(MotionControl.TaskEngine.Catalog.TaskResourceCatalog catalog, MethodInfo factory)
        {
            var node = (CoordinatedMoveNode)factory.Invoke(null, new object[] { "CoordinatedMove" });
            var definition = new TaskDefinition { TaskId = "Interpolation", Name = "直线", Root = new SequenceNode { Id = "root", Name = "流程", Children = new System.Collections.Generic.List<TaskNode> { node } } };
            var editor = new TaskEditorView(definition, catalog, () => catalog, new TaskDefinition[0]);
            var fields = (System.Collections.Generic.Dictionary<string, FrameworkElement>)typeof(TaskEditorView)
                .GetField("_fields", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(editor);
            Assert(fields.ContainsKey("PathSpeed") && fields.ContainsKey("TimeoutAlarms"), "直线插补未提供合成参数和超时报警。");
            ((TextBox)fields["PathSpeed"]).Text = "35";
            var tryRead = typeof(TaskEditorView).GetMethod("TryRead", BindingFlags.NonPublic | BindingFlags.Instance);
            Assert((bool)tryRead.Invoke(editor, null), "直线插补表单无法读回。");
            var saved = (CoordinatedMoveNode)((SequenceNode)editor.Definition.Root).Children.Single();
            Assert(saved.Targets.Count == 2 && saved.Profile.Speed == 35, "直线插补目标或合成速度未保存。");
        }

        /// <summary>长步骤名和引用对象在窄列表中完整换行，不改变原选择或草稿。</summary>
        private static void CheckLongStepHeaderWrap(TaskEditorView editor)
        {
            var tree = (TreeView)editor.FindName("StepsTree");
            object selection = tree.SelectedItem;
            bool dirty = editor.IsDirty;
            string longName = string.Concat(Enumerable.Repeat("夹具点胶工位动作", 8));
            string longInput = string.Concat(Enumerable.Repeat("产品到位检测输入", 8));
            var node = new WaitInputNode { Id = "wrap-probe", Name = longName, InputName = longInput };
            var createHeader = typeof(TaskEditorView).GetMethod("CreateStepHeader", BindingFlags.NonPublic | BindingFlags.Instance);
            var header = (DockPanel)createHeader.Invoke(editor, new object[] { node, "1" });
            var labels = header.Children.OfType<StackPanel>().Single();
            var texts = labels.Children.OfType<TextBlock>().ToArray();
            header.Measure(new Size(180, double.PositiveInfinity));
            header.Arrange(new Rect(new Point(0, 0), header.DesiredSize));
            Assert(texts.Length >= 2 && texts[0].Text == longName && texts[1].Text.Contains(longInput)
                && texts[0].TextWrapping == TextWrapping.Wrap && texts[1].TextWrapping == TextWrapping.Wrap
                && texts[0].ActualHeight > texts[0].FontSize * 2 && texts[1].ActualHeight > texts[1].FontSize * 2,
                "窄步骤列表未完整换行显示长名称和引用对象。");
            Assert(ReferenceEquals(tree.SelectedItem, selection) && editor.IsDirty == dirty,
                "步骤标题布局改变了选择或草稿状态。");
        }

        /// <summary>新目录步骤使用原型默认值，既有草稿的名称和时长经读取与编辑器复制后仍保持原值。</summary>
        private static void CheckDelayCreationDefaults(Workspace test, MethodInfo factory)
        {
            var created = (DelayNode)factory.Invoke(null, new object[] { "Delay" });
            Assert(created.Milliseconds == 100 && created.Name == "工艺延时", "目录新增延时没有使用工艺延时名称和 100 ms 默认值。");
            var draft = test.Store.Load(Workspace.Id);
            var task = draft.Tasks.First();
            task.Definition.Root = new SequenceNode { Id = "legacy-delay-root", Name = "原顺序",
                Children = { new DelayNode { Id = "legacy-delay", Name = "原有等待动作", Milliseconds = 1000 } } };
            test.Store.SaveDraft(draft);
            var loaded = test.Store.Load(Workspace.Id);
            var existing = loaded.Tasks.Single(item => item.Definition.TaskId == task.Definition.TaskId);
            var editor = new TaskEditorView(existing.Definition, test.Store.LoadCatalog(loaded), () => test.Store.LoadCatalog(loaded),
                loaded.Tasks.Where(item => item != existing).Select(item => item.Definition));
            var preserved = (DelayNode)((SequenceNode)editor.Definition.Root).Children.Single();
            Assert(preserved.Milliseconds == 1000 && preserved.Name == "原有等待动作", "新建默认值改写了已有任务草稿。");
        }

        /// <summary>目录确认后的实际追加落在当前顺序末尾；嵌套容器和结构根保护保持有效。</summary>
        private static void CheckAppendStepPlacement(Workspace test)
        {
            var root = new SequenceNode { Id = "append-root", Name = "流程" };
            root.Children.Add(new DelayNode { Id = "first", Name = "第一步", Milliseconds = 100 });
            root.Children.Add(new DelayNode { Id = "second", Name = "第二步", Milliseconds = 100 });
            var nested = new SequenceNode { Id = "nested", Name = "成立顺序" };
            nested.Children.Add(new DelayNode { Id = "nested-first", Name = "分支第一步", Milliseconds = 100 });
            nested.Children.Add(new DelayNode { Id = "nested-second", Name = "分支第二步", Milliseconds = 100 });
            root.Children.Add(new ConditionBranchNode { Id = "branch", Name = "条件", WhenTrue = nested,
                WhenFalse = new DelayNode { Id = "protected", Name = "不成立动作", Milliseconds = 100 } });
            root.Children.Add(new ResourceScopeNode { Id = "scope", Name = "资源范围", Body = new SequenceNode { Id = "body", Name = "正文" } });
            root.Children.Add(new ParallelGroupNode { Id = "parallel", Name = "并行", Branches = { new SequenceNode { Id = "branch-one", Name = "分支一" } } });
            var definition = new TaskDefinition { TaskId = "AppendProbe", Name = "追加位置检查", Root = root };
            var workspace = test.Store.Load(Workspace.Id);
            string beforeFiles = test.ActiveBytes();
            var editor = new TaskEditorView(definition, test.Store.LoadCatalog(workspace), () => test.Store.LoadCatalog(workspace), new TaskDefinition[0]);
            var current = (SequenceNode)editor.Definition.Root;
            var summary = typeof(TaskEditorView).Assembly.GetType("MotionControl.TaskEngine.Wpf.Editing.TaskEditorSelectionSummary")
                .GetMethod("InsertionContext", BindingFlags.Static | BindingFlags.NonPublic);
            string context = (string)summary.Invoke(null, new object[] { editor.Definition, current.Children[0], false });
            Assert(context.Contains("末尾") && !context.Contains("步骤之后"), "左侧新增说明仍指向所选步骤之后。");
            var append = typeof(TaskEditorView).GetMethod("AppendStep", BindingFlags.Instance | BindingFlags.NonPublic);
            var added = new DelayNode { Id = "appended", Name = "新增末步", Milliseconds = 100 };
            append.Invoke(editor, new object[] { added });
            Assert(ReferenceEquals(current.Children.Last(), added) && current.Children[1].Id == "second", "选中第一步后新增没有追加到顺序末尾。");
            Assert(ReferenceEquals(((TreeViewItem)((TreeView)editor.FindName("StepsTree")).SelectedItem).Tag, added), "追加后未定位新增步骤。");

            var currentBranch = current.Children.OfType<ConditionBranchNode>().Single();
            var currentNested = (SequenceNode)currentBranch.WhenTrue;
            editor.FocusNode("nested-first");
            var nestedAdded = new DelayNode { Id = "nested-appended", Name = "分支末步", Milliseconds = 100 };
            append.Invoke(editor, new object[] { nestedAdded });
            Assert(ReferenceEquals(currentNested.Children.Last(), nestedAdded) && currentNested.Children[1].Id == "nested-second"
                && current.Children.Count == 6, "分支内新增越出原顺序或插到所选步骤之后。");
            editor.FocusNode("scope");
            var bodyAdded = new DelayNode { Id = "body-first", Name = "正文首步", Milliseconds = 100 };
            append.Invoke(editor, new object[] { bodyAdded });
            Assert(ReferenceEquals(((SequenceNode)current.Children.OfType<ResourceScopeNode>().Single().Body).Children.Single(), bodyAdded), "新增没有保留资源范围正文入口。");
            editor.FocusNode("parallel");
            typeof(TaskEditorView).GetMethod("Add_Click", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(editor, new object[] { null, new RoutedEventArgs() });
            Assert(current.Children.OfType<ParallelGroupNode>().Single().Branches.Count == 2
                && current.Children.OfType<ParallelGroupNode>().Single().Branches.Last() is SequenceNode, "并行组新增不再创建顺序分支。");

            editor.FocusNode("protected");
            Assert(((Button)editor.FindName("InsertAfterButton")).Visibility == Visibility.Collapsed, "不可排序的条件分支根开放了同级插入。");
            append.Invoke(editor, new object[] { new DelayNode { Id = "rejected", Name = "不应添加", Milliseconds = 100 } });
            Assert(!AllNodes(current).Any(node => node.Id == "rejected"), "新增绕过了条件分支根的结构保护。");
            current.Children.Clear();
            editor.FocusNode(current.Id);
            var first = new DelayNode { Id = "empty-first", Name = "空任务首步", Milliseconds = 100 };
            append.Invoke(editor, new object[] { first });
            Assert(ReferenceEquals(current.Children.Single(), first), "空任务无法通过新增建立首步。");
            Assert(root.Children.Count == 5 && beforeFiles == test.ActiveBytes(), "追加草稿修改了传入定义或运行文件。");
        }

        /// <summary>枚举当前参数区的实际按钮，避免按翻译或同名文本误选入口。</summary>
        private static System.Collections.Generic.IEnumerable<Button> DescendantButtons(DependencyObject parent)
        {
            if (parent is Button button) yield return button;
            foreach (object child in LogicalTreeHelper.GetChildren(parent))
                if (child is DependencyObject dependency)
                    foreach (var nested in DescendantButtons(dependency)) yield return nested;
        }
    }
}
