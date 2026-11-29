using System;
using System.Linq;
using System.Reflection;
using System.Threading;
using MotionControl.Adapter.MotionCard.ZMotion;
using MotionControl.Framework.Contracts.Motion;

namespace MotionControl.ZMotionSimulatorCheck
{
    /// <summary>离线检查正运动轴的命令所有权，不调用 SDK 或软件控制器。</summary>
    internal static class AxisMotionOwnershipChecks
    {
        /// <summary>验证并发动作、停止续体和失败后的轴所有权交接。</summary>
        internal static int Run()
        {
            try
            {
                var axisConfiguration = new ZMotionAxisConfiguration
                {
                    ControllerId = "C", Name = "X", AxisNumber = 0,
                    UnitsPerEngineeringUnit = 1, MinimumPosition = -10, MaximumPosition = 10
                };
                var card = new ZMotionCard("C", new ZMotionCardConfiguration(),
                    new[] { axisConfiguration }, new ZMotionIoPointConfiguration[0],
                    new ZMotionIoPointConfiguration[0]);
                var axis = (ZMotionAxis)card.Axes.Single();
                Type type = typeof(ZMotionAxis);
                MethodInfo begin = Find(type, "BeginMotion");
                MethodInfo issued = Find(type, "MarkMotionCommandIssued");
                MethodInfo end = Find(type, "EndMotionOwner");
                MethodInfo beginStop = Find(type, "BeginStop");
                MethodInfo endStop = Find(type, "EndStop");

                begin.Invoke(axis, new object[] { false });
                issued.Invoke(axis, null);
                ExpectInvalid(begin, axis, new object[] { false });
                end.Invoke(axis, new object[] { true });
                begin.Invoke(axis, new object[] { false });
                issued.Invoke(axis, null);
                beginStop.Invoke(axis, null);
                endStop.Invoke(axis, new object[] { true });
                ExpectInvalid(begin, axis, new object[] { false });
                end.Invoke(axis, new object[] { false });

                begin.Invoke(axis, new object[] { false });
                beginStop.Invoke(axis, null);
                ExpectCanceled(issued, axis);
                end.Invoke(axis, new object[] { false });
                ExpectInvalid(begin, axis, new object[] { false });
                endStop.Invoke(axis, new object[] { true });

                begin.Invoke(axis, new object[] { false });
                issued.Invoke(axis, null);
                beginStop.Invoke(axis, null);
                end.Invoke(axis, new object[] { false });
                endStop.Invoke(axis, new object[] { false });
                ExpectInvalid(begin, axis, new object[] { false });
                beginStop.Invoke(axis, null);
                endStop.Invoke(axis, new object[] { true });

                // 停止在命令下发前失败，即使原发起方随后退出也必须保留失败锁存。
                begin.Invoke(axis, new object[] { false });
                beginStop.Invoke(axis, null);
                endStop.Invoke(axis, new object[] { false });
                end.Invoke(axis, new object[] { false });
                ExpectInvalid(begin, axis, new object[] { false });
                beginStop.Invoke(axis, null);
                endStop.Invoke(axis, new object[] { false });
                ExpectInvalid(begin, axis, new object[] { false });
                beginStop.Invoke(axis, null);
                endStop.Invoke(axis, new object[] { true });

                // 并发停止必须全部返回；最后失败则继续锁存，后续成功才恢复。
                beginStop.Invoke(axis, null);
                beginStop.Invoke(axis, null);
                endStop.Invoke(axis, new object[] { true });
                ExpectInvalid(begin, axis, new object[] { false });
                endStop.Invoke(axis, new object[] { false });
                ExpectInvalid(begin, axis, new object[] { false });
                beginStop.Invoke(axis, null);
                endStop.Invoke(axis, new object[] { true });

                begin.Invoke(axis, new object[] { true });
                issued.Invoke(axis, null);
                end.Invoke(axis, new object[] { true });
                ExpectInvalid(begin, axis, new object[] { false });
                beginStop.Invoke(axis, null);
                endStop.Invoke(axis, new object[] { true });
                begin.Invoke(axis, new object[] { false });
                end.Invoke(axis, new object[] { false });

                // 已取消的调用方仍需进入停止路径；未连接时应报告连接故障并保持锁存。
                using (var cancelled = new CancellationTokenSource())
                {
                    cancelled.Cancel();
                    try
                    {
                        axis.StopAsync(AxisStopMode.Controlled, cancelled.Token).GetAwaiter().GetResult();
                        throw new InvalidOperationException("未连接时停止未报告故障。");
                    }
                    catch (InvalidOperationException error) when (error.Message.Contains("连接")) { }
                }
                ExpectInvalid(begin, axis, new object[] { false });
                Console.WriteLine("正运动轴命令所有权、停止收尾和失败锁存离线检查通过，未连接 SDK。");
                return 0;
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error);
                return 1;
            }
        }

        /// <summary>查找同一适配器内的轴生命周期方法。</summary>
        private static MethodInfo Find(Type type, string name)
        {
            return type.GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new InvalidOperationException("找不到轴命令方法：" + name);
        }

        /// <summary>确认未完成收尾时拒绝新命令。</summary>
        private static void ExpectInvalid(MethodInfo method, object instance, object[] arguments)
        {
            try { method.Invoke(instance, arguments); }
            catch (TargetInvocationException error) when (error.InnerException is InvalidOperationException) { return; }
            throw new InvalidOperationException("轴命令重入未被拒绝。");
        }

        /// <summary>确认停止已经登记时拒绝即将下发的命令。</summary>
        private static void ExpectCanceled(MethodInfo method, object instance)
        {
            try { method.Invoke(instance, null); }
            catch (TargetInvocationException error) when (error.InnerException is OperationCanceledException) { return; }
            throw new InvalidOperationException("停止后动作仍被允许下发。");
        }
    }
}
