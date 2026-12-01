using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace MotionControl.CoordinatedPath.Checks
{
    /// <summary>直接运行控制器解析和派发边界，避免把数值故障带入网络检查进程；不创建运动替身。</summary>
    internal static class ControllerNumericBoundaryChecks
    {
        internal static Task RunAsync()
        {
            foreach (double scalar in new[] { double.MaxValue, double.Epsilon }) CheckProfile(scalar);
            return Task.CompletedTask;
        }

        private static void CheckProfile(double scalar)
        {
            string executable = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,
                "../../../../MotionControl.VirtualController/bin/Release/net48/MotionControl.VirtualController.exe"));
            Type type = Assembly.LoadFrom(executable).GetType("MotionControl.VirtualController.ControllerState", true);
            object state = Activator.CreateInstance(type, BindingFlags.Public | BindingFlags.Instance, null, new object[] { null }, null);
            var timer = (Timer)type.GetField("_leaseWatchdog", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(state);
            timer.Dispose();
            MethodInfo execute = type.GetMethod("Execute");
            JObject Send(JObject request) => (JObject)execute.Invoke(state, new object[] { request });
            string lease = (string)Send(new JObject { ["command"] = "acquireLease" })["leaseId"];
            JObject Command(string name) => new JObject { ["command"] = name, ["leaseId"] = lease };
            for (int axis = 0; axis < 2; axis++)
            {
                var servo = Command("servo"); servo["axis"] = axis; servo["value"] = true; Send(servo);
                var home = Command("home"); home["axis"] = axis; Send(home);
            }
            var bind = Command("bindLinearSafety"); bind["generation"] = 1; bind["channel"] = 900; bind["activeHigh"] = true; Send(bind);
            var move = Command("moveArc"); move["commandId"] = Guid.NewGuid().ToString("N");
            move["targets"] = new JArray {
                new JObject { ["axis"] = 0, ["position"] = 1, ["startPosition"] = 0 },
                new JObject { ["axis"] = 1, ["position"] = 1, ["startPosition"] = 0 } };
            move["centerX"] = 0; move["centerY"] = 1; move["clockwise"] = false;
            move["speed"] = scalar; move["acceleration"] = scalar; move["deceleration"] = scalar;
            bool rejected = false;
            try { Send(move); } catch (TargetInvocationException) { rejected = true; }
            if (!rejected) throw new InvalidOperationException("不可表示的运动时序被当作有效或零时长动作接受：" + scalar);
            // 拒绝后仍须可读反馈和执行停止，不能先登记含 NaN 的活动组再从刷新过程抛错。
            Send(Command("ping"));
            for (int axis = 0; axis < 2; axis++)
            {
                var stop = Command("stop"); stop["axis"] = axis; Send(stop);
                var read = Command("readAxis"); read["axis"] = axis;
                var feedback = Send(read)["axisState"];
                if ((double)feedback["position"] != 0 || (double)feedback["velocity"] != 0 || (bool)feedback["moving"])
                    throw new InvalidOperationException("拒绝极端时序参数后轴状态已发生变化。");
            }
        }
    }
}
