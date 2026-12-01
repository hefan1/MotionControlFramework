using System.Collections.Generic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MotionControl.EquipmentProjects.Communications
{
    /// <summary>一台设备的通讯连接和报文模板。此文件是工程配置，不表示连接已建立。</summary>
    public sealed class MachineCommunicationConfiguration
    {
        public int SchemaVersion { get; set; } = 1;
        /// <summary>保存时递增；旧页面不能无提示覆盖较新的配置。</summary>
        public int Revision { get; set; }
        public List<CommunicationConnectionConfiguration> Connections { get; set; }
            = new List<CommunicationConnectionConfiguration>();
        public List<CommunicationTemplateConfiguration> Templates { get; set; }
            = new List<CommunicationTemplateConfiguration>();
        [JsonExtensionData]
        public IDictionary<string, JToken> UnknownFields { get; set; }
    }

    /// <summary>连接身份、端点和报文边界；保存参数不建立连接。</summary>
    public sealed class CommunicationConnectionConfiguration
    {
        public string Id { get; set; }
        public string Name { get; set; }
        /// <summary>tcp-client、tcp-server、serial、modbus-tcp、modbus-rtu、file-transfer、custom 或 simulation。</summary>
        public string Transport { get; set; }
        public string Host { get; set; }
        public int? Port { get; set; }
        public string PortName { get; set; }
        public int? BaudRate { get; set; }
        public int? DataBits { get; set; }
        public string Parity { get; set; }
        public int? StopBits { get; set; }
        /// <summary>Modbus 客户端或服务端角色；内置运行时只支持客户端，服务端须另有寄存器映射实现。</summary>
        public string Role { get; set; }
        public int? UnitId { get; set; }
        public string CustomType { get; set; }
        public string Endpoint { get; set; }
        public string Description { get; set; }
        public string LocalPeerId { get; set; }
        /// <summary>连接及单次收发的总超时，毫秒；取消或超时会关闭该会话，避免迟到回复串入下一次请求。</summary>
        public int TimeoutMilliseconds { get; set; } = 3000;
        /// <summary>文本报文的结束标记，支持 CRLF、LF 或 CR；接收时保留不完整尾帧。</summary>
        public string TextTerminator { get; set; } = "\r\n";
        /// <summary>文本编码：utf-8、ascii 或 gb18030。</summary>
        public string TextEncoding { get; set; } = "utf-8";
        [JsonExtensionData]
        public IDictionary<string, JToken> UnknownFields { get; set; }
    }

    /// <summary>可复用的基础文本报文模板；具体任务步骤负责变量绑定和执行。</summary>
    public sealed class CommunicationTemplateConfiguration
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string ConnectionId { get; set; }
        public string Request { get; set; } = string.Empty;
        public string Response { get; set; } = string.Empty;
        [JsonExtensionData]
        public IDictionary<string, JToken> UnknownFields { get; set; }
    }
}
