using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MotionControl.Framework.Contracts.Clearance;
using MotionControl.Framework.Contracts.Motion;
using MotionControl.Framework.Runtime.Configuration;
using MotionControl.TaskEngine.Catalog;
using MotionControl.TaskEngine.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MotionControl.EquipmentProjects.Preparation
{
    /// <summary>
    /// 读取设备工程中固定的清料动作清单，转换为 Runtime 的受控清料计划。
    /// 缺少文件表示本设备没有自动清料方案；文件存在但任何引用或条件不完整时立即拒绝装配。
    /// </summary>
    public static class TaskControlledClearanceLoader
    {
        public const string ConfigurationPath = "Parameters/TaskClearance.json";

        public static IReadOnlyList<ControlledClearanceProfile> Load(MachineConfigurationStore store, string machineId)
        {
            if (store == null) throw new ArgumentNullException(nameof(store));
            string path = Path.Combine(store.GetMachineDirectory(machineId), ConfigurationPath.Replace('/', Path.DirectorySeparatorChar));
            FileAttributes attributes;
            try { attributes = File.GetAttributes(path); }
            catch (FileNotFoundException) { return System.Array.Empty<ControlledClearanceProfile>(); }
            catch (DirectoryNotFoundException) { return System.Array.Empty<ControlledClearanceProfile>(); }
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0)
                throw new InvalidDataException("清料配置必须是普通文件：" + path);
            if (new FileInfo(path).Length > 1024 * 1024)
                throw new InvalidDataException("清料配置超过 1 MiB：" + path);

            JObject document;
            using (var input = new StringReader(File.ReadAllText(path, new UTF8Encoding(false, true))))
            using (var reader = new JsonTextReader(input) { MaxDepth = 64, DateParseHandling = DateParseHandling.None })
            {
                document = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
                if (reader.Read()) throw new InvalidDataException("清料配置包含多余 JSON 内容。 ");
            }
            Fields(document, "清料配置", "schemaVersion", "profiles");
            if (Integer(document, "schemaVersion", "清料配置") != 1)
                throw new InvalidDataException("清料配置只支持 schemaVersion 1。");
            JArray profiles = Array(document, "profiles", "清料配置", 32);
            if (profiles.Count == 0) return System.Array.Empty<ControlledClearanceProfile>();

            var namedResources = new TaskMachineConfigurationStore(store).LoadNamedResources(machineId);
            TaskResourceCatalog catalog = new TaskResourceCatalogLoader(store).Load(machineId, namedResources);
            var result = new List<ControlledClearanceProfile>();
            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (JToken token in profiles)
            {
                JObject item = Object(token, "清料方案");
                string id = String(item, "id", "清料方案");
                if (!ids.Add(id)) throw new InvalidDataException("清料方案编号重复：" + id);
                try { result.Add(ReadProfile(item, catalog)); }
                catch (Exception error) when (error is ArgumentException || error is InvalidDataException)
                { throw new InvalidDataException("清料方案 '" + id + "' 无效：" + error.Message, error); }
            }
            return result.AsReadOnly();
        }

        private static ControlledClearanceProfile ReadProfile(JObject item, TaskResourceCatalog catalog)
        {
            Fields(item, "清料方案", "id", "axisLimits", "sharedResources", "sharedFeedback", "recovery", "actions");
            string id = String(item, "id", "清料方案");
            var limits = ReadAxisLimits(Array(item, "axisLimits", id, 64), catalog);
            string[] sharedResources = Names(Array(item, "sharedResources", id, 64), id + "/共享资源");
            var sharedFeedback = ReadSharedFeedback(Array(item, "sharedFeedback", id, 64), catalog);
            var recovery = ReadRecovery(Object(item["recovery"], id + "/恢复条件"), catalog);
            JArray actionItems = Array(item, "actions", id, 64);
            var actions = new List<ControlledClearanceAction>();
            foreach (JToken token in actionItems)
                actions.Add(ReadAction(Object(token, id + "/动作"), catalog));
            var profile = new ControlledClearanceProfile(id, new ControlledClearancePlan(actions, sharedResources),
                recovery, limits, sharedFeedback);
            foreach (string name in profile.RequiredResources)
                if (!catalog.Resources.Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("清料占用未在任务资源目录声明：" + name);
            return profile;
        }

        private static IReadOnlyList<ClearanceAxisLimit> ReadAxisLimits(JArray items, TaskResourceCatalog catalog)
        {
            var result = new List<ClearanceAxisLimit>();
            foreach (JToken token in items)
            {
                JObject item = Object(token, "清料轴边界");
                Fields(item, "清料轴边界", "name", "minimum", "maximum", "maximumSpeed", "maximumAcceleration", "maximumDeceleration");
                string name = String(item, "name", "清料轴边界");
                TaskAxisInfo axis;
                if (!catalog.Axes.TryGetValue(name, out axis) || string.IsNullOrWhiteSpace(axis.EngineeringUnit)
                    || !axis.MinimumPosition.HasValue || !axis.MaximumPosition.HasValue)
                    throw new InvalidDataException("清料轴缺少已映射的工程单位或行程：" + name);
                var limit = new ClearanceAxisLimit(name, Number(item, "minimum", name), Number(item, "maximum", name),
                    Number(item, "maximumSpeed", name), Number(item, "maximumAcceleration", name), Number(item, "maximumDeceleration", name));
                if (limit.Minimum < axis.MinimumPosition.Value || limit.Maximum > axis.MaximumPosition.Value)
                    throw new InvalidDataException("清料轴安全边界超出已映射行程：" + name);
                result.Add(limit);
            }
            if (result.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != result.Count)
                throw new InvalidDataException("清料轴安全边界重复。 ");
            return result;
        }

        private static IReadOnlyList<ClearanceSharedFeedback> ReadSharedFeedback(JArray items, TaskResourceCatalog catalog)
        {
            var result = new List<ClearanceSharedFeedback>();
            foreach (JToken token in items)
            {
                JObject item = Object(token, "清料共享区域");
                Fields(item, "清料共享区域", "resourceName", "inputs");
                string name = String(item, "resourceName", "清料共享区域");
                if (!catalog.Resources.Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("清料共享区域未在任务资源目录声明：" + name);
                result.Add(new ClearanceSharedFeedback(name, ReadInputs(Array(item, "inputs", name, 64), catalog)));
            }
            return result;
        }

        private static ControlledClearanceRecovery ReadRecovery(JObject item, TaskResourceCatalog catalog)
        {
            Fields(item, "清料恢复条件", "inputs", "axes", "outputs");
            var outputs = new List<ClearanceRecoveryOutput>();
            foreach (JToken token in Array(item, "outputs", "清料恢复条件", 64))
            {
                JObject output = Object(token, "清料恢复输出");
                Fields(output, "清料恢复输出", "name", "value");
                string name = String(output, "name", "清料恢复输出");
                RequireOutput(catalog, name);
                outputs.Add(new ClearanceRecoveryOutput(name, Boolean(output, "value", name)));
            }
            return new ControlledClearanceRecovery(ReadInputs(Array(item, "inputs", "清料恢复条件", 64), catalog),
                ReadAxes(Array(item, "axes", "清料恢复条件", 64), catalog), outputs);
        }

        private static ControlledClearanceAction ReadAction(JObject item, TaskResourceCatalog catalog)
        {
            string kind = String(item, "kind", "清料动作");
            string name = String(item, "name", "清料动作");
            bool move = string.Equals(kind, "MoveAbsolute", StringComparison.Ordinal);
            bool output = string.Equals(kind, "SetOutput", StringComparison.Ordinal);
            if (!move && !output) throw new InvalidDataException("清料动作类型不受支持：" + kind);
            if (move)
                Fields(item, name, "kind", "name", "axis", "target", "tolerance", "speed", "acceleration", "deceleration",
                    "inputs", "axes", "maintainInputs", "maintainAxes", "maintainOutputs", "timeoutMs");
            else
                Fields(item, name, "kind", "name", "output", "beforeValue", "value", "completionInputs", "completionConflicts",
                    "inputs", "axes", "maintainInputs", "maintainAxes", "maintainOutputs", "timeoutMs");
            var inputs = ReadInputs(Array(item, "inputs", name, 64), catalog);
            var axes = ReadAxes(Array(item, "axes", name, 64), catalog);
            var maintainInputs = ReadInputs(Array(item, "maintainInputs", name, 64), catalog);
            var maintainAxes = ReadAxes(Array(item, "maintainAxes", name, 64), catalog);
            var maintainOutputs = ReadOutputs(Array(item, "maintainOutputs", name, 64), catalog);
            int timeoutMs = Integer(item, "timeoutMs", name);
            if (timeoutMs < 1 || timeoutMs > 3600000) throw new InvalidDataException(name + " 的超时必须在 1 至 3600000 ms。 ");
            TimeSpan timeout = TimeSpan.FromMilliseconds(timeoutMs);
            if (move)
            {
                string axis = String(item, "axis", name); RequireAxis(catalog, axis);
                return new ClearanceAbsoluteMove(name, axis, Number(item, "target", name), Number(item, "tolerance", name),
                    new AxisMotionProfile(Number(item, "speed", name), Number(item, "acceleration", name), Number(item, "deceleration", name)),
                    inputs, axes, timeout, maintainInputs, maintainAxes, maintainOutputs);
            }
            string outputName = String(item, "output", name); RequireOutput(catalog, outputName);
            var conflicts = new List<ClearanceInputConflict>();
            foreach (JToken token in Array(item, "completionConflicts", name, 64))
            {
                JObject conflict = Object(token, name + "/反馈冲突");
                Fields(conflict, name + "/反馈冲突", "first", "second");
                conflicts.Add(new ClearanceInputConflict(String(conflict, "first", name), String(conflict, "second", name)));
            }
            return new ClearanceSetOutput(name, outputName, Boolean(item, "beforeValue", name), Boolean(item, "value", name),
                inputs, axes, ReadInputs(Array(item, "completionInputs", name, 64), catalog), timeout,
                conflicts, maintainInputs, maintainAxes, maintainOutputs);
        }

        private static IReadOnlyList<ClearanceInputCondition> ReadInputs(JArray items, TaskResourceCatalog catalog)
        {
            var result = new List<ClearanceInputCondition>();
            foreach (JToken token in items)
            {
                JObject item = Object(token, "清料输入条件"); Fields(item, "清料输入条件", "name", "expected");
                string name = String(item, "name", "清料输入条件");
                if (!catalog.Inputs.Contains(name, StringComparer.OrdinalIgnoreCase))
                    throw new InvalidDataException("清料输入未映射：" + name);
                result.Add(new ClearanceInputCondition(name, Boolean(item, "expected", name)));
            }
            return result;
        }

        private static IReadOnlyList<ClearanceAxisCondition> ReadAxes(JArray items, TaskResourceCatalog catalog)
        {
            var result = new List<ClearanceAxisCondition>();
            foreach (JToken token in items)
            {
                JObject item = Object(token, "清料轴条件"); Fields(item, "清料轴条件", "name", "minimum", "maximum");
                string name = String(item, "name", "清料轴条件"); RequireAxis(catalog, name);
                result.Add(new ClearanceAxisCondition(name, Number(item, "minimum", name), Number(item, "maximum", name)));
            }
            return result;
        }

        private static IReadOnlyList<ClearanceOutputCondition> ReadOutputs(JArray items, TaskResourceCatalog catalog)
        {
            var result = new List<ClearanceOutputCondition>();
            foreach (JToken token in items)
            {
                JObject item = Object(token, "清料输出保持条件"); Fields(item, "清料输出保持条件", "name", "expected");
                string name = String(item, "name", "清料输出保持条件"); RequireOutput(catalog, name);
                result.Add(new ClearanceOutputCondition(name, Boolean(item, "expected", name)));
            }
            return result;
        }

        private static void RequireAxis(TaskResourceCatalog catalog, string name)
        { if (!catalog.Axes.ContainsKey(name)) throw new InvalidDataException("清料轴未映射：" + name); }
        private static void RequireOutput(TaskResourceCatalog catalog, string name)
        { if (!catalog.Outputs.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("清料输出未映射：" + name); }

        private static string[] Names(JArray items, string context)
        { return items.Select(item => item.Type == JTokenType.String ? (string)item : throw new InvalidDataException(context + " 名称必须为字符串。 ")).ToArray(); }
        private static JObject Object(JToken token, string context)
        { return token as JObject ?? throw new InvalidDataException(context + " 必须是对象。 "); }
        private static JArray Array(JObject item, string name, string context, int maximum)
        {
            var values = item[name] as JArray ?? throw new InvalidDataException(context + " 缺少数组 " + name + "。 ");
            if (values.Count > maximum) throw new InvalidDataException(context + "/" + name + " 超过 " + maximum + " 项。 ");
            return values;
        }
        private static string String(JObject item, string name, string context)
        {
            JToken value = item[name];
            if (value?.Type != JTokenType.String || string.IsNullOrWhiteSpace((string)value) || (string)value != ((string)value).Trim())
                throw new InvalidDataException(context + " 缺少有效名称 " + name + "。 ");
            return (string)value;
        }
        private static int Integer(JObject item, string name, string context)
        { if (item[name]?.Type != JTokenType.Integer) throw new InvalidDataException(context + "/" + name + " 必须是整数。 "); return (int)item[name]; }
        private static bool Boolean(JObject item, string name, string context)
        { if (item[name]?.Type != JTokenType.Boolean) throw new InvalidDataException(context + "/" + name + " 必须是布尔值。 "); return (bool)item[name]; }
        private static double Number(JObject item, string name, string context)
        {
            JToken value = item[name];
            if (value?.Type != JTokenType.Integer && value?.Type != JTokenType.Float)
                throw new InvalidDataException(context + "/" + name + " 必须是数字。 ");
            double number = (double)value;
            if (double.IsNaN(number) || double.IsInfinity(number)) throw new InvalidDataException(context + "/" + name + " 必须是有限数。 ");
            return number;
        }
        private static void Fields(JObject item, string context, params string[] allowed)
        {
            foreach (JProperty property in item.Properties())
                if (!allowed.Contains(property.Name, StringComparer.Ordinal))
                    throw new InvalidDataException(context + " 包含未知字段：" + property.Name);
        }
    }
}
