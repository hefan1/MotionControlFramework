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
                Assert(types.Items.Count == 20, "全部目录丢失现有支持类型。");
                category.SelectedValue = "常用";
                Render((FrameworkElement)dialog.Content, "step-catalog-flow-zh", 580, 500);
                dialog.Close();
            }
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
