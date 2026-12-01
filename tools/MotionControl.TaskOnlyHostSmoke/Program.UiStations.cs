using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Definitions;
using MotionControl.TaskEngine.Editing;
using MotionControl.TaskEngine.Machine;

namespace MotionControl.TaskOnlyHostSmoke
{
    internal static partial class Program
    {
        /// <summary>仅为新建的 UI 检查工程增加独立工位和单次操作，不改动现有工程或恢复记录。</summary>
        private static void AddUiStations(string root)
        {
            RequireSmokeRoot(root, true);
            var store = new TaskWorkspaceStore(new MachineConfigurationStore(root));
            var draft = store.Load(MachineId);
            var wait = ((SequenceNode)draft.Tasks.Single(task => task.Definition.TaskId == "LoadCycle").Definition.Root)
                .Children.OfType<WaitInputNode>().Single(node => node.Id == "wait-part");
            wait.TimeoutMs = 45000;
            var single = DelayTask("UiCheckAction", "检查夹具位置", 500);
            draft.Tasks.Add(new TaskWorkspaceTask { FileName = "UiCheckAction.json", Definition = single });
            draft.Machine.Stations.Single().OperatorActions = new List<StationOperatorActionConfiguration>
            {
                new StationOperatorActionConfiguration { ActionId = "check", Name = "检查夹具位置", TaskId = single.TaskId }
            };
            foreach (var item in new[] { ("UiWeld", "焊接工位", 2800), ("UiPress", "压合工位", 3200), ("UiInspect", "检测工位", 3600) })
            {
                var task = DelayTask(item.Item1, item.Item2 + "循环", item.Item3);
                draft.Tasks.Add(new TaskWorkspaceTask { FileName = item.Item1 + ".json", Definition = task });
                draft.Machine.Stations.Add(new StationTaskConfiguration { StationId = item.Item1,
                    Name = item.Item2, TaskId = item.Item1, Enabled = true,
                    Mode = StationTaskMode.Cyclic, CycleIntervalMs = 100 });
            }
            store.SaveDraft(draft);
            RequireNoErrors(store.Check(draft));
            store.Apply(draft, out string warning);
            if (!string.IsNullOrWhiteSpace(warning)) throw new InvalidOperationException(warning);
            Console.WriteLine("Created four UI stations and one independent operator action.");
        }

        private static TaskDefinition DelayTask(string id, string name, int milliseconds) =>
            new TaskDefinition { TaskId = id, Name = name, Root = new SequenceNode { Id = id + "Root", Name = name,
                TimeoutMs = 10000, Children = new List<TaskNode> { new DelayNode { Id = id + "Wait",
                    Name = "工艺等待", Milliseconds = milliseconds, TimeoutMs = milliseconds + 1000 } } } };
    }
}
