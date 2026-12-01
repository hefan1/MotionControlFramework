using System;
using System.IO;
using System.Linq;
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
            var cycle = task["root"]?["children"]?[0]?["children"] as JArray;
            if (cycle?.Count != 3 || (string)cycle[0]["kind"] != "WaitInput"
                || (string)cycle[0]["inputName"] != "SourcePresent"
                || (string)cycle[1]["kind"] != "ResourceScope"
                || (string)cycle[2]["kind"] != "Delay"
                || (int?)cycle[2]["milliseconds"] != 3000)
                throw new InvalidDataException("Gantry 来料等待、作业区占用与周期让位顺序已变化，未改写任务文件。");
            var matches = task.Descendants().OfType<JObject>().Where(node =>
                (string)node["kind"] == "SetOutput" && (string)node["outputName"] == "Grip"
                && (bool?)node["value"] == true).ToArray();
            if (matches.Length != 1 || !(matches[0].Parent is JArray steps))
                throw new InvalidDataException("Gantry 夹紧步骤结构已变化，未改写任务文件。");
            var original = matches[0];
            string stepId = (string)original["id"];
            if (string.IsNullOrWhiteSpace(stepId))
                throw new InvalidDataException("Gantry 夹紧步骤缺少稳定标识，未改写任务文件。");
            steps[steps.IndexOf(original)] = new JObject {
                ["kind"] = "DeviceAction", ["actionId"] = GantryGripActions.CloseActionId,
                ["parameters"] = new JObject(), ["id"] = stepId,
                ["name"] = "C#夹爪夹紧并确认", ["timeoutMs"] = 3000
            };
            File.WriteAllText(file, task.ToString(Formatting.Indented));
            DeviceProject.Check(root, Program.GantryActionRegistry());
        }
    }
}
