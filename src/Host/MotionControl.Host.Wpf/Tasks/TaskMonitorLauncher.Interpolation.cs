using System;
using System.Collections.Generic;
using System.IO;
using MotionControl.Framework.Contracts.Configuration;
using Newtonsoft.Json.Linq;

namespace MotionControl.Host.Wpf.Tasks
{
    internal sealed partial class TaskMonitorLauncher
    {
        /// <summary>按当前工程读取供插补几何预演引用的输出映射；不访问实际 IO。</summary>
        internal IReadOnlyList<DigitalIoHardwareDefinition> ReadInterpolationOutputs()
        {
            if (!IsControllerConnected() || _closingTaskSession) return null;
            var document = _store.LoadJson<JObject>(_machineId, "HardwareConfig/IoMapping.json");
            if (document["schemaVersion"]?.Type != JTokenType.Integer || (int)document["schemaVersion"] != 1
                || !(document["digitalOutputs"] is JArray outputs))
                throw new InvalidDataException("输出映射格式无效。");
            var result = new List<DigitalIoHardwareDefinition>();
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var channels = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var token in outputs)
            {
                if (!(token is JObject item)) throw new InvalidDataException("输出映射包含无效记录。");
                string name = (string)item["name"];
                if (string.IsNullOrWhiteSpace(name)) continue;
                string controller = (string)item["controllerId"];
                if (name != name.Trim() || string.IsNullOrWhiteSpace(controller)
                    || item["channel"]?.Type != JTokenType.Integer || (int)item["channel"] < 0
                    || item["activeHigh"]?.Type != JTokenType.Boolean)
                    throw new InvalidDataException("输出映射的名称、控制器、通道或极性无效：" + name);
                int channel = (int)item["channel"];
                if (!names.Add(name) || !channels.Add(controller + "\0" + channel))
                    throw new InvalidDataException("输出映射名称或物理通道重复：" + name);
                result.Add(new DigitalIoHardwareDefinition { Name = name, ControllerId = controller,
                    Channel = channel, ActiveHigh = (bool)item["activeHigh"] });
            }
            return result;
        }
    }
}
