using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Device.Actions;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Wpf.Editing;

namespace MotionControl.TaskEditing.Checks
{
    internal static partial class Program
    {
        /// <summary>仅显式登记的动作可插入，参数表单修改会进入可保存的任务定义。</summary>
        private static void DeviceActionEditor()
        {
            using (var test = new Workspace())
            {
                var registry = new DeviceActionRegistry(new[] { "Vacuum" });
                registry.Register(new DeviceActionDescriptor("tool.pick", "取料",
                    new[] { new DeviceActionParameterDescriptor("force", "力度", DeviceActionParameterType.Number) },
                    new string[0], new[] { "Vacuum" }),
                    (context, token) => System.Threading.Tasks.Task.FromResult(DeviceActionResult.Confirmed));
                var draft = test.Store.Load(Workspace.Id);
                var task = new TaskDefinition { TaskId = "ActionEdit", Name = "设备动作编辑",
                    Root = new SequenceNode { Id = "root", Name = "步骤", Children = new List<TaskNode> {
                        new DeviceActionNode { Id = "pick", Name = "取料", ActionId = "tool.pick",
                            Parameters = new Dictionary<string, string> { { "force", "12" } } } } } };
                var editor = new TaskEditorView(task, test.Store.LoadCatalog(draft), () => test.Store.LoadCatalog(draft),
                    new TaskDefinition[0], registry);
                var fields = (Dictionary<string, FrameworkElement>)typeof(TaskEditorView)
                    .GetField("_fields", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(editor);
                Assert(fields.ContainsKey("Action") && fields.ContainsKey("Param:force"), "未显示已登记动作和参数。");
                ((TextBox)fields["Param:force"]).Text = "18";
                var tryRead = typeof(TaskEditorView).GetMethod("TryRead", BindingFlags.NonPublic | BindingFlags.Instance);
                Assert((bool)tryRead.Invoke(editor, null), "动作参数未从表单读回。");
                var saved = (DeviceActionNode)((SequenceNode)editor.Definition.Root).Children.Single();
                Assert(saved.ActionId == "tool.pick" && saved.Parameters["force"] == "18", "编辑器没有保存稳定动作 ID 和参数。");

                draft.Tasks[0].Definition = editor.Definition;
                var actionStore = new TaskWorkspaceStore(test.Configuration, actions: registry);
                actionStore.SaveDraft(draft);
                saved.ActionId = "tool.unknown";
                Throws(() => actionStore.SaveDraft(draft));
                saved.ActionId = "tool.pick";
                saved.Parameters["force"] = "invalid";
                Throws(() => actionStore.SaveDraft(draft));

                var dialogType = typeof(TaskEditorView).Assembly.GetType("MotionControl.TaskEngine.Wpf.Editing.TaskStepTypeDialog", true);
                var dialog = (Window)Activator.CreateInstance(dialogType, BindingFlags.Instance | BindingFlags.NonPublic,
                    null, new object[] { "zh-CN", "插入", registry }, null);
                var types = (ListBox)dialog.FindName("StepTypes");
                var category = (ComboBox)dialog.FindName("CategoryBox");
                category.SelectedValue = "全部";
                Assert(types.Items.Cast<ListBoxItem>().Any(item => (string)item.Tag == "DeviceAction"), "已登记动作未显示在步骤目录。");
                dialog.Close();
            }
        }
    }
}
