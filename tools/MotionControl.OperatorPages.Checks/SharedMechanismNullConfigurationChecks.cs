using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows.Controls;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;
using MotionControl.TaskEngine.Wpf.Editing;
using Newtonsoft.Json;

namespace MotionControl.OperatorPages.Checks
{
    /// <summary>无字段的旧工程保持空清单；显式 null 是损坏配置，编辑器不得补空后改变草稿。</summary>
    internal static class SharedMechanismNullConfigurationChecks
    {
        internal static void Run()
        {
            var empty = Machine();
            Construct(empty);
            Require(empty.SharedMechanisms.Count == 0, "旧工程默认空机构列表不能打开。");
            var failures = new List<string>();
            var machine = Machine(); machine.SharedMechanisms = null;
            CheckRejected(machine, "sharedMechanisms=null", failures);
            machine = Machine(); machine.SharedMechanisms.Add(null);
            CheckRejected(machine, "机构记录=null", failures);
            foreach (string property in new[] { "StationIds", "AxisNames", "InputNames", "OutputNames", "PreparationIds", "ResourceNames", "Actions", "TeachPoints" })
            {
                machine = WithMechanism();
                typeof(TaskSharedMechanismConfiguration).GetProperty(property).SetValue(machine.SharedMechanisms[0], null);
                CheckRejected(machine, property + "=null", failures);
            }
            machine = WithMechanism(); machine.SharedMechanisms[0].Actions.Add(null);
            CheckRejected(machine, "动作记录=null", failures);
            machine = WithMechanism(); machine.SharedMechanisms[0].TeachPoints.Add(null);
            CheckRejected(machine, "示教点记录=null", failures);
            Require(failures.Count == 0, string.Join(Environment.NewLine, failures));

            using (var files = new PreviewFiles())
            {
                var page = new TaskConfigurationView(files.Configuration, "TaskEditorPreview", () => null);
                const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Instance;
                var workspace = (TaskWorkspaceDocument)typeof(TaskConfigurationView).GetField("_workspace", flags).GetValue(page);
                workspace.Machine.SharedMechanisms = null;
                string before = JsonConvert.SerializeObject(workspace);
                var panel = new StackPanel();
                typeof(TaskConfigurationView).GetMethod("BuildSharedMechanismEditor", flags).Invoke(page, new object[] { panel });
                Require(JsonConvert.SerializeObject(workspace) == before, "显示关联目录错误时改变了当前草稿。");
                Require(panel.Children.OfType<TextBlock>().Any(text => text.Text.Contains("共用机构关联目录未确认") && text.Text.Contains("null")),
                    "损坏配置没有沿现有目录错误入口显示具体原因。");
            }
        }

        private static void CheckRejected(TaskMachineConfiguration machine, string name, ICollection<string> failures)
        {
            string before = JsonConvert.SerializeObject(machine);
            Exception rejected = null;
            try { Construct(machine); }
            catch (TargetInvocationException error) { rejected = error.InnerException; }
            if (!(rejected is InvalidOperationException) || !rejected.Message.Contains("共用机构") || !rejected.Message.Contains("null"))
                failures.Add(name + "：没有明确拒绝 null 损坏配置。");
            if (JsonConvert.SerializeObject(machine) != before) failures.Add(name + "：打开编辑器或采集表单时修改了原草稿。");
        }

        private static void Construct(TaskMachineConfiguration machine)
        {
            var catalog = new TaskResourceCatalog(new TaskAxisInfo[0], new string[0], new string[0],
                new Dictionary<string, DeviceVariableType>(), new TaskTeachPoint[0]);
            Type type = typeof(TaskConfigurationView).Assembly.GetType("MotionControl.TaskEngine.Wpf.Editing.SharedMechanismConfigurationEditor", true);
            var editor = Activator.CreateInstance(type, BindingFlags.NonPublic | BindingFlags.Instance, null,
                new object[] { machine, catalog, new Dictionary<string, string>(), (Func<Action, bool>)(change => { change(); return true; }) }, null);
            type.GetMethod("Capture", BindingFlags.NonPublic | BindingFlags.Instance).Invoke(editor, null);
        }

        private static TaskMachineConfiguration Machine() => new TaskMachineConfiguration
        {
            MachineId = "Machine01", Name = "空值边界检查",
            Stations = new List<StationTaskConfiguration> { new StationTaskConfiguration { StationId = "Station", Name = "工位" } }
        };
        private static TaskMachineConfiguration WithMechanism()
        {
            var machine = Machine();
            machine.SharedMechanisms.Add(new TaskSharedMechanismConfiguration { Id = "Shared", Name = "机构" });
            return machine;
        }
        private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
    }
}
