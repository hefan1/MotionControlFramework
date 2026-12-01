using System;
using System.Collections.Generic;
using System.Linq;

namespace MotionControl.EquipmentProjects.Communications
{
    /// <summary>离线检查通讯工程资料；不会打开端口或把配置当作实际连接状态。</summary>
    public static class MachineCommunicationConfigurationValidator
    {
        private static readonly HashSet<string> Transports = new HashSet<string>(new[]
        {
            "tcp-client", "tcp-server", "serial", "modbus-tcp", "modbus-rtu",
            "file-transfer", "custom", "simulation"
        }, StringComparer.Ordinal);

        public static IReadOnlyList<string> Validate(MachineCommunicationConfiguration configuration)
        {
            var issues = new List<string>();
            if (configuration == null) return new[] { "通讯配置不能为空。" };
            if (configuration.SchemaVersion != 1) issues.Add("只支持通讯配置 schemaVersion=1。");
            if (configuration.Revision < 0) issues.Add("通讯配置 revision 不能小于零。");
            if (configuration.UnknownFields?.Count > 0) issues.Add("通讯配置包含当前版本不支持的字段："
                + string.Join("、", configuration.UnknownFields.Keys));
            if (configuration.Connections == null || configuration.Connections.Count > 128)
                issues.Add("通讯连接必须是列表，且最多 128 个。");
            if (configuration.Templates == null || configuration.Templates.Count > 256)
                issues.Add("报文模板必须是列表，且最多 256 个。");
            if (configuration.Connections == null || configuration.Templates == null) return issues.AsReadOnly();

            var connections = new Dictionary<string, CommunicationConnectionConfiguration>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < configuration.Connections.Count; index++)
            {
                var item = configuration.Connections[index];
                string prefix = "连接第 " + (index + 1) + " 项：";
                if (item == null) { issues.Add(prefix + "记录为空。"); continue; }
                if (!ValidId(item.Id)) issues.Add(prefix + "ID 无效。");
                else if (connections.ContainsKey(item.Id)) issues.Add(prefix + "ID 重复：" + item.Id);
                else connections.Add(item.Id, item);
                if (!ValidName(item.Name)) issues.Add(prefix + "名称无效。");
                if (!Transports.Contains(item.Transport ?? string.Empty)) issues.Add(prefix + "通讯类型不受支持：" + item.Transport);
                if (!OptionalText(item.Endpoint, 1024) || !OptionalText(item.Description, 4096))
                    issues.Add(prefix + "端点说明或参数说明过长。");
                if (item.UnknownFields?.Count > 0) issues.Add(prefix + "包含当前版本不支持的字段："
                    + string.Join("、", item.UnknownFields.Keys));
                if (item.TimeoutMilliseconds < 100 || item.TimeoutMilliseconds > 120000)
                    issues.Add(prefix + "超时须为 100–120000 毫秒。");
                if (item.TextTerminator != "\r\n" && item.TextTerminator != "\n" && item.TextTerminator != "\r")
                    issues.Add(prefix + "文本终止符须为 CRLF、LF 或 CR。");
                if (item.TextEncoding != "utf-8" && item.TextEncoding != "ascii" && item.TextEncoding != "gb18030")
                    issues.Add(prefix + "文本编码须为 utf-8、ascii 或 gb18030。");
                if (item.Transport == "custom" && !ValidId(item.CustomType))
                    issues.Add(prefix + "自定义类型标识无效。");
                if (item.Transport == "tcp-client" || item.Transport == "tcp-server" || item.Transport == "modbus-tcp")
                {
                    if (!ValidName(item.Host)) issues.Add(prefix + "请填写主机或监听地址。");
                    if (!Between(item.Port, 1, 65535)) issues.Add(prefix + "端口须为 1–65535。");
                }
                if (item.Transport == "serial" || item.Transport == "modbus-rtu")
                {
                    if (!ValidName(item.PortName) || !Between(item.BaudRate, 1, 4000000)
                        || !Between(item.DataBits, 5, 8) || !new[] { "none", "even", "odd" }.Contains(item.Parity)
                        || !new[] { 1, 2 }.Contains(item.StopBits ?? 0))
                        issues.Add(prefix + "串口名称、波特率、数据位、校验或停止位无效。");
                }
                if (item.Transport == "modbus-tcp" || item.Transport == "modbus-rtu")
                {
                    if (item.Role != "client" && item.Role != "server")
                        issues.Add(prefix + "Modbus 工作角色必须是客户端或服务端。");
                    int minimum = item.Transport == "modbus-rtu" ? 1 : 0;
                    int maximum = item.Transport == "modbus-rtu" ? 247 : 255;
                    if (!Between(item.UnitId, minimum, maximum)) issues.Add(prefix + "Modbus 单元号无效。");
                }
            }

            foreach (var item in configuration.Connections.Where(value => value != null && !string.IsNullOrWhiteSpace(value.LocalPeerId)))
            {
                if (!connections.TryGetValue(item.LocalPeerId, out var peer) || ReferenceEquals(item, peer))
                {
                    issues.Add("连接 " + item.Id + " 的本地对端不存在或指向自身：" + item.LocalPeerId);
                    continue;
                }
                bool compatible = item.Transport == "tcp-client" && peer.Transport == "tcp-server"
                    && SameTcpEndpoint(item, peer)
                    || item.Transport == "modbus-tcp" && peer.Transport == "modbus-tcp"
                        && item.Role == "client" && peer.Role == "server"
                        && SameTcpEndpoint(item, peer) && item.UnitId == peer.UnitId
                    || item.Transport == "modbus-rtu" && peer.Transport == "modbus-rtu"
                        && item.Role == "client" && peer.Role == "server"
                        && SameSerialFormat(item, peer) && item.UnitId == peer.UnitId;
                if (!compatible) issues.Add("连接 " + item.Id + " 的本地对端类型、角色或端点不匹配。");
            }

            var templateIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < configuration.Templates.Count; index++)
            {
                var item = configuration.Templates[index];
                string prefix = "模板第 " + (index + 1) + " 项：";
                if (item == null) { issues.Add(prefix + "记录为空。"); continue; }
                if (!ValidId(item.Id) || !templateIds.Add(item.Id)) issues.Add(prefix + "ID 无效或重复。");
                if (!ValidName(item.Name)) issues.Add(prefix + "名称无效。");
                if (!ValidId(item.ConnectionId) || !connections.TryGetValue(item.ConnectionId, out var owner))
                    issues.Add(prefix + "所属连接不存在：" + item.ConnectionId);
                else if (owner.Transport == "modbus-tcp" || owner.Transport == "modbus-rtu")
                    issues.Add(prefix + "Modbus 点表不使用文本报文模板。");
                if (item.Request == null || item.Request.Length > 16384 || item.Response == null || item.Response.Length > 16384)
                    issues.Add(prefix + "发送模板或回复示例无效，最多 16384 字符。");
                if (item.UnknownFields?.Count > 0) issues.Add(prefix + "包含当前版本不支持的字段："
                    + string.Join("、", item.UnknownFields.Keys));
            }
            return issues.AsReadOnly();
        }

        private static bool Between(int? value, int minimum, int maximum)
            => value.HasValue && value.Value >= minimum && value.Value <= maximum;

        private static bool SameTcpEndpoint(CommunicationConnectionConfiguration client,
            CommunicationConnectionConfiguration server)
            => client.Port == server.Port
                && (string.Equals(client.Host, server.Host, StringComparison.OrdinalIgnoreCase)
                    || server.Host == "0.0.0.0" || server.Host == "::");

        // RTU 两端可使用不同串口（例如虚拟串口对）；这里只核对协议参数，物理配对由设备项目验证。
        private static bool SameSerialFormat(CommunicationConnectionConfiguration client,
            CommunicationConnectionConfiguration server)
            => client.BaudRate == server.BaudRate && client.DataBits == server.DataBits
                && client.Parity == server.Parity && client.StopBits == server.StopBits;

        private static bool OptionalText(string value, int maximum)
            => value == null || value.Length <= maximum;

        private static bool ValidName(string value)
            => !string.IsNullOrWhiteSpace(value) && value.Length <= 120;

        private static bool ValidId(string value)
            => !string.IsNullOrWhiteSpace(value) && value.Length <= 120 && value.Trim() == value
                && value != "__proto__" && value != "prototype" && value != "constructor"
                && !value.Any(char.IsControl);
    }
}
