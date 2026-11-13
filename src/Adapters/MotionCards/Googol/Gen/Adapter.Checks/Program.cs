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
