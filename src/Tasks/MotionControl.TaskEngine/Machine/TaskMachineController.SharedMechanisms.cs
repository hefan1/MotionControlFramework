using System.Collections.Generic;
using System.Linq;

namespace MotionControl.TaskEngine.Machine
{
    public sealed partial class TaskMachineController
    {
        /// <summary>读取当前会话冻结的机构清单副本；编辑草稿与返回对象都不能改变正在运行的分组或动作绑定。</summary>
        public IReadOnlyList<TaskSharedMechanismConfiguration> GetSharedMechanisms()
        {
            lock (_sync) return _configuration.SharedMechanisms.Select(mechanism => mechanism.Copy()).ToList().AsReadOnly();
        }
    }
}
