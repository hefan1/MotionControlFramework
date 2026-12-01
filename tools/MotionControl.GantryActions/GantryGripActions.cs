using System;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.TaskEngine.Device;
using MotionControl.TaskEngine.Device.Actions;

namespace MotionControl.GantryActions
{
    /// <summary>
    /// 双轴龙门设备的夹爪夹紧动作。工序顺序由任务文件负责；本类只核对 Z 轴避让位置、
    /// 下发夹紧输出并等待两路真实到位反馈。设备项目可按自身逻辑名称编写同类动作。
    /// </summary>
    public static class GantryGripActions
    {
        public const string CloseActionId = "gantry.closeGrip";
        private const string AxisName = "Gantry_Z";
        private const string OutputName = "Grip";
        private const string ClosedInput = "GripClosed";
        private const string ReleasedInput = "GripReleased";
        private const double PickPosition = 10;
        private const double PositionTolerance = 0.05;

        /// <summary>只在该设备的 Host 编译期登记；缺少此类库时通用 Host 不认识该动作。</summary>
        public static void Register(DeviceActionRegistry actions)
        {
            if (actions == null) throw new ArgumentNullException(nameof(actions));
            actions.Register(new DeviceActionDescriptor(CloseActionId, "龙门夹爪夹紧并确认",
                new DeviceActionParameterDescriptor[0],
                new[] { "Axis:" + AxisName, "Output:" + OutputName },
                new string[0]), CloseAsync);
        }

        private static async Task<DeviceActionResult> CloseAsync(DeviceActionContext context, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            ITaskDevice device = context.Device;
            TaskAxisState axis = device.ReadAxis(AxisName);
            if (axis == null || !axis.Enabled || !axis.Homed || axis.IsBusy || !string.IsNullOrEmpty(axis.Alarm)
                || double.IsNaN(axis.Position) || double.IsInfinity(axis.Position)
                || Math.Abs(axis.Position - PickPosition) > PositionTolerance)
                return DeviceActionResult.Unconfirmed(AxisName + " 未确认在取料位置停稳，禁止夹紧。");

            bool? output = device.ReadOutput(OutputName);
            bool? closed = device.ReadInput(ClosedInput);
            bool? released = device.ReadInput(ReleasedInput);
            if (!output.HasValue || !closed.HasValue || !released.HasValue || closed == released)
                return DeviceActionResult.Unconfirmed("夹爪输出或双到位反馈未知、冲突，未下发夹紧。");
            if (output == true)
                return closed == true && released == false
                    ? DeviceActionResult.Confirmed
                    : DeviceActionResult.Unconfirmed("夹紧输出已触发，但夹爪未确认到位。");
            if (closed == true || released == false)
                return DeviceActionResult.Unconfirmed("夹爪输出与松开到位反馈不一致，未下发夹紧。");

            token.ThrowIfCancellationRequested();
            device.WriteOutput(OutputName, true);
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(1800);
            while (DateTime.UtcNow < deadline)
            {
                if (token.IsCancellationRequested)
                    return DeviceActionResult.Unconfirmed("夹紧等待被中断，夹爪保持输出但到位状态待核查。");
                output = device.ReadOutput(OutputName);
                closed = device.ReadInput(ClosedInput);
                released = device.ReadInput(ReleasedInput);
                if (output != true || !closed.HasValue || !released.HasValue || (closed == true && released == true))
                    return DeviceActionResult.Unconfirmed("夹紧过程的输出或双到位反馈未知、冲突。");
                if (closed == true && released == false) return DeviceActionResult.Confirmed;
                await Task.Delay(20).ConfigureAwait(false);
            }
            return DeviceActionResult.Unconfirmed("夹爪夹紧超时，保持输出并等待现场核查。");
        }
    }
}
