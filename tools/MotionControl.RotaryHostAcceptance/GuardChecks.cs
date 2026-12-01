using System;
using System.Linq;
using System.Threading;
using Newtonsoft.Json.Linq;

namespace MotionControl.RotaryHostAcceptance
{
    internal static partial class Program
    {
        /// <summary>独立验证设备模型能拒绝错误的动作顺序，而不是只验证正确配置能运行。</summary>
        private static void GuardCheck(string exe)
        {
            const int port = 19763;
            using (var controller = StartController(exe, port, new string('b', 64)))
            {
                string lease = null;
                try
                {
                    SetupController(port);
                    Reject(() => SetInput(port, 41, true), "不能直接改写");
                    Reject(() => Raw(port, new JObject { ["command"] = "removeCamera" }), "不可更改依赖模型");
                    lease = (string)Raw(port, new JObject { ["command"] = "acquireLease" })["leaseId"];
                    JObject Command(string kind, params object[] values)
                    {
                        Raw(port, new JObject { ["command"] = "heartbeat", ["leaseId"] = lease });
                        var request = new JObject { ["command"] = kind, ["leaseId"] = lease };
                        for (int i = 0; i < values.Length; i += 2) request[(string)values[i]] = JToken.FromObject(values[i + 1]);
                        return Raw(port, request);
                    }
                    void Move(int axis, double target)
                    {
                        Command("move", "axis", axis, "position", target, "speed", axis == 11 ? 360 : 20);
                        Wait(() => !(bool)Command("readAxis", "axis", axis)["axisState"]["moving"], "轴未到位");
                    }
                    void Output(int channel, bool value)
                    {
                        Command("writeOutput", "channel", channel, "value", value);
                        Thread.Sleep(180); Raw(port, new JObject { ["command"] = "readRotaryProductionPlant" });
                    }
                    for (int i = 0; i < 13; i++) { Command("servo", "axis", i, "value", true); Command("home", "axis", i); }
                    Move(11, -90);
                    SetInput(port, 82, false);
                    Reject(() => Move(11, 90), "旋转区被占用");
                    SetInput(port, 82, true);
                    Reject(() => Command("jog", "axis", 12, "speed", 1), "未声明点动");
                    Move(6, 1); Move(7, 1);
                    Reject(() => Move(6, 0), "未让位"); Move(7, 0);
                    SetInput(port, 4, true); Move(7, 1); Output(40, true);
                    Reject(() => Output(40, false), "取料松开前");
                    Move(7, 0); Move(6, 0); Output(40, false);
                    Move(3, 1); Move(1, 1); Output(41, true); Move(1, 0); Move(3, 0);
                    Reject(() => Output(41, false), "共同夹持");
                    Move(12, 1); Output(16, true); Output(16, false); Move(12, 0);
                    Command("move", "axis", 11, "position", 90d, "speed", 30d);
                    Reject(() => Command("move", "axis", 2, "position", 1d, "speed", 20d), "转台未停稳");
                    Wait(() => !(bool)Command("readAxis", "axis", 11)["axisState"]["moving"], "转台未到位", 8000);
                    Move(2, 1); Output(45, true); Output(45, false); Move(2, 0); Move(0, 1); Output(51, true);
                    Reject(() => Move(0, 0), "原夹位未释放");
                    Output(41, false); Move(0, 0);
                    Reject(() => Output(51, false), "缓存承接未确认");
                    Console.WriteLine("PASS: 反馈所有权、点动、Z让位、转台反向互锁及共同夹持保护。");
                }
                finally
                {
                    if (lease != null)
                        try { Raw(port, new JObject { ["command"] = "releaseLease", ["leaseId"] = lease }); }
                        catch (Exception error) { Console.Error.WriteLine("释放检查租约失败：" + error.Message); }
                    bool stopped = Enumerable.Range(0, 13).All(i => !(bool)Raw(port, new JObject { ["command"] = "readAxis", ["axis"] = i })["axisState"]["moving"]);
                    if (stopped && !controller.HasExited) { controller.Kill(); controller.WaitForExit(5000); }
                }
            }
        }

        private static void Reject(Action action, string reason)
        {
            try { action(); }
            catch (InvalidOperationException error) { Require(error.Message.Contains(reason), "拒绝原因不正确：" + error.Message); return; }
            throw new InvalidOperationException("错误动作未被拒绝：" + reason);
        }

        private static void Wait(Func<bool> ready, string reason, int milliseconds = 5000)
        {
            DateTime end = DateTime.UtcNow.AddMilliseconds(milliseconds);
            while (DateTime.UtcNow < end) { if (ready()) return; Thread.Sleep(15); }
            throw new TimeoutException(reason);
        }
    }
}
