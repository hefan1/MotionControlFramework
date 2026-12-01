using System;
using System.IO;
using MotionControl.GantryActions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MotionControl.DeviceScenarios.Checks
{
    /// <summary>显式创建使用设备 C# 动作的 Gantry 验证工程；普通 create 路径不注入动作。</summary>
    internal static class GantryActionProject
    {
        internal static void Create(string root, int port)
        {
            DeviceProject.Create(ScenarioDefinition.Create("gantry"), root, port);
            string file = Path.Combine(root, "Machine01", "Tasks", "GantryCycle.json");
            var task = JObject.Parse(File.ReadAllText(file));
            var steps = task["root"]?["children"]?[0]?["body"]?["children"] as JArray;
            var original = steps?[2] as JObject;
            if ((string)original?["id"] != "step-3" || (string)original["kind"] != "SetOutput"
                || (string)original["outputName"] != "Grip" || (bool?)original["value"] != true)
                throw new InvalidDataException("Gantry 夹紧步骤结构已变化，未改写任务文件。");
            steps[2] = new JObject {
                ["kind"] = "DeviceAction", ["actionId"] = GantryGripActions.CloseActionId,
                ["parameters"] = new JObject(), ["id"] = "step-3",
                ["name"] = "C#夹爪夹紧并确认", ["timeoutMs"] = 3000
            };
            File.WriteAllText(file, task.ToString(Formatting.Indented));
            DeviceProject.Check(root, Program.GantryActionRegistry());
        }
    }
}
