using System;
using System.Collections.Generic;
using System.Linq;
using MotionControl.TaskEngine.Catalog;

namespace MotionControl.TaskEngine.Machine
{
    /// <summary>共用机构只能引用本设备已有对象；分组不会授予动作许可或代替任务资源作用域。</summary>
    public static class TaskSharedMechanismValidator
    {
        public static IReadOnlyList<string> Validate(TaskMachineConfiguration machine, TaskResourceCatalog catalog)
        {
            var errors = new List<string>();
            if (machine.SharedMechanisms == null || machine.SharedMechanisms.Count > 64)
            { errors.Add("共用机构必须是列表，且最多 64 项。"); return errors.AsReadOnly(); }
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var stations = machine.Stations?.Where(station => station != null).ToList() ?? new List<StationTaskConfiguration>();
            foreach (var mechanism in machine.SharedMechanisms)
            {
                if (mechanism == null || !NameValid(mechanism.Id) || !NameValid(mechanism.Name) || !ids.Add(mechanism.Id))
                { errors.Add("共用机构标识或名称无效，或标识重复。"); continue; }
                string prefix = "共用机构「" + mechanism.Name + "」：";
                CheckNames(mechanism.StationIds, stations.Select(station => station.StationId), prefix + "关联工位", errors);
                CheckNames(mechanism.AxisNames, catalog.Axes.Keys, prefix + "关联轴", errors);
                CheckNames(mechanism.InputNames, catalog.Inputs, prefix + "关联输入", errors);
                CheckNames(mechanism.OutputNames, catalog.Outputs, prefix + "关联输出", errors);
                CheckNames(mechanism.ResourceNames, catalog.Resources, prefix + "关联资源", errors);
                CheckNames(mechanism.PreparationIds, null, prefix + "准备项", errors);
                if (mechanism.TeachPoints == null || mechanism.TeachPoints.Count > 128)
                    errors.Add(prefix + "示教点引用必须是列表，且最多 128 项。");
                else
                {
                    var pointKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var point in mechanism.TeachPoints)
                        if (point == null || !NameValid(point.AxisName) || !NameValid(point.PointId)
                            || mechanism.AxisNames == null || !mechanism.AxisNames.Contains(point.AxisName, StringComparer.OrdinalIgnoreCase)
                            || !pointKeys.Add(point.AxisName.Length + ":" + point.AxisName + point.PointId)
                            || !catalog.TeachPoints.Any(candidate => string.Equals(candidate.AxisName, point.AxisName, StringComparison.OrdinalIgnoreCase)
                                && string.Equals(candidate.PointId, point.PointId, StringComparison.OrdinalIgnoreCase)))
                            errors.Add(prefix + "示教点必须唯一引用关联轴已有的点位。");
                }
                if (mechanism.Actions == null || mechanism.Actions.Count > 64)
                { errors.Add(prefix + "动作引用必须是列表，且最多 64 项。"); continue; }
                var actionKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var action in mechanism.Actions)
                {
                    var owner = stations.FirstOrDefault(station => action != null
                        && string.Equals(station.StationId, action.StationId, StringComparison.OrdinalIgnoreCase));
                    if (action == null || owner == null || !NameValid(action.ActionId)
                        || mechanism.StationIds == null || !mechanism.StationIds.Contains(owner.StationId, StringComparer.OrdinalIgnoreCase)
                        || !actionKeys.Add(owner.StationId.Length + ":" + owner.StationId + action.ActionId)
                        || owner.OperatorActions?.Count(item => item != null && string.Equals(item.ActionId, action.ActionId, StringComparison.OrdinalIgnoreCase)) != 1)
                        errors.Add(prefix + "动作必须唯一引用关联工位已有的独立操作：" + action?.StationId + " / " + action?.ActionId);
                }
            }
            return errors.AsReadOnly();
        }

        public static IReadOnlyList<string> ValidatePreparations(TaskMachineConfiguration machine, IEnumerable<string> preparationIds)
        {
            var errors = new List<string>();
            var valid = new HashSet<string>(preparationIds ?? new string[0], StringComparer.OrdinalIgnoreCase);
            foreach (var mechanism in machine.SharedMechanisms ?? new List<TaskSharedMechanismConfiguration>())
                if (mechanism != null)
                    foreach (string id in mechanism.PreparationIds ?? new List<string>())
                        if (!valid.Contains(id)) errors.Add("共用机构「" + mechanism.Name + "」的准备项不存在：" + id);
            return errors.AsReadOnly();
        }

        private static void CheckNames(IReadOnlyList<string> names, IEnumerable<string> existing, string title, ICollection<string> errors)
        {
            if (names == null || names.Count > 128) { errors.Add(title + "必须是列表，且最多 128 项。"); return; }
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var valid = existing == null ? null : new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
            foreach (string name in names)
                if (!NameValid(name) || !seen.Add(name) || valid != null && !valid.Contains(name))
                    errors.Add(title + "无效、重复或引用不存在：" + name);
        }

        private static bool NameValid(string value) => !string.IsNullOrWhiteSpace(value) && value == value.Trim();
    }
}
