using System;
using System.Linq;
using MotionControl.VirtualController;
using Newtonsoft.Json.Linq;

namespace MotionControl.RotaryHostAcceptance
{
    internal static partial class Program
    {
        /// <summary>只用内存控制器复现带料共同夹持；不启动或结束外部设备进程。</summary>
        private static void GuardUnknownReleaseInMemory()
        {
            var controller = new ControllerState(null);
            JObject Send(string kind, params object[] values)
            {
                var request = new JObject { ["command"] = kind };
                for (int i = 0; i < values.Length; i += 2) request[(string)values[i]] = JToken.FromObject(values[i + 1]);
                return controller.Execute(request);
            }
            for (int axis = 0; axis < 13; axis++)
                Send("configureAxisSensors", "axis", axis, "originInputChannel", 100 + axis * 3,
                    "negativeInputChannel", 101 + axis * 3, "positiveInputChannel", 102 + axis * 3,
                    "originPosition", 0, "originHalfWidth", 0.05,
                    "negativeLimit", axis == 11 ? -125 : -105, "positiveLimit", axis == 11 ? 125 : 105);
            foreach (int output in new[] { 40, 41, 42, 51 })
                Send("configureActuator", "outputChannel", output, "clampInputChannel", output,
                    "releaseInputChannel", output == 51 ? 75 : output + 20, "delayMs", 20);
            foreach (int channel in new[] { 16, 45, 48, 49, 50 })
                Send("configureFeedback", "outputChannel", channel, "inputChannel", channel, "delayMs", 20, "activeHigh", true);
            Send("configureFeedback", "outputChannel", 16, "inputChannel", 68, "delayMs", 20, "activeHigh", true);
            Send("configureFeedback", "outputChannel", 45, "inputChannel", 64, "delayMs", 20, "activeHigh", true);
            Send("configureCamera", "triggerOutputChannel", 6, "acknowledgeInputChannel", 6,
                "completeInputChannel", 14, "okInputChannel", 18, "ngInputChannel", 19,
                "resetOutputChannel", 15, "processingDelayMs", 20, "result", "OK");
            foreach (string name in MaterialKeys.Keys)
            {
                Send("configureMaterialSensors", "name", name,
                    "presentInputChannel", Inputs[name + "有料"], "emptyInputChannel", Inputs[name + "无料"]);
                Send("setMaterialSensorState", "name", name, "state", "empty");
            }
            Send("setInput", "channel", 82, "value", true);
            Send("configureRotaryProductionPlant");
            string lease = (string)Send("acquireLease")["leaseId"];
            JObject Command(string kind, params object[] values)
            {
                Send("heartbeat", "leaseId", lease);
                var request = new JObject { ["command"] = kind, ["leaseId"] = lease };
                for (int i = 0; i < values.Length; i += 2) request[(string)values[i]] = JToken.FromObject(values[i + 1]);
                return controller.Execute(request);
            }
            void Move(int axis, double target)
            {
                Command("move", "axis", axis, "position", target, "speed", axis == 11 ? 360 : 20);
                Wait(() => !(bool)Command("readAxis", "axis", axis)["axisState"]["moving"], "轴未到位", 8000);
            }
            void Output(int channel, bool value)
            {
                Command("writeOutput", "channel", channel, "value", value);
                int feedback = !value && channel >= 40 && channel <= 42 ? channel + 20
                    : !value && channel == 51 ? 75 : channel;
                Wait(() => (bool)Command("readInput", "channel", feedback)["value"],
                    "执行器反馈未到位");
                Send("readRotaryProductionPlant");
            }
            void FeedIntoCurrentCarrier(int clampOutput)
            {
                Move(6, 1); Move(7, 1); Output(40, true);
                Move(7, 0); Move(6, 0); Output(40, false);
                Move(3, 1); Move(1, 1); Output(clampOutput, true);
                Move(1, 0); Move(3, 0);
            }
            void Process(int axis, int output, int resultInput)
            {
                Move(axis, 1); Command("writeOutput", "channel", output, "value", true);
                Wait(() => (bool)Command("readInput", "channel", output)["value"]
                    && (bool)Command("readInput", "channel", resultInput)["value"], "加工反馈未到位");
                Command("writeOutput", "channel", output, "value", false); Move(axis, 0);
            }
            void RejectUnknownCarrier(string carrier, int clampOutput)
            {
                JObject plant = Send("readRotaryProductionPlant");
                Require((string)plant["plant"]["transfer"] == "Shared"
                    && (string)Command("readMaterialSensors", "name", carrier)["materialState"]["name"] == carrier,
                    "没有进入夹位共同夹持阶段：" + carrier);
                foreach (string fault in new[] { "unknown", "conflict" })
                {
                    Send("setMaterialSensorState", "name", carrier, "state", fault);
                    Reject(() => Command("writeOutput", "channel", clampOutput, "value", false), "反馈");
                    Require((bool)Command("readOutput", "channel", clampOutput)["value"]
                        && (bool)Command("readOutput", "channel", 51)["value"], "物料反馈不确定时原夹位或承接夹具被松开：" + carrier);
                    Require((string)Send("readRotaryProductionPlant")["plant"]["transfer"] == "Shared", "共同夹持状态丢失。");
                    Send("setMaterialSensorState", "name", carrier, "state", "present");
                }
            }
            foreach (int axis in Enumerable.Range(0, 13))
            {
                Command("servo", "axis", axis, "value", true);
                Command("home", "axis", axis);
            }
            Move(11, -90);
            Send("setInput", "channel", 4, "value", true);
            FeedIntoCurrentCarrier(41);
            Process(12, 16, 68);
            Move(11, 90);
            Process(2, 45, 64);
            Move(0, 1); Output(51, true);
            RejectUnknownCarrier("A夹位", 41);
            Output(41, false); Move(0, 0);
            Send("setInput", "channel", 65, "value", true);
            Command("writeOutput", "channel", 49, "value", true);
            Wait(() => (bool)Command("readInput", "channel", 49)["value"], "缓存交接反馈未到位");
            Output(51, false);
            Require((string)Send("readRotaryProductionPlant")["plant"]["transfer"] == "Idle", "A 夹位交接未安全完成。");
            FeedIntoCurrentCarrier(42);
            Process(12, 16, 68);
            Move(11, -90);
            Process(2, 45, 64);
            Move(0, 1); Output(51, true);
            RejectUnknownCarrier("B夹位", 42);
            Output(42, false);
            Require((string)Send("readRotaryProductionPlant")["plant"]["transfer"] == "Transit",
                "B 夹位反馈恢复后未按原交接步骤推进。");
            foreach (int axis in Enumerable.Range(0, 13)) Command("stop", "axis", axis);
            Send("releaseLease", "leaseId", lease);
            Console.WriteLine("PASS: A/B 共同夹持时原夹位反馈未知或冲突均拒绝松夹，双夹持输出保持。");
        }
    }
}
