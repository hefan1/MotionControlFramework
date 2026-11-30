using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MotionControl.Framework.Runtime.Materials
{
    /// <summary>单机占料位置定义。仅保存工程绑定，不保存运行时占料值或产品身份。</summary>
    public sealed class MaterialPositionConfiguration
    {
        [JsonProperty("schemaVersion", Required = Required.Always)]
        public int SchemaVersion { get; set; } = 1;
        /// <summary>保存时递增，旧窗口的配置不得覆盖较新的位置绑定。</summary>
        [JsonProperty("revision")]
        public int Revision { get; set; }
        [JsonProperty("positions", Required = Required.Always)]
        public List<MaterialPositionDefinition> Positions { get; set; } = new List<MaterialPositionDefinition>();
        [JsonExtensionData]
        public IDictionary<string, JToken> UnknownFields { get; set; }
    }

    /// <summary>一个设备机构上的占料位置，以及可选的实际无料输入。</summary>
    public sealed class MaterialPositionDefinition
    {
        /// <summary>配置及任务引用使用的稳定标识。</summary>
        public string Id { get; set; }
        public string Name { get; set; }
        public string StationId { get; set; }
        /// <summary>任务流程维护的布尔占料变量；其值本身不是物理无料证明。</summary>
        public string OccupiedVariableName { get; set; }
        /// <summary>可选的逻辑 DI；未配置时不得自动确认空料。</summary>
        public string EmptyInputName { get; set; }
        /// <summary>DI 表示无料时的逻辑状态；配置 DI 时必须填写。</summary>
        public bool? EmptyInputExpected { get; set; }
        [JsonExtensionData]
        public IDictionary<string, JToken> UnknownFields { get; set; }
    }
}
