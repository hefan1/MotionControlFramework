using System.Collections.Generic;

namespace MotionControl.TaskEngine.Definitions
{
    /// <summary>调用 Host 显式登记的设备具名动作；这里只保存稳定 ID、参数和继承的时限。</summary>
    public sealed class DeviceActionNode : TaskNode
    {
        public override string Kind => "DeviceAction";

        /// <summary>设备类库公布的稳定动作 ID，不使用显示名称定位 handler。</summary>
        public string ActionId { get; set; }

        /// <summary>按动作描述符声明的参数名保存文本值；执行前由描述符校验。</summary>
        public Dictionary<string, string> Parameters { get; set; } = new Dictionary<string, string>();
    }
}
