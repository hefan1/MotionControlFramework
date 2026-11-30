using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MotionControl.EquipmentProjects
{
    public sealed partial class MachineProjectPackageService
    {
        /// <summary>控制器选择只改变单卡声明、后端及明确选择的连接文件。</summary>
        private const string ControllerCardPath = "HardwareConfig/MotionCards.json";
        /// <summary>Host 在进程启动时读取的后端选择文件。</summary>
        private const string ControllerBackendPath = "Parameters/ControllerBackend.json";

        /// <summary>在当前工程的快照上预检后端、单卡类型、轴通道容量及厂商连接配置，不写入工程。</summary>
        public MachineProjectPreview PreviewControllerChange(MachineProjectCardSelection selection, int? softwarePort, string connectionFile)
        {
            if (selection == null) throw new ArgumentNullException(nameof(selection));
            using (AcquireProjectLock())
            {
                RequireNoPending();
                var current = ReadCurrentFiles(out Dictionary<string, byte[]> currentBytes, true);
                if (!current.TryGetValue(ControllerCardPath, out string cardText))
                    throw new InvalidDataException("当前工程缺少运动卡配置，请先导入完整设备工程。");
                JObject card = ReadStrictObject(cardText, ControllerCardPath);
                if (!(card["motionCards"] is JArray cards) || cards.Count != 1 || !(cards[0] is JObject connection))
                    throw new InvalidDataException("请选择已有单卡映射的设备工程，当前操作不能生成或替换逻辑轴、IO 映射。");
                string oldPath = RequireAllowedPath(((string)connection["connectionConfigurationFile"])?.Replace('\\', '/'));
                // 旧映射只用于核对卡型；首次选卡必须生成明确的后端文件。
                string backend = current.TryGetValue(ControllerBackendPath, out string backendText)
                    ? (string)ReadStrictObject(backendText, ControllerBackendPath)["backend"] : null;
                bool softwareController = string.Equals(selection.Backend, "Virtual", StringComparison.OrdinalIgnoreCase);
                bool sameCard = string.Equals(selection.Vendor, (string)card["motionCardVendor"], StringComparison.Ordinal)
                    && string.Equals(selection.CardType, (string)card["motionCardType"], StringComparison.Ordinal)
                    && string.Equals(selection.AdapterType, (string)connection["adapterType"], StringComparison.Ordinal);
                string compatibility = _validateCard?.Invoke(selection);
                if (_validateCard == null || !string.IsNullOrEmpty(compatibility))
                    throw new InvalidDataException("所选控制器配置不受当前 Host 支持：" + (compatibility ?? "未提供兼容性检查。"));
                if (softwareController && (!sameCard || !softwarePort.HasValue || softwarePort.Value < 1 || softwarePort.Value > 65535))
                    throw new InvalidDataException("软件控制器须使用兼容的现有卡型映射和有效本机端口（1 至 65535）。");
                if (!softwareController && (!sameCard || !string.Equals(backend, selection.Backend, StringComparison.OrdinalIgnoreCase))
                    && string.IsNullOrWhiteSpace(connectionFile))
                    throw new InvalidDataException("更换厂商、卡型或硬件后端时，请明确选择目标控制器的连接配置 JSON。");

                string connectionPath = oldPath;
                var candidate = CopyCurrentProjectFiles(current, oldPath);
                if (!softwareController && !string.IsNullOrWhiteSpace(connectionFile))
                {
                    connectionPath = GetCandidateConnectionPath(selection.Backend);
                    candidate[connectionPath] = ReadConnectionFile(connectionFile);
                    if (!string.Equals(connectionPath, oldPath, StringComparison.OrdinalIgnoreCase)) candidate.Remove(oldPath);
                }
                if (!sameCard || (int?)card["axisCount"] != selection.AxisCount
                    || !string.Equals(connectionPath, oldPath, StringComparison.OrdinalIgnoreCase))
                {
                    card["motionCardVendor"] = selection.Vendor;
                    card["motionCardType"] = selection.CardType;
                    card["axisCount"] = selection.AxisCount;
                    connection["adapterType"] = selection.AdapterType;
                    connection["connectionConfigurationFile"] = connectionPath;
                    candidate[ControllerCardPath] = card.ToString(Formatting.Indented);
                }
                bool sameBackend = string.Equals(backend, selection.Backend, StringComparison.OrdinalIgnoreCase);
                if (!sameBackend || softwareController && ((int?)ReadStrictObject(backendText, ControllerBackendPath)["port"] ?? 18520) != softwarePort)
                {
                    var newBackend = new JObject { ["backend"] = selection.Backend };
                    if (softwareController) newBackend["port"] = softwarePort.Value;
                    candidate[ControllerBackendPath] = newBackend.ToString(Formatting.Indented);
                }
                if (!candidate.Any(item => !current.TryGetValue(item.Key, out string prior)
                    || !string.Equals(prior, item.Value, StringComparison.Ordinal)))
                    throw new InvalidOperationException("候选控制器配置与当前工程一致，没有需要应用的变更。");
                return CreatePreview(candidate, current, currentBytes, _machineId, ReadCurrentProjectIdentity(), true);
            }
        }

        /// <summary>复制完整预检所需文件，保留而不引入其他厂商的历史硬件文件。</summary>
        private static Dictionary<string, string> CopyCurrentProjectFiles(Dictionary<string, string> current, string connectionPath)
        {
            var hardware = new HashSet<string>(new[] { ControllerCardPath, "HardwareConfig/AxisParameters.json",
                "HardwareConfig/IoMapping.json", "HardwareConfig/SafetyInterlock.json", connectionPath }, StringComparer.OrdinalIgnoreCase);
            return current.Where(item => !item.Key.StartsWith("HardwareConfig/", StringComparison.OrdinalIgnoreCase)
                || hardware.Contains(item.Key)).ToDictionary(item => item.Key, item => item.Value, StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>从已校验后端名称确定候选连接文件名，不复制来源文件名或父路径。</summary>
        private static string GetCandidateConnectionPath(string backend)
        {
            if (string.IsNullOrWhiteSpace(backend) || !backend.All(char.IsLetterOrDigit))
                throw new InvalidDataException("控制器后端名称无效。");
            return "HardwareConfig/ControllerConnection." + backend + ".json";
        }

        /// <summary>只读取明确选中的 UTF-8 JSON，保留厂商字段并限制文件大小。</summary>
        private static string ReadConnectionFile(string filePath)
        {
            if (new FileInfo(filePath).Length > MaximumBytes) throw new InvalidDataException("厂商连接配置超过大小限制。");
            string content = File.ReadAllText(filePath, new UTF8Encoding(false, true));
            ReadStrictObject(content, "厂商连接配置");
            return content;
        }
    }
}
