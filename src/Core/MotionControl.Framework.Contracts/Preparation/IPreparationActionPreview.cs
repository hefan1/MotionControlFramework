using System.Collections.Generic;

namespace MotionControl.Framework.Contracts.Preparation
{
    /// <summary>设备准备定义提供的只读动作清单；不得读取或驱动设备。</summary>
    public interface IPreparationActionPreview
    {
        /// <summary>实际可能执行的动作，按设备定义描述；条件分支应明确标示。</summary>
        IReadOnlyList<string> PreparationActions { get; }
    }
}
