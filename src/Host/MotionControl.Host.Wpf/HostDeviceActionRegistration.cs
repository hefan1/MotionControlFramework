using MotionControl.TaskEngine.Device.Actions;
using MotionControl.GantryActions;

namespace MotionControl.Host.Wpf
{
    /// <summary>
    /// 设备专属动作的唯一编译期登记点。设备项目类库只实现单个动作，工艺顺序仍由任务列表定义。
    /// 将来接入设备项目时，在 Host 项目中显式引用该类库并在这里逐项 Register。
    /// </summary>
    internal static class HostDeviceActionRegistration
    {
        internal static DeviceActionRegistry Create()
        {
            var actions = new DeviceActionRegistry();
            GantryGripActions.Register(actions);
            return actions;
        }
    }
}
