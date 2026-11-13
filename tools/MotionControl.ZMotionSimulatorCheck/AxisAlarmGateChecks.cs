using System;
using System.Reflection;
using MotionControl.Adapter.MotionCard.ZMotion;

namespace MotionControl.ZMotionSimulatorCheck
{
    /// <summary>离线验证正运动轴状态位准入，不连接 SDK 或控制器。</summary>
    internal static class AxisAlarmGateChecks
    {
        /// <summary>确认每种已知报警均拒绝，限位状态交给具体操作处理。</summary>
        internal static int Run()
        {
            try
            {
                var method = typeof(ZMotionCard).GetMethod("EnsureNoActiveAxisAlarm",
                    BindingFlags.NonPublic | BindingFlags.Static);
                if (method == null) throw new InvalidOperationException("找不到轴报警准入检查。");
                method.Invoke(null, new object[] { "X", 0, "定位" });
                method.Invoke(null, new object[] { "X", 1 << 4, "定位" });
                foreach (int bit in new[] { 2, 3, 8, 18, 20, 21, 22 })
                {
                    try
                    {
                        method.Invoke(null, new object[] { "X", 1 << bit, "定位" });
                        throw new InvalidOperationException("报警位 " + bit + " 未被拒绝。");
                    }
                    catch (TargetInvocationException error)
                    {
                        if (!(error.InnerException is InvalidOperationException)
                            || !error.InnerException.Message.Contains("X"))
                            throw;
                    }
                }
                var stopCheck = typeof(ZMotionCard).GetMethod("EnsureStoppedFeedback",
                    BindingFlags.NonPublic | BindingFlags.Static);
                var positionCheck = typeof(ZMotionCard).GetMethod("EnsureFiniteMotionPositions",
                    BindingFlags.NonPublic | BindingFlags.Static);
                if (stopCheck == null || positionCheck == null) throw new InvalidOperationException("找不到运动反馈准入检查。");
                stopCheck.Invoke(null, new object[] { "X", -1, 0f });
                positionCheck.Invoke(null, new object[] { "X", 1f, 1f });
                ExpectInvalidFeedback(stopCheck, new object[] { "X", 0, 0f });
                ExpectInvalidFeedback(stopCheck, new object[] { "X", 1, 0f });
                ExpectInvalidFeedback(stopCheck, new object[] { "X", -1, float.NaN });
                ExpectInvalidFeedback(stopCheck, new object[] { "X", -1, float.PositiveInfinity });
                ExpectInvalidFeedback(stopCheck, new object[] { "X", -1, 0.1f });
                ExpectInvalidFeedback(positionCheck, new object[] { "X", float.NaN, 0f });
                ExpectInvalidFeedback(positionCheck, new object[] { "X", 0f, float.PositiveInfinity });
                CheckHomingCompletionFeedback();
                var defaultConfiguration = new ZMotionCardConfiguration();
                defaultConfiguration.Validate();
                var oldConfiguration = Newtonsoft.Json.JsonConvert.DeserializeObject<ZMotionCardConfiguration>(
                    "{\"schemaVersion\":1,\"address\":\"127.0.0.1\",\"motionTimeoutMilliseconds\":120000}");
                oldConfiguration.Validate();
                if (oldConfiguration.ConnectPhysicalController)
                    throw new InvalidOperationException("旧连接配置错误启用了实体控制器模式。");
                var hardwareConfiguration = new ZMotionCardConfiguration
                {
                    Address = "192.0.2.10",
                    ConnectPhysicalController = true
                };
                hardwareConfiguration.Validate();
                ExpectInvalidConfiguration(new ZMotionCardConfiguration { Address = "192.0.2.10" });
                ExpectInvalidConfiguration(new ZMotionCardConfiguration
                {
                    ConnectPhysicalController = true,
                    Address = "127.0.0.1"
                });
                ExpectInvalidConfiguration(new ZMotionCardConfiguration
                {
                    ConnectPhysicalController = true,
                    Address = "not-an-ip"
                });
                Console.WriteLine("正运动轴报警位和连接配置离线检查通过，未连接 SDK。");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        /// <summary>离线检查回零结果必须属于本次已观察到运动的操作。</summary>
        private static void CheckHomingCompletionFeedback()
        {
            var completionCheck = typeof(ZMotionCard).GetMethod("HasObservedHomingSucceeded",
                BindingFlags.NonPublic | BindingFlags.Static);
            if (completionCheck == null)
                throw new InvalidOperationException("回零完成尚未核对本次运动启动，旧的空闲成功状态可能被误认。");

            ExpectHomingCompletion(completionCheck, false, -1, 1, false);
            ExpectHomingCompletion(completionCheck, true, 0, 1, false);
            ExpectHomingCompletion(completionCheck, true, -1, 0, false);
            ExpectHomingCompletion(completionCheck, true, -1, 2, false);
            ExpectHomingCompletion(completionCheck, true, 1, 1, false);
            ExpectHomingCompletion(completionCheck, true, -1, 1, true);
        }

        /// <summary>确认每组真实状态值只在本次运动和成功结果均成立时通过。</summary>
        private static void ExpectHomingCompletion(MethodInfo method, bool observedMotion, int idle, uint status, bool expected)
        {
            bool actual = (bool)method.Invoke(null, new object[] { observedMotion, idle, status });
            if (actual != expected)
                throw new InvalidOperationException("回零完成判定错误：本次运动=" + observedMotion
                    + "，空闲=" + idle + "，结果=" + status + "。");
        }

        /// <summary>确认运动前收到无效状态时必须保留轴名并拒绝。</summary>
        private static void ExpectInvalidFeedback(MethodInfo method, object[] arguments)
        {
            try
            {
                method.Invoke(null, arguments);
            }
            catch (TargetInvocationException error)
            {
                if (error.InnerException is InvalidOperationException
                    && error.InnerException.Message.Contains("X"))
                    return;
                throw;
            }
            throw new InvalidOperationException("无效运动反馈被错误接受。");
        }

        /// <summary>无效连接模式或地址必须在发起 SDK 连接之前拒绝。</summary>
        private static void ExpectInvalidConfiguration(ZMotionCardConfiguration configuration)
        {
            try
            {
                configuration.Validate();
            }
            catch (InvalidOperationException)
            {
                return;
            }
            throw new InvalidOperationException("无效连接配置被错误接受。");
        }
    }
}
