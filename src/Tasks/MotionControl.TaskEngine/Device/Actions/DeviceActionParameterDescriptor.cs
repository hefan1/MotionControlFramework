using System;
using System.Globalization;

namespace MotionControl.TaskEngine.Device.Actions
{
    /// <summary>一个可编辑参数的稳定名称、显示名和基本值类型。</summary>
    public sealed class DeviceActionParameterDescriptor
    {
        public string Name { get; }
        public string DisplayName { get; }
        public DeviceActionParameterType Type { get; }
        public bool Required { get; }

        public DeviceActionParameterDescriptor(string name, string displayName, DeviceActionParameterType type,
            bool required = true)
        {
            if (!DeviceActionDescriptor.ValidId(name)) throw new ArgumentException("动作参数名无效。", nameof(name));
            if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("动作参数显示名称不能为空。", nameof(displayName));
            if (!Enum.IsDefined(typeof(DeviceActionParameterType), type)) throw new ArgumentException("动作参数类型无效。", nameof(type));
            Name = name; DisplayName = displayName; Type = type; Required = required;
        }

        internal string Check(string value)
        {
            if (value == null || value.Length == 0)
                return Required ? "参数 " + Name + " 不能为空。" : null;
            switch (Type)
            {
                case DeviceActionParameterType.String: return null;
                case DeviceActionParameterType.Boolean:
                    return bool.TryParse(value, out _) ? null : "参数 " + Name + " 必须是 true 或 false。";
                case DeviceActionParameterType.Integer:
                    return long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
                        ? null : "参数 " + Name + " 必须是整数。";
                case DeviceActionParameterType.Number:
                    return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                        && !double.IsNaN(number) && !double.IsInfinity(number)
                        ? null : "参数 " + Name + " 必须是有限数。";
                default: return "参数 " + Name + " 的类型无效。";
            }
        }
    }

    public enum DeviceActionParameterType { String, Boolean, Integer, Number }
}
