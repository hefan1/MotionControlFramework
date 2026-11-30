using System;
using System.Collections.Generic;
using System.Linq;

namespace MotionControl.Framework.Contracts.Preparation
{
    /// <summary>设备准备项可选的只读定义摘要；不读取现场，也不决定命令准入。</summary>
    public interface IPreparationDefinitionPreview
    {
        PreparationDefinitionSummary DefinitionSummary { get; }
    }

    /// <summary>准备配置安装时冻结的操作员说明；当前状态仍以工位准备快照为准。</summary>
    public sealed class PreparationDefinitionSummary
    {
        public PreparationDefinitionSummary(string taskName, IEnumerable<string> relatedStations,
            IEnumerable<string> acceptanceConditions)
        {
            TaskName = taskName;
            RelatedStations = Array.AsReadOnly((relatedStations ?? Enumerable.Empty<string>()).ToArray());
            AcceptanceConditions = Array.AsReadOnly((acceptanceConditions ?? Enumerable.Empty<string>()).ToArray());
        }

        /// <summary>任务列表准备项的任务名称；其他准备来源可留空。</summary>
        public string TaskName { get; }
        /// <summary>仅供定位的生产工位说明；不构成准备依赖。</summary>
        public IReadOnlyList<string> RelatedStations { get; }
        /// <summary>设备定义的验收目标；不是当前测量结果。</summary>
        public IReadOnlyList<string> AcceptanceConditions { get; }
    }
}
