using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MotionControl.Framework.Contracts.Variables;
using MotionControl.Framework.Runtime.Materials;

namespace MotionControl.Framework.Wpf.Materials
{
    /// <summary>工程师页面调用的设备占料位置功能入口；Host 提供当前工程和会话。</summary>
    public interface IMaterialPositionWorkspace
    {
        bool CanConfigure { get; }
        MaterialPositionConfiguration Load();
        MaterialPositionCatalog GetCatalog();
        /// <summary>实现方须重新核对当前身份、设备工程与任务会话，并由配置模块校验和保存。</summary>
        Task SaveAsync(MaterialPositionConfiguration configuration);
        /// <summary>仅返回本次真实反馈；连接失效、变量或 DI 读取失败不得当作无料。</summary>
        Task<MaterialPositionObservation> ObserveAsync(MaterialPositionDefinition position,
            CancellationToken cancellationToken);
    }

    public sealed class MaterialPositionCatalog
    {
        public MaterialPositionCatalog(IReadOnlyList<string> stationIds,
            IReadOnlyList<DeviceVariableDefinition> variables, IReadOnlyList<string> digitalInputNames,
            IReadOnlyDictionary<string, string> stationNames = null)
        {
            StationIds = stationIds;
            Variables = variables;
            DigitalInputNames = digitalInputNames;
            StationNames = stationNames ?? new Dictionary<string, string>();
        }

        public IReadOnlyList<string> StationIds { get; }
        public IReadOnlyList<DeviceVariableDefinition> Variables { get; }
        public IReadOnlyList<string> DigitalInputNames { get; }
        /// <summary>仅供页面显示工位名称；保存和引用仍使用稳定的 StationId。</summary>
        public IReadOnlyDictionary<string, string> StationNames { get; }
    }
}
