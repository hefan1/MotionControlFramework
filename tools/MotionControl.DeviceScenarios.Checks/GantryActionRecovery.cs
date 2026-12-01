using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using MotionControl.TaskEngine.Device.Actions;
using Newtonsoft.Json.Linq;

namespace MotionControl.DeviceScenarios.Checks
{
    /// <summary>只清理本轮 Gantry 软件控制器故障夹爪；先保存轴、输出、反馈和资源证据。</summary>
    internal static class GantryActionRecovery
    {
        internal static void Run(string root, string exe, DeviceActionRegistry actions)
        {
            var controller = new DeviceController(root, exe, attach: true, actions: actions);
            bool closed = false;
            try
            {
                if (controller.Scenario.Key != "gantry") throw new InvalidOperationException("只能处理 Gantry 验证工程。");
                var axes = new JArray();
                for (int i = 0; i < controller.Scenario.Axes.Length; i++)
                {
                    JObject state = controller.Axis(i);
                    axes.Add(state.DeepClone());
                    if ((bool)state["moving"] || Math.Abs((double)state["velocity"]) > 0.001)
                        throw new InvalidOperationException("仍有运动轴，不处理输出或控制器进程。");
                }
                JObject actuator = (JObject)controller.Raw(new JObject { ["command"] = "readActuator", ["outputChannel"] = 4 })["actuatorState"];
                string[] guards = Directory.GetFiles(Path.Combine(root, "Machine01", "Runtime", "ResourceGuards"), "*.guard", SearchOption.AllDirectories);
                var before = new JObject { ["processId"] = controller.Process.Id, ["axes"] = axes,
                    ["actuator"] = actuator.DeepClone(), ["gripOutput"] = controller.Output(4),
                    ["closedInput"] = controller.Input(4), ["releasedInput"] = controller.Input(5),
                    ["resourceGuardFiles"] = new JArray(guards.Select(Path.GetFileName)) };
                File.WriteAllText(Path.Combine(root, "GantryActionFailureBeforeRecovery.json"), before.ToString());
                Console.WriteLine("保存故障现场：DO4=" + before["gripOutput"] + " DI4=" + before["closedInput"]
                    + " DI5=" + before["releasedInput"] + " guard=" + guards.Length);

                if ((bool?)actuator["stuck"] == true)
                    controller.Raw(new JObject { ["command"] = "setActuatorFault", ["outputChannel"] = 4, ["value"] = false });
                string lease = (string)controller.Raw(new JObject { ["command"] = "acquireLease" })["leaseId"];
                try { controller.Raw(new JObject { ["command"] = "writeOutput", ["leaseId"] = lease, ["channel"] = 4, ["value"] = false }); }
                finally { controller.Raw(new JObject { ["command"] = "releaseLease", ["leaseId"] = lease }); }
                DeviceController.UntilAsync(() => !controller.Output(4) && !controller.Input(4) && controller.Input(5),
                    3000, "夹爪释放反馈未确认，保留控制器。").GetAwaiter().GetResult();
                int pid = controller.Process.Id;
                controller.CloseConfirmedAsync().GetAwaiter().GetResult();
                closed = true;
                using (Process process = Process.GetProcessById(pid))
                {
                    if (!string.Equals(Path.GetFullPath(process.MainModule.FileName), Path.GetFullPath(exe), StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("控制器身份变化，未结束进程。");
                    process.Kill();
                    if (!process.WaitForExit(5000)) throw new IOException("控制器未退出。");
                }
                File.WriteAllText(Path.Combine(root, "GantryActionRecovery.json"), new JObject {
                    ["processId"] = pid, ["gripOutput"] = false, ["closedInput"] = false,
                    ["releasedInput"] = true, ["controllerExited"] = true }.ToString());
                Console.WriteLine("PASS 故障现场已保存、夹爪释放反馈确认、控制器退出 PID=" + pid);
            }
            finally
            {
                if (!closed)
                {
                    Exception cleanup = controller.StopModelTransport();
                    if (cleanup != null) Console.Error.WriteLine("模型连接收尾失败：" + cleanup);
                }
            }
        }
    }
}
