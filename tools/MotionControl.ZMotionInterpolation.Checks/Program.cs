using System;
using System.Collections.Generic;
using MotionControl.Adapter.MotionCard.ZMotion;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.ZMotionInterpolation.Checks
{
    /// <summary>正运动插补 SDK 边界离线检查；不连接控制器。</summary>
    internal static class Program
    {
        /// <summary>检查参数顺序、错误码和停止失败。</summary>
        private static int Main()
        {
            try
            {
                var sdk = new FakeSdk();
                var command = new ZMotionLinearInterpolationCommand(sdk);
                int[] axes = { 3, 1 }; float[] positions = { 5, 8 };
                command.Send(new IntPtr(7), axes, positions, new AxisMotionProfile(10, 20, 30));
                Expect(string.Join(",", sdk.Calls) == "speed:3:10,accel:3:20,decel:3:30,move:3:1:5:8", "轴顺序、主轴或曲线错误");
                sdk.Calls.Clear(); sdk.Fail = "accel";
                ExpectFailure(() => command.Send(new IntPtr(7), axes, positions, new AxisMotionProfile(10, 20, 30)), "123");
                Expect(!sdk.Calls.Exists(x => x.StartsWith("move")), "曲线失败后仍下发运动");
                sdk.Calls.Clear(); sdk.Fail = "move";
                ExpectFailure(() => command.Send(new IntPtr(7), axes, positions, new AxisMotionProfile(10, 20, 30)), "123");
                sdk.Fail = "stop"; ExpectFailure(() => command.Stop(new IntPtr(7), axes), "123");
                sdk.Fail = null; command.Stop(new IntPtr(7), axes);
                Expect(sdk.Calls.Contains("stop:3:1:0"), "停止模式或轴顺序错误");
                ExpectFailure(() => command.Send(new IntPtr(7), new[] { 1, 1 }, positions, new AxisMotionProfile(1, 1, 1)), "重复");
                Console.WriteLine("正运动插补 SDK 离线检查通过，未连接控制器。"); return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }
        /// <summary>检查预期条件。</summary>
        private static void Expect(bool result, string message) { if (!result) throw new Exception(message); }
        /// <summary>确认操作失败且保留错误信息。</summary>
        private static void ExpectFailure(Action action, string message)
        {
            try { action(); } catch (Exception error) { Expect(error.Message.Contains(message), error.Message); return; }
            throw new Exception("预期失败但操作成功：" + message);
        }
        /// <summary>记录 SDK 入参及注入错误码。</summary>
        private sealed class FakeSdk : IZMotionInterpolationSdk
        {
            internal readonly List<string> Calls = new List<string>();
            internal string Fail;
            public int SetSpeed(IntPtr h, int a, float v) { Calls.Add("speed:" + a + ":" + v); return Fail == "speed" ? 123 : 0; }
            public int SetAccel(IntPtr h, int a, float v) { Calls.Add("accel:" + a + ":" + v); return Fail == "accel" ? 123 : 0; }
            public int SetDecel(IntPtr h, int a, float v) { Calls.Add("decel:" + a + ":" + v); return Fail == "decel" ? 123 : 0; }
            public int MoveAbs(IntPtr h, int[] a, float[] p) { Calls.Add("move:" + a[0] + ":" + a[1] + ":" + p[0] + ":" + p[1]); return Fail == "move" ? 123 : 0; }
            public int Cancel(IntPtr h, int[] a, int mode) { Calls.Add("stop:" + a[0] + ":" + a[1] + ":" + mode); return Fail == "stop" ? 123 : 0; }
        }
    }
}
