using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Wpf.Editing;
namespace MotionControl.OperatorPages.Checks
{
    /// <summary>新增步骤插入位置的只读说明检查，不弹出模态框或执行新增。</summary>
    internal static class V14InsertionContextChecks
    {
        /// <summary>覆盖顺序、普通步骤、资源、条件根、并行分支及缺失对象和长文本。</summary>
        internal static void Run()
        {
            var leaf = new DelayNode { Id = "leaf", Name = "同名", Milliseconds = 20 };
            var scope = new ResourceScopeNode { Id = "scope", Name = "资源", Body = new SequenceNode { Id = "body", Name = "内部顺序" } };
            var branch = new ConditionBranchNode { Id = "condition", Name = "条件" };
            var parallel = new ParallelGroupNode { Id = "parallel", Name = "并行" };
            var root = new SequenceNode { Id = "root", Name = "同名", Children = new List<TaskNode> { leaf, scope, branch, parallel } };
            var task = new TaskDefinition { TaskId = "task", Name = new string('长', 400), Root = root };
            var type = typeof(TaskEditorView).Assembly.GetType("MotionControl.TaskEngine.Wpf.Editing.TaskEditorSelectionSummary");
            var method = type.GetMethod("InsertionContext", BindingFlags.Static | BindingFlags.NonPublic);
            var objects = new TaskNode[] { root, leaf, scope, branch, parallel, new DelayNode { Id = "leaf", Name = "同名" } };
            string[] expected = { "所选顺序结构末尾", "原父列表末尾", "资源范围内部顺序结构末尾", "原父列表末尾", "新增顺序分支", "对象不在当前草稿" };
            for (int i = 0; i < objects.Length; i++)
            {
                string text = (string)method.Invoke(null, new object[] { task, objects[i], false });
                if (!text.Contains(expected[i])) throw new InvalidOperationException("新增步骤说明与当前追加规则不一致：" + expected[i]);
            }
            string english = (string)method.Invoke(null, new object[] { task, leaf, true });
            if (!english.Contains(task.Name + " > " + leaf.Name) || !english.Contains("end of the selected step's existing parent list"))
                throw new InvalidOperationException("英文或对象父级路径缺失");
            var dialogType = typeof(TaskEditorView).Assembly.GetType("MotionControl.TaskEngine.Wpf.Editing.TaskStepTypeDialog");
            var dialog = (Window)Activator.CreateInstance(dialogType, BindingFlags.Instance | BindingFlags.NonPublic, null, new object[] { "en-US", english }, null);
            try
            {
                // 按命名控件和实际所属滚动区域核对，根布局改为 Border/Grid 不影响插入语义。
                var text = (TextBlock)dialog.FindName("InsertionContext");
                var scroll = text == null ? null : LogicalTreeHelper.GetParent(text) as ScrollViewer;
                if (scroll == null || scroll.MaxHeight <= 0 || scroll.MaxHeight > 140
                    || scroll.VerticalScrollBarVisibility != ScrollBarVisibility.Auto || text.Text != english)
                    throw new InvalidOperationException("长插入路径不能完整查看或挤占类型列表");
                var list = (ListBox)dialog.FindName("StepTypes");
                var category = (ComboBox)dialog.FindName("CategoryBox");
                if ((string)category.SelectedValue != "常用" || list.Items.Count != 8
                    || list.Items.Cast<ListBoxItem>().Any(item => !(item.Content is Button)))
                    throw new InvalidOperationException("常用目录或直接添加卡片入口不符合原型");
                category.SelectedValue = "全部";
                if (list.Items.Count != 21 || list.Items.Cast<ListBoxItem>().Count(item => (string)item.Tag == "CoordinatedMove") != 1)
                    throw new InvalidOperationException("目录未提供直线插补配置或丢失现有步骤类型");
                var factory = typeof(TaskEditorView).Assembly.GetType("MotionControl.TaskEngine.Wpf.Editing.TaskEditorNodes")
                    .GetMethod("New", BindingFlags.Static | BindingFlags.NonPublic);
                var coordinated = factory.Invoke(null, new object[] { "CoordinatedMove" }) as CoordinatedMoveNode;
                if (coordinated == null || coordinated.Targets.Count != 2)
                    throw new InvalidOperationException("目录不能建立直线插补草稿。");
                var issues = new MotionControl.TaskEngine.Validation.TaskDeviceCapabilityValidator().ValidateNode("test", coordinated,
                    MotionControl.TaskEngine.MachineDevice.MachineTaskDevice.ExecutionCapabilities);
                if (!issues.Any(issue => issue.Field == "Capability.CoordinatedMove"))
                    throw new InvalidOperationException("未接入的正式设备未拒绝直线插补任务。");
                var search = (TextBox)dialog.FindName("SearchBox");
                search.Text = "MoveAxis";
                if (text.Text != english || list.Items.Count != 2)
                    throw new InvalidOperationException("筛选步骤类型改变了插入上下文或筛选结果不正确");
                if (root.Children.Count != 4 || ((DelayNode)root.Children[0]).Milliseconds != 20) throw new InvalidOperationException("显示上下文修改了草稿");
            }
            finally { dialog.Close(); }
        }
    }
}
