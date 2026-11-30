using System;
using System.Collections.Generic;
using System.Linq;

namespace MotionControl.TaskEngine.Device.Actions
{
    /// <summary>设备类库显式提供的动作声明；不含流程编排或任意 CLR 类型装载。</summary>
    public sealed class DeviceActionDescriptor
    {
        private readonly Func<IReadOnlyDictionary<string, string>, string> _validateParameters;
        private readonly Func<IReadOnlyDictionary<string, string>, IReadOnlyList<string>> _resolveResources;

        public string Id { get; }
        public string DisplayName { get; }
        public IReadOnlyList<DeviceActionParameterDescriptor> Parameters { get; }
        public IReadOnlyList<string> RequiredResources { get; }
        public IReadOnlyList<string> RequiredCapabilities { get; }

        /// <summary>固定资源与按参数求得的资源都会在动作开始前整组占用；自定义校验返回错误文字或 null。</summary>
        public DeviceActionDescriptor(string id, string displayName,
            IEnumerable<DeviceActionParameterDescriptor> parameters,
            IEnumerable<string> requiredResources, IEnumerable<string> requiredCapabilities,
            Func<IReadOnlyDictionary<string, string>, string> validateParameters = null,
            Func<IReadOnlyDictionary<string, string>, IReadOnlyList<string>> resolveResources = null)
        {
            if (!ValidId(id)) throw new ArgumentException("设备动作 ID 无效。", nameof(id));
            if (string.IsNullOrWhiteSpace(displayName)) throw new ArgumentException("设备动作显示名称不能为空。", nameof(displayName));
            var listedParameters = (parameters ?? throw new ArgumentNullException(nameof(parameters))).ToList();
            if (listedParameters.Any(item => item == null)
                || listedParameters.Select(item => item.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != listedParameters.Count)
                throw new ArgumentException("设备动作参数名为空或重复。", nameof(parameters));
            var resources = (requiredResources ?? throw new ArgumentNullException(nameof(requiredResources))).ToList();
            var capabilities = (requiredCapabilities ?? throw new ArgumentNullException(nameof(requiredCapabilities))).ToList();
            if (resources.Any(string.IsNullOrWhiteSpace) || resources.Select(item => item.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Count() != resources.Count)
                throw new ArgumentException("动作资源名称为空或重复。", nameof(requiredResources));
            if (capabilities.Any(item => !ValidId(item)) || capabilities.Distinct(StringComparer.OrdinalIgnoreCase).Count() != capabilities.Count)
                throw new ArgumentException("动作能力名称无效或重复。", nameof(requiredCapabilities));
            Id = id; DisplayName = displayName;
            Parameters = listedParameters.AsReadOnly(); RequiredResources = resources.AsReadOnly(); RequiredCapabilities = capabilities.AsReadOnly();
            _validateParameters = validateParameters; _resolveResources = resolveResources;
        }

        internal static bool ValidId(string value)
        {
            return !string.IsNullOrWhiteSpace(value) && value == value.Trim()
                && value.All(character => char.IsLetterOrDigit(character) || character == '.' || character == '_' || character == '-');
        }

        /// <summary>拒绝未知、缺失、类型错误及设备自定义无效参数。</summary>
        public string CheckParameters(IReadOnlyDictionary<string, string> values)
        {
            if (values == null) return "动作参数对象不能为空。";
            foreach (string name in values.Keys)
                if (!Parameters.Any(item => string.Equals(item.Name, name, StringComparison.Ordinal)))
                    return "未登记的动作参数：" + name;
            foreach (DeviceActionParameterDescriptor parameter in Parameters)
            {
                values.TryGetValue(parameter.Name, out string value);
                string error = parameter.Check(value);
                if (error != null) return error;
            }
            return _validateParameters?.Invoke(values);
        }

        /// <summary>从已校验参数得出完整占用；动态资源名称由设备动作登记代码提供。</summary>
        public IReadOnlyList<string> ResolveResources(IReadOnlyDictionary<string, string> values)
        {
            var resources = new List<string>(RequiredResources);
            if (_resolveResources != null)
            {
                IReadOnlyList<string> dynamic = _resolveResources(values);
                if (dynamic == null) throw new InvalidOperationException("动作 " + Id + " 的资源解析返回 null。");
                resources.AddRange(dynamic);
            }
            if (resources.Any(string.IsNullOrWhiteSpace) || resources.Distinct(StringComparer.OrdinalIgnoreCase).Count() != resources.Count)
                throw new InvalidOperationException("动作 " + Id + " 所需资源为空或重复。");
            return resources.AsReadOnly();
        }
    }
}
