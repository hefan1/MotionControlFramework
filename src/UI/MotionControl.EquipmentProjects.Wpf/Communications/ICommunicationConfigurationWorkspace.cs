using MotionControl.EquipmentProjects.Communications;
using System.Threading.Tasks;

namespace MotionControl.EquipmentProjects.Wpf.Communications
{
    /// <summary>
    /// 通讯配置页只依赖此工程工作区。Host 实现负责当前设备身份、工程权限与保存时的设备状态门禁；
    /// 页面不访问配置路径；联机收发由另行注入的独立通讯运行时执行。
    /// </summary>
    public interface ICommunicationConfigurationWorkspace
    {
        MachineCommunicationConfiguration Load();
        Task<MachineCommunicationConfiguration> SaveAsync(MachineCommunicationConfiguration configuration);
        /// <summary>返回当前禁止编辑或保存的原因；可编辑时返回 null。</summary>
        string GetEditBlockReason();
    }
}
