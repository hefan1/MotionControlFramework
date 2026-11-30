using System;
using System.IO;
using Newtonsoft.Json.Linq;

namespace MotionControl.EquipmentProjects
{
    /// <summary>v2 工程根入口保存的唯一设备身份；运行目录编号与设备标识分别保存。</summary>
    public sealed class EquipmentProjectIdentity
    {
        internal const string Format = "MotionControlEquipmentProject";

        internal EquipmentProjectIdentity(string machineId, string equipmentId, string name)
        { MachineId = machineId; EquipmentId = equipmentId; Name = name; }

        public string MachineId { get; }
        public string EquipmentId { get; }
        public string Name { get; }

        internal static EquipmentProjectIdentity Parse(JObject document, string expectedMachineId)
        {
            if (document == null) throw new InvalidDataException("工程入口缺少设备身份。");
            if (document["schemaVersion"]?.Type != JTokenType.Integer || (int)document["schemaVersion"] != 2)
                throw new InvalidDataException("设备工程入口只支持 v2/task-only；v1 请归档后另建工程，不会自动迁移或删除。");
            if ((string)document["format"] != Format || document["machineId"]?.Type != JTokenType.String
                || !string.Equals((string)document["machineId"], expectedMachineId, StringComparison.Ordinal))
                throw new InvalidDataException("设备工程入口格式或运行实例标识无效。");
            if (document["definition"] != null || document["executionOwner"] != null)
                throw new InvalidDataException("v2 工程入口不能声明旧设备定义或执行方式。");
            if (document["equipmentId"]?.Type != JTokenType.String)
                throw new InvalidDataException("设备工程入口缺少设备标识。");
            string equipmentId;
            try { equipmentId = MachineProjectCreationService.ValidateEquipmentId((string)document["equipmentId"]); }
            catch (ArgumentException error) { throw new InvalidDataException("设备工程入口的设备标识无效。", error); }
            if (!string.Equals(equipmentId, (string)document["equipmentId"], StringComparison.Ordinal))
                throw new InvalidDataException("设备工程入口的设备标识不能包含首尾空白。");
            if (document["name"]?.Type != JTokenType.String)
                throw new InvalidDataException("设备工程入口的设备名称无效。");
            string name = (string)document["name"];
            if (string.IsNullOrWhiteSpace(name)
                || name != name.Trim() || name.Length > 80 || Array.Exists(name.ToCharArray(), char.IsControl))
                throw new InvalidDataException("设备工程入口的设备名称无效。");
            return new EquipmentProjectIdentity(expectedMachineId, equipmentId, name);
        }

        internal JObject ToPackageDocument()
        {
            return new JObject { ["schemaVersion"] = 2, ["format"] = Format,
                ["machineId"] = MachineId, ["equipmentId"] = EquipmentId, ["name"] = Name };
        }
    }
}
