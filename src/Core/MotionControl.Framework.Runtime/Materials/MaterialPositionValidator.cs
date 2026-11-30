using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.Framework.Contracts.Variables;

namespace MotionControl.Framework.Runtime.Materials
{
    /// <summary>独立校验占料位置配置；不读取当前反馈，也不改写设备变量。</summary>
    public static class MaterialPositionValidator
    {
        public static IReadOnlyList<string> ValidateStructure(MaterialPositionConfiguration configuration)
        {
            var errors = new List<string>();
            if (configuration == null || configuration.SchemaVersion != 1 || configuration.Positions == null)
            {
                errors.Add("物料位置配置格式无效或版本不受支持。");
                return errors.AsReadOnly();
            }
            if (configuration.Revision < 0)
                errors.Add("物料位置配置版本无效。");
            if (configuration.UnknownFields?.Count > 0)
                errors.Add("物料位置配置包含当前版本不支持的字段："
                    + string.Join("、", configuration.UnknownFields.Keys));
            if (configuration.Positions.Count > 256)
                errors.Add("物料位置最多配置 256 个。");
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var occupiedVariables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var emptyInputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (MaterialPositionDefinition position in configuration.Positions)
            {
                if (position == null)
                {
                    errors.Add("物料位置不能包含空记录。");
                    continue;
                }
                string prefix = "物料位置 " + (position.Id ?? "(未命名)") + "：";
                if (position.UnknownFields?.Count > 0)
                    errors.Add(prefix + "包含当前版本不支持的字段："
                        + string.Join("、", position.UnknownFields.Keys));
                if (!Valid(position.Id) || !ids.Add(position.Id))
                    errors.Add(prefix + "标识无效或重复。");
                if (!Valid(position.Name) || !Valid(position.StationId))
                    errors.Add(prefix + "名称或所属工位无效。");
                if (!Valid(position.OccupiedVariableName)
                    || !occupiedVariables.Add(position.OccupiedVariableName))
                    errors.Add(prefix + "占料变量无效或被多个位置共用。");
                if (string.IsNullOrWhiteSpace(position.EmptyInputName))
                {
                    if (position.EmptyInputName != null && position.EmptyInputName.Length > 0
                        || position.EmptyInputExpected.HasValue)
                        errors.Add(prefix + "未配置无料输入时不能填写期望状态。");
                }
                else if (!Valid(position.EmptyInputName) || !position.EmptyInputExpected.HasValue
                    || !emptyInputs.Add(position.EmptyInputName))
                    errors.Add(prefix + "无料输入、期望状态无效或输入被多个位置共用。");
            }
            return errors.AsReadOnly();
        }

        /// <summary>核对工位、布尔占料变量和实际 DI 目录；引用失效时不得应用配置。</summary>
        public static IReadOnlyList<string> ValidateBindings(MaterialPositionConfiguration configuration,
            IEnumerable<string> stationIds, IEnumerable<DeviceVariableDefinition> variables,
            IEnumerable<string> digitalInputNames)
        {
            if (stationIds == null) throw new ArgumentNullException(nameof(stationIds));
            if (variables == null) throw new ArgumentNullException(nameof(variables));
            if (digitalInputNames == null) throw new ArgumentNullException(nameof(digitalInputNames));
            var errors = ValidateStructure(configuration).ToList();
            if (errors.Count != 0) return errors.AsReadOnly();
            var stations = new HashSet<string>(stationIds.Where(Valid), StringComparer.OrdinalIgnoreCase);
            var inputs = new HashSet<string>(digitalInputNames.Where(Valid), StringComparer.OrdinalIgnoreCase);
            var definitions = variables.Where(item => item != null && Valid(item.Name))
                .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.OrdinalIgnoreCase);
            foreach (MaterialPositionDefinition position in configuration.Positions)
            {
                string prefix = "物料位置 " + position.Id + "：";
                if (!stations.Contains(position.StationId))
                    errors.Add(prefix + "所属工位不存在：" + position.StationId);
                if (!definitions.TryGetValue(position.OccupiedVariableName, out List<DeviceVariableDefinition> matches)
                    || matches.Count != 1 || !string.Equals(matches[0].DataType, "Boolean", StringComparison.OrdinalIgnoreCase))
                    errors.Add(prefix + "占料变量必须唯一且为 Boolean：" + position.OccupiedVariableName);
                if (!string.IsNullOrEmpty(position.EmptyInputName) && !inputs.Contains(position.EmptyInputName))
                    errors.Add(prefix + "无料输入未配置为逻辑 DI：" + position.EmptyInputName);
            }
            return errors.AsReadOnly();
        }

        private static bool Valid(string value)
        {
            return !string.IsNullOrWhiteSpace(value) && value.Length <= 160 && value == value.Trim()
                && value.All(character => !char.IsControl(character));
        }
    }
}
