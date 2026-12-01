using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Newtonsoft.Json.Linq;
using System.Threading;
using MotionControl.Framework.Runtime.Configuration;

namespace MotionControl.RotaryHostAcceptance
{
    internal static partial class Program
    {
        private static string ProjectSession(string root)
        {
            string id = File.ReadAllText(Path.Combine(root, "ProjectSession.id"), Encoding.UTF8).Trim();
            Require(Guid.TryParseExact(id, "N", out Guid value) && value != Guid.Empty, "工程会话无效。");
            using (var hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(
                Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant() + "|" + id))).Replace("-", "").ToLowerInvariant();
        }

        /// <summary>建立独立设备反馈模型；不获取运动租约，不替 Host 操作轴。</summary>
        private static void SetupController(int port)
        {
            for (int axis = 0; axis < 13; axis++)
                Raw(port, new JObject { ["command"] = "configureAxisSensors", ["axis"] = axis,
                    ["originInputChannel"] = 100 + axis * 3, ["negativeInputChannel"] = 101 + axis * 3, ["positiveInputChannel"] = 102 + axis * 3,
                    ["originPosition"] = 0, ["originHalfWidth"] = 0.05, ["negativeLimit"] = axis == 11 ? -125 : -105, ["positiveLimit"] = axis == 11 ? 125 : 105 });
            foreach (int output in new[] { 40, 41, 42, 51 })
                Raw(port, new JObject { ["command"] = "configureActuator", ["outputChannel"] = output, ["clampInputChannel"] = output,
                    ["releaseInputChannel"] = output == 51 ? 75 : output + 20, ["delayMs"] = 70 });
            foreach (int channel in new[] { 16, 45, 48, 49, 50 })
                Raw(port, new JObject { ["command"] = "configureFeedback", ["outputChannel"] = channel, ["inputChannel"] = channel, ["delayMs"] = 120, ["activeHigh"] = true });
            foreach (var pair in new[] { new[] { 16, 68 }, new[] { 45, 64 } })
                Raw(port, new JObject { ["command"] = "configureFeedback", ["outputChannel"] = pair[0], ["inputChannel"] = pair[1], ["delayMs"] = 150, ["activeHigh"] = true });
            Raw(port, new JObject { ["command"] = "configureCamera", ["triggerOutputChannel"] = 6, ["acknowledgeInputChannel"] = 6,
                ["completeInputChannel"] = 14, ["okInputChannel"] = 18, ["ngInputChannel"] = 19,
                ["resetOutputChannel"] = 15, ["processingDelayMs"] = 180, ["result"] = "OK" });
            foreach (string position in MaterialKeys.Keys)
            {
                Raw(port, new JObject { ["command"] = "configureMaterialSensors", ["name"] = position,
                    ["presentInputChannel"] = Inputs[position + "有料"], ["emptyInputChannel"] = Inputs[position + "无料"] });
                Raw(port, new JObject { ["command"] = "setMaterialSensorState", ["name"] = position, ["state"] = "empty" });
            }
            foreach (int input in new[] { 65, 66, 67, 82, 83, 84, 85, 86, 87, 88, 89 })
                SetInput(port, input, true);
            Raw(port, new JObject { ["command"] = "configureRotaryProductionPlant" });
        }

        private static void SetInput(int port, int channel, bool value) => Raw(port, new JObject { ["command"] = "setInput", ["channel"] = channel, ["value"] = value });

        private static int ProjectPort(string root) => (int)new MachineConfigurationStore(root).LoadJson<JObject>(MachineId, "Parameters/ControllerBackend.json")["port"];

        /// <summary>为正式 Host 保持独立设备模型；初始伺服上电但尚未回零，由 Host 的准备任务建立坐标。</summary>
        private static void Serve(string root, string exe)
        {
            int port = ProjectPort(root);
            string stopFile = Path.Combine(root, "EndAcceptanceController.flag");
            Require(!File.Exists(stopFile), "停止标记已存在，请使用新的独立工程。");
            using (var controller = StartController(exe, port, ProjectSession(root)))
            {
                SetupController(port);
                string lease = (string)Raw(port, new JObject { ["command"] = "acquireLease" })["leaseId"];
                for (int i = 0; i < 13; i++) Raw(port, new JObject { ["command"] = "servo", ["leaseId"] = lease, ["axis"] = i, ["value"] = true });
                Raw(port, new JObject { ["command"] = "releaseLease", ["leaseId"] = lease });
                Console.WriteLine("设备模型已就绪，控制器 PID=" + controller.Id + "，端口=" + port + "；十三轴未回零，等待正式 Host 初始化。");
                while (!File.Exists(stopFile)) { if (controller.HasExited) throw new InvalidOperationException("设备模型控制器意外退出。"); Thread.Sleep(250); }
                for (int i = 0; i < 13; i++)
                {
                    JObject state = (JObject)Raw(port, new JObject { ["command"] = "readAxis", ["axis"] = i })["axisState"];
                    Require(!(bool)state["moving"] && Math.Abs((double)state["velocity"]) < 0.001, "结束时轴未停稳，保留控制器进程：" + i);
                }
                File.WriteAllText(Path.Combine(root, "FormalHostControllerResult.json"), Raw(port, new JObject { ["command"] = "readRotaryProductionPlant" }).ToString());
                controller.Kill(); controller.WaitForExit(5000); Console.WriteLine("已确认十三轴停稳并关闭本轮设备模型。");
            }
        }
    }
}
