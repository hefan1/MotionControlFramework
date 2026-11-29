using System;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Reflection;
using MotionControl.Adapter.MotionCard.Googol.Gen;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.VendorApi.Googol.Gen;

namespace MotionControl.Adapter.MotionCard.Googol.Gen.Checks
{
    /// <summary>不调用厂商 SDK 的配置与未连接拒绝检查。</summary>
    internal static class Program
    {
        /// <summary>检查轴配置、内核、规划器冲突及未连接的控制入口。</summary>
        private static int Main()
        {
            try
            {
                CheckInterpolationNativeDeclarations();
                CheckInterpolationCalls();
                if (Marshal.SizeOf(typeof(GenNative.TrapParameters)) != 32
                    || Marshal.OffsetOf(typeof(GenNative.TrapParameters), "SmoothTime").ToInt32() != 24
                    || Marshal.SizeOf(typeof(GenNative.JogParameters)) != 24)
                    throw new InvalidOperationException("GEN 点位或点动参数结构与 SDK 默认对齐不一致。");
                CheckIndependentStops();
                CheckDisconnectedOutputs();
                ExpectFailure(() => Create(1, Axis("X", 1, 1), Axis("Y", 2, 1)), "规划器");
                ExpectFailure(() => Create(2, Axis("X", 1, 1)), "内核");
                ExpectFailure(() => Create(1, Axis("X", 1, 33)), "规划器");
                var cancelledStopCard = Create(1, Axis("取消停止检查轴", 1, 1));
                foreach (IAxis cancelledAxis in cancelledStopCard.Axes)
                {
                    using (var cancelled = new CancellationTokenSource())
                    {
                        cancelled.Cancel();
                        ExpectFailure(() => cancelledAxis.StopAsync(AxisStopMode.Controlled, cancelled.Token).GetAwaiter().GetResult(), "未连接");
                        ExpectFailure(() => cancelledAxis.ReadStatusAsync(CancellationToken.None).GetAwaiter().GetResult(), "尚未确认");
                    }
                }
                GenAxisConfiguration original = Axis("X", 1, 1);
                var card = Create(1, original);
                try
                {
                    card.ConnectAsync(CancellationToken.None).GetAwaiter().GetResult();
                    throw new Exception("未核实全卡安全关闭时不应允许连接。");
                }
                catch (NotSupportedException error)
                {
                    if (!error.Message.Contains("禁止连接")) throw;
                }
                if (card.HasPendingCleanup) throw new Exception("未调用 SDK 的连接拒绝不应留下待清理会话。");
                original.Axis.Name = "变更后的名称";
                original.PositionUnitsPerEngineeringUnit = 0;
                if (card.IsConnected || card.Axes.Count != 1) throw new Exception("未连接卡的轴配置状态错误。");
                foreach (IAxis axis in card.Axes)
                {
                    if (axis.Name != "X") throw new Exception("轴映射被外部配置修改，未保持连接期间的配置快照。");
                    ExpectFailure(() => axis.ReadStatusAsync(CancellationToken.None).GetAwaiter().GetResult(), "未连接");
                    ExpectFailure(() => axis.StopAsync(AxisStopMode.Controlled, CancellationToken.None).GetAwaiter().GetResult(), "未连接");
                    ExpectFailure(() => axis.ReadStatusAsync(CancellationToken.None).GetAwaiter().GetResult(), "尚未确认");
                    Task first = Task.Run(() => axis.StopAsync(AxisStopMode.Controlled, CancellationToken.None));
                    Task second = Task.Run(() => axis.StopAsync(AxisStopMode.Controlled, CancellationToken.None));
                    try { Task.WhenAll(first, second).GetAwaiter().GetResult(); }
                    catch (InvalidOperationException error)
                    {
                        if (!error.Message.Contains("未连接")) throw;
                    }
                    if (!first.IsFaulted || !second.IsFaulted)
                        throw new Exception("未连接轴的并发停止请求未全部拒绝。");
                    ExpectFailure(() => axis.ReadStatusAsync(CancellationToken.None).GetAwaiter().GetResult(), "尚未确认");
                }
                Console.WriteLine("固高 GEN 配置和未连接拒绝离线检查通过，未调用 SDK。");
                return 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); return 1; }
        }

        /// <summary>使用替身检查直线段参数顺序、FIFO 与失败时不继续派发。</summary>
        private static void CheckInterpolationCalls()
        {
            var fake = new FakeInterpolationSdk();
            var command = new GenLinearInterpolationCommand(fake);
            var prm = new GenNative.CoordinateParameters { Dimension = 2, Profile = new short[] { 1, 2, 0, 0, 0, 0, 0, 0 }, OriginPosition = new int[8], MaxVelocity = 100, MaxAcceleration = 1 };
            command.ConfigureAndStart(1, 2, 0, prm, 1200, -400, 10, 0.1);
            if (fake.Calls != "configure,clear,line,start" || fake.Mask != 2 || fake.X != 1200 || fake.Y != -400 || fake.EndVelocity != 0)
                throw new InvalidOperationException("GEN 插补调用顺序或参数错误。");
            fake = new FakeInterpolationSdk { ErrorAt = "line" };
            command = new GenLinearInterpolationCommand(fake);
            ExpectFailure(() => command.ConfigureAndStart(1, 2, 0, prm, 1200, -400, 10, 0.1), "77");
            if (fake.Calls != "configure,clear,line") throw new InvalidOperationException("插补线段写入失败后仍启动。");
            fake = new FakeInterpolationSdk();
            command = new GenLinearInterpolationCommand(fake);
            command.ConfigureAndStart(1, 2, 1, prm, 1200, -400, 10, 0.1);
            if (fake.Mask != 2 || fake.Option != 2 || fake.Fifo != 1) throw new InvalidOperationException("GEN FIFO1 启动位或缓存编号错误。");
            short running; int segment;
            command.ReadStatus(1, 2, 1, out running, out segment);
            if (running != 0 || segment != 1) throw new InvalidOperationException("GEN 坐标系状态读取错误。");
            foreach (string errorAt in new[] { "configure", "clear", "start", "status" })
            {
                fake = new FakeInterpolationSdk { ErrorAt = errorAt };
                command = new GenLinearInterpolationCommand(fake);
                if (errorAt == "status") ExpectFailure(() => { short r; int s; command.ReadStatus(1, 2, 0, out r, out s); }, "77");
                else ExpectFailure(() => command.ConfigureAndStart(1, 2, 0, prm, 1200, -400, 10, 0.1), "77");
                if (errorAt == "configure" && fake.Calls != "configure" || errorAt == "clear" && fake.Calls != "configure,clear")
                    throw new InvalidOperationException("GEN 前置步骤失败后仍继续调用 SDK。");
            }
        }

        /// <summary>只记录调用、不访问 DLL 的 GEN 插补替身。</summary>
        private sealed class FakeInterpolationSdk : IGenInterpolationSdk
        {
            public string Calls = "";
            public string ErrorAt;
            public short Mask;
            public short Option, Fifo;
            public int X, Y;
            public double EndVelocity;
            private short Add(string value) { Calls += (Calls.Length == 0 ? "" : ",") + value; return value == ErrorAt ? (short)77 : (short)0; }
            public short SetCoordinate(short core, short coordinate, ref GenNative.CoordinateParameters prm) { return Add("configure"); }
            public short Clear(short core, short coordinate, short fifo) { return Add("clear"); }
            public short LineXY(short core, short coordinate, int x, int y, double velocity, double acceleration, double endVelocity, short fifo) { X=x; Y=y; EndVelocity=endVelocity; Fifo=fifo; return Add("line"); }
            public short Start(short core, short mask, short option) { Mask=mask; Option=option; return Add("start"); }
            public short Status(short core, short coordinate, out short running, out int segment, short fifo) { running=0; segment=1; return Add("status"); }
        }

        /// <summary>离线核对 GEN 手册定义的二维插补结构大小和入口；不加载厂商 DLL。</summary>
        private static void CheckInterpolationNativeDeclarations()
        {
            var type = typeof(GenNative.CoordinateParameters);
            if (Marshal.SizeOf(type) != 80 || Marshal.OffsetOf(type, "Profile").ToInt32() != 2
                || Marshal.OffsetOf(type, "MaxVelocity").ToInt32() != 24
                || Marshal.OffsetOf(type, "OriginPosition").ToInt32() != 44)
                throw new InvalidOperationException("GEN 坐标参数结构与手册默认布局不匹配。");
            foreach (string name in new[] { "GTN_SetCrdPrm", "GTN_CrdClear", "GTN_LnXY", "GTN_CrdStart", "GTN_CrdStatus" })
            {
                var method = typeof(GenNative).GetMethod(name);
                if (method == null || method.ReturnType != typeof(short)) throw new InvalidOperationException("缺少 GEN 插补入口：" + name);
                var import = (DllImportAttribute)Attribute.GetCustomAttribute(method, typeof(DllImportAttribute));
                if (import == null || import.CallingConvention != CallingConvention.StdCall || import.Value != "gen.dll")
                    throw new InvalidOperationException("GEN 插补入口的原生调用约定不正确：" + name);
            }
            var line = typeof(GenNative).GetMethod("GTN_LnXY").GetParameters();
            if (line.Length != 8 || line[2].ParameterType != typeof(int) || line[3].ParameterType != typeof(int))
                throw new InvalidOperationException("GEN XY 脉冲坐标必须使用 Windows 32 位 long。");
            var status = typeof(GenNative).GetMethod("GTN_CrdStatus").GetParameters();
            if (status.Length != 5 || status[2].ParameterType != typeof(short).MakeByRefType()
                || status[3].ParameterType != typeof(int).MakeByRefType())
                throw new InvalidOperationException("GEN 插补状态输出类型不匹配。");
        }

        /// <summary>未建立会话时，通过正式逻辑 IO 入口拒绝读取及写入输出。</summary>
        private static void CheckDisconnectedOutputs()
        {
            var output = new GenOutputConfiguration { Name = "Clamp", PdoByteOffset = 10, Bit = 7, ActiveHigh = false };
            var card = new GenMotionCard("Card", 0, 0, 1, new[] { Axis("X", 1, 1) }, null, new[] { output });
            ExpectFailure(() => card.ReadOutputAsync(output.Name, CancellationToken.None).GetAwaiter().GetResult(), "未连接");
            ExpectFailure(() => card.WriteOutputAsync(output.Name, true, CancellationToken.None).GetAwaiter().GetResult(), "未连接");
        }

        /// <summary>离线验证规划停止失败时仍尝试回零停止，并保留两侧错误。</summary>
        private static void CheckIndependentStops()
        {
            var method = typeof(GenMotionCard).GetMethod("AttemptBothStops", BindingFlags.NonPublic | BindingFlags.Static);
            if (method == null) throw new Exception("缺少停止双路径检查入口。");
            bool homingCalled = false;
            try
            {
                method.Invoke(null, new object[]
                {
                    (Action)(() => throw new InvalidOperationException("规划错误 101")),
                    (Action)(() => { homingCalled = true; throw new InvalidOperationException("回零错误 202"); })
                });
                throw new Exception("双停止失败未报错。");
            }
            catch (TargetInvocationException error)
            {
                var combined = error.InnerException as AggregateException;
                if (!homingCalled || combined == null || combined.InnerExceptions.Count != 2
                    || !combined.InnerExceptions[0].Message.Contains("101") || !combined.InnerExceptions[1].Message.Contains("202"))
                    throw new Exception("双停止路径未保留各自错误。", error);
            }
        }

        /// <summary>建立设备配置中显式使用的 GEN 卡。</summary>
        private static GenMotionCard Create(short core, params GenAxisConfiguration[] axes)
        {
            return new GenMotionCard("Card", 0, 0, core, axes);
        }

        /// <summary>建立用于配置检查的逻辑轴映射。</summary>
        private static GenAxisConfiguration Axis(string name, int axis, short profile)
        {
            return new GenAxisConfiguration
            {
                Axis = new AxisHardwareDefinition { ControllerId = "Card", Name = name, AxisNumber = axis },
                PositionUnitsPerEngineeringUnit = 1000,
                ProfileNumber = profile,
                ProfileUnitsPerEngineeringUnit = 1000,
                DriveEncoderUnitsPerEngineeringUnit = 1000
            };
        }

        /// <summary>确认操作按预期拒绝并报告具体原因。</summary>
        private static void ExpectFailure(Action action, string reason)
        {
            try { action(); }
            catch (InvalidOperationException error)
            {
                if (error.Message.Contains(reason)) return;
                throw;
            }
            throw new Exception("操作未按预期拒绝：" + reason);
        }
    }
}
