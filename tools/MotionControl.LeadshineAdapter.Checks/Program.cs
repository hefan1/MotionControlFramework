using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Reflection;
using MotionControl.Adapter.MotionCard.Leadshine;
using MotionControl.Framework.Contracts.Configuration;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.LeadshineAdapter.Checks
{
    /// <summary>不加载厂商 SDK 的配置和断连准入检查。</summary>
    internal static class Program
    {
        /// <summary>验证重复轴、无效当量及断连状态不能执行轴与 IO 操作。</summary>
        private static int Main()
        {
            try
            {
                var axis = new AxisHardwareDefinition
                {
                    ControllerId = "card", Name = "X", AxisNumber = 0,
                    MinimumPosition = -10, MaximumPosition = 10, PositionTolerance = 0.01,
                    SoftLimitEnabled = false
                };
                var input = new DigitalIoHardwareDefinition { ControllerId = "card", Name = "DI", Channel = 1, ActiveHigh = false };
                var output = new DigitalIoHardwareDefinition { ControllerId = "card", Name = "DO", Channel = 1, ActiveHigh = true };
                var equivalents = new Dictionary<string, double> { ["X"] = 1000 };
                var homes = new Dictionary<string, LeadshineHomeProfile> { ["X"] = new LeadshineHomeProfile(33, 1, 2, 1, 1, 0) };
                var nodes = new Dictionary<string, LeadshineAxisNodeAddress> { ["X"] = new LeadshineAxisNodeAddress(1, 0) };
                var card = new LeadshineBusMotionCard("card", 0, 2, new[] { axis }, equivalents, homes, new[] { input }, new[] { output }, nodes);
                CheckUnverifiedInterpolationIsUnavailable(card);
                CheckInterpolationSdkBoundary();
                IAxis logicalAxis = card.Axes.Single();
                var token = CancellationToken.None;
                ExpectFailure(() => logicalAxis.ReadStatusAsync(token).GetAwaiter().GetResult());
                ExpectFailure(() => logicalAxis.EnableServoAsync(token).GetAwaiter().GetResult());
                ExpectFailure(() => logicalAxis.HomeAsync(token).GetAwaiter().GetResult());
                ExpectFailure(() => logicalAxis.MoveAbsoluteAsync(1, new AxisMotionProfile(1, 1, 1), token).GetAwaiter().GetResult());
                ExpectFailure(() => logicalAxis.StartJogAsync(MotionDirection.Positive, new AxisMotionProfile(1, 1, 1), token).GetAwaiter().GetResult());
                ExpectFailure(() => logicalAxis.StopAsync(AxisStopMode.Controlled, token).GetAwaiter().GetResult());
                ExpectFailure(() => card.ReadInputAsync("DI", token).GetAwaiter().GetResult());
                ExpectFailure(() => card.WriteOutputAsync("DO", true, token).GetAwaiter().GetResult());
                using (var canceled = new CancellationTokenSource())
                {
                    canceled.Cancel();
                    ExpectFailure(() => logicalAxis.StopAsync(AxisStopMode.Controlled, canceled.Token).GetAwaiter().GetResult());
                }
                CheckPendingCleanup(card, logicalAxis);
                CheckPositionAgreement();
                bool rejected = false;
                try { new LeadshineBusMotionCard("card", 0, 2, new[] { axis, axis }, equivalents, homes, new[] { input }, new[] { output }, nodes); }
                catch (ArgumentException) { rejected = true; }
                if (!rejected) throw new Exception("重复轴映射没有拒绝。");
                Console.WriteLine("雷赛适配器离线配置与断连准入检查通过；未连接厂商 SDK。");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        /// <summary>核对插补路径参数换算、调用顺序与厂商错误传播；不连接控制器。</summary>
        private static void CheckInterpolationSdkBoundary()
        {
            var sdk = new FakeInterpolationSdk();
            var command = new LeadshineLinearInterpolationCommand(sdk);
            command.Send(2, 1, new ushort[] { 3, 7 }, new double[] { 12, 20 }, new AxisMotionProfile(20, 40, 10));
            if (sdk.Sequence != "profile,line" || sdk.Card != 2 || sdk.Coordinate != 1
                || sdk.AccelerationTime != 0.5 || sdk.DecelerationTime != 2
                || sdk.Axes[0] != 3 || sdk.Axes[1] != 7 || sdk.Positions[1] != 20 || sdk.Mode != 1)
                throw new Exception("雷赛插补参数或调用顺序错误。");
            sdk = new FakeInterpolationSdk { ProfileResult = -3 };
            ExpectFailure(() => new LeadshineLinearInterpolationCommand(sdk).Send(2, 1, new ushort[] { 3, 7 }, new double[] { 12, 20 }, new AxisMotionProfile(20, 40, 10)));
            if (sdk.Sequence != "profile") throw new Exception("雷赛插补曲线设置失败后仍发送了运动。");
            sdk = new FakeInterpolationSdk { LineResult = -4 };
            ExpectFailure(() => new LeadshineLinearInterpolationCommand(sdk).Send(2, 1, new ushort[] { 3, 7 }, new double[] { 12, 20 }, new AxisMotionProfile(20, 40, 10)));
            if (sdk.Sequence != "profile,line") throw new Exception("雷赛插补发送失败前未执行预期调用。");
            sdk = new FakeInterpolationSdk { DoneResult = 0 };
            var control = new LeadshineLinearInterpolationCommand(sdk);
            if (control.IsCoordinateStopped(2, 1)) throw new Exception("坐标系运动中被误认为已停稳。");
            sdk.DoneResult = 1;
            if (!control.IsCoordinateStopped(2, 1)) throw new Exception("坐标系停止状态解析错误。");
            sdk.DoneResult = -1;
            ExpectFailure(() => control.IsCoordinateStopped(2, 1));
            sdk.StopResult = -2;
            ExpectFailure(() => control.StopCoordinate(2, 1));
            sdk.StopResult = 0;
            control.StopCoordinate(2, 1);
            if (sdk.StopMode != 0) throw new Exception("雷赛坐标系未使用受控减速停止模式。");
            sdk = new FakeInterpolationSdk();
            try { new LeadshineLinearInterpolationCommand(sdk).Send(2, 1, new ushort[] { 3, 3 }, new double[] { 12, 20 }, new AxisMotionProfile(20, 40, 10)); }
            catch (ArgumentException) { if (sdk.Sequence == null) return; throw; }
            throw new Exception("重复插补轴未在调用 SDK 前拒绝。");
        }

        /// <summary>只记录插补参数，不调用硬件。</summary>
        private sealed class FakeInterpolationSdk : ILeadshineInterpolationSdk
        {
            public string Sequence;
            public ushort Card, Coordinate, Mode;
            public ushort[] Axes;
            public double[] Positions;
            public double AccelerationTime, DecelerationTime;
            public short ProfileResult, LineResult, DoneResult, StopResult;
            public ushort StopMode;
            public short SetProfile(ushort card, ushort coordinate, double speed, double accelerationTime, double decelerationTime)
            { Sequence = "profile"; Card = card; Coordinate = coordinate; AccelerationTime = accelerationTime; DecelerationTime = decelerationTime; return ProfileResult; }
            public short LineAbsolute(ushort card, ushort coordinate, ushort[] axes, double[] positions, ushort mode)
            { Sequence += ",line"; Axes = axes; Positions = positions; Mode = mode; return LineResult; }
            public short CheckCoordinateDone(ushort card, ushort coordinate) { return DoneResult; }
            public short StopCoordinate(ushort card, ushort coordinate, ushort stopMode) { StopMode = stopMode; return StopResult; }
        }

        /// <summary>未完成组动作派发、单轴互斥及停车验证前，禁止向框架声明雷赛插补能力。</summary>
        private static void CheckUnverifiedInterpolationIsUnavailable(LeadshineBusMotionCard card)
        {
            if ((object)card is ICoordinatedMotionCard)
                throw new Exception("雷赛插补尚未完成 SDK、组停车和命令竞争验证，不能向框架公开插补能力。");
        }

        /// <summary>验证指令与反馈坐标偏差、非有限值均按容差处理。</summary>
        private static void CheckPositionAgreement()
        {
            MethodInfo compare = typeof(LeadshineBusMotionCard).GetMethod("PositionsAgree", BindingFlags.Static | BindingFlags.NonPublic);
            if (!(bool)compare.Invoke(null, new object[] { 1.0, 1.005, 0.01 })
                || (bool)compare.Invoke(null, new object[] { 1.0, 1.02, 0.01 })
                || (bool)compare.Invoke(null, new object[] { double.NaN, 1.0, 0.01 })
                || (bool)compare.Invoke(null, new object[] { 1.0, double.PositiveInfinity, 0.01 }))
                throw new Exception("指令位置与反馈位置的容差边界检查错误。");
        }

        /// <summary>不加载 SDK，验证旧引用的清理门禁和并发停车版本锁存。</summary>
        private static void CheckPendingCleanup(LeadshineBusMotionCard card, IAxis axis)
        {
            Type cardType = typeof(LeadshineBusMotionCard);
            var flags = BindingFlags.Instance | BindingFlags.NonPublic;
            FieldInfo connected = cardType.GetField("connected", flags);
            FieldInfo cleanup = cardType.GetField("cleanupPending", flags);
            MethodInfo begin = cardType.GetMethod("BeginStop", flags);
            MethodInfo finish = cardType.GetMethod("FinishStop", flags);
            PropertyInfo unsettled = axis.GetType().GetProperty("Unsettled", flags);
            connected.SetValue(card, true);
            cleanup.SetValue(card, true);
            try
            {
                ExpectFailure(() => axis.EnableServoAsync(CancellationToken.None).GetAwaiter().GetResult());
                ExpectFailure(() => axis.ResetAlarmAsync(CancellationToken.None).GetAwaiter().GetResult());
                ExpectFailure(() => axis.HomeAsync(CancellationToken.None).GetAwaiter().GetResult());
                ExpectFailure(() => axis.MoveAbsoluteAsync(1, new AxisMotionProfile(1, 1, 1), CancellationToken.None).GetAwaiter().GetResult());
                ExpectFailure(() => axis.StartJogAsync(MotionDirection.Positive, new AxisMotionProfile(1, 1, 1), CancellationToken.None).GetAwaiter().GetResult());
                ExpectFailure(() => card.WriteOutputAsync("DO", true, CancellationToken.None).GetAwaiter().GetResult());
                ExpectFailure(() => card.WriteDigitalOutputChannelAsync(1, true, CancellationToken.None).GetAwaiter().GetResult());
                int first = (int)begin.Invoke(card, new object[] { axis });
                int second = (int)begin.Invoke(card, new object[] { axis });
                finish.Invoke(card, new object[] { axis, second, false });
                finish.Invoke(card, new object[] { axis, first, true });
                if (!(bool)unsettled.GetValue(axis)) throw new Exception("较早停车错误清除了较新停车失败的门禁。");
                int retry = (int)begin.Invoke(card, new object[] { axis });
                finish.Invoke(card, new object[] { axis, retry, true });
                if ((bool)unsettled.GetValue(axis)) throw new Exception("停车重试确认成功后未解除门禁。");
            }
            finally { connected.SetValue(card, false); cleanup.SetValue(card, false); }
        }

        /// <summary>要求断连时抛出明确状态异常。</summary>
        private static void ExpectFailure(Action action)
        {
            try { action(); }
            catch (InvalidOperationException) { return; }
            throw new Exception("断连操作未被拒绝。");
        }
    }
}
